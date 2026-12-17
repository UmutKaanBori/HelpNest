using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HelpNestApp;

/// <summary>
/// XLM-R / multilingual-E5 SentencePiece Unigram belirteçleyici; HuggingFace tokenizer.json'dan okunur.
/// Normalleştirme: NFKC (orijinal "nmt_nfkc" haritasının yaklaşığı) + çoklu boşluk sadeleştirme; Metaspace ön belirteçleme; Viterbi.
/// Python `tokenizers` ile eşitlik testi: tests/MlTests.cs (ml/retrieval/data/tokenizer_parity.jsonl).
/// </summary>
public sealed class UnigramTokenizer
{
    readonly Dictionary<string, (int Id, double Score)> vocab = new(StringComparer.Ordinal);
    readonly int maxPiece;
    readonly double unkScore;
    public const int Bos = 0, Pad = 1, Eos = 2, Unk = 3;

    public UnigramTokenizer(string tokenizerJson)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(tokenizerJson));
        int id = 0; double min = 0;
        foreach (var e in doc.RootElement.GetProperty("model").GetProperty("vocab").EnumerateArray())
        {
            string piece = e[0].GetString()!;
            double score = e[1].GetDouble();
            vocab.TryAdd(piece, (id, score));
            maxPiece = Math.Max(maxPiece, piece.Length);
            min = Math.Min(min, score);
            id++;
        }
        unkScore = min - 10;
    }

    public static string Normalize(string text)
    {
        string s = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (c == ' ') { if (!space) sb.Append(' '); space = true; }
            else { sb.Append(c); space = false; }
        }
        return sb.ToString();
    }

    public List<int> Encode(string text, int maxLength = 512)
    {
        string n = Normalize(text);
        var ids = new List<int> { Bos };
        // Metaspace: boşluk → ▁, başa ▁; her kelime ▁ ile başlayan ayrı parça olarak Viterbi'ye girer.
        foreach (var word in n.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            EncodeWord("\u2581" + word, ids);
            if (ids.Count >= maxLength - 1) break;
        }
        if (ids.Count > maxLength - 1) ids.RemoveRange(maxLength - 1, ids.Count - (maxLength - 1));
        ids.Add(Eos);
        return ids;
    }

    void EncodeWord(string w, List<int> output)
    {
        int n = w.Length;
        var best = new double[n + 1];
        var back = new int[n + 1];
        var backId = new int[n + 1];
        Array.Fill(best, double.NegativeInfinity);
        best[0] = 0;
        for (int end = 1; end <= n; end++)
        {
            for (int start = Math.Max(0, end - maxPiece); start < end; start++)
            {
                if (double.IsNegativeInfinity(best[start])) continue;
                if (vocab.TryGetValue(w.Substring(start, end - start), out var v) && best[start] + v.Score > best[end])
                { best[end] = best[start] + v.Score; back[end] = start; backId[end] = v.Id; }
            }
            // Sözlükte olmayan tek karakter (vekil çifti dahil) bilinmeyen belirteç olur.
            int s1 = end - 1;
            if (char.IsLowSurrogate(w[s1]) && s1 > 0) s1--;
            if (double.IsNegativeInfinity(best[end]) && !double.IsNegativeInfinity(best[s1]))
            { best[end] = best[s1] + unkScore; back[end] = s1; backId[end] = Unk; }
        }
        var stack = new Stack<int>();
        for (int i = n; i > 0; i = back[i]) stack.Push(backId[i]);
        int last = -1;
        foreach (var id in stack)
        {
            if (id == Unk && last == Unk) continue; // ardışık bilinmeyenler birleşir
            output.Add(id); last = id;
        }
    }
}

