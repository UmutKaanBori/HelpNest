using System.Globalization;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HelpNestApp;

public sealed record DayForecast(DateOnly Date, double Mean, double P10, double P90);
public sealed record ProductForecast(string Key, string Name, string Method, IReadOnlyList<DayForecast> Days, double? Stock, string Unit)
{
    public (double Mean, double P10, double P90) Sum(int days)
    {
        var d = Days.Take(days).ToList();
        double mean = d.Sum(x => x.Mean);
        // Günlerin toplamı için P10/P90: NB varyansları toplanıp normal yaklaşım (günler bağımsız varsayılır).
        double sd = Math.Sqrt(d.Sum(x => Math.Pow((x.P90 - x.P10) / 2.5631, 2)));
        return (mean, Math.Max(0, Math.Round(mean - 1.2816 * sd)), Math.Round(mean + 1.2816 * sd));
    }
}

/// <summary>
/// Talep tahmini çalışma zamanı (eklenti seti Prompt 07). Eğitim Python'da (ml/forecast/forecast.py): ürün başına günlük satış, ufuk 1–7 gün,
/// gradyan artırma (Poisson kaybı) ONNX'e aktarıldı; belirsizlik negatif binomdan (α hacim grubuna göre). Ürün başına seçim:
/// az satılan üründe model tabandan belirgin iyi değilse 4 haftalık aynı gün ortalaması ya da mevsimsel naif. Hiçbir tahmin fiyat, stok
/// ya da kampanyayı otomatik değiştirmez; yalnızca sahibe bilgi verir.
/// </summary>
public sealed class Forecaster
{
    public const int MinHistoryDays = 56;   // en az 8 hafta
    readonly InferenceSession session;
    readonly double[] alpha, muBuckets;
    readonly Dictionary<string, (string Model, string Base)> selection;
    readonly HashSet<string> holidays;
    public string Version { get; }
    public DateOnly TrainedUntil { get; }
    public double LowDaily { get; }

    Forecaster(InferenceSession s, JsonElement meta, string version)
    {
        session = s; Version = version;
        alpha = meta.GetProperty("alpha").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        muBuckets = meta.GetProperty("mu_buckets").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        LowDaily = meta.TryGetProperty("low_daily", out var ld) ? ld.GetDouble() : 2.0;
        selection = meta.GetProperty("selection").EnumerateObject().ToDictionary(p => p.Name, p => (p.Value.GetProperty("model").GetString()!, p.Value.GetProperty("base").GetString()!));
        holidays = meta.GetProperty("calendar").GetProperty("holidays").EnumerateArray().Select(x => x.GetString()!).ToHashSet();
        TrainedUntil = DateOnly.Parse(meta.GetProperty("trained_until").GetString()!, CultureInfo.InvariantCulture);
    }

