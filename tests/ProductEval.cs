using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using HelpNestApp;

/// <summary>
/// Prompt 06 ürün arama ölçümü: 150 sorgu (ml/product_search/sorgular.jsonl), katalog ml/data/catalog.csv.
/// Eşikler (FoundCosine/NearCosine) dev bölümünde seçilir, test bölümünde raporlanır. Taban: WordPress "search" benzeri anahtar kelime araması.
/// Kullanım: dotnet run --project tests/IntegrationTests.csproj -- --product-eval → ml/product_search/results.json
/// </summary>
static class ProductEval
{
    public static List<(CatalogProduct P, LiveProduct L)> LoadCatalog(string root)
    {
        var lines = File.ReadAllLines(Path.Combine(root, "ml", "data", "catalog.csv"));
        var head = Csv(lines[0]);
        var list = new List<(CatalogProduct, LiveProduct)>();
        for (int i = 1; i < lines.Length; i++)
        {
            if (lines[i].Trim() == "") continue;
            var c = Csv(lines[i]); var r = head.Select((h, k) => (h, v: c[k])).ToDictionary(x => x.h, x => x.v);
            var p = new CatalogProduct(i, r["sku"], r["name"], r["category"], r["tags"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), r["short"] + ". " + r["description"]);
            list.Add((p, new LiveProduct(i, r["name"], (long)Math.Round(decimal.Parse(r["price"], CultureInfo.InvariantCulture) * 100), int.Parse(r["stock"]) > 0, int.Parse(r["stock"]))));
        }
        return list;
    }

