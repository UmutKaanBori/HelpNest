using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>
/// Prompt 06: widget'ta anlamsal ürün arama, "Sepete ekle" belirteçleri ve sepete eklemeden sonra en fazla bir "birlikte alınan" önerisi.
/// Fiyat ve stok her zaman WooCommerce REST'ten canlı okunur; sepete ekleme mağazanın kendi alan adında Store API ile yapılır.
/// </summary>
public static class ShopAssistant
{
    static readonly ConcurrentDictionary<long, (DateTime At, List<CatalogProduct> Items)> Catalogs = new();
    public static TimeSpan CatalogTtl = TimeSpan.FromMinutes(10);

    static readonly Regex ProductCue = new(@"\b(fiyat\w*|stok\w*|urun\w*|var mi|ne kadar|kac tl|kac para|satin|almak|alayim|alacagim|alcam|alsam|sati\w*|oner\w*|ne gider|yanina|malzeme\w*|meyve\w*|sebze\w*|yesillik\w*|tatli|eksi|aci|acili|acisiz|acimsi|vitamin\w*|alti|ucuz\w*|icin ne|lazim|istiyorum|istiyom|taze\w*|kilo\w*|kg|adet|tane|demet|paket|kutu|sepet\w*|ekle\w*|olsun)\b", RegexOptions.Compiled);
    // Umut: "siparis" ve "adres" kural sinyali değil (yeni sipariş ürün kartına, adres işlemi ConversationAgent'a gider). Destek sözcükleri kural sinyali.
    static readonly Regex PolicyCue = new(@"\b(kargo\w*|iade\w*|teslimat\w*|odeme\w*|iptal\w*|fatura\w*|hesap\w*|kurye\w*|temsilci\w*|gonder\w*|fotograf\w*|musteri\s+hizmet\w*|iletisim\w*|telefon\w*|e\s?posta\w*|mail\w*|ulas\w*|organik\w*|sertifika\w*|indirim\w*|kampanya\w*|kupon\w*|bedava|ucretsiz|hakkinizda|hakkimizda|kimsiniz|gizlilik\w*|kvkk|kisisel\s+veri\w*|verilerim\w*|calisma\s+saat\w*|acik\s+mi\w*|kacta\s+acik\w*|hediye\w*|minimum|degisim\w*)\b", RegexOptions.Compiled);
    // Şikâyet ve kalite sözcükleri ("ürün ezik gelirse"): "ürün" sözcüğü ürün sinyali olsa da bunlar kural/iade sorusudur.
    static readonly Regex ComplaintCue = new(@"\b(ezik\w*|ezil\w*|bozuk\w*|bozul\w*|curuk\w*|kuflu\w*|hasar\w*|kirik\w*|bayat\w*|sikayet\w*|(kotu|eksik)\s+(gel\w*|cik\w*)|yanlis\s+(gel\w*|cik\w*|urun\w*))\b", RegexOptions.Compiled);
    static readonly Regex FreshCue = new(@"\b(taze\w*)\b", RegexOptions.Compiled);
    static readonly Regex OpenEndedCue = new(@"\b(misafir\w*|ikram\w*|ne\s+al(sam|ayim|inir|mali|sak|iyim)|ne\s+oner\w*|ne\s+hazirla\w*|ne\s+pisir\w*|ne\s+yapsam|ne\s+gider)\b", RegexOptions.Compiled);
    public static bool HasComplaint(string message) => ComplaintCue.IsMatch(IntentRouter.Fold(message));
    /// <summary>Ürün sorusu mu? Kargo/iade/sipariş gibi politika sözcükleri ve şikâyet sözcükleri ("ezik", "bozuk"…) içeren soru ürün aramasına gitmez (politika yolu cevaplar).</summary>
    public static bool LooksLikeProductQuestion(string message)
    {
        string f = IntentRouter.Fold(message);
        return ProductCue.IsMatch(f) && !PolicyCue.IsMatch(f) && !ComplaintCue.IsMatch(f);
    }
    public static bool LooksLikePolicyQuestion(string message) { string f = IntentRouter.Fold(message); return PolicyCue.IsMatch(f) || ComplaintCue.IsMatch(f); }
    /// <summary>Kısa ve kural sözcüğü içermeyen mesaj ("domates", "domatez", "2 kilo domates sepete ekle"): ürün adı olabilir, ürün araması denenir.</summary>
    public static bool MaybeProductName(string message)
    {
        string f = IntentRouter.Fold(message);
        int words = f.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return words is >= 1 and <= 6 && f.Any(char.IsLetter) && !LooksLikePolicyQuestion(message) && !NotAName.IsMatch(f);
    }
    // Soru ve fiil kalıpları ("domates nasıl saklanır", "evde olmazsam ne olur") ve evet/hayır ürün adı değildir; bunlar kural yoluna gider.
    static readonly Regex NotAName = new(@"\b(nasil|neden|niye|ne\s+zaman|ne\s+olur|nedir|kim|nerede|hangi|mi|mu|misiniz|musunuz|olur|olacak|anlat\w*|evet|hayir|tamam|ok)\b|\w+(maz|mez|sam|sem|irsa|arsa)\b|^\W*$", RegexOptions.Compiled);
    static readonly Regex CheapCue = new(@"\b(en\s+ucuz\w*|ucuzdan|en\s+uygun\s+fiyat\w*)\b", RegexOptions.Compiled);
    static readonly Regex DearCue = new(@"\b(en\s+pahali\w*|pahalidan)\b", RegexOptions.Compiled);
    static readonly Regex PairCue = new(@"\b(yanina|yaninda|yanindaki|ile\s+ne\s+gider|ne\s+gider|birlikte\s+ne)\b", RegexOptions.Compiled);
    /// <summary>"Domatesler taze mi?": ürün bilgisi (fiyat, stok) ile mağazanın tazelik kuralı birlikte cevaplanır.</summary>
    public static bool LooksLikeFreshnessQuestion(string message) => FreshCue.IsMatch(IntentRouter.Fold(message)) && LooksLikeProductQuestion(message);

