using System.Text.Json;

namespace HelpNestApp;

/// <summary>Aktarım riski (ml/handoff_risk/train.py): ilk müşteri mesajından temsilci gerektirme olasılığı. Sentetik veriyle eğitildi.</summary>
public sealed class HandoffRiskModel
{
    readonly double[] w, mean, scale; readonly double bias; readonly string[] negative, order;
    readonly IIntentClassifier intent; readonly string[] classes;

    HandoffRiskModel(JsonElement r, IIntentClassifier intent, string[] classes)
    {
        double[] A(string n) => r.GetProperty(n).EnumerateArray().Select(x => x.GetDouble()).ToArray();
        w = A("weights"); mean = A("mean"); scale = A("scale"); bias = r.GetProperty("bias").GetDouble();
        negative = r.GetProperty("negative").EnumerateArray().Select(x => x.GetString()!).ToArray();
        order = r.GetProperty("order").EnumerateArray().Select(x => x.GetString()!).ToArray();
        this.intent = intent; this.classes = classes;
    }

    public static HandoffRiskModel? TryLoad(string root)
    {
        var e = ModelRegistry.Load(root).Active("handoff-risk");
        var lr = IntentModel.TryLoad(root, out _);
        if (e == null || lr == null || !ModelRegistry.Verify(root, e, out _)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, e.File)));
        return new HandoffRiskModel(doc.RootElement, lr, lr.Classes);
    }

    static int Count(string hay, string needle) { int c = 0, i = 0; while ((i = hay.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { c++; i += needle.Length; } return c; }

    public double Probability(string text)
    {
        var p = intent.Predict(text);
        string n = IntentModel.Normalize(text);
        int letters = text.Count(char.IsLetter);
        var f = classes.Select(c => c == p.Intent ? 1.0 : 0.0).Concat([
            p.Confidence, negative.Sum(x => Count(n, x)), order.Any(n.Contains) ? 1 : 0,
            text.Contains('!') || text.Count(char.IsUpper) > 0.5 * Math.Max(1, letters) ? 1 : 0,
            Math.Min(n.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, 30) / 30.0]).ToArray();
        double z = bias;
        for (int i = 0; i < w.Length; i++) z += w[i] * (f[i] - mean[i]) / scale[i];
        return 1 / (1 + Math.Exp(-z));
    }
}

public sealed record QuestionCluster(string Title, int Size, string[] Examples, int Last7Days, int Previous7Days);

/// <summary>
/// Cevaplanamayan soru kümeleri: temsilciye aktarılan veya "belgede yok" denen müşteri mesajları embedding ile vektörlenir,
/// k-means++ (k = 2..8, siluet skoruyla seçilir) ile kümelenir. Başlık: merkeze en yakın soru; örnekler: en temsilî 3 soru.
/// </summary>
public static class QuestionClustering
{
    public static (List<QuestionCluster> Clusters, int K, double Silhouette) Cluster(IReadOnlyList<(string Text, DateTime At)> items, EmbeddingModel emb, DateTime now)
    {
        var unique = items.GroupBy(i => IntentModel.Normalize(i.Text)).Select(g => (g.First().Text, Dates: g.Select(x => x.At).ToList())).ToList();
        if (unique.Count < 4) return ([], 0, 0);
        var vecs = emb.EmbedBatch(unique.Select(u => u.Text).ToList(), query: true).ToArray();
        int[]? bestAssign = null; float[][]? bestCent = null; double bestSil = double.MinValue; int bestK = 0;
        for (int k = 2; k <= Math.Min(8, unique.Count - 1); k++)
        {
            var (assign, cent) = KMeans(vecs, k, seed: 11);
            double s = Silhouette(vecs, assign, k);
            if (s > bestSil) { bestSil = s; bestK = k; bestAssign = assign; bestCent = cent; }
        }
        var clusters = new List<QuestionCluster>();
        for (int c = 0; c < bestK; c++)
        {
            var members = Enumerable.Range(0, unique.Count).Where(i => bestAssign![i] == c)
                .OrderByDescending(i => EmbeddingModel.Cosine(vecs[i], bestCent![c])).ToList();
            if (members.Count == 0) continue;
            var dates = members.SelectMany(i => unique[i].Dates).ToList();
            clusters.Add(new(unique[members[0]].Text, dates.Count, members.Take(3).Select(i => unique[i].Text).ToArray(),
                dates.Count(d => d >= now.AddDays(-7)), dates.Count(d => d < now.AddDays(-7) && d >= now.AddDays(-14))));
        }
        return (clusters.OrderByDescending(c => c.Size).ToList(), bestK, Math.Round(bestSil, 3));
    }

    static double Dist(float[] a, float[] b) => 1 - EmbeddingModel.Cosine(a, b);

    public static (int[] Assign, float[][] Centroids) KMeans(float[][] x, int k, int seed)
    {
        var rng = new Random(seed);
        var cent = new List<float[]> { x[rng.Next(x.Length)] };
        while (cent.Count < k)
        {
            var d = x.Select(v => cent.Min(c => Dist(v, c))).Select(v => v * v).ToArray();
            double r = rng.NextDouble() * d.Sum(), acc = 0; int pick = 0;
            for (; pick < d.Length - 1; pick++) { acc += d[pick]; if (acc >= r) break; }
            cent.Add(x[pick]);
        }
        var assign = new int[x.Length];
        for (int it = 0; it < 50; it++)
        {
            bool changed = false;
            for (int i = 0; i < x.Length; i++)
            {
                int best = Enumerable.Range(0, k).OrderBy(c => Dist(x[i], cent[c])).First();
                if (best != assign[i] || it == 0) { changed |= best != assign[i]; assign[i] = best; }
            }
            for (int c = 0; c < k; c++)
            {
                var m = Enumerable.Range(0, x.Length).Where(i => assign[i] == c).ToList();
                if (m.Count == 0) continue;
                var v = new float[x[0].Length];
                foreach (var i in m) for (int d = 0; d < v.Length; d++) v[d] += x[i][d];
                double norm = Math.Sqrt(v.Sum(a => (double)a * a));
                for (int d = 0; d < v.Length; d++) v[d] = (float)(v[d] / norm);
                cent[c] = v;
            }
            if (!changed && it > 0) break;
        }
        return (assign, cent.ToArray());
    }

    public static double Silhouette(float[][] x, int[] assign, int k)
    {
        double total = 0;
        for (int i = 0; i < x.Length; i++)
        {
            var own = Enumerable.Range(0, x.Length).Where(j => j != i && assign[j] == assign[i]).ToList();
            if (own.Count == 0) continue;
            double a = own.Average(j => Dist(x[i], x[j]));
            double b = Enumerable.Range(0, k).Where(c => c != assign[i]).Select(c =>
            {
                var o = Enumerable.Range(0, x.Length).Where(j => assign[j] == c).ToList();
                return o.Count == 0 ? double.MaxValue : o.Average(j => Dist(x[i], x[j]));
            }).Min();
            total += (b - a) / Math.Max(a, b);
        }
        return total / x.Length;
    }
}