    static List<string> Csv(string line)
    {
        var res = new List<string>(); var sb = new System.Text.StringBuilder(); bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (q) { if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else if (ch == '"') q = false; else sb.Append(ch); }
            else if (ch == '"') q = true; else if (ch == ',') { res.Add(sb.ToString()); sb.Clear(); } else sb.Append(ch);
        }
        res.Add(sb.ToString());
        return res;
    }

    sealed record Q(string Id, string Type, string Query, Dictionary<string, int> Rel, string Split);

    public static int Run(string root)
    {
        var cat = LoadCatalog(root);
        var products = cat.Select(c => c.P).ToList();
        var live = cat.ToDictionary(c => c.P.Id, c => c.L);
        var bySku = products.ToDictionary(p => p.Id, p => p.Sku);
        var emb = EmbeddingModel.TryLoad(root, out var embStatus);
        var sw0 = Stopwatch.StartNew();
        var index = new ProductSearch.Index(products, emb);
        double buildMs = sw0.Elapsed.TotalMilliseconds;
        var qs = File.ReadAllLines(Path.Combine(root, "ml", "product_search", "sorgular.jsonl")).Where(l => l.Trim() != "").Select(l =>
        {
            var e = JsonSerializer.Deserialize<JsonElement>(l);
            return new Q(e.GetProperty("id").GetString()!, e.GetProperty("type").GetString()!, e.GetProperty("query").GetString()!,
                e.GetProperty("relevance").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32()), e.GetProperty("split").GetString()!);
        }).ToList();

        (double Recall, double Mrr, double Ndcg, bool Empty) Score(List<string> ranked, Dictionary<string, int> rel)
        {
            if (rel.Count == 0) return (0, 0, 0, ranked.Count == 0);
            var top = ranked.Take(5).ToList();
            double recall = top.Count(s => rel.ContainsKey(s)) / (double)Math.Min(5, rel.Count);
            int first = top.FindIndex(s => rel.ContainsKey(s));
            double dcg = top.Select((s, i) => rel.TryGetValue(s, out var g) ? (Math.Pow(2, g) - 1) / Math.Log2(i + 2) : 0).Sum();
            double idcg = rel.Values.OrderByDescending(g => g).Take(5).Select((g, i) => (Math.Pow(2, g) - 1) / Math.Log2(i + 2)).Sum();
            return (recall, first < 0 ? 0 : 1.0 / (first + 1), idcg == 0 ? 0 : dcg / idcg, top.Count == 0);
        }
        List<string> Ours(string query, out double ms)
        {
            var sw = Stopwatch.StartNew();
            var pq = ProductSearch.Parse(query);
            var (hits, near) = index.Search(pq);
            var (_, shown) = ProductSearch.Render(pq, hits.Concat(index.Search(pq, 50).Hits.Skip(hits.Count)).ToList(), near, live);
            ms = sw.Elapsed.TotalMilliseconds;
            return shown.Select(s => s.Product.Sku).ToList();
        }
        List<string> Base(string query) => ProductSearch.KeywordBaseline(products, query).Select(p => p.Sku).ToList();

        object Summ(IEnumerable<Q> set, Func<string, List<string>> run)
        {
            var rows = set.Select(q => (q, s: Score(run(q.Query), q.Rel))).ToList();
            var ans = rows.Where(r => r.q.Rel.Count > 0).ToList();
            var none = rows.Where(r => r.q.Rel.Count == 0).ToList();
            return new
            {
                n = ans.Count, recallAt5 = Math.Round(ans.Average(r => r.s.Recall), 3), mrr = Math.Round(ans.Average(r => r.s.Mrr), 3), ndcgAt5 = Math.Round(ans.Average(r => r.s.Ndcg), 3),
                notFoundCorrect = none.Count == 0 ? (double?)null : Math.Round(none.Count(r => r.s.Empty) / (double)none.Count, 3),
                byType = rows.GroupBy(r => r.q.Type).ToDictionary(g => g.Key, g => g.Key == "katalogda_yok"
                    ? (object)new { n = g.Count(), notFoundCorrect = Math.Round(g.Count(r => r.s.Empty) / (double)g.Count(), 3) }
                    : new { n = g.Count(), recallAt5 = Math.Round(g.Average(r => r.s.Recall), 3), mrr = Math.Round(g.Average(r => r.s.Mrr), 3), ndcgAt5 = Math.Round(g.Average(r => r.s.Ndcg), 3) }),
            };
        }

        // Dev: eşik seçimi (nDCG@5 + "katalogda yok" doğruluğu)
        var grid = new List<object>();
        double bestObj = double.MinValue, bestF = ProductSearch.FoundCosine, bestN = ProductSearch.NearCosine;
        foreach (double f in Enumerable.Range(78, 13).Select(x => x / 100.0))
            foreach (double nr in new[] { f - 0.04, f - 0.02, f })
            {
                ProductSearch.FoundCosine = f; ProductSearch.NearCosine = nr;
                var dev = qs.Where(q => q.Split == "dev").Select(q => (q, s: Score(Ours(q.Query, out _), q.Rel))).ToList();
                double ndcg = dev.Where(r => r.q.Rel.Count > 0).Average(r => r.s.Ndcg), nf = dev.Where(r => r.q.Rel.Count == 0).Average(r => r.s.Empty ? 1.0 : 0.0);
                double obj = ndcg + nf * 0.5;
                grid.Add(new { found = f, near = Math.Round(nr, 2), ndcg = Math.Round(ndcg, 3), notFound = Math.Round(nf, 3) });
                if (obj > bestObj + 1e-9) { bestObj = obj; bestF = f; bestN = nr; }
            }
        ProductSearch.FoundCosine = bestF; ProductSearch.NearCosine = bestN;

        var lat = new List<double>();
        foreach (var q in qs) { Ours(q.Query, out var ms); lat.Add(ms); }
        lat.Sort();
        var result = new Dictionary<string, object>
        {
            ["note"] = "Sorgular geliştirme asistanı (bir dil modeli) tarafından katalog görülerek yazıldı; körlemesine 30 sorgu beklemede.",
            ["embedding"] = emb?.Version ?? embStatus, ["selected"] = new { foundCosine = bestF, nearCosine = Math.Round(bestN, 2) }, ["devGrid"] = grid,
            ["test"] = new { model = Summ(qs.Where(q => q.Split == "test"), q => Ours(q, out _)), baseline = Summ(qs.Where(q => q.Split == "test"), Base) },
            ["dev"] = new { model = Summ(qs.Where(q => q.Split == "dev"), q => Ours(q, out _)), baseline = Summ(qs.Where(q => q.Split == "dev"), Base) },
            ["latencyMs"] = new { p50 = Math.Round(lat[lat.Count / 2], 1), p95 = Math.Round(lat[(int)(lat.Count * 0.95)], 1), indexBuildMs = Math.Round(buildMs) },
            ["detail"] = qs.Where(q => q.Split == "test").Select(q => new { q.Id, q.Type, q.Query, ours = Ours(q.Query, out _), baseline = Base(q.Query) }).ToList(),
        };
        string json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        File.WriteAllText(Path.Combine(root, "ml", "product_search", "results.json"), json);
        var t = JsonSerializer.SerializeToElement(result["test"]);
        Console.WriteLine($"embedding: {emb?.Version ?? embStatus}; seçilen eşik: found {bestF}, near {bestN:0.00}");
        foreach (var name in new[] { "baseline", "model" })
        {
            var m = t.GetProperty(name);
            Console.WriteLine($"{name}: recall@5 {m.GetProperty("recallAt5")} mrr {m.GetProperty("mrr")} ndcg@5 {m.GetProperty("ndcgAt5")} bulamadım-doğru {m.GetProperty("notFoundCorrect")}");
            foreach (var bt in m.GetProperty("byType").EnumerateObject()) Console.WriteLine($"   {bt.Name}: {bt.Value}");
        }
        Console.WriteLine(JsonSerializer.Serialize(result["latencyMs"]));
        return 0;
    }
}