/// <summary>
/// intfloat/multilingual-e5-small (int8 ONNX) ile cümle vektörü: "query: " / "passage: " öneki, ortalama havuzlama, L2 normalleştirme.
/// Model dosyası Git'te değildir (ml/retrieval/download_model.py); yoksa veya özet uyuşmazsa <see cref="TryLoad"/> null döner
/// ve arama yalnızca BM25 ile çalışır.
/// </summary>
public sealed class EmbeddingModel : IDisposable
{
    readonly InferenceSession session;
    readonly UnigramTokenizer tokenizer;
    readonly object gate = new();
    public string Version { get; }
    public int Dimension => 384;

    EmbeddingModel(InferenceSession session, UnigramTokenizer tokenizer, string version)
    { this.session = session; this.tokenizer = tokenizer; Version = version; }

    static readonly Dictionary<string, EmbeddingModel?> Cache = [];
    static readonly object CacheGate = new();

    public static EmbeddingModel? TryLoad(string root, out string status)
    {
        lock (CacheGate)
        {
            var reg = ModelRegistry.Load(root);
            var entry = reg.Active("embedding-e5-small");
            var tok = reg.Active("embedding-e5-small-tokenizer");
            if (entry == null || tok == null) { status = "kayıt yok"; return null; }
            if (!ModelRegistry.Verify(root, entry, out status) || !ModelRegistry.Verify(root, tok, out status)) return null;
            string key = Path.Combine(root, entry.File);
            if (Cache.TryGetValue(key, out var cached)) { status = $"hazır ({entry.Version})"; return cached; }
            try
            {
                var options = new Microsoft.ML.OnnxRuntime.SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR, IntraOpNumThreads = Math.Min(4, Environment.ProcessorCount) };
                var m = new EmbeddingModel(new InferenceSession(key, options), new UnigramTokenizer(Path.Combine(root, tok.File)), entry.Version);
                Cache[key] = m;
                status = $"hazır ({entry.Version})";
                return m;
            }
            catch (Exception e) when (e is OnnxRuntimeException or IOException or JsonException)
            { status = "yüklenemedi: " + e.Message; return null; }
        }
    }

    public List<int> Tokenize(string text) => tokenizer.Encode(text);

    public float[] Embed(string text, bool query) => EmbedBatch([text], query)[0];

    public List<float[]> EmbedBatch(IReadOnlyList<string> texts, bool query) =>
        EmbedTokens(texts.Select(t => tokenizer.Encode((query ? "query: " : "passage: ") + t, 256)).ToList());

    /// <summary>Önek eklemeden (eşitlik testi için).</summary>
    public float[] EmbedRaw(string text) => EmbedTokens([tokenizer.Encode(text, 256)])[0];

    List<float[]> EmbedTokens(List<List<int>> tokenized)
    {
        int batch = tokenized.Count, len = tokenized.Max(t => t.Count);
        var ids = new DenseTensor<long>([batch, len]);
        var mask = new DenseTensor<long>([batch, len]);
        var types = new DenseTensor<long>([batch, len]);
        for (int b = 0; b < batch; b++)
            for (int i = 0; i < len; i++)
            {
                bool real = i < tokenized[b].Count;
                ids[b, i] = real ? tokenized[b][i] : UnigramTokenizer.Pad;
                mask[b, i] = real ? 1 : 0;
            }
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", ids),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask),
            NamedOnnxValue.CreateFromTensor("token_type_ids", types),
        };
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue> output;
        lock (gate) output = session.Run(inputs);
        using (output)
        {
            var hidden = output.First().AsTensor<float>();
            var result = new List<float[]>(batch);
            for (int b = 0; b < batch; b++)
            {
                var v = new float[Dimension];
                int count = tokenized[b].Count;
                for (int i = 0; i < count; i++)
                    for (int d = 0; d < Dimension; d++) v[d] += hidden[b, i, d];
                double norm = 0;
                for (int d = 0; d < Dimension; d++) { v[d] /= count; norm += v[d] * v[d]; }
                norm = Math.Sqrt(norm);
                for (int d = 0; d < Dimension; d++) v[d] = (float)(v[d] / norm);
                result.Add(v);
            }
            return result;
        }
    }

    public static double Cosine(float[] a, float[] b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    public void Dispose() => session.Dispose();
}
