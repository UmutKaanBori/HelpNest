using System.Globalization;
using System.Text;
using System.Text.Json;

namespace HelpNestApp;

public sealed record ReviewResult(string Sentiment, double Confidence, IReadOnlyList<string> Topics);
public sealed record ReviewIn(long ProductId, string Product, string Text, DateTime At, int Rating);
public sealed record ProductReviewSummary(long ProductId, string Product, int Count, int Negative, int PreviousCount, int PreviousNegative, string TopTopic, int TopTopicCount,
    IReadOnlyList<(string Text, string Sentiment, string[] Topics)> Examples, int ReturnsDamaged, int PreviousReturnsDamaged, bool Combined, string Sentence);

/// <summary>
/// Yorum analizi çalışma zamanı (ml/reviews/train.py ile birebir aynı öznitelikler): duygu (olumlu/olumsuz/nötr) ve konu (çoklu etiket).
/// TF-IDF (5 harf kökü, kelime 1–2 gram) ya da e5 embedding üzerinde lojistik regresyon; model kayıt defterinden SHA-256 ile doğrulanarak yüklenir.
/// Yorum metni maskelenir, yorumcu adı alınmaz.
/// </summary>
public sealed class ReviewAnalyzer
{
    public string Version { get; }
    public string Kind { get; }
    readonly string[] sentClasses, topics;
    readonly double[][] sentCoef, topicCoef;
    readonly double[] sentIntercept, topicIntercept, thresholds, idf;
    readonly Dictionary<string, int>? vocab;
    readonly EmbeddingModel? emb;

    ReviewAnalyzer(JsonElement m, EmbeddingModel? emb)
    {
        Kind = m.GetProperty("type").GetString()!; Version = m.GetProperty("version").GetString() ?? "";
        sentClasses = m.GetProperty("sentiment_classes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        topics = m.GetProperty("topics").EnumerateArray().Select(x => x.GetString()!).ToArray();
        double[][] M(string n) => m.GetProperty(n).EnumerateArray().Select(r => r.EnumerateArray().Select(v => v.GetDouble()).ToArray()).ToArray();
        double[] V(string n) => m.GetProperty(n).EnumerateArray().Select(v => v.GetDouble()).ToArray();
        sentCoef = M("sentiment_coef"); topicCoef = M("topic_coef"); sentIntercept = V("sentiment_intercept"); topicIntercept = V("topic_intercept"); thresholds = V("topic_thresholds");
        if (Kind == "tfidf") { vocab = m.GetProperty("vocab").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32()); idf = V("idf"); } else { idf = []; this.emb = emb; }
    }