    public static async Task<List<CatalogProduct>> CatalogAsync(StoreDb db, long store, WooCommerceConnector woo, CancellationToken ct)
    {
        if (Catalogs.TryGetValue(store, out var c) && DateTime.UtcNow - c.At < CatalogTtl) return c.Items;
        var items = await woo.ListCatalogAsync(10, ct);
        // Prompt 05'te öğrenilen ürün sayfası metni açıklamaya eklenir (fiyat cümleleri zaten süzülmüş).
        SiteKnowledge.EnsureSchema(db);
        var learned = db.Rows("SELECT page_key, description FROM hn.site_products WHERE store_id=$p0", store)
            .ToDictionary(r => Convert.ToString(r["page_key"])!, r => Convert.ToString(r["description"]) ?? "");
        items = items.Select(p => learned.TryGetValue("wp:" + p.Id, out var extra) && extra != "" && !p.Description.Contains(extra, StringComparison.Ordinal)
            ? p with { Description = p.Description + ". " + extra } : p).ToList();
        Catalogs[store] = (DateTime.UtcNow, items);
        return items;
    }
    public static void ForgetCatalog(long store) => Catalogs.TryRemove(store, out _);

    public sealed record ProductCard(long Id, string Name, long PriceKurus, bool InStock, int Quantity, string Token);
    public sealed record Reply(string Text, List<ProductCard> Products, bool OfferHandoff = false, bool Miss = false);

