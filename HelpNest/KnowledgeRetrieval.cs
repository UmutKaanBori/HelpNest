using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelpNestApp;

public sealed record KbSentence(string Id, string Section, string Text, int Page = 0, string Url = "");

public sealed record KbCandidate(KbSentence Sentence, double Bm25, double Cosine, double Fused, int Rank);

/// <summary>Türkçe hafif kök bulma ve belirteçleme (ASCII katlanmış, 5 harflik önek kökü, durak kelimeler atılır).</summary>
public static class TurkishText
{
    static readonly HashSet<string> Stop =
    [
        "ve", "ile", "bir", "bu", "su", "da", "de", "mi", "mu", "misiniz", "musunuz", "miyim", "muyum", "icin", "olarak", "var", "yok", "ne", "nasil",
        "ben", "benim", "siz", "sizin", "bana", "acaba", "lutfen", "olur", "olabilir", "mumkun", "ya", "veya", "ama", "gibi", "her", "tum", "cok",
        "daha", "en", "kadar", "hangi", "nedir", "neler", "qq", "ki", "o", "bu", "sey", "mi", "midir", "yapiyor", "yapiyorsunuz", "ediyor", "ediyorsunuz",
    ];

    public static string Stem(string token) => token.Length > 5 ? token[..5] : token;

    public static List<string> Tokens(string text) =>
        IntentModel.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 2 && !Stop.Contains(t)).ToList();

    public static List<string> Stems(string text) => Tokens(text).Select(Stem).ToList();
}

/// <summary>Okapi BM25 (k1 = 1,2, b = 0,75) Türkçe önek kökleri üzerinde.</summary>
public sealed class Bm25Index
{
    readonly List<List<string>> docs;
    readonly Dictionary<string, int> df = new();
    readonly double avgLen;
    const double K1 = 1.2, B = 0.75;

    public Bm25Index(IEnumerable<string> texts)
    {
        docs = texts.Select(TurkishText.Stems).ToList();
        foreach (var d in docs) foreach (var t in d.Distinct()) df[t] = df.GetValueOrDefault(t) + 1;
        avgLen = docs.Count == 0 ? 1 : Math.Max(1, docs.Average(d => d.Count));
    }

    public double[] Scores(string query)
    {
        var q = TurkishText.Stems(query).Distinct().ToList();
        int n = docs.Count;
        var scores = new double[n];
        foreach (var term in q)
        {
            if (!df.TryGetValue(term, out int f)) continue;
            double idf = Math.Log(1 + (n - f + 0.5) / (f + 0.5));
            for (int i = 0; i < n; i++)
            {
                int tf = docs[i].Count(t => t == term);
                if (tf == 0) continue;
                scores[i] += idf * tf * (K1 + 1) / (tf + K1 * (1 - B + B * docs[i].Count / avgLen));
            }
        }
        return scores;
    }
}

/// <summary>Bugünkü yaklaşımın referansı: kök bulmasız kelime TF-IDF + kosinüs (PdfKnowledgeService.SearchChunks'ın cümle düzeyi eşdeğeri).</summary>
public sealed class TfIdfIndex
{
    readonly List<Dictionary<string, double>> vecs = [];
    readonly Dictionary<string, double> idf = new();

    public TfIdfIndex(IEnumerable<string> texts)
    {
        var docs = texts.Select(TurkishText.Tokens).ToList();
        var df = new Dictionary<string, int>();
        foreach (var d in docs) foreach (var t in d.Distinct()) df[t] = df.GetValueOrDefault(t) + 1;
        foreach (var (t, f) in df) idf[t] = 1 + Math.Log((1.0 + docs.Count) / (1.0 + f));
        foreach (var d in docs) vecs.Add(Vec(d));
    }

    Dictionary<string, double> Vec(List<string> tokens)
    {
        var v = tokens.GroupBy(t => t).Where(g => idf.ContainsKey(g.Key)).ToDictionary(g => g.Key, g => g.Count() * idf[g.Key]);
        double n = Math.Sqrt(v.Values.Sum(x => x * x));
        return n == 0 ? v : v.ToDictionary(p => p.Key, p => p.Value / n);
    }

