using System.Text;
using System.Text.Json;

namespace HelpNestApp;

public sealed record IntentCandidate(string Intent, double Probability);

public sealed record IntentPrediction(string Intent, double Confidence, IReadOnlyList<IntentCandidate> Top, double LatencyMs)
{
    /// <summary>Kademeli sınıflandırıcıda tahmini üreten aşama ("" tek model).</summary>
    public string Stage { get; init; } = "";
    public bool IsAction => IntentModel.ActionIntents.Contains(Intent);
}

/// <summary>
/// Eğitilmiş Türkçe niyet sınıflandırıcısının C# çıkarımı (ml/intent/train.py ile birebir aynı öznitelikler):
/// normalize → kelime sınırlı karakter 2–5 gram + kelime 1–2 gram → sublinear TF-IDF (blok başına L2) → lojistik regresyon
/// → sıcaklık ölçekli softmax. Ağ erişimi yok; model JSON dosyası model/registry.json'daki SHA-256 ile doğrulanır.
/// Model yalnızca öneri yapar: para, stok, onay ve sahiplik kararları C# araçlarındadır.
/// </summary>
public sealed class IntentModel : IIntentClassifier
{
    public static readonly HashSet<string> ActionIntents = ["create_order", "cart_change", "cancel_order", "change_address", "create_return", "cancel_return"];

    public string Name => "lr";
    public string Version { get; }
    public string[] Classes { get; }
    public double Temperature { get; }
    public double ClarifyAction { get; }
    public double ClarifyInfo { get; }
    public double Escalate { get; }

    private readonly Dictionary<string, int> charVocab, wordVocab;
    private readonly double[] charIdf, wordIdf, intercept;
    private readonly double[] coef; // sınıf × öznitelik, satır öncelikli
    private readonly int features;

    private IntentModel(JsonElement root)
    {
        Version = root.GetProperty("version").GetString() ?? "";
        Classes = root.GetProperty("classes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Temperature = root.GetProperty("temperature").GetDouble();
        var th = root.GetProperty("thresholds");
        ClarifyAction = th.GetProperty("clarify_action").GetDouble();
        ClarifyInfo = th.GetProperty("clarify_info").GetDouble();
        Escalate = th.GetProperty("escalate").GetDouble();
        (charVocab, charIdf) = Block(root.GetProperty("char"));
        (wordVocab, wordIdf) = Block(root.GetProperty("word"));
        features = charIdf.Length + wordIdf.Length;
        intercept = root.GetProperty("intercept").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        coef = new double[Classes.Length * features];
        int r = 0;
        foreach (var row in root.GetProperty("coef").EnumerateArray())
        {
            int c = 0;
            foreach (var v in row.EnumerateArray()) coef[r * features + c++] = v.GetDouble();
            if (c != features) throw new InvalidDataException("Niyet modeli ağırlık boyutu uyuşmuyor.");
            r++;
        }
        if (r != Classes.Length || intercept.Length != Classes.Length) throw new InvalidDataException("Niyet modeli sınıf sayısı uyuşmuyor.");
    }

    static (Dictionary<string, int>, double[]) Block(JsonElement e)
    {
        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in e.GetProperty("vocab").EnumerateObject()) vocab[p.Name] = p.Value.GetInt32();
        return (vocab, e.GetProperty("idf").EnumerateArray().Select(x => x.GetDouble()).ToArray());
    }

    public static IntentModel LoadFile(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        return new IntentModel(doc.RootElement);
    }

    /// <summary>Kayıt defterindeki etkin "intent-lr" modelini özet doğrulamasıyla yükler; yoksa veya uyuşmazsa null.</summary>
    public static IntentModel? TryLoad(string root, out string status)
    {
        var entry = ModelRegistry.Load(root).Active("intent-lr");
        if (entry == null) { status = "kayıt yok"; return null; }
        if (!ModelRegistry.Verify(root, entry, out status)) return null;
        try { var m = LoadFile(Path.Combine(root, entry.File)); status = $"hazır ({entry.Version})"; return m; }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or KeyNotFoundException)
        { status = "yüklenemedi: " + e.Message; return null; }
    }

    // --- Python common.py ile aynı ön işleme ---
    public static string Normalize(string text)
    {
        bool question = text.Contains('?');
        var sb = new StringBuilder(text.Length);
        foreach (char raw in text)
        {
            char ch = raw switch { 'İ' => 'i', 'I' => 'ı', _ => char.ToLowerInvariant(raw) };
            ch = ch switch { 'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', 'â' => 'a', 'î' => 'i', 'û' => 'u', _ => ch };
            sb.Append(ch is >= 'a' and <= 'z' or >= '0' and <= '9' ? ch : ' ');
        }
        var s = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return question ? (s + " qq").Trim() : s;
    }

    public static IEnumerable<string> CharNgrams(string normalized)
    {
        foreach (var word in normalized.Split(' '))
        {
            if (word.Length == 0) continue;
            string w = " " + word + " ";
            for (int n = 2; n <= 5; n++)
            {
                int offset = 0;
                yield return w.Substring(0, Math.Min(n, w.Length));
                while (offset + n < w.Length) { offset++; yield return w.Substring(offset, Math.Min(n, w.Length - offset)); }
                if (offset == 0) break;
            }
        }
    }

    public static IEnumerable<string> WordNgrams(string normalized)
    {
        var toks = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var t in toks) yield return t;
        for (int i = 0; i + 1 < toks.Length; i++) yield return toks[i] + " " + toks[i + 1];
    }

    static Dictionary<int, double> Vectorize(IEnumerable<string> grams, Dictionary<string, int> vocab, double[] idf, int offset)
    {
        var counts = new Dictionary<int, int>();
        foreach (var g in grams) if (vocab.TryGetValue(g, out int i)) counts[i] = counts.GetValueOrDefault(i) + 1;
        var vec = new Dictionary<int, double>(counts.Count);
        double norm = 0;
        foreach (var (i, c) in counts) { double v = (1 + Math.Log(c)) * idf[i]; vec[offset + i] = v; norm += v * v; }
        norm = norm > 0 ? Math.Sqrt(norm) : 1;
        foreach (var k in vec.Keys.ToList()) vec[k] /= norm;
        return vec;
    }

    public double[] Probabilities(string message)
    {
        string n = Normalize(message.Length > 4000 ? message[..4000] : message);
        var x = Vectorize(CharNgrams(n), charVocab, charIdf, 0);
        foreach (var (k, v) in Vectorize(WordNgrams(n), wordVocab, wordIdf, charIdf.Length)) x[k] = v;
        var z = new double[Classes.Length];
        for (int c = 0; c < z.Length; c++)
        {
            double s = intercept[c];
            int row = c * features;
            foreach (var (k, v) in x) s += coef[row + k] * v;
            z[c] = s / Temperature;
        }
        double max = z.Max(), sum = 0;
        for (int c = 0; c < z.Length; c++) { z[c] = Math.Exp(z[c] - max); sum += z[c]; }
        for (int c = 0; c < z.Length; c++) z[c] /= sum;
        return z;
    }

    public IntentPrediction Predict(string message)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var p = Probabilities(message);
        var top = p.Select((v, i) => new IntentCandidate(Classes[i], v)).OrderByDescending(c => c.Probability).Take(3).ToList();
        return new(top[0].Intent, top[0].Probability, top, sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>Kalibre güvenin, işlem niyetleri için daha yüksek tutulan netleştirme eşiğini geçip geçmediği.</summary>
    public bool Confident(IntentPrediction p) => p.Confidence >= (p.IsAction ? ClarifyAction : ClarifyInfo);
}
