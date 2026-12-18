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

    static readonly Regex ProductCue = new(@"\b(fiyat\w*|stok\w*|urun\w*|var mi|ne kadar|kac tl|satin|almak|alayim|alsam|sati\w*|oner\w*|ne gider|yanina|malzeme\w*|meyve\w*|sebze\w*|yesillik\w*|tatli|eksi|aci\w*|vitamin\w*|alti|ucuz\w*|icin ne|lazim|istiyorum)\b", RegexOptions.Compiled);
    static readonly Regex PolicyCue = new(@"\b(kargo\w*|iade\w*|teslimat\w*|siparis\w*|odeme\w*|iptal\w*|adres\w*|fatura\w*|hesap\w*|kurye\w*|temsilci\w*)\b", RegexOptions.Compiled);
    /// <summary>Ürün sorusu mu? Kargo/iade/sipariş gibi politika sözcükleri içeren soru ürün aramasına gitmez (politika yolu cevaplar).</summary>
    public static bool LooksLikeProductQuestion(string message)
    {
        string f = IntentRouter.Fold(message);
        return ProductCue.IsMatch(f) && !PolicyCue.IsMatch(f);
    }
    public static bool LooksLikePolicyQuestion(string message) => PolicyCue.IsMatch(IntentRouter.Fold(message));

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
    public sealed record Reply(string Text, List<ProductCard> Products);

    public static async Task<Reply?> SearchAsync(StoreDb db, long store, string ticket, string message, WooCommerceConnector woo, string root, CancellationToken ct)
    {
        var catalog = await CatalogAsync(db, store, woo, ct);
        if (catalog.Count == 0) return null;
        var q = ProductSearch.Parse(message);
        var index = ProductSearch.For(store, catalog, root);
        var (hits, near) = index.Search(q, 20);
        var ids = hits.Select(h => h.Product.Id).Concat(near == null ? [] : [near.Product.Id]).Take(20).ToList();
        var live = await woo.LiveProductsAsync(ids, ct);
        var (text, shown) = ProductSearch.Render(q, hits, near, live);
        string? secret = WooCustomerAuth.Secret(db, store, "link_secret");
        int qty = Math.Max(1, (int)Math.Ceiling(q.Quantity ?? 1));
        var cards = shown.Select(s => new ProductCard(s.Live.Id, s.Live.Name, s.Live.PriceKurus, s.Live.InStock, qty,
            secret == null || !s.Live.InStock ? "" : Recommend.CartToken(secret, s.Live.Id, qty, ticket, DateTimeOffset.UtcNow.AddMinutes(30)))).ToList();
        return new(text, cards);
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
