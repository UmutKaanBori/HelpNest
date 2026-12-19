using System.Text.Json;

namespace HelpNestApp;

/// <summary>Niyet sınıflandırıcı sözleşmesi: B (TF-IDF + LR), C (e5 kodlayıcı + LR) ve E (kademeli) aynı karar politikasını kullanır.</summary>
public interface IIntentClassifier
{
    string Name { get; }
    double ClarifyAction { get; }
    double ClarifyInfo { get; }
    double Escalate { get; }
    IntentPrediction Predict(string message);
    /// <summary>İstek yollarında kullanılan giriş. Yerel modeller (lr, e5) CPU'da eşzamanlı çalışır; varsayılan uygulama onları sarar.
    /// Ağ çağrısı yapan sınıflandırıcılar (NestLM) bunu gerçek async olarak uygular, böylece istek iş parçacığı bloklanmaz.</summary>
    ValueTask<IntentPrediction> PredictAsync(string message, CancellationToken ct = default) => ValueTask.FromResult(Predict(message));
    bool Confident(IntentPrediction p) => p.Confidence >= (p.IsAction ? ClarifyAction : ClarifyInfo);
}

/// <summary>Yaklaşım C: dondurulmuş multilingual-e5-small kodlayıcı + lojistik regresyon başı (ml/intent_transformer/train_frozen.py).</summary>
public sealed class E5IntentModel : IIntentClassifier
{
    public string Name => "e5";
    public string[] Classes { get; }
    public double ClarifyAction { get; }
    public double ClarifyInfo { get; }
    public double Escalate { get; }
    readonly double[][] coef;
    readonly double[] intercept;
    readonly double temperature;
    readonly EmbeddingModel encoder;

    E5IntentModel(JsonElement r, EmbeddingModel encoder)
    {
        this.encoder = encoder;
        Classes = r.GetProperty("classes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        coef = r.GetProperty("coef").EnumerateArray().Select(row => row.EnumerateArray().Select(x => x.GetDouble()).ToArray()).ToArray();
        intercept = r.GetProperty("intercept").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        temperature = r.GetProperty("temperature").GetDouble();
        var th = r.GetProperty("thresholds");
        ClarifyAction = th.GetProperty("clarify_action").GetDouble();
        ClarifyInfo = th.GetProperty("clarify_info").GetDouble();
        Escalate = th.GetProperty("escalate").GetDouble();
    }

    public static E5IntentModel? TryLoad(string root, out string status)
    {
        var reg = ModelRegistry.Load(root);
        var entry = reg.Models.FirstOrDefault(m => m.Name == "intent-e5" && m.Status is "active" or "shadow");
        if (entry == null) { status = "kayıt yok"; return null; }
        if (!ModelRegistry.Verify(root, entry, out status)) return null;
        var enc = EmbeddingModel.TryLoad(root, out var encStatus);
        if (enc == null) { status = "kodlayıcı yok: " + encStatus; return null; }
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, entry.File)));
        status = $"hazır ({entry.Version}, {entry.Status})";
        return new E5IntentModel(doc.RootElement, enc);
    }

    public double[] Probabilities(string message)
    {
        var v = encoder.Embed(message.Length > 1000 ? message[..1000] : message, query: true);
        var z = new double[Classes.Length];
        for (int c = 0; c < z.Length; c++)
        {
            double s = intercept[c];
            for (int d = 0; d < v.Length; d++) s += coef[c][d] * v[d];
            z[c] = s / temperature;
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
}

/// <summary>
/// Yaklaşım E (kademeli): B emin ise B'nin kararı; değilse C. C de emin değilse C'nin ilk iki adayıyla netleştirme.
/// Böylece pahalı kodlayıcı yalnızca belirsiz mesajlarda çalışır. Eşikler her modelin kendi dosyasındaki dev eşikleridir.
/// </summary>
public sealed class CascadeIntentClassifier(IIntentClassifier first, IIntentClassifier second, double? tau = null) : IIntentClassifier
{
    public string Name => $"cascade({first.Name}→{second.Name})";
    public double ClarifyAction => second.ClarifyAction;
    public double ClarifyInfo => second.ClarifyInfo;
    public double Escalate => second.Escalate;
    public int SecondStageCalls { get; private set; }
    public int Calls { get; private set; }

    public IntentPrediction Predict(string message)
    {
        Calls++;
        var a = first.Predict(message);
        if (FirstAccepts(a)) return a with { Stage = first.Name };
        SecondStageCalls++;
        var b = second.Predict(message);
        return b with { LatencyMs = a.LatencyMs + b.LatencyMs, Stage = second.Name };
    }

    public async ValueTask<IntentPrediction> PredictAsync(string message, CancellationToken ct = default)
    {
        Calls++;
        var a = await first.PredictAsync(message, ct);
        if (FirstAccepts(a)) return a with { Stage = first.Name };
        SecondStageCalls++;
        var b = await second.PredictAsync(message, ct);
        return b with { LatencyMs = a.LatencyMs + b.LatencyMs, Stage = second.Name };
    }

    // Tahmin hangi aşamadan geldiyse onun dev'de seçilmiş eşikleri uygulanır.
    public bool Confident(IntentPrediction p) => p.Stage == first.Name ? FirstAccepts(p) : second.Confident(p);

    /// <summary>τ verilirse B güveni ≥ τ ise kabul (doğruluk–gecikme eğrisi, docs/deney-raporu.md); verilmezse B'nin kendi eşikleri.</summary>
    bool FirstAccepts(IntentPrediction a) => tau is { } t ? a.Confidence >= t : first.Confident(a);
}