    public double[] Scores(string query)
    {
        var q = Vec(TurkishText.Tokens(query));
        return vecs.Select(d => q.Sum(p => d.TryGetValue(p.Key, out var w) ? w * p.Value : 0)).ToArray();
    }
}

public enum FusionMethod { Rrf, Linear }

/// <summary>
/// Hibrit arama: BM25 + yoğun vektör (multilingual-e5-small) kosinüsü. Birleştirme RRF veya dev kümesinde öğrenilmiş doğrusal ağırlık
/// (ml/retrieval/train_answerability.py → model/answerability/*.json içinde "fusion"). Embedding yoksa yalnızca BM25.
/// </summary>
public sealed class HybridRetriever
{
    public IReadOnlyList<KbSentence> Sentences { get; }
    readonly Bm25Index bm25;
    readonly EmbeddingModel? embedding;
    readonly float[][]? vectors;
    public FusionMethod Fusion { get; init; } = FusionMethod.Linear;
    public double LinearWeight { get; init; } = 0.5;   // yoğun skorun ağırlığı
    public bool UsesEmbedding => embedding != null && vectors != null;

    public HybridRetriever(IReadOnlyList<KbSentence> sentences, EmbeddingModel? embedding, float[][]? vectors = null)
    {
        Sentences = sentences;
        bm25 = new Bm25Index(sentences.Select(s => s.Section + " " + s.Text));
        this.embedding = embedding;
        this.vectors = embedding == null ? null : vectors ?? embedding.EmbedBatch(sentences.Select(s => s.Text).ToList(), query: false).ToArray();
    }

    public float[][]? Vectors => vectors;

    /// <summary>Belgenin tüm kökleri (cevaplanabilirlik: sorudaki kavram belgede hiç geçiyor mu).</summary>
    public HashSet<string> DocStems => docStems ??= Sentences.SelectMany(s => TurkishText.Stems(s.Section + " " + s.Text)).ToHashSet();
    HashSet<string>? docStems;

    /// <summary>BM25 ve yoğun arama ilk sırada aynı cümlede mi (embedding yoksa 1).</summary>
    public int Agreement(string query)
    {
        if (!UsesEmbedding) return 1;
        var b = bm25.Scores(query);
        var q = embedding!.Embed(query, query: true);
        int bi = Array.IndexOf(b, b.Max());
        int ci = 0; double best = double.MinValue;
        for (int i = 0; i < vectors!.Length; i++) { double c = EmbeddingModel.Cosine(q, vectors[i]); if (c > best) { best = c; ci = i; } }
        return bi == ci ? 1 : 0;
    }

    /// <summary>
    /// <paramref name="bias"/>: yalnızca sıralama anahtarını değiştirir (bildirilen Bm25/Cosine/Fused değerleri aynı kalır; cevaplanabilirlik öznitelikleri bozulmaz).
    /// Artı değer yalnızca en iyi adayın <paramref name="band"/> aralığındaki cümlelere uygulanır (alakasız cümle öne geçemez); eksi değer her cümleye uygulanır.
    /// </summary>
    public List<KbCandidate> Search(string query, int k = 3, Func<KbSentence, double>? bias = null, double band = 0.15)
    {
        int n = Sentences.Count;
        if (n == 0) return [];
        var b = bm25.Scores(query);
        var c = new double[n];
        if (UsesEmbedding)
        {
            var q = embedding!.Embed(query, query: true);
            for (int i = 0; i < n; i++) c[i] = EmbeddingModel.Cosine(q, vectors![i]);
        }
        var fused = new double[n];
        if (!UsesEmbedding) Array.Copy(b, fused, n);
        else if (Fusion == FusionMethod.Rrf)
        {
            var rb = Ranks(b); var rc = Ranks(c);
            for (int i = 0; i < n; i++) fused[i] = 1.0 / (60 + rb[i]) + 1.0 / (60 + rc[i]);
        }
        else
        {
            double bmax = Math.Max(1e-9, b.Max());
            for (int i = 0; i < n; i++) fused[i] = (1 - LinearWeight) * (b[i] / bmax) + LinearWeight * c[i];
        }
        var key = (double[])fused.Clone();
        if (bias != null)
        {
            double top = fused.Max();
            for (int i = 0; i < n; i++)
            {
                double d = bias(Sentences[i]);
                if (d > 0 && fused[i] < top - band) d = 0;
                key[i] += d;
            }
        }
        return Enumerable.Range(0, n).OrderByDescending(i => key[i]).ThenBy(i => i).Take(k)
            .Select((i, r) => new KbCandidate(Sentences[i], b[i], c[i], fused[i], r + 1)).ToList();
    }