    static (Forecaster? F, string Status, DateTime Stamp) cache;
    public static Forecaster? TryLoad(string root, out string status)
    {
        var entry = ModelRegistry.Load(root).Active("forecast-hgb");
        if (entry == null) { status = "talep modeli kayıt defterinde yok"; return null; }
        if (!ModelRegistry.Verify(root, entry, out status)) return null;
        string file = Path.Combine(root, entry.File);
        var stamp = File.GetLastWriteTimeUtc(file);
        if (cache.F != null && cache.Stamp == stamp) { status = "hazır"; return cache.F; }
        var meta = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "meta.json")));
        var options = new Microsoft.ML.OnnxRuntime.SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR, IntraOpNumThreads = 1 };
        var f = new Forecaster(new InferenceSession(file, options), meta, entry.Version);
        cache = (f, "hazır", stamp);
        status = "hazır";
        return f;
    }

    bool IsHoliday(DateOnly d) => holidays.Contains(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>Çıkış anı o (history[o] = son bilinen gün) için hedef gün t = o + h öznitelikleri (ml/forecast/forecast.py: features ile aynı tanım).</summary>
    public float[] Features(IReadOnlyList<double> y, int o, int h, DateOnly originDate, IReadOnlySet<DateOnly>? campaigns = null)
    {
        int t = o + h, k = (h + 6) / 7;
        var target = originDate.AddDays(h);
        double At(int i) => i >= 0 && i < y.Count ? y[i] : 0;
        double s1 = t - 7 * k >= 0 ? At(t - 7 * k) : 0, s2 = t - 7 * (k + 1) >= 0 ? At(t - 7 * (k + 1)) : 0;
        var same = Enumerable.Range(0, 4).Where(j => t - 7 * (k + j) >= 0).Select(j => At(t - 7 * (k + j))).ToList();
        double m4 = same.Count == 0 ? 0 : same.Average();
        double Mean(int from, int to) { from = Math.Max(0, from); double s = 0; for (int i = from; i <= to; i++) s += At(i); return s / (to - from + 1); }
        bool hol = IsHoliday(target);
        bool pre = !hol && (IsHoliday(target.AddDays(1)) || IsHoliday(target.AddDays(2)));
        int dow = ((int)target.DayOfWeek + 6) % 7;  // Python weekday(): pazartesi = 0
        return [h, dow, target.Month, hol ? 1 : 0, pre ? 1 : 0, campaigns != null && campaigns.Contains(target) ? 1 : 0, (float)At(o), (float)Mean(o - 6, o), (float)Mean(o - 27, o), (float)s1, (float)m4, (float)s2];
    }

    public double[] Mean(IReadOnlyList<float[]> rows)
    {
        var t = new DenseTensor<float>([rows.Count, 12]);
        for (int i = 0; i < rows.Count; i++) for (int j = 0; j < 12; j++) t[i, j] = rows[i][j];
        using var res = session.Run([NamedOnnxValue.CreateFromTensor("X", t)]);
        return res.First().AsEnumerable<float>().Select(v => Math.Max(1e-6, (double)v)).ToArray();
    }

    int Bucket(double mu) => mu < muBuckets[0] ? 0 : mu < muBuckets[1] ? 1 : 2;

    /// <summary>Negatif binom nicelleri (scipy.stats.nbinom.ppf ile aynı: cdf ≥ q olan en küçük k). Var = μ + αμ².</summary>
    public (double P10, double P90) Interval(double mu)
    {
        double a = alpha[Bucket(mu)], r = 1 / a, p = r / (r + mu);
        double pmf = Math.Pow(p, r), cdf = 0;
        double? p10 = null, p90 = null;
        for (int k = 0; k < 20000; k++)
        {
            cdf += pmf;
            if (p10 == null && cdf >= 0.1) p10 = k;
            if (cdf >= 0.9) { p90 = k; break; }
            pmf *= (k + r) / (k + 1) * (1 - p);
        }
        return (p10 ?? 0, p90 ?? Math.Ceiling(mu * 3));
    }

    public string MethodFor(string key, IReadOnlyList<double> history)
    {
        if (selection.TryGetValue(key, out var s)) return s.Model;
        // Eğitimde görülmeyen ürün: yeterli hacim varsa model, yoksa 4 haftalık aynı gün ortalaması
        double daily = history.Count == 0 ? 0 : history.Skip(Math.Max(0, history.Count - 56)).Average();
        return daily >= LowDaily ? "hgb" : "ort4";
    }

    public static string Reason(int historyDays) => historyDays < MinHistoryDays
        ? $"Talep tahmini en az {MinHistoryDays / 7} haftalık satış geçmişi ister; bu üründe {historyDays / 7} hafta ({historyDays} gün) var." : "";

    /// <summary>Sonraki 7 gün. history[i] = originDate − (Count−1−i) günü satışı.</summary>
    public ProductForecast Predict(string key, string name, string unit, IReadOnlyList<double> history, DateOnly originDate, double? stock, IReadOnlySet<DateOnly>? campaigns = null)
    {
        int o = history.Count - 1;
        string method = MethodFor(key, history);
        var rows = Enumerable.Range(1, 7).Select(h => Features(history, o, h, originDate, campaigns)).ToList();
        double[] mu = method switch { "hgb" => Mean(rows), "naif" => rows.Select(r => (double)r[9]).ToArray(), _ => rows.Select(r => (double)r[10]).ToArray() };
        var days = Enumerable.Range(1, 7).Select(h => { var (lo, hi) = Interval(mu[h - 1]); return new DayForecast(originDate.AddDays(h), mu[h - 1], Math.Min(lo, mu[h - 1]), Math.Max(hi, mu[h - 1])); }).ToList();
        return new(key, name, method, days, stock, unit);
    }

    /// <summary>Stok fazlası: stok, önümüzdeki 3 günün tahmini talebinin üst sınırını (P90) aşıyorsa. Karar sahibindedir; indirim yalnızca öneri.</summary>
    public static string? Overstock(ProductForecast f)
    {
        if (f.Stock is not { } stock) return null;
        var (mean, lo, hi) = f.Sum(3);
        if (hi <= 0 && stock <= 0) return null;
        if (stock <= Math.Max(hi, 1) * 1.0) return null;
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        return $"{f.Name} stoğu ({stock.ToString("0.##", tr)} {f.Unit}) önümüzdeki 3 günün tahmini talebinin ({lo:0}–{hi:0} {f.Unit}) üstünde. Taze ürünse fire riski var; indirim ya da kampanya düşünebilirsiniz (karar sizin, HelpNest fiyatı ya da stoğu değiştirmez).";
    }

    /// <summary>Ekranda gösterilen cümle: aralık ve en olası değer.</summary>
    public static string Sentence(ProductForecast f, int dayIndex, string label)
    {
        var d = f.Days[dayIndex];
        return $"{label} {f.Name}: {d.P10:0}–{d.P90:0} {f.Unit} (en olası {Math.Round(d.Mean):0} {f.Unit})";
    }
}
