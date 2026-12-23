using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>Arama dizinindeki ürün. Fiyat ve stok dizine girmez; her sonuçta API'den canlı okunur.</summary>
public sealed record CatalogProduct(long Id, string Sku, string Name, string Category, IReadOnlyList<string> Tags, string Description);
public sealed record LiveProduct(long Id, string Name, long PriceKurus, bool InStock, int? Stock);
public sealed record ParsedQuery(string Text, decimal? Quantity, string Unit, IReadOnlyList<string> Negated, long? MaxPriceKurus, long? MinPriceKurus);
public sealed record ProductHit(CatalogProduct Product, double Score, double Bm25, double Cosine);

/// <summary>
/// Anlamsal ürün arama (eklenti seti Prompt 06): ad, açıklama, kategori, etiket ve öğrenilen ürün sayfası metni üzerinde
/// BM25 + e5 (KnowledgeRetrieval.HybridRetriever). Sorgu anlama hafif kurallarla: miktar, olumsuzluk, fiyat sınırı.
/// Büyük dil modeli kullanılmaz. Eşikler dev ölçümünden (ml/product_search/results.json).
/// </summary>
public static class ProductSearch
{
    // Dev bölümünde seçildi: sözcük eşleşmesi yoksa en az bu kosinüs benzerliği "bulundu", altında ama YakınEşik üstünde "şunu mu demek istediniz".
    public static double FoundCosine = 0.86, NearCosine = 0.82;
    public const int MaxResults = 5;

    static string Fold(string s) => IntentRouter.Fold(s);

    static readonly Regex Qty = new(@"(\d+(?:[.,]\d+)?|yarim|bir|iki|uc|dort|bes)\s*(kilo|kg|kilogram|adet|tane|demet|paket|kutu|file)\b", RegexOptions.Compiled);
    static readonly Regex Price = new(@"(\d+(?:[.,]\d+)?)\s*(tl|lira)\s*(alti|altinda|altindaki|dan ucuz|den ucuz|ten ucuz|tan ucuz|ucuz|ustu|uzeri|uzerinde|ustunde)", RegexOptions.Compiled);
    static readonly Regex PriceMax = new(@"(en fazla|max|maksimum)\s*(\d+(?:[.,]\d+)?)\s*(tl|lira)", RegexOptions.Compiled);
    static readonly Regex Negation = new(@"(\w+)\s+(olmayan|olmasin|degil|icermeyen|haric)\b|\b(\w+)(siz|suz|sız|süz)\b", RegexOptions.Compiled);
    static readonly Dictionary<string, decimal> Words = new() { ["yarim"] = 0.5m, ["bir"] = 1, ["iki"] = 2, ["uc"] = 3, ["dort"] = 4, ["bes"] = 5 };
    static readonly HashSet<string> NotNegatable = ["cekirdek"]; // "çekirdeksiz" bir özellik etiketidir, olumsuzluk değil

