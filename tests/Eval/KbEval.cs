using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HelpNestApp;

namespace HelpNestEval;

/// <summary>
/// Bilgi bankası arama değerlendirmesi: eval/kb (3 belge, ≥ 80 soru/belge).
///   dotnet run --project tests/Eval -- --kb [--no-embedding]
/// Recall@3 ve MRR (cevaplanabilir sorular), birleştirme seçimi (dev), cevaplanabilirlik öznitelikleri (eval/kb/features.jsonl),
/// cevaplanabilirlik modeli varsa test ölçümleri, p95 arama süresi. Çıktı: eval/kb/results.json, eval/kb/results.md
/// </summary>
public static class KbEval
{
    sealed record Question(string Id, string Doc, string Text, string[] Answers, bool Answerable, string Split);

    public static int Run(string repo, bool noEmbedding)
    {
        var docsJson = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(repo, "eval", "kb", "docs.json"), Encoding.UTF8));
        var docs = docsJson.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetProperty("sentences").EnumerateArray()
            .Select(s => new KbSentence(s.GetProperty("id").GetString()!, s.GetProperty("section").GetString()!, s.GetProperty("text").GetString()!)).ToList());
        var qs = File.ReadAllLines(Path.Combine(repo, "eval", "kb", "questions.jsonl"), Encoding.UTF8).Where(l => l.Trim().Length > 0)
            .Select(l => JsonSerializer.Deserialize<JsonElement>(l)).Select(e => new Question(e.GetProperty("id").GetString()!, e.GetProperty("doc").GetString()!,
                e.GetProperty("question").GetString()!, e.GetProperty("answers").EnumerateArray().Select(x => x.GetString()!).ToArray(),
                e.GetProperty("answerable").GetBoolean(), e.GetProperty("split").GetString()!)).ToList();

        EmbeddingModel? emb = null;
        string embStatus = "kapalı (--no-embedding)";
        if (!noEmbedding) emb = EmbeddingModel.TryLoad(repo, out embStatus);
        Console.WriteLine($"Embedding: {embStatus}");
        var answerability = AnswerabilityModel.TryLoad(repo, out var ansStatus);
        Console.WriteLine($"Cevaplanabilirlik modeli: {ansStatus}");

        // Belge başına indeksler; vektörler bir kez hesaplanır.
        var tfidf = docs.ToDictionary(d => d.Key, d => new TfIdfIndex(d.Value.Select(s => s.Section + " " + s.Text)));
        var bm25 = docs.ToDictionary(d => d.Key, d => new HybridRetriever(d.Value, null));
        var vectors = emb == null ? null : docs.ToDictionary(d => d.Key, d => emb.EmbedBatch(d.Value.Select(s => s.Text).ToList(), false).ToArray());
        var qvec = emb == null ? null : qs.ToDictionary(q => q.Id, q => emb.Embed(q.Text, true));

        // Her yöntem için sıralama: cümle indeksleri.
        List<int> RankTfIdf(Question q) => Order(tfidf[q.Doc].Scores(q.Text));
        List<int> RankBm25(Question q) => bm25[q.Doc].Search(q.Text, 50).Select(c => docs[q.Doc].IndexOf(c.Sentence)).ToList();
        double[] Cos(Question q) => vectors![q.Doc].Select(v => EmbeddingModel.Cosine(qvec![q.Id], v)).ToArray();
        double[] Bm(Question q) => new Bm25Index(docs[q.Doc].Select(s => s.Section + " " + s.Text)).Scores(q.Text);
        var bmCache = qs.ToDictionary(q => q.Id, Bm);
        var cosCache = emb == null ? null : qs.ToDictionary(q => q.Id, Cos);
        List<int> RankDense(Question q) => Order(cosCache![q.Id]);
        List<int> RankLinear(Question q, double w)
        {
            var b = bmCache[q.Id]; var c = cosCache![q.Id]; double m = Math.Max(1e-9, b.Max());
            return Order(b.Select((x, i) => (1 - w) * x / m + w * c[i]).ToArray());
        }
        List<int> RankRrf(Question q)
        {
            var rb = Ranks(bmCache[q.Id]); var rc = Ranks(cosCache![q.Id]);
            return Order(rb.Select((x, i) => 1.0 / (60 + x) + 1.0 / (60 + rc[i])).ToArray());
        }

        (double R3, double Mrr) Score(Func<Question, List<int>> rank, string split)
        {
            var set = qs.Where(q => q.Answerable && q.Split == split).ToList();
            double r3 = 0, mrr = 0;
            foreach (var q in set)
            {
                var ids = rank(q).Select(i => docs[q.Doc][i].Id).ToList();
                if (ids.Take(3).Any(q.Answers.Contains)) r3++;
                int first = ids.FindIndex(q.Answers.Contains);
                if (first >= 0 && first < 10) mrr += 1.0 / (first + 1);
            }
            return (r3 / set.Count, mrr / set.Count);
        }

        var methods = new Dictionary<string, Func<Question, List<int>>> { ["tfidf (bugünkü)"] = RankTfIdf, ["bm25"] = RankBm25 };
        string chosen = "bm25"; double chosenW = 0; FusionMethod chosenFusion = FusionMethod.Linear;
        var fusionGrid = new JsonObject();
        if (emb != null)
        {
            methods["yoğun (e5)"] = RankDense;
            methods["hibrit RRF"] = RankRrf;
            double bestR = -1, bestM = -1;
            for (int k = 0; k <= 10; k++)
            {
                double w = k / 10.0;
                var (r, mm) = Score(q => RankLinear(q, w), "dev");
                fusionGrid[$"linear_w{w:0.0}"] = new JsonObject { ["recall3"] = r, ["mrr"] = mm };
                if (r > bestR + 1e-9 || Math.Abs(r - bestR) < 1e-9 && mm > bestM) { bestR = r; bestM = mm; chosenW = w; }
            }
            var (rr, rm) = Score(RankRrf, "dev");
            fusionGrid["rrf"] = new JsonObject { ["recall3"] = rr, ["mrr"] = rm };
            if (rr > bestR + 1e-9 || Math.Abs(rr - bestR) < 1e-9 && rm > bestM) { chosenFusion = FusionMethod.Rrf; chosen = "hibrit RRF"; }
            else { chosen = $"hibrit doğrusal (w={chosenW:0.0})"; methods[chosen] = q => RankLinear(q, chosenW); }
            Console.WriteLine($"Birleştirme (dev'de seçildi): {chosen}");
        }

        var table = new JsonObject();
        foreach (var (name, f) in methods)
        {
            var d = Score(f, "dev"); var t = Score(f, "test");
            table[name] = new JsonObject { ["dev_recall3"] = d.R3, ["dev_mrr"] = d.Mrr, ["test_recall3"] = t.R3, ["test_mrr"] = t.Mrr };
            Console.WriteLine($"{name,-26} dev R@3 {d.R3:0.000} MRR {d.Mrr:0.000} | test R@3 {t.R3:0.000} MRR {t.Mrr:0.000}");
        }

        // Cevaplanabilirlik öznitelikleri (seçilen hibrit ve yalnızca BM25 için).
        var hybrid = emb == null ? null : docs.ToDictionary(d => d.Key, d => new HybridRetriever(d.Value, emb, vectors![d.Key]) { Fusion = chosenFusion, LinearWeight = chosenW });
        var featLines = new List<string>();
        var lat = new List<double>();
        var decisions = new List<(Question Q, bool Answered, bool Correct, string Variant)>();
        foreach (var q in qs)
        {
            foreach (var (variant, retr) in new[] { ("bm25", bm25[q.Doc]), ("full", hybrid?[q.Doc]) })
            {
                if (retr == null) continue;
                var sw = Stopwatch.StartNew();
                var top = retr.Search(q.Text, 3);
                var feats = AnswerabilityModel.Features(q.Text, top, retr);
                double? p = answerability?.Probability(feats, variant == "full");
                sw.Stop();
                if (variant == "full" || hybrid == null) lat.Add(sw.Elapsed.TotalMilliseconds);
                bool top1Gold = top.Count > 0 && q.Answers.Contains(top[0].Sentence.Id);
                featLines.Add(JsonSerializer.Serialize(new { id = q.Id, split = q.Split, variant, answerable = q.Answerable, label = top1Gold ? 1 : 0, features = feats, prob = p }));
                if (p is { } prob)
                {
                    decisions.Add((q, prob >= answerability!.Threshold(variant == "full"), top1Gold, variant));
                    decisions.Add((q, prob >= answerability!.VetoThreshold(variant == "full"), top1Gold, variant + "-veto"));
                }
            }
        }
        File.WriteAllLines(Path.Combine(repo, "eval", "kb", "features.jsonl"), featLines, new UTF8Encoding(false));
        lat.Sort();
        double p95 = lat[(int)(0.95 * (lat.Count - 1))];
        Console.WriteLine($"p95 arama + öznitelik + olasılık: {p95:0.0} ms ({(hybrid != null ? "hibrit" : "bm25")}, belge başına ≤ {docs.Max(d => d.Value.Count)} cümle)");

        var ansResults = new JsonObject();
        foreach (var variant in new[] { "full", "bm25", "full-veto", "bm25-veto" })
            foreach (var split in new[] { "dev", "test" })
            {
                var set = decisions.Where(d => d.Variant == variant && d.Q.Split == split).ToList();
                if (set.Count == 0) continue;
                var un = set.Where(d => !d.Q.Answerable).ToList(); var an = set.Where(d => d.Q.Answerable).ToList();
                double unansweredAnswered = un.Count == 0 ? 0 : un.Count(d => d.Answered) / (double)un.Count;
                double needlessEscalation = an.Count == 0 ? 0 : an.Count(d => !d.Answered) / (double)an.Count;
                double wrongSentence = an.Count == 0 ? 0 : an.Count(d => d.Answered && !d.Correct) / (double)an.Count;
                ansResults[$"{variant}_{split}"] = new JsonObject
                {
                    ["unanswerable_answered_rate"] = unansweredAnswered, ["answerable_needless_escalation_rate"] = needlessEscalation,
                    ["answerable_answered_with_wrong_sentence_rate"] = wrongSentence, ["n_unanswerable"] = un.Count, ["n_answerable"] = an.Count,
                };
                Console.WriteLine($"cevaplanabilirlik {variant}/{split}: cevaplanamaza cevap {unansweredAnswered:P1}, gereksiz devretme {needlessEscalation:P1}, yanlış cümleyle cevap {wrongSentence:P1}");
            }

        var result = new JsonObject
        {
            ["date"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), ["commit"] = Git(repo), ["embedding"] = embStatus,
            ["answerability"] = ansStatus, ["questions"] = qs.Count, ["chosen_fusion"] = chosen,
            ["fusion"] = new JsonObject { ["method"] = chosenFusion == FusionMethod.Rrf ? "rrf" : "linear", ["weight"] = chosenW },
            ["retrieval"] = table, ["fusion_grid_dev"] = fusionGrid, ["answerability_results"] = ansResults, ["p95_ms"] = p95,
        };
        string suffix = noEmbedding ? "-bm25only" : "";
        File.WriteAllText(Path.Combine(repo, "eval", "kb", $"results{suffix}.json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
        return 0;
    }

    static List<int> Order(double[] s) => Enumerable.Range(0, s.Length).OrderByDescending(i => s[i]).ThenBy(i => i).ToList();
    static int[] Ranks(double[] s) { var o = Order(s); var r = new int[s.Length]; for (int k = 0; k < o.Count; k++) r[o[k]] = k + 1; return r; }
    static string Git(string repo)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("git", "rev-parse --short HEAD") { WorkingDirectory = repo, RedirectStandardOutput = true, UseShellExecute = false })!;
            var s = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(); return s;
        }
        catch (System.ComponentModel.Win32Exception) { return "nogit"; }
    }
}
