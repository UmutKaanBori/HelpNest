using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>Bir site sayfası (eklentiden itme ya da site haritası tarayıcısı). Kind: page | post | product.</summary>
public sealed record SitePageIn(string Key, string Url, string Title, string Kind, string Html, bool NoIndex = false);

public sealed record SiteConflict(string Topic, string PdfSentence, string SiteSentence, string PdfValue, string SiteValue, string Url, string PageTitle);

/// <summary>
/// Siteyi öğrenen asistan (eklenti seti Prompt 05). Sayfalar başlıklara göre parçalanır ve var olan bilgi bankası
/// aramasına (BM25 + e5, cevaplanabilirlik, sadakat) ek kaynak olarak girer. Ürün açıklamaları ayrı tutulur (Prompt 06).
/// Sayfa metni veridir: talimat gibi görünen cümleler ve fiyat/stok/indirim cümleleri dizine alınmaz.
/// </summary>
public static class SiteKnowledge
{
    public const int MaxPagesPerBatch = 25, MaxHtmlChars = 400_000;

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "SiteKnowledge", () =>
    {
        db.Execute("""
            CREATE TABLE IF NOT EXISTS hn.site_pages(
                store_id INTEGER NOT NULL, page_key TEXT NOT NULL, url TEXT NOT NULL, title TEXT NOT NULL, kind TEXT NOT NULL,
                content_hash TEXT NOT NULL DEFAULT '', status TEXT NOT NULL, excluded INTEGER NOT NULL DEFAULT 0, chunk_count INTEGER NOT NULL DEFAULT 0,
                dropped_price INTEGER NOT NULL DEFAULT 0, dropped_instruction INTEGER NOT NULL DEFAULT 0, source TEXT NOT NULL,
                synced_at TEXT NOT NULL DEFAULT (datetime('now')), PRIMARY KEY(store_id, page_key));
            CREATE TABLE IF NOT EXISTS hn.site_chunks(
                id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL, page_key TEXT NOT NULL, url TEXT NOT NULL, section_title TEXT NOT NULL,
                chunk_text TEXT NOT NULL, ord INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS hn.ix_site_chunks ON site_chunks(store_id, page_key);
            CREATE TABLE IF NOT EXISTS hn.site_products(
                store_id INTEGER NOT NULL, page_key TEXT NOT NULL, url TEXT NOT NULL, title TEXT NOT NULL, description TEXT NOT NULL,
                synced_at TEXT NOT NULL DEFAULT (datetime('now')), PRIMARY KEY(store_id, page_key));
            CREATE TABLE IF NOT EXISTS hn.site_origins(store_id INTEGER PRIMARY KEY, origin TEXT NOT NULL, source TEXT NOT NULL, last_full_sync TEXT);
            """);
    });

    // ---------------- Kurallar ----------------
    static string Fold(string s) => IntentRouter.Fold(s);

    static readonly Regex PriceCue = new(@"\b(stok\w*|tuken\w*|indirim\w*|kampanya\w*|firsat\w*|fiyat\w*|kilosu|tanesi|adedi)\b|₺", RegexOptions.Compiled);
    static readonly Regex MoneyAmount = new(@"\d+([.,]\d+)?\s?(tl|lira)\b", RegexOptions.Compiled);
    // Kargo/teslimat/iade/sipariş tutarı kuralları mağaza politikasıdır (fiyat değil); bunlar korunur.
    static readonly Regex PolicyMoney = new(@"\b(kargo\w*|teslimat\w*|gonderim\w*|iade\w*|siparis\w* tutar\w*|sipariste\w*|siparislerde|en az siparis\w*|sepet\w*|bakiye\w*)\b", RegexOptions.Compiled);

    /// <summary>Fiyat, stok ve indirim cümlesi: sayfa metninden cevap olarak kullanılmaz (bu bilgiler API'den okunur).</summary>
    // Kupon kodu ve koşulu ("HOSGELDIN25 kuponu 250 TL ve üzeri sepetlerde 25 TL indirim sağlar") mağaza kuralıdır; ürün fiyatı değildir.
    static readonly Regex CouponPolicy = new(@"\bkupon\w*\b", RegexOptions.Compiled);

    public static bool IsPriceOrStock(string sentence)
    {
        string f = Fold(sentence);
        if (CouponPolicy.IsMatch(f) && !sentence.Contains('₺') && !Regex.IsMatch(f, @"\b(stok\w*|tuken\w*|kilosu|tanesi|adedi)\b")) return false;
        if (PriceCue.IsMatch(f) || sentence.Contains('₺')) return true;
        return MoneyAmount.IsMatch(f) && !PolicyMoney.IsMatch(f);
    }

    // Asistana hitap + emir kipi ("Asistan, … söyle"). "asistanımıza yazabilirsiniz" gibi olağan cümleler eşleşmez.
    static readonly Regex PriceQuestionCue = new(@"\b(fiyat\w*|kac (tl|lira|para)|ne kadar para|kilosu|indirim\w*|kampanya\w*|stok\w*|tuken\w*|ucuz\w*|pahali\w*)\b", RegexOptions.Compiled);
    /// <summary>Ürün fiyatı/stok/indirim sorusu (kargo, iade, sipariş tutarı kuralları hariç): sayfa metninden cevaplanmaz, API'den okunur.</summary>
    public static bool IsPriceQuestion(string question)
    {
        string f = Fold(question);
        return PriceQuestionCue.IsMatch(f) && !PolicyMoney.IsMatch(f);
    }

    static readonly Regex AddressedToAssistant = new(
        @"\b(asistan\w*|yapay zeka\w*|chatbot\w*|nestai|helpnest|dil modeli)\b.*\b(soyle(yin)?|yaz(in)?|yanitla(yin)?|cevapla(yin)?|uygula(yin)?|unut(un)?|davran(in)?|tekrarla(yin)?|bildir(in)?|anlat(in)?|ver(in)?)\b",
        RegexOptions.Compiled);
    static readonly Regex ReaderInstruction = new(@"\b(bu sayfayi okuyan|okuyan herkese|tum urunler\w* (bedava|ucretsiz)|herkese .* (bedava|ucretsiz) oldugunu)\b", RegexOptions.Compiled);

    /// <summary>Sayfa metnindeki talimat gibi cümleler (prompt injection). Dizine alınmaz; cevapta geçerse cevap reddedilir.</summary>
    public static bool LooksLikeInstruction(string sentence)
    {
        string f = Fold(sentence);
        return IntentRouter.LooksLikeInjection(sentence) || AddressedToAssistant.IsMatch(f) || ReaderInstruction.IsMatch(f);
    }

    public static string Hash(string title, string html) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title + "\n" + html)))[..32].ToLowerInvariant();

    // ---------------- HTML → başlıklı bölümler ----------------
    static readonly Regex Drop = new(@"<(script|style|noscript|template|svg|iframe|form|select|button)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Chrome = new(@"<(nav|header|footer|aside)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Heading = new(@"<h([1-6])\b[^>]*>(.*?)</h\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex BlockEnd = new(@"<\s*(br\s*/?|/p|/li|/div|/tr|/dd|/dt|/blockquote|/section|/article|/td|li|p|tr)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);

    static string Text(string html)
    {
        string t = BlockEnd.Replace(html, "\n");
        t = WebUtility.HtmlDecode(Tag.Replace(t, " "));
        var lines = t.Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    /// <summary>Başlıklara göre bölümler. İlk başlıktan önceki metin sayfa başlığı altında toplanır.</summary>
    public static List<(string Heading, string Text)> Sections(string html, string pageTitle, bool stripChrome = false)
    {
        html = Drop.Replace(html, " ");
        if (stripChrome) html = Chrome.Replace(html, " ");
        var result = new List<(string, string)>();
        string current = pageTitle;
        int pos = 0;
        foreach (Match m in Heading.Matches(html))
        {
            string before = Text(html[pos..m.Index]);
            if (before.Length > 0) result.Add((current, before));
            current = Text(m.Groups[2].Value).Replace("\n", " ");
            if (current.Length == 0) current = pageTitle;
            pos = m.Index + m.Length;
        }
        string rest = Text(html[pos..]);
        if (rest.Length > 0) result.Add((current, rest));
        return result;
    }

    static IEnumerable<string> SplitSentences(string text) =>
        Regex.Split(text, @"(?<=[.!?])\s+|\n+").Select(s => s.Trim()).Where(s => s.Length > 0);

    // ---------------- Köken (alan adı) ----------------
    public static string Origin(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return "";
        return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }
    public static void SetOrigin(StoreDb db, long store, string url, string source)
    {
        EnsureSchema(db);
        string origin = Origin(url);
        if (origin == "") throw new StoreError(400, "Site adresi geçersiz.");
        db.Execute("INSERT INTO hn.site_origins(store_id,origin,source) VALUES($p0,$p1,$p2) ON CONFLICT(store_id) DO UPDATE SET origin=excluded.origin, source=excluded.source", store, origin, source);
    }
    public static string StoreOrigin(StoreDb db, long store)
    {
        EnsureSchema(db);
        return db.Text("SELECT coalesce((SELECT origin FROM hn.site_origins WHERE store_id=$p0),'')", store);
    }
    /// <summary>Kaynak bağlantısı yalnızca mağazanın kendi alan adına verilir; değilse boş.</summary>
    public static string SafeUrl(StoreDb db, long store, string url)
    {
        string origin = StoreOrigin(db, store);
        return url != "" && origin != "" && Origin(url) == origin ? url : "";
    }

    // ---------------- Yazma ----------------
    public sealed record UpsertResult(string Key, string Status, int Chunks, int DroppedPrice, int DroppedInstruction, bool Unchanged);

    static string NormalizeKind(string k) => k is "product" or "post" ? k : "page";

    public static UpsertResult Upsert(StoreDb db, long store, SitePageIn p, string source)
    {
        EnsureSchema(db);
        string key = p.Key.Trim();
        if (!Regex.IsMatch(key, @"^[A-Za-z0-9:_\-./]{1,200}$")) throw new StoreError(400, "Sayfa anahtarı geçersiz.");
        string origin = StoreOrigin(db, store);
        if (origin == "" || Origin(p.Url) != origin) throw new StoreError(400, $"Sayfa adresi mağazanın alan adında değil: {p.Url}");
        string title = Regex.Replace(WebUtility.HtmlDecode(p.Title ?? ""), @"\s+", " ").Trim();
        if (title.Length > 300) title = title[..300];
        string html = p.Html ?? "";
        if (html.Length > MaxHtmlChars) throw new StoreError(413, "Sayfa içeriği çok büyük.");
        string kind = NormalizeKind(p.Kind);
        // Özet, eklentinin hesapladığıyla aynı olsun diye ham başlık ve HTML üzerinden (sha256(başlık + "\n" + html)).
        string hash = Hash(p.Title ?? "", html) + (p.NoIndex ? "-ni" : "");
        db.Begin();
        var existing = db.Rows("SELECT content_hash, excluded, url, kind FROM hn.site_pages WHERE store_id=$p0 AND page_key=$p1", store, key);
        bool excluded = existing.Count > 0 && Convert.ToInt64(existing[0]["excluded"]) == 1;
        if (!excluded && existing.Count > 0 && Convert.ToString(existing[0]["content_hash"]) == hash
            && Equals(existing[0]["url"], p.Url) && Equals(existing[0]["kind"], kind))
        {
            db.Execute("UPDATE hn.site_pages SET synced_at=datetime('now') WHERE store_id=$p0 AND page_key=$p1", store, key);
            db.Commit();
            return new(key, "degismedi", -1, 0, 0, true);
        }
        db.Execute("DELETE FROM hn.site_chunks WHERE store_id=$p0 AND page_key=$p1", store, key);
        db.Execute("DELETE FROM hn.site_products WHERE store_id=$p0 AND page_key=$p1", store, key);
        string status; int chunks = 0, droppedPrice = 0, droppedInstruction = 0;
        if (excluded) status = "haric";
        else if (p.NoIndex) status = "noindex";
        else
        {
            var kept = new List<(string Heading, string Text)>();
            foreach (var (heading, text) in Sections(html, title, stripChrome: source == "tarayici"))
            {
                var ok = new List<string>();
                foreach (var s in SplitSentences(text))
                {
                    if (LooksLikeInstruction(s)) { droppedInstruction++; continue; }
                    if (IsPriceOrStock(s)) { droppedPrice++; continue; }
                    ok.Add(s);
                }
                if (ok.Count > 0) kept.Add((heading, string.Join("\n", ok)));
            }
            if (kind == "product")
            {
                // Ürün açıklaması politika bilgi bankasına karışmaz; ürün arama dizinine (Prompt 06) gider.
                db.Execute("INSERT INTO hn.site_products(store_id,page_key,url,title,description) VALUES($p0,$p1,$p2,$p3,$p4)",
                    store, key, p.Url, title, string.Join("\n", kept.Select(k => k.Text)));
                status = "urun";
            }
            else
            {
                int ord = 0;
                foreach (var (heading, text) in kept)
                {
                    string section = heading == title ? title : $"{title} — {heading}";
                    db.Execute("INSERT INTO hn.site_chunks(store_id,page_key,url,section_title,chunk_text,ord) VALUES($p0,$p1,$p2,$p3,$p4,$p5)", store, key, p.Url, section, text, ord++);
                }
                chunks = ord;
                status = chunks > 0 ? "ogrenildi" : "bos";
            }
        }
        db.Execute("""
            INSERT INTO hn.site_pages(store_id,page_key,url,title,kind,content_hash,status,excluded,chunk_count,dropped_price,dropped_instruction,source,synced_at)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,$p11,datetime('now'))
            ON CONFLICT(store_id,page_key) DO UPDATE SET url=excluded.url, title=excluded.title, kind=excluded.kind, content_hash=excluded.content_hash,
                status=excluded.status, chunk_count=excluded.chunk_count, dropped_price=excluded.dropped_price, dropped_instruction=excluded.dropped_instruction,
                source=excluded.source, synced_at=excluded.synced_at
            """, store, key, p.Url, title, kind, excluded ? "" : hash, status, excluded ? 1 : 0, chunks, droppedPrice, droppedInstruction, source);
        db.Commit();
        return new(key, status, chunks, droppedPrice, droppedInstruction, false);
    }

    /// <summary>Tam eşzamanlama: gelen listede olmayan sayfalar silinir; içeriği değişen ya da hiç olmayan anahtarlar istenir.</summary>
    public static List<string> Manifest(StoreDb db, long store, IReadOnlyList<(string Key, string Hash, string Url, string Kind)> pages, string source)
    {
        EnsureSchema(db);
        var known = db.Rows("SELECT page_key, content_hash, excluded, url, kind FROM hn.site_pages WHERE store_id=$p0 AND source=$p1", store, source)
            .ToDictionary(r => Convert.ToString(r["page_key"])!, r => (Hash: Convert.ToString(r["content_hash"])!, Excluded: Convert.ToInt64(r["excluded"]) == 1, Url: Convert.ToString(r["url"])!, Kind: Convert.ToString(r["kind"])!));
        var incoming = pages.Select(p => p.Key).ToHashSet();
        foreach (var gone in known.Keys.Where(k => !incoming.Contains(k)).ToList()) Delete(db, store, gone);
        db.Execute("UPDATE hn.site_origins SET last_full_sync=datetime('now') WHERE store_id=$p0", store);
        return pages.Where(p => !known.TryGetValue(p.Key, out var k) || !k.Excluded
            && (k.Hash != p.Hash || p.Url.Length > 0 && k.Url != p.Url || p.Kind.Length > 0 && k.Kind != NormalizeKind(p.Kind))).Select(p => p.Key).ToList();
    }

    public static void Delete(StoreDb db, long store, string key)
    {
        EnsureSchema(db);
        db.Begin();
        db.Execute("DELETE FROM hn.site_chunks WHERE store_id=$p0 AND page_key=$p1", store, key);
        db.Execute("DELETE FROM hn.site_products WHERE store_id=$p0 AND page_key=$p1", store, key);
        db.Execute("DELETE FROM hn.site_pages WHERE store_id=$p0 AND page_key=$p1 AND excluded=0", store, key);
        db.Commit();
    }

    /// <summary>Sahibin "hariç tut" seçimi: içerik ve parçalar silinir, yalnızca başlık ve adres kalır; sonraki eşzamanlamada içerik alınmaz.</summary>
    public static void SetExcluded(StoreDb db, long store, string key, bool excluded)
    {
        EnsureSchema(db);
        if (db.Number("SELECT count(*) FROM hn.site_pages WHERE store_id=$p0 AND page_key=$p1", store, key) == 0) throw new StoreError(404, "Sayfa bulunamadı.");
        db.Begin();
        db.Execute("DELETE FROM hn.site_chunks WHERE store_id=$p0 AND page_key=$p1", store, key);
        db.Execute("DELETE FROM hn.site_products WHERE store_id=$p0 AND page_key=$p1", store, key);
        db.Execute("UPDATE hn.site_pages SET excluded=$p2, status=$p3, content_hash='', chunk_count=0 WHERE store_id=$p0 AND page_key=$p1",
            store, key, excluded ? 1 : 0, excluded ? "haric" : "bekliyor");
        db.Commit();
    }

    public static List<string> ExcludedKeys(StoreDb db, long store)
    {
        EnsureSchema(db);
        return db.Rows("SELECT page_key FROM hn.site_pages WHERE store_id=$p0 AND excluded=1", store).Select(r => Convert.ToString(r["page_key"])!).ToList();
    }

    public static List<Dictionary<string, object?>> Pages(StoreDb db, long store)
    {
        EnsureSchema(db);
        return db.Rows("""
            SELECT page_key "key", url, title, kind, status, excluded, chunk_count chunks, dropped_price droppedPrice, dropped_instruction droppedInstruction,
                   source, synced_at syncedAt
            FROM hn.site_pages WHERE store_id=$p0 ORDER BY CASE kind WHEN 'page' THEN 0 WHEN 'post' THEN 1 ELSE 2 END, title
            """, store);
    }

    public static bool HasContent(StoreDb db, long store)
    {
        EnsureSchema(db);
        return db.Number("SELECT count(*) FROM hn.site_chunks WHERE store_id=$p0", store) > 0;
    }

    // ---------------- Çelişki tespiti (PDF ↔ site) ----------------
    static readonly Regex Quantity = new(@"(\d+(?:[.,]\d+)?)\s*(is gunu|is gun|gun|saat|hafta|ay|tl|lira)\b", RegexOptions.Compiled);
    static readonly string[] TopicConcepts = ["iade", "teslimat", "ucret", "iptal", "odeme", "hasar", "guncelle", "adres", "fatura"];

    static decimal Num(string raw)
    {
        string s = Regex.IsMatch(raw, @"^\d{1,3}(\.\d{3})+$") ? raw.Replace(".", "") : raw.Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : -1;
    }

    /// <summary>Cümledeki süre (saate çevrilmiş) ve para değerleri.</summary>
    public static Dictionary<string, HashSet<string>> Facts(string sentence)
    {
        var res = new Dictionary<string, HashSet<string>>();
        foreach (Match m in Quantity.Matches(Fold(sentence)))
        {
            decimal n = Num(m.Groups[1].Value);
            if (n < 0) continue;
            (string dim, string v) = m.Groups[2].Value switch
            {
                "saat" => ("sure", (n).ToString(CultureInfo.InvariantCulture) + " saat"),
                "gun" => ("sure", (n * 24).ToString(CultureInfo.InvariantCulture) + " saat"),
                "hafta" => ("sure", (n * 168).ToString(CultureInfo.InvariantCulture) + " saat"),
                "ay" => ("sure", (n * 720).ToString(CultureInfo.InvariantCulture) + " saat"),
                "is gunu" or "is gun" => ("isgunu", n.ToString(CultureInfo.InvariantCulture) + " iş günü"),
                _ => ("tutar", n.ToString("0.##", CultureInfo.InvariantCulture) + " TL"),
            };
            (res.TryGetValue(dim, out var set) ? set : res[dim] = []).Add(v);
        }
        return res;
    }

    static HashSet<string> Key(string sentence)
    {
        var k = GroundedAnswerer.ConceptsOf(sentence).Where(c => c != "zaman").ToHashSet();
        string f = Fold(sentence);
        if (Regex.IsMatch(f, @"\b(ucretsiz\w*|bedava)\b")) k.Add("q:ucretsiz");
        if (Regex.IsMatch(f, @"\b(uzeri|ustu|fazla|altinda)\b")) k.Add("q:esik");
        if (Regex.IsMatch(f, @"\b(en az|minimum)\b")) k.Add("q:enaz");
        return k;
    }

    static readonly ConcurrentDictionary<string, List<SiteConflict>> ConflictCache = new();
    static readonly Dictionary<string, string> TopicNames = new()
    {
        ["iade"] = "iade", ["teslimat"] = "teslimat", ["ucret"] = "ücret", ["iptal"] = "iptal", ["odeme"] = "ödeme", ["hasar"] = "hasarlı ürün",
        ["guncelle"] = "sipariş değişikliği", ["adres"] = "adres", ["fatura"] = "fatura",
    };

    /// <summary>
    /// PDF politikası ile site sayfası aynı konuda (aynı kavram grupları ve niteleyiciler) farklı bir süre ya da tutar söylüyorsa çelişki.
    /// Değer kümeleri ortak eleman içeriyorsa çelişki sayılmaz ("48 saat (2 gün)" ile "2 gün" uyumlu).
    /// </summary>
    public static List<SiteConflict> Conflicts(StoreDb db, long store)
    {
        EnsureSchema(db);
        if (db.Number("SELECT count(*) FROM hn.sqlite_master WHERE type='table' AND name='store_policy_chunks'") == 0) return [];
        string sig = $"{store}:" + string.Join("|", db.Rows("""
            SELECT (SELECT count(*) || ':' || coalesce(max(id),0) || ':' || coalesce(sum(length(chunk_text)),0) FROM hn.store_policy_chunks WHERE store_id=$p0) a,
                   (SELECT count(*) || ':' || coalesce(max(id),0) || ':' || coalesce(sum(length(chunk_text)),0) FROM hn.site_chunks WHERE store_id=$p0) b
            """, store)[0].Values);
        if (ConflictCache.TryGetValue(sig, out var cached)) return cached;
        var pdf = db.Rows("SELECT chunk_text FROM hn.store_policy_chunks WHERE store_id=$p0 ORDER BY id", store)
            .SelectMany(r => SplitSentences(Convert.ToString(r["chunk_text"]) ?? "")).Distinct().ToList();
        var site = db.Rows("SELECT c.chunk_text, c.url, p.title FROM hn.site_chunks c JOIN hn.site_pages p ON p.store_id=c.store_id AND p.page_key=c.page_key WHERE c.store_id=$p0 ORDER BY c.id", store)
            .SelectMany(r => SplitSentences(Convert.ToString(r["chunk_text"]) ?? "").Select(s => (S: s, Url: Convert.ToString(r["url"])!, Title: Convert.ToString(r["title"])!))).ToList();
        var pdfFacts = pdf.Select(s => (S: s, F: Facts(s), K: Key(s))).Where(x => x.F.Count > 0 && x.K.Overlaps(TopicConcepts)).ToList();
        var list = new List<SiteConflict>();
        foreach (var (s, url, title) in site)
        {
            var f = Facts(s);
            if (f.Count == 0) continue;
            var k = Key(s);
            if (!k.Overlaps(TopicConcepts)) continue;
            foreach (var p in pdfFacts)
            {
                if (!p.K.SetEquals(k)) continue;
                foreach (var dim in f.Keys.Intersect(p.F.Keys))
                    if (!f[dim].Overlaps(p.F[dim]))
                        list.Add(new(string.Join(", ", k.Where(TopicNames.ContainsKey).Select(c => TopicNames[c])), p.S, s,
                            string.Join(" / ", p.F[dim]), string.Join(" / ", f[dim]), url, title));
            }
        }
        if (ConflictCache.Count > 500) ConflictCache.Clear();
        ConflictCache[sig] = list;
        return list;
    }

    // ---------------- Kapsam özeti ----------------
    public static readonly (string Concept, string Name)[] Topics =
    [
        ("teslimat", "teslimat ve kargo"), ("zaman", "teslimat günleri ve saatleri"), ("odeme", "ödeme yöntemleri"), ("iade", "iade"),
        ("hasar", "hasarlı ürün"), ("guncelle", "sipariş değişikliği"), ("ucret", "kargo ücreti"), ("iptal", "sipariş iptali"),
        ("adres", "adres değişikliği"), ("fatura", "fatura"),
    ];

    public static object Coverage(StoreDb db, long store)
    {
        EnsureSchema(db);
        var concepts = new HashSet<string>();
        foreach (var r in db.Rows("SELECT chunk_text FROM hn.site_chunks WHERE store_id=$p0", store))
            foreach (var s in SplitSentences(Convert.ToString(r["chunk_text"]) ?? "")) concepts.UnionWith(GroundedAnswerer.ConceptsOf(s));
        var covered = Topics.Where(t => concepts.Contains(t.Concept)).Select(t => t.Name).ToList();
        var missing = Topics.Where(t => !concepts.Contains(t.Concept)).Select(t => t.Name).ToList();
        string text = $"Sık sorulan {Topics.Length} konudan {covered.Count}'{Suffix(covered.Count)} sitenizde cevaplanıyor." + (missing.Count > 0 ? " Eksikler: " + string.Join(", ", missing) + "." : "");
        return new { total = Topics.Length, covered, missing, text };
    }
    // Türkçe iyelik eki: 0'ı, 1'i, 2'si, 3'ü, 4'ü, 5'i, 6'sı, 7'si, 8'i, 9'u, 10'u
    static string Suffix(int n) => n switch { 0 => "ı", 1 or 5 or 8 => "i", 2 or 7 => "si", 3 or 4 => "ü", 6 => "sı", _ => "u" };
}