    public static async Task<Reply?> SearchAsync(StoreDb db, long store, string ticket, string message, WooCommerceConnector woo, string root, CancellationToken ct)
    {
        var catalog = await CatalogAsync(db, store, woo, ct);
        if (catalog.Count == 0) return null;
        var q = ProductSearch.Parse(message);
        var index = ProductSearch.For(store, catalog, root);
        var (hits, near) = index.Search(q, 20);
        // Belirsiz öneri isteği ("akşama misafir gelcek ne alsam") veya genel "yeni sipariş" isteği: stoktaki gerçek ürünleri kartla sun.
        if (hits.Count == 0 && (OpenEndedCue.IsMatch(IntentRouter.Fold(message))
            || ConversationAgent.HasWord(IntentRouter.Fold(message), "siparis") && ConversationAgent.HasWord(IntentRouter.Fold(message), "yeni", "vermek", "olustur", "baslat", "istiyorum")))
            return await PopularAsync(db, store, ticket, catalog, woo, root, ct);
        string fm = IntentRouter.Fold(message);
        // "En ucuz ürün hangisi": adı geçen ürün yoksa bütün katalog fiyata göre sıralanır.
        if (hits.Count == 0 && (CheapCue.IsMatch(fm) || DearCue.IsMatch(fm))) hits = catalog.Select(p => new ProductHit(p, 0, 0, 0)).ToList();
        // "Şunu mu demek istediniz" yalnızca yazım hatasına benzeyen durumda (sorgudaki bir kelime ürün adıyla ilk 3 harfi paylaşıyorsa); "bitcoin fiyatı" → "Patates?" olmaz.
        if (near != null && !TypoLike(fm, near.Product.Name)) near = null;
        var ids = hits.Select(h => h.Product.Id).Concat(near == null ? [] : [near.Product.Id]).Take(100).ToList();
        var live = await woo.LiveProductsAsync(ids, ct);
        // "en ucuz meyve": bulunan ürünler canlı fiyata göre sıralanır.
        bool cheap = CheapCue.IsMatch(fm), dear = DearCue.IsMatch(fm);
        if (cheap || dear)
        {
            long Price(ProductHit h) => live.TryGetValue(h.Product.Id, out var l) ? l.PriceKurus : -1;
            hits = cheap ? hits.OrderBy(h => Price(h) < 0 ? long.MaxValue : Price(h)).ToList() : hits.OrderByDescending(Price).ToList();
        }
        var (text, shown) = ProductSearch.Render(q, hits, near, live);
        if (shown.Count == 0) return new(text, [], Miss: true);
        // "domates alırsam yanına ne önerirsin": bulunan ilk ürün için birlikte alınanlar (en fazla 3, stokta, canlı fiyat). Otomatik ekleme yok.
        if (PairCue.IsMatch(fm) && await PairsAsync(db, store, ticket, catalog, shown[0].Product, woo, root, ct) is { } pair) return pair;
        string? secret = WooCustomerAuth.Secret(db, store, "link_secret");
        int qty = Math.Max(1, (int)Math.Ceiling(q.Quantity ?? 1));
        var cards = shown.Select(s => new ProductCard(s.Live.Id, s.Live.Name, s.Live.PriceKurus, s.Live.InStock, qty,
            secret == null || !s.Live.InStock ? "" : Recommend.CartToken(secret, s.Live.Id, qty, ticket, DateTimeOffset.UtcNow.AddMinutes(30)))).ToList();
        if (fm.Contains("sepet") && cards.Any(c => c.Token != ""))
            text += $"\nSepete eklemek için karttaki \"Sepete ekle\" düğmesine basın (miktar: {qty}). Sepete ben eklemem; ekleme sizin onayınızla yapılır.";
        return new(text, cards);
    }
    static bool TypoLike(string foldedQuery, string productName)
    {
        var words = IntentRouter.Fold(productName.Split('(')[0]).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).ToList();
        return foldedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).Any(q => words.Any(w => w[..3] == q[..3]));
    }
    static async Task<Reply?> PairsAsync(StoreDb db, long store, string ticket, List<CatalogProduct> catalog, CatalogProduct baseProduct, WooCommerceConnector woo, string root, CancellationToken ct)
    {
        var model = Recommend.ForStore(db, store, root);
        if (model == null) return null;
        var byKey = new Dictionary<string, CatalogProduct>();
        foreach (var p in catalog) foreach (var k in Recommend.Keys(p.Id, p.Sku)) byKey.TryAdd(k, p);
        var cands = Recommend.Candidates(model, Recommend.Keys(baseProduct.Id, baseProduct.Sku), baseProduct.Category, 8)
            .Select(k => byKey.TryGetValue(k, out var p) ? p : null).Where(p => p != null && p.Id != baseProduct.Id).Cast<CatalogProduct>().Distinct().Take(6).ToList();
        if (cands.Count == 0) return null;
        var live = await woo.LiveProductsAsync(cands.Select(c => c.Id), ct);
        var shown = cands.Select(c => live.TryGetValue(c.Id, out var l) ? l : null).Where(l => l is { InStock: true }).Cast<LiveProduct>().Take(3).ToList();
        if (shown.Count == 0) return null;
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string? secret = WooCustomerAuth.Secret(db, store, "link_secret");
        var cards = shown.Select(l => new ProductCard(l.Id, l.Name, l.PriceKurus, true, 1, secret == null ? "" : Recommend.CartToken(secret, l.Id, 1, ticket, DateTimeOffset.UtcNow.AddMinutes(30)))).ToList();
        return new($"{Short(baseProduct.Name)} alanların sık birlikte aldığı ürünler:\n" + string.Join("\n", shown.Select(l => $"{l.Name}: {(l.PriceKurus / 100m).ToString("N2", tr)} TL"))
            + "\nFiyat ve stok mağazanın güncel kaydından. Eklemek isterseniz karttaki düğmeyi kullanın.", cards);
    }

    /// <summary>Netleştirme sorusu + en fazla 3 stoktaki ürün (birlikte alınanlar modelinin popüler listesi; model yoksa katalog sırası). Fiyat ve stok canlı okunur.</summary>
    public static async Task<Reply> PopularAsync(StoreDb db, long store, string ticket, List<CatalogProduct> catalog, WooCommerceConnector woo, string root, CancellationToken ct)
    {
        const string ask = "Biraz daha açar mısınız: salata mı, meyve tabağı mı, yoksa ana yemek mi hazırlayacaksınız?";
        var byKey = new Dictionary<string, CatalogProduct>();
        foreach (var p in catalog) foreach (var k in Recommend.Keys(p.Id, p.Sku)) byKey.TryAdd(k, p);
        var ordered = new List<CatalogProduct>();
        if (Recommend.ForStore(db, store, root) is { } model)
            foreach (var key in model.Popular) if (byKey.TryGetValue(key, out var pp) && !ordered.Contains(pp)) ordered.Add(pp);
        foreach (var p in catalog) if (!ordered.Contains(p)) ordered.Add(p);
        var candidates = ordered.Take(12).ToList();
        var live = await woo.LiveProductsAsync(candidates.Select(c => c.Id), ct);
        var shown = candidates.Select(c => live.TryGetValue(c.Id, out var l) ? l : null).Where(l => l is { InStock: true }).Cast<LiveProduct>().Take(3).ToList();
        if (shown.Count == 0) return new(ask, []);
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string? secret = WooCustomerAuth.Secret(db, store, "link_secret");
        var cards = shown.Select(l => new ProductCard(l.Id, l.Name, l.PriceKurus, true, 1, secret == null ? "" : Recommend.CartToken(secret, l.Id, 1, ticket, DateTimeOffset.UtcNow.AddMinutes(30)))).ToList();
        return new($"{ask} Şimdilik mağazamızda sık tercih edilen, stoktaki ürünler:\n" + string.Join("\n", shown.Select(l => $"{l.Name}: {(l.PriceKurus / 100m).ToString("N2", tr)} TL"))
            + "\nFiyat ve stok mağazanın güncel kaydından.", cards);
    }
    static readonly Regex FreshWords = new(@"\b(taze\w*|bugün\w*|bugun\w*|mi|mı|mu|mü|midir|mıdır|acaba|şu\s+an|şimdi)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex FreshSource = new(@"tedarik|hasat|sabah|gunluk|yerel uretici|ayni gun paket", RegexOptions.Compiled);
    static readonly Regex NotFreshRule = new(@"iade|degisim|saklan|saklar|korur|dolap|buzdolab", RegexOptions.Compiled);
    /// <summary>
    /// "Domateslerimiz taze mi": bulunan ürünün canlı fiyatı ve stoku + mağaza sayfalarında yazan tazelik cümlesi (kaynak bağlantısıyla). Sayfalarda
    /// tazelik hakkında bir şey yazmıyorsa "taze" iddiası kurulmaz; bu açıkça söylenir ve temsilciye aktarım önerilir. Ürün bulunamazsa null.
    /// </summary>
    public static async Task<Reply?> FreshnessAsync(StoreDb db, Microsoft.Data.Sqlite.SqliteConnection hn, long store, string ticket, string message, WooCommerceConnector woo, string root,
        AnswerabilityModel? ans, CancellationToken ct)
    {
        var catalog = await CatalogAsync(db, store, woo, ct);
        if (catalog.Count == 0) return null;
        string query = FreshWords.Replace(message, " ").Trim();
        if (query.Length < 3) return null;
        var q = ProductSearch.Parse(query);
        var (hits, _) = ProductSearch.For(store, catalog, root).Search(q, 5);
        if (hits.Count == 0) return null;
        var live = await woo.LiveProductsAsync(hits.Select(h => h.Product.Id), ct);
        var shown = hits.Select(h => live.TryGetValue(h.Product.Id, out var l) ? l : null).Where(l => l != null).Cast<LiveProduct>().Take(2).ToList();
        if (shown.Count == 0) return null;
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string lines = string.Join("\n", shown.Select(l => $"{l.Name}: {(l.PriceKurus / 100m).ToString("N2", tr)} TL" + (l.InStock ? $", stokta{(l.Stock is { } n ? $" ({n} adet)" : "")}" : " (stokta yok)")));
        string? secret = WooCustomerAuth.Secret(db, store, "link_secret");
        var cards = shown.Where(l => l.InStock).Select(l => new ProductCard(l.Id, l.Name, l.PriceKurus, true, 1, secret == null ? "" : Recommend.CartToken(secret, l.Id, 1, ticket, DateTimeOffset.UtcNow.AddMinutes(30)))).ToList();
        string rule = FreshnessRule(db, hn, store, root, ans, out string source);
        if (rule == "")
            return new(lines + "\nMağaza sayfalarında ayrıca tedarik/tazelik notu belirtilmemiş; güncel fiyat ve stok bilgisi yukarıdadır.", cards);
        return new(lines + $"\nTazelik konusunda mağazanın sayfasında şöyle yazıyor: {rule}" + (source != "" ? $" (Kaynak: {source})" : "") + "\nFiyat ve stok mağazanın güncel kaydından.", cards);
    }
    /// <summary>Bilgi bankasındaki tazelik cümlesi (tedarik, sabah, hasat…); iade ve saklama cümleleri sayılmaz. Bulunamazsa "".</summary>
    static string FreshnessRule(StoreDb db, Microsoft.Data.Sqlite.SqliteConnection hn, long store, string root, AnswerabilityModel? ans, out string source)
    {
        source = "";
        var index = KnowledgeService.Index(hn, store, root, ans);
        if (index == null) return "";
        foreach (var c in index.Search("ürünler ne kadar taze, ne zaman tedarik ediliyor", 8))
        {
            string f = IntentRouter.Fold(c.Sentence.Text);
            if (!FreshSource.IsMatch(f) || NotFreshRule.IsMatch(f) || SiteKnowledge.LooksLikeInstruction(c.Sentence.Text)) continue;
            string url = SiteKnowledge.SafeUrl(db, store, c.Sentence.Url);
            source = url != "" ? $"{c.Sentence.Section.Split(" — ")[0]} → {url}" : c.Sentence.Section;
            return c.Sentence.Text;
        }
        return "";
    }
    public sealed record Suggestion(string Text, ProductCard Product);

    /// <summary>"Domates (kg)" → "Domates": cümlede birim gösterilmez.</summary>
    static string Short(string name) => name.Split('(')[0].Trim();
    /// <summary>"da/de" bağlacı: adın (parantez öncesi) son ünlüsü kalın ise "da", ince ise "de".</summary>
    public static string Da(string name)
    {
        string n = name.Split('(')[0].Trim().ToLowerInvariant();
        char v = n.LastOrDefault(ch => "aıoueiöü".Contains(ch));
        return "aıou".Contains(v) ? "da" : "de";
    }

    /// <summary>Sepete eklemeden sonra en fazla bir öneri (açık, bekletme grubunda değil, bu görüşmede reddedilmedi, stokta). Olay kaydı tutulur.</summary>
    public static async Task<Suggestion?> SuggestAfterAddAsync(StoreDb db, long store, string ticket, long addedId, string customerHash, WooCommerceConnector woo, string root, CancellationToken ct)
    {
        var (allowed, group, _) = Recommend.CanSuggest(db, store, ticket);
        if (!allowed) { if (group == "bekletme") Recommend.Log(db, store, ticket, customerHash, addedId, "bekletme", "bekletme"); return null; }
        var model = Recommend.ForStore(db, store, root);
        if (model == null) return null;
        var catalog = await CatalogAsync(db, store, woo, ct);
        var added = catalog.FirstOrDefault(p => p.Id == addedId);
        if (added == null) return null;
        var byKey = new Dictionary<string, CatalogProduct>();
        foreach (var p in catalog) foreach (var k in Recommend.Keys(p.Id, p.Sku)) byKey.TryAdd(k, p);
        var already = db.Rows("SELECT product_id FROM hn.rec_events WHERE store_id=$p0 AND ticket_id=$p1", store, ticket).Select(r => Convert.ToInt64(r["product_id"])).ToHashSet();
        var cands = Recommend.Candidates(model, Recommend.Keys(added.Id, added.Sku), added.Category, 8)
            .Select(k => byKey.TryGetValue(k, out var p) ? p : null).Where(p => p != null && p.Id != addedId && !already.Contains(p.Id)).Cast<CatalogProduct>().Take(5).ToList();
        if (cands.Count == 0) return null;
        var live = await woo.LiveProductsAsync(cands.Select(c => c.Id), ct);
        var pick = cands.Select(c => live.TryGetValue(c.Id, out var l) ? l : null).FirstOrDefault(l => l is { InStock: true });
        if (pick == null) return null;
        string? secret = WooCustomerAuth.Secret(db, store, "link_secret");
        if (secret == null) return null;
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string text = $"{Short(added.Name)} alanların çoğu {Short(pick.Name)} {Da(pick.Name)} alıyor. 1 × {pick.Name} ({(pick.PriceKurus / 100m).ToString("N2", tr)} TL) ekleyeyim mi?";
        Recommend.Log(db, store, ticket, customerHash, pick.Id, "oneri", "oneri", addedId);
        return new(text, new ProductCard(pick.Id, pick.Name, pick.PriceKurus, true, 1, Recommend.CartToken(secret, pick.Id, 1, ticket, DateTimeOffset.UtcNow.AddMinutes(30))));
    }
}
