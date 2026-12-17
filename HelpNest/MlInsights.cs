using System.Text.Json;

namespace HelpNestApp;

/// <summary>
/// Explainable output of the 24-class fresh/rotten produce classifier.
/// The raw softmax is folded into two questions a returns desk actually asks:
/// "Is this the product that was ordered?" and "Is it spoiled?".
/// </summary>
public sealed record VisionClassScore(string Label, string Product, string ProductTr, bool Rotten, double P);
public sealed record VisionProductScore(string Product, string ProductTr, double P, double RotP);
public sealed record ImageQuality(double Brightness, double Contrast, double Sharpness, string[] Issues);
public sealed record VisionAnalysis(
    bool ModelOk,
    string Message,
    string Label,
    double Confidence,
    string Product,
    string ProductTr,
    bool Rotten,
    double RotProbability,
    double Uncertainty,
    VisionClassScore[] Top,
    VisionProductScore[] Products,
    ImageQuality Quality,
    long LatencyMs)
{
    /// <summary>Kalite sorunu, düşük en yüksek olasılık veya yüksek belirsizlik: otomatik karar yok.</summary>
    public bool OutOfScope { get; init; }
    public string[] OodReasons { get; init; } = [];
    public double Temperature { get; init; } = 1;
    public string ModelVersion { get; init; } = "";
    public VisionShadowPrediction? Shadow { get; init; }
}

public static class ProduceNames
{
    static readonly Dictionary<string, string> Tr = new()
    {
        ["apple"] = "Elma", ["banana"] = "Muz", ["bellpepper"] = "Dolmalık biber", ["bittergourd"] = "Kudret narı",
        ["carrot"] = "Havuç", ["cucumber"] = "Salatalık", ["mango"] = "Mango", ["okra"] = "Bamya",
        ["orange"] = "Portakal", ["potato"] = "Patates", ["strawberry"] = "Çilek", ["tomato"] = "Domates",
    };

    public static (string Product, bool Rotten) Split(string label)
    {
        if (label.StartsWith("rotten", StringComparison.Ordinal)) return (label[6..], true);
        if (label.StartsWith("fresh", StringComparison.Ordinal)) return (label[5..], false);
        return (label, false);
    }

    public static string Turkish(string product) => Tr.TryGetValue(product, out var name) ? name : product;

    public static string Describe(string label)
    {
        var (product, rotten) = Split(label);
        return Tr.ContainsKey(product) ? $"{Turkish(product)} · {(rotten ? "bozulmuş" : "sağlam")}" : label;
    }
}

/// <summary>
/// Turns the raw model output plus the explicit store policy into a list of human-readable checks.
/// Money is still decided only by the explicit rule in StoreApi; this explains *why*.
/// </summary>
public static class ReturnExplainer
{
    public sealed record Check(string Key, string Title, bool Passed, string Detail);

    public static Check[] Explain(string expectedProduct, string expectedTr, string label, double confidence,
        double threshold, bool returnsEnabled, bool inWindow, bool paid, int returnDays)
    {
        var (product, rotten) = ProduceNames.Split(label);
        bool knownLabel = label.StartsWith("fresh", StringComparison.Ordinal) || label.StartsWith("rotten", StringComparison.Ordinal);
        bool productMatch = knownLabel && product == expectedProduct;
        return
        [
            new("policy", "Otomatik iade politikası", returnsEnabled,
                returnsEnabled ? "Mağaza otomatik iadeye izin veriyor." : "Mağaza otomatik iadeyi kapatmış; her talep temsilciye gider."),
            new("window", "İade süresi", inWindow,
                inWindow ? $"Sipariş {returnDays} günlük iade süresi içinde." : $"Sipariş {returnDays} günlük iade süresini aşmış."),
            new("payment", "Ödeme kaydı", paid,
                paid ? "Siparişin ödeme kaydı defterde bulundu." : "Siparişin ödeme kaydı bulunamadı."),
            new("product", "Ürün eşleşmesi", productMatch,
                !knownLabel ? "Görsel modeli bir sonuç üretemedi."
                : productMatch ? $"Fotoğraftaki ürün sipariş edilen ürünle aynı ({expectedTr})."
                : $"Fotoğrafta {ProduceNames.Turkish(product)} görünüyor; sipariş edilen ürün {expectedTr}."),
            new("damage", "Bozulma tespiti", knownLabel && rotten,
                !knownLabel ? "Bozulma değerlendirilemedi."
                : rotten ? "Model ürünü bozulmuş olarak sınıflandırdı."
                : "Model ürünü sağlam olarak sınıflandırdı; hasar görünmüyor."),
            new("confidence", "Model güveni", confidence >= threshold,
                $"Güven %{confidence * 100:0.0}, otomatik onay eşiği %{threshold * 100:0}."),
        ];
    }

    /// <summary>The first failing check, phrased for the agent queue.</summary>
    public static string EscalationReason(Check[] checks)
    {
        var failed = checks.FirstOrDefault(c => !c.Passed);
        return failed == null ? "Tüm kontroller geçti." : $"{failed.Title}: {failed.Detail}";
    }

    public static string Serialize(Check[] checks, VisionAnalysis? analysis) =>
        JsonSerializer.Serialize(new { checks, analysis }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
}