    static ReviewAnalyzer? cache; static DateTime cacheStamp;
    public static ReviewAnalyzer? TryLoad(string root, out string status)
    {
        var e = ModelRegistry.Load(root).Active("review-model");
        if (e == null) { status = "yorum modeli kayıt defterinde yok"; return null; }
        if (!ModelRegistry.Verify(root, e, out status)) return null;
        string file = Path.Combine(root, e.File); var stamp = File.GetLastWriteTimeUtc(file);
        if (cache != null && cacheStamp == stamp) { status = "hazır"; return cache; }
        var doc = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file));
        EmbeddingModel? emb = doc.GetProperty("type").GetString() == "e5" ? EmbeddingModel.TryLoad(root, out status) : null;
        if (doc.GetProperty("type").GetString() == "e5" && emb == null) return null;
        cache = new ReviewAnalyzer(doc, emb); cacheStamp = stamp; status = "hazır";
        return cache;
    }

    /// <summary>ml/reviews/train.py normalize ile aynı (IntentModel.Normalize'dan farklı: soru işareti işareti eklenmez).</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char raw in text)
        {
            char ch = raw switch { 'İ' => 'i', 'I' => 'i', _ => char.ToLowerInvariant(raw) };
            ch = ch switch { 'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', 'â' => 'a', 'î' => 'i', 'û' => 'u', _ => ch };
            sb.Append(ch is >= 'a' and <= 'z' or >= '0' and <= '9' ? ch : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    static List<string> Grams(string text)
    {
        var s = Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2).Select(w => w.Length > 5 ? w[..5] : w).ToList();
        var g = new List<string>(s);
        for (int i = 0; i + 1 < s.Count; i++) g.Add(s[i] + "_" + s[i + 1]);
        return g;
    }

    double[] Features(string text)
    {
        if (Kind == "e5") return emb!.EmbedBatch([text], query: true)[0].Select(x => (double)x).ToArray();
        var x = new double[vocab!.Count];
        foreach (var (g, c) in Grams(text).GroupBy(g => g).Select(g => (g.Key, g.Count())))
            if (vocab.TryGetValue(g, out int j)) x[j] = (1 + Math.Log(c)) * idf[j];
        double n = Math.Sqrt(x.Sum(v => v * v));
        if (n > 0) for (int i = 0; i < x.Length; i++) x[i] /= n;
        return x;
    }

    static double Dot(double[] w, double[] x) { double s = 0; for (int i = 0; i < w.Length; i++) if (x[i] != 0) s += w[i] * x[i]; return s; }

    public (Dictionary<string, double> Sentiment, Dictionary<string, double> Topics) Probabilities(string text)
    {
        var x = Features(text);
        var z = sentCoef.Select((w, i) => Dot(w, x) + sentIntercept[i]).ToArray();
        double mx = z.Max(), sum = z.Sum(v => Math.Exp(v - mx));
        var sent = sentClasses.Select((c, i) => (c, Math.Exp(z[i] - mx) / sum)).ToDictionary(t => t.c, t => t.Item2);
        var top = topics.Select((t, i) => (t, 1 / (1 + Math.Exp(-(Dot(topicCoef[i], x) + topicIntercept[i]))))).ToDictionary(t => t.t, t => t.Item2);
        return (sent, top);
    }

    public ReviewResult Analyze(string text)
    {
        var (s, t) = Probabilities(PiiMasker.Mask(text));
        var best = s.OrderByDescending(p => p.Value).First();
        return new(best.Key, best.Value, topics.Where((n, i) => t[n] >= thresholds[i]).ToList());
    }

    public static readonly Dictionary<string, string> TopicNames = new()
    {
        ["tazelik_olgunluk"] = "tazelik/olgunluk", ["ezik_hasar"] = "ezik/hasar", ["lezzet"] = "lezzet", ["miktar_gramaj"] = "miktar/gramaj",
        ["paketleme"] = "paketleme", ["kargo_teslimat"] = "kargo/teslimat", ["fiyat"] = "fiyat",
    };

    /// <summary>Ürün başına son 30 gün (ve önceki 30 gün). returnsDamaged: Prompt 03 iade nedenleri (çürük/ezik) ile birlikte bakılır.</summary>
    public IReadOnlyList<ProductReviewSummary> Summarize(IEnumerable<ReviewIn> reviews, DateTime today, IReadOnlyDictionary<long, (int Now, int Before)> damagedReturns, int topN = 8)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var analyzed = reviews.Select(r => (r, a: Analyze(r.Text))).ToList();
        var result = new List<ProductReviewSummary>();
        foreach (var g in analyzed.GroupBy(x => (x.r.ProductId, x.r.Product)))
        {
            var cur = g.Where(x => x.r.At > today.AddDays(-30)).ToList(); var prev = g.Where(x => x.r.At <= today.AddDays(-30) && x.r.At > today.AddDays(-60)).ToList();
            if (cur.Count == 0) continue;
            int neg = cur.Count(x => x.a.Sentiment == "olumsuz"), pneg = prev.Count(x => x.a.Sentiment == "olumsuz");
            var topicCounts = cur.Where(x => x.a.Sentiment == "olumsuz").SelectMany(x => x.a.Topics).GroupBy(t => t).Select(t => (Topic: t.Key, N: t.Count())).OrderByDescending(t => t.N).ThenBy(t => t.Topic, StringComparer.Ordinal).ToList();
            var top = topicCounts.FirstOrDefault();
            damagedReturns.TryGetValue(g.Key.ProductId, out var ret);
            bool qualityTopic = topicCounts.Any(t => t.Topic is "tazelik_olgunluk" or "ezik_hasar" && t.N >= 2);
            bool combined = qualityTopic && ret.Now >= 2 && neg > pneg && ret.Now > ret.Before;
            string sentence = $"{g.Key.Product}: son 30 günde {cur.Count} yorum, {neg}'{(neg % 10 is 1 or 5 or 8 ? "i" : neg % 10 is 2 or 7 ? "si" : neg % 10 is 3 or 4 ? "ü" : neg % 10 == 6 ? "sı" : "u")} olumsuz." +
                (top.Topic != null ? $" En sık olumsuz konu: {TopicNames[top.Topic]} ({top.N})." : "") +
                (combined ? $" Aynı üründe çürük/ezik iadesi de arttı ({ret.Before} → {ret.Now}); iki sinyal birlikte daha güçlü." : "");
            var examples = cur.Where(x => x.a.Sentiment == "olumsuz").Take(3).Select(x => (PiiMasker.Mask(x.r.Text), x.a.Sentiment, x.a.Topics.ToArray())).ToList();
            result.Add(new(g.Key.ProductId, g.Key.Product, cur.Count, neg, prev.Count, pneg, top.Topic ?? "", top.N, examples, ret.Now, ret.Before, combined, sentence));
        }
        return result.OrderByDescending(r => r.Combined).ThenByDescending(r => r.Negative).ThenByDescending(r => r.Count).Take(topN).ToList();
    }
}
