using System.Globalization;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>Url: site sayfasından gelen kaynakta sayfa adresi (Prompt 05); PDF kaynağında boş.</summary>
public sealed record AnswerSource(string Title, int Page, string Quote, string Url = "");

/// <summary>
/// One assistant reply built only from store data. <see cref="Escalate"/> means "we do not know":
/// the caller hands the conversation to a person instead of guessing.
/// </summary>
public sealed record GroundedReply(
    string Text,
    IReadOnlyList<AnswerSource> Sources,
    IReadOnlyList<string> Suggestions,
    bool Escalate = false,
    string EscalationReason = "",
    string Kind = "");

/// <summary>
/// Offline, no-hallucination answer layer for the store chat.
/// Every sentence it returns is either copied from the store's own policy document
/// (sentence-level retrieval with Turkish synonym expansion) or computed from the
/// store database (prices, order status, return deadlines). It never writes free text
/// about facts it has not looked up; when nothing matches it says so and escalates.
/// </summary>
public static class GroundedAnswerer
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    // Concept groups: a word in the question pulls in its whole group (folded ASCII, 5-char stems).
    private static readonly Dictionary<string, string[]> Concepts = new()
    {
        ["teslimat"] = ["teslimat", "teslim", "kargo", "sevk", "gonderi", "gonder", "gelir", "gelecek", "ulasir", "ulasacak", "kurye", "dagitim"],
        ["zaman"] = ["zaman", "saat", "saatleri", "kacta", "gun", "hafta", "haftasonu", "cumartesi", "pazar", "aksam", "sabah", "ayni"],
        ["odeme"] = ["odeme", "ode", "odemeleri", "kapida", "nakit", "kredi", "kart", "havale", "eft", "taksit", "cuzdan", "bakiye"],
        ["iade"] = ["iade", "geri", "cayma"],
        // Hasarlı ürün ayrı kavram: "ezik geldi, iade olur mu?" sorusu genel 14 gün kuralına değil, hasarlı ürün cümlesine gitmeli.
        ["hasar"] = ["bozuk", "curuk", "hasar", "hasarli", "ezik", "ezil", "kirik", "kusurlu", "zarar"],
        ["guncelle"] = ["degistir", "degistirmek", "degisiklik", "guncelle", "guncelleme", "duzenle", "sonradan"],
        ["ucret"] = ["ucret", "ucreti", "ucretsiz", "bedava", "fiyat", "para", "kac", "limit", "limiti", "bedeli"],
        ["iptal"] = ["iptal", "vazgec", "vazgecmek"],
        ["adres"] = ["adres", "adresi", "adresimi", "konum"],
        ["fatura"] = ["fatura", "fis", "makbuz"],
    };

    private static readonly HashSet<string> StopWords =
    [
        "ve", "ile", "bir", "bu", "su", "da", "de", "mi", "mu", "mii", "midir", "musunuz", "misiniz", "icin", "olarak", "var", "yok", "ne", "nasil",
        "ben", "benim", "siz", "sizin", "bana", "acaba", "lutfen", "merhaba", "selam", "olur", "olabilir", "mumkun", "yapiyor", "yapiyorsunuz",
        "ediyor", "ediyorsunuz", "oluyor", "kadar", "hangi", "neler", "nedir", "the", "en", "cok", "daha", "her", "tum", "veya", "ama", "gibi",
    ];

    private static readonly string[] ProductAttributeWords = ["organik", "yerli", "ithal", "gdo", "sertifika", "ilacsiz", "koy ", "hormon", "dogal", "mensei", "nereden geliyor", "hangi bolge"];

    private static string Fold(string s) => PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(s));
    private static string Stem(string w) => w.Length > 5 ? w[..5] : w;

    private static List<string> Tokens(string folded) =>
        Regex.Split(folded, @"[^a-z0-9]+").Where(w => w.Length >= 2 && !StopWords.Contains(w)).ToList();

    public static string StatusTr(string status) => status switch
    {
        "HAZIRLANIYOR" => "hazırlanıyor",
        "HAZIR" => "hazırlandı",
        "KARGODA" => "kargoda",
        "TESLIM_EDILDI" => "teslim edildi",
        "IPTAL" => "iptal edildi",
        "ONAYLANDI" => "onaylandı",
        "INCELEMEDE" => "temsilci incelemesinde",
        "REDDEDILDI" => "reddedildi",
        "VAZGECILDI" => "geri çekildi",
        _ => status.ToLower(Tr),
    };

    private static string Money(decimal tl) => tl.ToString("N2", Tr) + " TL";
    private static string Day(DateTime d) => d.ToString("d MMMM", Tr);

    private static DateTime ParseDb(object? v) =>
        DateTime.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : DateTime.UtcNow;

    /// <summary>Returns null when this layer has nothing grounded to say; the caller then keeps its previous behaviour.</summary>
    public static GroundedReply? TryAnswer(StoreDb db, long store, long uid, string message)
    {
        string folded = Fold(message);
        var words = Tokens(folded);
        if (folded.Length == 0) return null;

        if (Regex.IsMatch(folded, @"^(merhaba|selam|selamlar|iyi gunler|gunaydin|iyi aksamlar|hey|slm)\b") && folded.Split(' ').Length <= 4)
            return Greeting(db, store);

        if (Regex.IsMatch(folded, @"\b(tesekkur|tesekkurler|sagol|sagolun|eyvallah)\b") && folded.Split(' ').Length <= 5)
            return new("Rica ederim. Başka bir sorunuz olursa buradayım.", [], ["Siparişlerim", "Bakiyem"], Kind: "thanks");

        var products = db.Rows("SELECT id, ad, fiyat_kurus, kategori, stok FROM urunler WHERE fiyat_kurus > 0 ORDER BY id");
        var mentioned = products.Where(p => { var n = Fold(Convert.ToString(p["ad"]) ?? ""); return n.Length >= 3 && Regex.IsMatch(folded, $@"\b{Regex.Escape(n)}"); }).ToList();

        // Product facts nobody recorded (organic, origin…): say so instead of guessing.
        string? attribute = ProductAttributeWords.FirstOrDefault(a => (folded + " ").Contains(a));
        if (attribute != null)
        {
            string what = mentioned.Count > 0 ? string.Join(", ", mentioned.Select(p => p["ad"])) + " için " : "Ürünlerimiz için ";
            return new(
                $"{what}kayıtlarımızda \"{attribute.Trim()}\" bilgisi bulunmuyor, bu yüzden kesin bir şey söyleyemem. Sorunuzu doğru bilgiyle yanıtlayabilmesi için bir müşteri temsilcisine iletiyorum.",
                [], [], Escalate: true, EscalationReason: $"Ürün kayıtlarında olmayan bir özellik soruldu ({attribute.Trim()}).", Kind: "product_availability");
        }

        bool asksPrice = Regex.IsMatch(folded, @"\b(fiyat\w*|kac (tl|lira|para)|ne kadar|kilosu|kg)\b");
        if (mentioned.Count > 0 && asksPrice)
        {
            var lines = mentioned.Select(p => $"{p["ad"]}: kilosu {Money(Convert.ToInt64(p["fiyat_kurus"]) / 100m)}");
            return new(string.Join("\n", lines) + "\nFiyatlar mağazadaki güncel listeden alınmıştır.", [new("Ürün kataloğu", 0, "")],
                ["Kargo ücreti ne kadar?", "Ürünleriniz neler?"], Kind: "product_price");
        }

        if (Regex.IsMatch(folded, @"\b(urunler\w*|neler (var|satiyorsunuz)|katalog|urun listesi|ne satiyorsunuz)\b"))
        {
            var byCat = products.GroupBy(p => Convert.ToString(p["kategori"]) ?? "Diğer")
                .Select(g => $"{g.Key}: " + string.Join(", ", g.Select(p => $"{p["ad"]} ({Money(Convert.ToInt64(p["fiyat_kurus"]) / 100m)}/kg)")));
            return new("Şu an satıştaki ürünlerimiz:\n" + string.Join("\n", byCat), [new("Ürün kataloğu", 0, "")], ["Kargo ücreti ne kadar?"], Kind: "catalog_list");
        }

        bool aboutMyOrder = Regex.IsMatch(folded, @"\b(siparis\w*|kargom\w*|paketim\w*)\b") &&
                            Regex.IsMatch(folded, @"\b(ne zaman|nerede|durum\w*|gelir|gelecek|ulas\w*|geldi mi|kargoya)\b");
        if (aboutMyOrder) return OrderStatus(db, store, uid, folded, words);

        return PolicyAnswer(db, store, uid, folded, words);
    }

    // --- Niyet modeli yönlendiricisi için doğrudan girişler (niyet zaten belli; anahtar kelime kapısı yok) ---
    public static GroundedReply AnswerGreeting(StoreDb db, long store) => Greeting(db, store);
    public static GroundedReply AnswerThanks() => new("Rica ederim. Başka bir sorunuz olursa buradayım.", [], ["Siparişlerim", "Bakiyem"], Kind: "thanks");
    public static GroundedReply AnswerOrderStatus(StoreDb db, long store, long uid, string message)
    {
        string folded = Fold(message);
        return OrderStatus(db, store, uid, folded, Tokens(folded));
    }
    /// <summary>Yalnızca politika belgesinden cümle; bulunamazsa null (çağıran tahmin etmez, devreder).</summary>
    public static GroundedReply? AnswerPolicy(StoreDb db, long store, long uid, string message)
    {
        string folded = Fold(message);
        return PolicyAnswer(db, store, uid, folded, Tokens(folded));
    }
    /// <summary>Kayıtlarda olmayan ürün özelliği soruluyorsa (organik, yerli, menşe…) devretme cevabı.</summary>
    public static GroundedReply? AttributeQuestion(StoreDb db, string message)
    {
        string folded = Fold(message);
        string? attribute = ProductAttributeWords.FirstOrDefault(a => (folded + " ").Contains(a));
        if (attribute == null) return null;
        var products = db.Rows("SELECT ad FROM urunler WHERE fiyat_kurus > 0 ORDER BY id");
        var mentioned = products.Where(p => { var n = Fold(Convert.ToString(p["ad"]) ?? ""); return n.Length >= 3 && Regex.IsMatch(folded, $@"\b{Regex.Escape(n)}"); }).ToList();
        string what = mentioned.Count > 0 ? string.Join(", ", mentioned.Select(p => p["ad"])) + " için " : "Ürünlerimiz için ";
        return new($"{what}kayıtlarımızda \"{attribute.Trim()}\" bilgisi bulunmuyor, bu yüzden kesin bir şey söyleyemem.",
            [], [], Escalate: true, EscalationReason: $"Ürün kayıtlarında olmayan bir özellik soruldu ({attribute.Trim()}).", Kind: "product_availability");
    }

    private static GroundedReply Greeting(StoreDb db, long store)
    {
        string storeName = db.Text("SELECT store_name FROM hn.stores WHERE id=$p0", store);
        return new(
            $"Merhaba, {storeName} destek asistanıyım. Siparişlerinizin durumu, iade, kargo ve ödeme kuralları, ürün fiyatları gibi konularda yardımcı olabilirim. " +
            "Cevaplarımı yalnızca mağazanın kendi kayıtlarından veririm; bilmediğim bir şey olursa sizi bir temsilciye aktarırım.",
            [], ["Siparişim ne zaman gelir?", "İade süresi kaç gün?", "Kargo ücreti ne kadar?"], Kind: "greeting");
    }

    private static GroundedReply OrderStatus(StoreDb db, long store, long uid, string folded, List<string> words)
    {
        var orders = db.Rows("SELECT id, durum, toplam_kurus, tarih FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 ORDER BY id DESC LIMIT 3", uid, store);
        if (orders.Count == 0)
            return new("Hesabınızda henüz bir sipariş görünmüyor. Ürünler sayfasından sipariş verdiğinizde durumunu buradan sorabilirsiniz.", [], ["Ürünleriniz neler?"], Kind: "order_status");

        var lines = orders.Select(o =>
            $"#{o["id"]} — {Day(ParseDb(o["tarih"]))}, {Money(Convert.ToInt64(o["toplam_kurus"]) / 100m)}: {StatusTr(Convert.ToString(o["durum"]) ?? "")}");
        string text = (orders.Count == 1 ? "Siparişinizin durumu:\n" : "Son siparişleriniz:\n") + string.Join("\n", lines);

        // Add the store's own dispatch rule if the policy document has one; never invent a delivery date.
        var dispatch = BestSentences(db, store, Tokens("siparis hazirlan sevk saat gun teslimat"), out _);
        var sources = new List<AnswerSource>();
        if (dispatch.Count > 0)
        {
            text += "\n\nGönderim kuralımız: " + dispatch[0].Text;
            sources.Add(new(dispatch[0].Title, dispatch[0].Page, dispatch[0].Text));
        }
        else
        {
            text += "\n\nMağazanın belgelerinde gönderim saati bilgisi olmadığı için tahmini bir teslim tarihi veremiyorum.";
        }
        bool cancellable = orders.Any(o => Equals(o["durum"], "HAZIRLANIYOR"));
        return new(text, sources, cancellable ? ["Siparişimi iptal etmek istiyorum", "Adresimi değiştir"] : ["İade süresi kaç gün?"], Kind: "order_status");
    }

    private static string SectionText(StoreDb db, long store, string title)
    {
        SiteKnowledge.EnsureSchema(db);
        return string.Join(" ", db.Rows("SELECT chunk_text FROM hn.store_policy_chunks WHERE store_id=$p0 AND section_title=$p1 UNION ALL SELECT chunk_text FROM hn.site_chunks WHERE store_id=$p0 AND section_title=$p1", store, title).Select(r => Convert.ToString(r["chunk_text"])));
    }

    /// <summary>Metindeki kavram grupları (teslimat, iade, ücret…): soru eşleştirmesiyle aynı kural. Çelişki ve kapsam özetinde kullanılır.</summary>
    public static HashSet<string> ConceptsOf(string text)
    {
        var found = new HashSet<string>();
        foreach (var w in Tokens(Fold(text)))
        {
            string st = Stem(w);
            var concept = Concepts.FirstOrDefault(c => c.Value.Any(v => Stem(v) == st || (Stem(v).Length >= 4 && w.StartsWith(Stem(v), StringComparison.Ordinal)))).Key;
            if (concept != null) found.Add(concept);
        }
        return found;
    }

    /// <summary>Keeps two sentences of one section in document order, so the answer reads like the policy.</summary>
    private static int SectionOrder(StoreDb db, long store, string sentence)
    {
        var all = string.Join(" ", db.Rows("SELECT chunk_text FROM hn.store_policy_chunks WHERE store_id=$p0 ORDER BY id", store).Select(r => Convert.ToString(r["chunk_text"])));
        int i = all.IndexOf(sentence, StringComparison.Ordinal);
        return i < 0 ? int.MaxValue : i;
    }

    private sealed record Hit(string Text, string Title, int Page, double Score, int Concepts, string Url = "");

    private static GroundedReply? PolicyAnswer(StoreDb db, long store, long uid, string folded, List<string> words)
    {
        if (words.Count == 0) return null;
        var hits = BestSentences(db, store, words, out var matchedConcepts);
        if (hits.Count == 0) return null; // nothing grounded: caller escalates

        var chosen = new List<Hit> { hits[0] };
        if (hits.Count > 1 && hits[1].Title == hits[0].Title && hits[1].Concepts == hits[0].Concepts && hits[1].Score >= hits[0].Score * 0.6)
            chosen.Add(hits[1]);
        chosen = chosen.OrderBy(h => SectionOrder(db, store, h.Text)).ToList();

        string text = string.Join(" ", chosen.Select(h => h.Text));
        var suggestions = new List<string>();
        var policy = CommerceTools.Policy(db, store);

        // Personal, computed facts that the policy sentence alone cannot give.
        if (matchedConcepts.Contains("iade"))
        {
            var last = db.Rows("SELECT id, tarih FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 AND durum<>'IPTAL' ORDER BY id DESC LIMIT 1", uid, store);
            if (last.Count == 1)
            {
                var until = ParseDb(last[0]["tarih"]).AddDays(policy.ReturnDays);
                text += until >= DateTime.UtcNow.Date
                    ? $"\n\nSizin için: #{last[0]["id"]} numaralı siparişinizde iade talebini {Day(until)} tarihine kadar açabilirsiniz."
                    : $"\n\nSizin için: #{last[0]["id"]} numaralı siparişinizin iade süresi {Day(until)} tarihinde doldu.";
            }
            suggestions.Add("İade yapmak istiyorum");
        }
        if (matchedConcepts.Contains("ucret") || matchedConcepts.Contains("teslimat"))
        {
            // The money rules actually applied come from store settings; flag it if the document says otherwise.
            string free = Money(policy.FreeShipping / 100m), fee = Money(policy.Shipping / 100m);
            string section = SectionText(db, store, chosen[0].Title);
            bool docMentionsFee = section.Contains(fee.Replace(" TL", ""), StringComparison.Ordinal);
            bool docMentionsFree = Regex.IsMatch(section, $@"\b{Regex.Escape((policy.FreeShipping / 100m).ToString("0.##", Tr))}\b");
            bool aboutShippingMoney = text.Contains("kargo", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(text, @"\d");
            if (aboutShippingMoney && !(docMentionsFee && docMentionsFree))
                text += $"\n\nNot: Mağazanın şu an uyguladığı güncel ayar: kargo ücreti {fee}, {free} ve üzeri siparişlerde kargo ücretsiz.";
            suggestions.Add("Siparişim ne zaman gelir?");
        }
        if (matchedConcepts.Contains("hasar") && !suggestions.Contains("İade yapmak istiyorum")) suggestions.Add("İade yapmak istiyorum");
        if (matchedConcepts.Contains("iptal")) suggestions.Add("Siparişimi iptal etmek istiyorum");
        if (matchedConcepts.Contains("adres")) suggestions.Add("Adresimi değiştir");
        if (suggestions.Count == 0) suggestions.Add("Siparişlerim");

        return new(text, chosen.Select(h => new AnswerSource(h.Title, h.Page, h.Text, h.Url)).ToList(), suggestions.Distinct().Take(3).ToList(), Kind: "policy_question");
    }

    /// <summary>
    /// Sentence-level retrieval over the store's indexed policy document.
    /// Score = Σ idf over matched stems (synonyms weighted 0.6, title words 0.4).
    /// A sentence qualifies only if it covers enough of the question's concepts.
    /// </summary>
    private static List<Hit> BestSentences(StoreDb db, long store, List<string> words, out HashSet<string> matchedConcepts)
    {
        matchedConcepts = [];
        // Prompt 05: site sayfalarından öğrenilen parçalar PDF parçalarının ardından aynı aramaya girer (url ile).
        SiteKnowledge.EnsureSchema(db);
        var rows = db.Rows("SELECT section_title, page_number, chunk_text, '' url FROM hn.store_policy_chunks WHERE store_id=$p0 ORDER BY id", store);
        if (rows.Count == 0)
            rows = db.Rows("SELECT title section_title, 0 page_number, policy_text chunk_text, '' url FROM hn.store_policies WHERE store_id=$p0", store);
        rows.AddRange(db.Rows("SELECT section_title, 0 page_number, chunk_text, url FROM hn.site_chunks WHERE store_id=$p0 ORDER BY id", store));
        var sentences = new List<(string Text, string Title, int Page, HashSet<string> Stems, HashSet<string> TitleStems, string Url)>();
        foreach (var r in rows)
        {
            string title = Convert.ToString(r["section_title"]) ?? "";
            int page = Convert.ToInt32(r["page_number"] ?? 0);
            string url = Convert.ToString(r["url"]) ?? "";
            foreach (var raw in Regex.Split(Convert.ToString(r["chunk_text"]) ?? "", @"(?<=[.!?])\s+|\n+"))
            {
                string s = raw.Trim();
                if (s.Length < KnowledgeService.MinLength(url) || sentences.Any(x => x.Text == s)) continue;
                sentences.Add((s, title, page, Tokens(Fold(s)).Select(Stem).ToHashSet(), Tokens(Fold(title)).Select(Stem).ToHashSet(), url));
            }
        }
        if (sentences.Count == 0) return [];

        // Query terms: original stems (weight 1) plus synonyms of every concept the question touches (weight 0.6).
        var terms = new Dictionary<string, (double Weight, string Concept)>();
        var queryConcepts = new HashSet<string>();
        string joined = " " + string.Join(" ", words) + " ";
        if (joined.Contains(" hafta sonu ") || joined.Contains(" haftasonu ")) words = [.. words, "her", "gun"];
        foreach (var w in words)
        {
            string st = Stem(w);
            var concept = Concepts.FirstOrDefault(c => c.Value.Any(v => Stem(v) == st || (Stem(v).Length >= 4 && w.StartsWith(Stem(v), StringComparison.Ordinal)))).Key;
            terms[st] = (1.0, concept ?? "w:" + st);
            if (concept != null)
            {
                queryConcepts.Add(concept);
                foreach (var syn in Concepts[concept])
                    terms.TryAdd(Stem(syn), (0.6, concept));
            }
            else queryConcepts.Add("w:" + st);
        }
        if (joined.Contains(" hafta sonu ")) { terms.TryAdd("her", (0.8, "zaman")); terms.TryAdd("gun", (0.8, "zaman")); }

        int n = sentences.Count;
        double Idf(string stem) => Math.Log(1 + n / (1.0 + sentences.Count(s => s.Stems.Contains(stem))));

        var hits = new List<Hit>();
        var conceptsBySentence = new Dictionary<string, HashSet<string>>();
        foreach (var s in sentences)
        {
            double score = 0;
            var covered = new HashSet<string>();
            bool original = false;
            foreach (var (stem, (weight, concept)) in terms)
            {
                if (s.Stems.Contains(stem)) { score += weight * Idf(stem); covered.Add(concept); if (weight >= 1) original = true; }
                else if (s.TitleStems.Contains(stem)) { score += 0.4 * weight * Idf(stem); covered.Add(concept); }
            }
            int needed = Math.Min(2, queryConcepts.Count);
            if (covered.Count >= needed && (original || covered.Count >= 2) && score >= 1.2)
            {
                hits.Add(new(s.Text, s.Title, s.Page, score, covered.Count, s.Url));
                conceptsBySentence[s.Text] = covered;
            }
        }
        var ranked = hits.OrderByDescending(h => h.Concepts).ThenByDescending(h => h.Score).Take(3).ToList();
        if (ranked.Count > 0) matchedConcepts = conceptsBySentence[ranked[0].Text];
        return ranked;
    }
}