    static int[] Ranks(double[] s)
    {
        var order = Enumerable.Range(0, s.Length).OrderByDescending(i => s[i]).ToArray();
        var r = new int[s.Length];
        for (int k = 0; k < order.Length; k++) r[order[k]] = k + 1;
        return r;
    }
}

/// <summary>
/// "Bulunan cümle soruyu gerçekten cevaplıyor mu?" — lojistik regresyon, öznitelikler C#'ta hesaplanır, ağırlıklar Python'da öğrenilir.
/// İki değişken: embedding'li ("full") ve yalnızca BM25 ("bm25"). Eşik, dev kümesinde cevaplanamaz soruya cevap verme oranı ≤ %3 olacak şekilde seçilir.
/// </summary>
public sealed class AnswerabilityModel
{
    /// <param name="Threshold">Katı çalışma noktası: cevaplanamaz soruya cevap ≤ %3 (dev).</param>
    /// <param name="Veto">Ürün çalışma noktası: gereksiz devretme ≤ %15 (dev); altında cevap verilmez.</param>
    public sealed record Variant(string[] Features, double[] Weights, double Bias, double[] Mean, double[] Scale, double Threshold)
    {
        public double Veto { get; init; }
    }
    public Variant Full { get; }
    public Variant Bm25Only { get; }
    public FusionMethod Fusion { get; }
    public double LinearWeight { get; }
    public string Version { get; }

    AnswerabilityModel(JsonElement r)
    {
        Version = r.GetProperty("version").GetString() ?? "";
        Full = Read(r.GetProperty("full"));
        Bm25Only = Read(r.GetProperty("bm25"));
        var f = r.GetProperty("fusion");
        Fusion = f.GetProperty("method").GetString() == "rrf" ? FusionMethod.Rrf : FusionMethod.Linear;
        LinearWeight = f.GetProperty("weight").GetDouble();
    }

    static Variant Read(JsonElement v)
    {
        double[] A(string n) => v.GetProperty(n).EnumerateArray().Select(x => x.GetDouble()).ToArray();
        return new(v.GetProperty("features").EnumerateArray().Select(x => x.GetString()!).ToArray(), A("weights"), v.GetProperty("bias").GetDouble(),
            A("mean"), A("scale"), v.GetProperty("threshold").GetDouble()) { Veto = v.TryGetProperty("veto", out var t) ? t.GetDouble() : 0 };
    }