    public static ParsedQuery Parse(string query)
    {
        string f = Fold(query);
        decimal? qty = null; string unit = "";
        if (Qty.Match(f) is { Success: true } q)
        {
            qty = Words.TryGetValue(q.Groups[1].Value, out var w) ? w : decimal.Parse(q.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            unit = q.Groups[2].Value is "kilo" or "kilogram" ? "kg" : q.Groups[2].Value == "tane" ? "adet" : q.Groups[2].Value;
            f = f.Remove(q.Index, q.Length);
        }
        long? max = null, min = null;
        if (Price.Match(f) is { Success: true } p)
        {
            long v = (long)Math.Round(decimal.Parse(p.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * 100);
            if (p.Groups[3].Value.Contains("ust") || p.Groups[3].Value.Contains("uzer")) min = v; else max = v;
            f = f.Remove(p.Index, p.Length);
        }
        else if (PriceMax.Match(f) is { Success: true } pm)
        {
            max = (long)Math.Round(decimal.Parse(pm.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * 100);
            f = f.Remove(pm.Index, pm.Length);
        }
        var neg = new List<string>();
        foreach (Match m in Negation.Matches(f))
        {
            string w = m.Groups[1].Success && m.Groups[1].Value != "" ? m.Groups[1].Value : m.Groups[3].Value;
            if (w.Length >= 3 && !NotNegatable.Contains(w)) neg.Add(w);
        }
        string text = Negation.Replace(f, m => m.Groups[3].Success && m.Groups[3].Value != "" && NotNegatable.Contains(m.Groups[3].Value) ? m.Value : " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return new(text, qty, unit, neg, max, min);
    }

    public sealed class Index
    {
        public IReadOnlyList<CatalogProduct> Products { get; }
        readonly HybridRetriever retriever;
        public bool UsesEmbedding => retriever.UsesEmbedding;
        public Index(IReadOnlyList<CatalogProduct> products, EmbeddingModel? embedding)
        {
            Products = products;
            var docs = products.Select((p, i) => new KbSentence(i.ToString(CultureInfo.InvariantCulture), p.Name,
                $"{p.Name}. {p.Category}. {string.Join(", ", p.Tags)}. {p.Description}")).ToList();
            retriever = new HybridRetriever(docs, embedding) { Fusion = FusionMethod.Linear, LinearWeight = 0.5 };
            nameTokens = products.Select(p => Fold(p.Name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Concat([Fold(p.Name).Replace(" ", "")]).ToArray()).ToArray();
        }
        readonly string[][] nameTokens;

        /// <summary>Yazım hatası: sorgu kelimesi ürün adındaki bir kelimeye düzenleme uzaklığıyla yakınsa (4–6 harfte 1, 7+ harfte 2).</summary>
        bool FuzzyName(int i, IReadOnlyList<string> words) => words.Any(w => w.Length >= 4 && nameTokens[i].Any(t => t.Length >= 3 && Edit(w, t) <= (w.Length >= 7 ? 2 : 1)));

        static int Edit(string a, string b)
        {
            if (Math.Abs(a.Length - b.Length) > 2) return 3;
            var d = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) d[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int prev = d[0]; d[0] = i;
                for (int j = 1; j <= b.Length; j++) { int tmp = d[j]; d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1)); prev = tmp; }
            }
            return d[b.Length];
        }

        /// <summary>Sonuçlar (en fazla k). Found=false ise "bulamadım"; Near doluysa "şunu mu demek istediniz".</summary>
        public (List<ProductHit> Hits, ProductHit? Near) Search(ParsedQuery q, int k = MaxResults)
        {
            if (q.Text.Length == 0) return ([], null);
            var words = q.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cands = retriever.Search(q.Text, Products.Count)
                .Select(c => (c, fuzzy: FuzzyName(int.Parse(c.Sentence.Id, CultureInfo.InvariantCulture), words)))
                .OrderByDescending(x => x.c.Fused + (x.fuzzy ? 0.3 : 0)).ToList();
            var hits = new List<ProductHit>();
            ProductHit? near = null;
            foreach (var (c, fuzzy) in cands)
            {
                var p = Products[int.Parse(c.Sentence.Id, CultureInfo.InvariantCulture)];
                if (q.Negated.Any(n => p.Tags.Any(t => Fold(t) == n || Fold(t).StartsWith(n + " ", StringComparison.Ordinal) && !Fold(t).Contains("degil")) || Fold(p.Name).Contains(n))) continue;
                bool lexical = c.Bm25 > 0 || fuzzy;
                bool found = lexical || !UsesEmbedding ? lexical : c.Cosine >= FoundCosine;
                var hit = new ProductHit(p, c.Fused, c.Bm25, c.Cosine);
                if (found) hits.Add(hit);
                else if (near == null && UsesEmbedding && c.Cosine >= NearCosine) near = hit;
            }
            // Sözcük eşleşmesi olan sonuç varsa, eşleşmeyenlerin en iyileri yine de gösterilebilir (anlamsal), ama en fazla k.
            return (hits.Take(k).ToList(), hits.Count == 0 ? near : null);
        }
    }

    /// <summary>Bugünkü taban yöntem: WooCommerce/WordPress "search" (her kelime ad ya da metinde geçmeli, LIKE).</summary>
    public static List<CatalogProduct> KeywordBaseline(IReadOnlyList<CatalogProduct> products, string query, int k = MaxResults)
    {
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2).ToList();
        if (words.Count == 0) return [];
        return products.Where(p => { string t = Fold(p.Name + " " + p.Description); return words.All(w => t.Contains(w)); }).Take(k).ToList();
    }

    // ---------- Mağaza dizini (önbellek) ----------
    static readonly ConcurrentDictionary<string, (Index Index, DateTime At)> Cache = new();

    public static Index For(long store, IReadOnlyList<CatalogProduct> products, string root)
    {
        string key = store + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", products.Select(p => $"{p.Id}|{p.Name}|{p.Description}|{string.Join(",", p.Tags)}")))))[..24];
        if (Cache.TryGetValue(key, out var hit)) return hit.Index;
        var idx = new Index(products, EmbeddingModel.TryLoad(root, out _));
        if (Cache.Count > 50) Cache.Clear();
        Cache[key] = (idx, DateTime.UtcNow);
        return idx;
    }

    /// <summary>Canlı fiyat/stokla sonuç metni. Fiyat sınırı canlı fiyatla süzülür; stokta olmayan "stokta yok" diye işaretlenir.</summary>
    public static (string Text, List<(LiveProduct Live, CatalogProduct Product)> Shown) Render(ParsedQuery q, List<ProductHit> hits, ProductHit? near,
        IReadOnlyDictionary<long, LiveProduct> live)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var shown = new List<(LiveProduct, CatalogProduct)>();
        foreach (var h in hits)
        {
            if (!live.TryGetValue(h.Product.Id, out var l)) continue;  // canlı kayıt yoksa gösterilmez (uydurma yok)
            if (q.MaxPriceKurus is { } max && l.PriceKurus > max) continue;
            if (q.MinPriceKurus is { } min && l.PriceKurus < min) continue;
            shown.Add((l, h.Product));
            if (shown.Count == MaxResults) break;
        }
        if (shown.Count == 0)
        {
            if (near != null && live.TryGetValue(near.Product.Id, out var nl))
                return ($"Bu aramaya uyan bir ürün bulamadım. Şunu mu demek istediniz: {nl.Name}?", []);
            return (q.MaxPriceKurus != null || q.MinPriceKurus != null ? "Bu fiyat aralığında uygun bir ürün bulamadım." : "Bu aramaya uyan bir ürün bulamadım.", []);
        }
        var lines = shown.Select(s => $"{s.Item1.Name}: {(s.Item1.PriceKurus / 100m).ToString("N2", tr)} TL" + (s.Item1.InStock ? "" : " (stokta yok)"));
        return ("Şunları buldum:\n" + string.Join("\n", lines) + "\nFiyat ve stok mağazanın güncel kaydından.", shown);
    }
}
