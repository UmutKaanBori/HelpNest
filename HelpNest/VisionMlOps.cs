using System.Globalization;

namespace HelpNestApp;

public sealed record VisionShadowPrediction(string Version, string Label, double Confidence, long LatencyMs);
public sealed record ThresholdSuggestion(bool Available, string Reason, double? Threshold, int Decisions, double CostRatio,
    int FalseApprovals, int FalseRejections, double CurrentThreshold, int CurrentFalseApprovals, int CurrentFalseRejections);

/// <summary>
/// Görsel iade modelinin üretim hattı: sıcaklık ölçekleme, kapsam dışı tespiti, gölge model kaydı, aktif öğrenme kuyruğu
/// ve mağaza bazlı eşik önerisi. Para kuralı değişmez: otomatik onay için iade açık + süre içinde + ödenmiş + "çürük &lt;beklenen ürün&gt;"
/// + güven ≥ mağaza eşiği gerekir; bu sınıf yalnızca "güven" sayısını anlamlı kılar ve kapsam dışı fotoğrafta güveni 0 yapar.
/// </summary>
public static class VisionMlOps
{
    // Kapsam dışı eşikleri: bağımsız bir kapsam dışı test kümesiyle doğrulanmadı (ml/vision/MODEL_CARD.md).
    public const double MinTopProbability = 0.50;
    public const double MaxNormalizedEntropy = 0.70;
    public const double ActiveLearningBand = 0.10;
    public const int MinDecisionsForSuggestion = 30;

    /// <summary>Model çıktısı olasılık olduğu için log-olasılık üzerinden sıcaklık: softmax(log p / T).</summary>
    public static double[] ApplyTemperature(IReadOnlyList<float> probs, double temperature)
    {
        if (Math.Abs(temperature - 1) < 1e-9) return probs.Select(p => (double)p).ToArray();
        var z = probs.Select(p => Math.Log(Math.Max(p, 1e-12)) / temperature).ToArray();
        double max = z.Max(), sum = 0;
        for (int i = 0; i < z.Length; i++) { z[i] = Math.Exp(z[i] - max); sum += z[i]; }
        return z.Select(v => v / sum).ToArray();
    }

    public static string[] OutOfScopeReasons(ImageQuality quality, double topProbability, double normalizedEntropy)
    {
        var reasons = new List<string>(quality.Issues);
        if (topProbability < MinTopProbability) reasons.Add($"Model hiçbir sınıftan emin değil (en yüksek olasılık %{topProbability * 100:0}).");
        if (normalizedEntropy > MaxNormalizedEntropy) reasons.Add("Tahmin dağılımı çok belirsiz; fotoğraf meyve/sebze olmayabilir.");
        return reasons.ToArray();
    }

    public const string RetakeHint = "Fotoğrafı gün ışığında, ürüne yakın ve net çekip yeniden yükleyebilirsiniz.";

    /// <summary>İade kararına giren (etiket, güven). Kapsam dışı fotoğrafta güven 0: otomatik karar olmaz, temsilciye gider.</summary>
    public static (string Label, double Confidence) DecisionInput(VisionAnalysis detail)
    {
        if (!detail.ModelOk) return (detail.Message + " Temsilci incelemesi gerekli.", 0d);
        if (detail.OutOfScope) return ("Kapsam dışı veya düşük kaliteli fotoğraf: " + string.Join(" ", detail.OodReasons), 0d);
        return (detail.Label, detail.Confidence);
    }

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "VisionMlOps", () => db.Execute("""
        CREATE TABLE IF NOT EXISTS vision_shadow_predictions(
            id INTEGER PRIMARY KEY, iade_id INTEGER NOT NULL, active_label TEXT NOT NULL, active_confidence REAL NOT NULL,
            shadow_version TEXT NOT NULL, shadow_label TEXT NOT NULL, shadow_confidence REAL NOT NULL, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
        CREATE TABLE IF NOT EXISTS vision_label_queue(
            id INTEGER PRIMARY KEY, iade_id INTEGER NOT NULL UNIQUE, reason TEXT NOT NULL, model_label TEXT NOT NULL, model_confidence REAL NOT NULL,
            label TEXT, labeled_by INTEGER, labeled_at TEXT, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
        """));

    /// <summary>İade kaydından sonra: gölge tahmini ve aktif öğrenme kuyruğu (eşiğe yakın veya kapsam dışı).</summary>
    public static void AfterReturn(StoreDb db, long returnId, VisionAnalysis? detail, (string Label, double Confidence) used, double threshold)
    {
        if (detail?.Shadow is { } s)
            db.Execute("INSERT INTO vision_shadow_predictions(iade_id,active_label,active_confidence,shadow_version,shadow_label,shadow_confidence) VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
                returnId, detail.Label, detail.Confidence, s.Version, s.Label, s.Confidence);
        string? reason = detail is { OutOfScope: true } ? "kapsam dışı / kalite"
            : detail is { ModelOk: true } && Math.Abs(detail.Confidence - threshold) <= ActiveLearningBand ? "eşiğe yakın güven" : null;
        if (reason != null && detail != null)
            db.Execute("INSERT OR IGNORE INTO vision_label_queue(iade_id,reason,model_label,model_confidence) VALUES($p0,$p1,$p2,$p3)",
                returnId, reason, detail.Label, detail.Confidence);
    }

    /// <summary>
    /// Temsilci kararlarından eşik önerisi. Toplam maliyet = oran × hatalı onay + hatalı ret. Hatalı onay: güven ≥ t ama temsilci reddetmiş;
    /// hatalı ret: güven &lt; t ama temsilci onaylamış. Öneri otomatik uygulanmaz; sahip onaylar.
    /// </summary>
    public static ThresholdSuggestion Suggest(IReadOnlyList<(double Confidence, bool AgentApproved)> decisions, double costRatio, double current)
    {
        (int fa, int fr) Errors(double t) => (decisions.Count(d => d.Confidence >= t && !d.AgentApproved), decisions.Count(d => d.Confidence < t && d.AgentApproved));
        var (cfa, cfr) = Errors(current);
        if (decisions.Count < MinDecisionsForSuggestion)
            return new(false, $"Yeterli temsilci kararı yok: {decisions.Count}/{MinDecisionsForSuggestion}. Öneri gösterilmez.", null, decisions.Count, costRatio, 0, 0, current, cfa, cfr);
        double bestT = current, bestCost = double.MaxValue;
        for (int k = 50; k <= 99; k++)
        {
            double t = k / 100.0;
            var (fa, fr) = Errors(t);
            double cost = costRatio * fa + fr;
            if (cost < bestCost - 1e-9 || Math.Abs(cost - bestCost) < 1e-9 && Math.Abs(t - current) < Math.Abs(bestT - current)) { bestCost = cost; bestT = t; }
        }
        var (bfa, bfr) = Errors(bestT);
        return new(true, $"{decisions.Count} temsilci kararı, 1 hatalı onay = {costRatio.ToString("0.#", CultureInfo.InvariantCulture)} hatalı ret maliyeti.",
            bestT, decisions.Count, costRatio, bfa, bfr, current, cfa, cfr);
    }
}