    public static AnswerabilityModel? TryLoad(string root, out string status)
    {
        var entry = ModelRegistry.Load(root).Active("answerability-lr");
        if (entry == null) { status = "kayıt yok"; return null; }
        if (!ModelRegistry.Verify(root, entry, out status)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, entry.File)));
        status = $"hazır ({entry.Version})";
        return new AnswerabilityModel(doc.RootElement);
    }

    static readonly Regex NumberQuestion = new(@"\b(kac|ne kadar|ne zaman|hangi|kacta|nereye|nerede|limit\w*|ucret\w*|sure\w*|tutar\w*)\b", RegexOptions.Compiled);
    static readonly Regex YesNo = new(@"\b(mi|mu|misiniz|musunuz|miyim|muyum|var mi|olur mu)\b|qq", RegexOptions.Compiled);
    static readonly Regex HasNumber = new(@"\d", RegexOptions.Compiled);

    /// <summary>Öznitelikler: bm25, cos, coverage, q_number, q_yesno, s_number, number_match, margin.</summary>
    public static Dictionary<string, double> Features(string question, IReadOnlyList<KbCandidate> top, HybridRetriever retriever)
    {
        var f = Features(question, top);
        var qs = TurkishText.Stems(question).Where(s => s.Length >= 4).Distinct().ToList();
        var doc = retriever.DocStems;
        f["doc_oov"] = qs.Count == 0 ? 0 : qs.Count(s => !doc.Contains(s)) / (double)qs.Count;
        f["max_coverage3"] = top.Count == 0 ? 0 : top.Max(c =>
        {
            var ss = TurkishText.Stems(c.Sentence.Section + " " + c.Sentence.Text).ToHashSet();
            return qs.Count == 0 ? 0 : qs.Count(ss.Contains) / (double)qs.Count;
        });
        f["agreement"] = retriever.Agreement(question);
        return f;
    }

    public static Dictionary<string, double> Features(string question, IReadOnlyList<KbCandidate> top)
    {
        var f = new Dictionary<string, double>();
        string fq = IntentModel.Normalize(question);
        var qs = TurkishText.Stems(question).Distinct().ToList();
        var best = top.Count > 0 ? top[0] : null;
        var ss = best == null ? [] : TurkishText.Stems(best.Sentence.Section + " " + best.Sentence.Text).ToHashSet();
        f["bm25"] = best?.Bm25 ?? 0;
        f["cos"] = best?.Cosine ?? 0;
        f["coverage"] = qs.Count == 0 ? 0 : qs.Count(ss.Contains) / (double)qs.Count;
        f["q_number"] = NumberQuestion.IsMatch(fq) ? 1 : 0;
        f["q_yesno"] = YesNo.IsMatch(fq) ? 1 : 0;
        f["s_number"] = best != null && HasNumber.IsMatch(best.Sentence.Text) ? 1 : 0;
        f["number_match"] = f["q_number"] * f["s_number"];
        f["margin"] = top.Count > 1 ? top[0].Fused - top[1].Fused : top.Count == 1 ? top[0].Fused : 0;
        f["cos_margin"] = top.Count > 1 ? top[0].Cosine - top[1].Cosine : 0;
        return f;
    }

    public double Probability(Dictionary<string, double> features, bool withEmbedding)
    {
        var v = withEmbedding ? Full : Bm25Only;
        double z = v.Bias;
        for (int i = 0; i < v.Features.Length; i++)
            z += v.Weights[i] * (features[v.Features[i]] - v.Mean[i]) / v.Scale[i];
        return 1 / (1 + Math.Exp(-z));
    }

    public double Threshold(bool withEmbedding) => (withEmbedding ? Full : Bm25Only).Threshold;
    public double VetoThreshold(bool withEmbedding) => (withEmbedding ? Full : Bm25Only).Veto;
}

/// <summary>
/// Sadakat kontrolü: cevaptaki her sayı, tutar, süre, yüzde ve tarih kaynak cümlelerde veya veritabanı hesaplarında geçmeli.
/// Geçmeyen bir sayı varsa cevap gönderilmez (çağıran devreder). İleride bir LLM cevabı yeniden yazarsa da bu kontrol uygulanır.
/// </summary>
public static class Faithfulness
{
    static readonly Regex Number = new(@"\d{1,3}(?:\.\d{3})+(?:,\d+)?|\d+(?:[.,]\d+)?", RegexOptions.Compiled);

    public static string Canonical(string raw)
    {
        string s = raw;
        if (Regex.IsMatch(s, @"^\d{1,3}(\.\d{3})+(,\d+)?$")) s = s.Replace(".", "");   // 1.000,50 → 1000,50
        s = s.Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d.ToString("0.####", CultureInfo.InvariantCulture) : raw;
    }

    public static HashSet<string> Numbers(string text) => Number.Matches(text).Select(m => Canonical(m.Value)).ToHashSet();

    /// <param name="sources">Cevabın dayandığı kaynak cümleler.</param>
    /// <param name="computed">Veritabanından hesaplanan değerlerin metni (ör. bakiye, sipariş no, tarih).</param>
    public static bool Check(string answer, IEnumerable<string> sources, IEnumerable<string>? computed, out List<string> unsupported)
    {
        var allowed = new HashSet<string>();
        foreach (var s in sources.Concat(computed ?? [])) allowed.UnionWith(Numbers(s));
        unsupported = Numbers(answer).Where(n => !allowed.Contains(n)).ToList();
        return unsupported.Count == 0;
    }
}
