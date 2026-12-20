using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>
/// İçgörüler (eklenti seti Prompt 07): soru eğilimleri, ürün yorumları, talep tahmini ve satış katkısı. Haftalık özet kural tabanlı şablonlardan,
/// ölçülen sayılarla üretilir; dil modeli kullanılmaz. Her bölüm veri yetersizse bunu ve nedenini söyler. Hiçbir içgörü fiyat, stok ya da
/// kampanyayı otomatik değiştirmez. Örnek (sentetik) veri kipinde aynı analizler ml/insights/sample.json girdileriyle çalışır ve ekranda etiketlenir.
/// </summary>
public static class Insights
{
    static readonly Regex UnitRe = new(@"\((kg|adet|demet|paket|kutu|file|kavanoz)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static string UnitOf(string name) => UnitRe.Match(name) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : "adet";
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public sealed record Section(string State, string? Reason, object? Data);

    public static JsonElement LoadSample(string root) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "ml", "insights", "sample.json")));

    // ---------- Sorular ----------
    public static Section Questions(StoreDb db, long store, string root, bool sample, DateTime today)
    {
        List<TrendSignal> signals; List<ClusterSummary> clusters; string? insufficient; object? proposal = null;
        if (sample)
        {
            var s = LoadSample(root).GetProperty("questions");
            var cl = s.EnumerateArray().Select((c, i) => ((long)i + 1, c.GetProperty("name").GetString()!, false, c.GetProperty("examples").EnumerateArray().Select(x => x.GetString()!).ToArray(),
                c.GetProperty("daily").EnumerateArray().ToDictionary(d => today.AddDays(-d.GetProperty("offset").GetInt32()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    d => (d.GetProperty("n").GetInt32(), d.GetProperty("unanswered").GetInt32())))).ToList();
            (signals, clusters, insufficient) = QuestionTrends.Analyze(cl, today);
        }
        else
        {
            var emb = EmbeddingModel.TryLoad(root, out var st);
            if (emb == null)
            {
                // Model yoksa (ör. CI: büyük model dosyası git'te değil) önce veri durumu söylenir; kayıtlı küme de yoksa asıl eksik veridir.
                bool hasClusters = false;
                try { hasClusters = QuestionTrends.ForStore(db, store, today).Item2.Count > 0; } catch (Microsoft.Data.Sqlite.SqliteException) { }
                return new("yetersiz", hasClusters
                    ? "Soru eğilimleri için embedding modeli yüklenemedi: " + st
                    : $"Soru kümeleri için en az {QuestionTrends.MinMessagesForClusters} müşteri mesajı gerekir; henüz yeterli mesaj yok. (Embedding modeli de yüklenemedi: {st})", null);
            }
            QuestionTrends.Update(db, store, emb);
            (signals, clusters, insufficient) = QuestionTrends.ForStore(db, store, today);
            if (QuestionTrends.Proposal(db, store) is { } p) proposal = new { name = p.Name, examples = p.Examples, size = p.Size };
            if (clusters.Count == 0) insufficient = $"Soru kümeleri için en az {QuestionTrends.MinMessagesForClusters} müşteri mesajı gerekir; henüz yeterli mesaj yok.";
        }
        if (clusters.Count == 0) return new("yetersiz", insufficient, null);
        return new(insufficient != null ? "yetersiz" : "tamam", insufficient, new
        {
            signals = signals.Select(x => new { x.ClusterId, x.Name, x.Current, baseline = Math.Round(x.Baseline, 1), ratio = Math.Round(x.Ratio, 1), p = x.PValue, x.Text, x.NeedsTeaching, unansweredRate = Math.Round(x.UnansweredRate, 2) }),
            clusters = clusters.Select(c => new { c.Id, c.Name, c.Renamed, c.Examples, c.Last7, c.Baseline, c.Total28, unansweredRate = Math.Round(c.UnansweredRate, 2), unansweredPrevious = Math.Round(c.UnansweredRatePrevious, 2),
                answeredChange = c.Total28 >= 5 ? $"cevaplanma oranı: önceki 4 hafta %{(1 - c.UnansweredRatePrevious) * 100:0}, son 4 hafta %{(1 - c.UnansweredRate) * 100:0}" : "" }),
            proposal, method = new { mode = QuestionTrends.Mode, p = QuestionTrends.PThreshold, note = "Son 8 haftalık tabana göre Poisson testi; sayım ≥ 5 ve tabanın ≥ 1,5 katı." },
        });
    }

    // ---------- Talep ----------
    public static async Task<Section> DemandAsync(StoreDb db, long store, string root, bool sample, WooCommerceConnector? woo, DateTime today, CancellationToken ct, Func<StoreDb>? openDb = null)
    {
        var f = Forecaster.TryLoad(root, out var status);
        if (f == null) return new("yetersiz", "Talep modeli yüklenemedi: " + status, null);
        var items = new List<(string Key, string Name, string Unit, List<double> History, double? Stock)>(); DateOnly origin; var notes = new List<string>(); bool synthetic = sample;
        if (sample)
        {
            var s = LoadSample(root).GetProperty("sales");
            origin = DateOnly.Parse(s.GetProperty("origin").GetString()!, CultureInfo.InvariantCulture);
            foreach (var p in s.GetProperty("products").EnumerateArray())
                items.Add((p.GetProperty("sku").GetString()!, p.GetProperty("name").GetString()!, p.GetProperty("unit").GetString()!, p.GetProperty("daily").EnumerateArray().Select(x => x.GetDouble()).ToList(), p.GetProperty("stock").GetDouble()));
        }
        else
        {
            if (woo == null) return new("yetersiz", "Talep tahmini WooCommerce bağlantısı gerektirir.", null);
            Dictionary<long, (string Sku, string Name, Dictionary<DateOnly, double> Daily)> sales; bool synth;
            if (openDb != null)
            {
                // Panel isteği: özet HelpNest'te saklanır ve arka planda yenilenir (WooSalesCache); istek uzun süre beklemez.
                await WooSalesCache.RefreshAsync(openDb, store, woo, today.AddDays(-150), ct);
                var cached = WooSalesCache.Read(db, store, today.AddDays(-150));
                if (cached == null) return new("yetersiz", "Sipariş geçmişi WooCommerce'ten alınıyor; bu ilk seferde birkaç dakika sürebilir. Biraz sonra sayfayı yenileyin.", null);
                (sales, synth) = cached.Value;
            }
            else (sales, synth) = await woo.ListDailySalesAsync(today.AddDays(-150), 60, ct);
            synthetic = synth;
            if (sales.Count == 0) return new("yetersiz", "Talep tahmini için sipariş geçmişi gerekir; WooCommerce'te tamamlanmış ya da işlenen sipariş bulunamadı.", null);
            var lastDay = sales.Values.SelectMany(v => v.Daily.Keys).Max();
            origin = synth ? lastDay : DateOnly.FromDateTime(today.AddDays(-1));
            if (!synth && lastDay < origin.AddDays(-14)) return new("yetersiz", $"Son sipariş {lastDay:dd.MM.yyyy} tarihli; tahmin için güncel sipariş verisi gerekir.", null);
            var firstDay = sales.Values.SelectMany(v => v.Daily.Keys).Min();
            int span = origin.DayNumber - firstDay.DayNumber + 1;
            if (span < Forecaster.MinHistoryDays) return new("yetersiz", Forecaster.Reason(span) + " Sipariş geçmişi biriktikçe tahmin açılır.", null);
            var live = await woo.LiveProductsAsync(sales.Keys, ct);
            int removed = 0;
            foreach (var (pid, (sku, name, daily)) in sales)
            {
                // Mağazadan kaldırılmış ürün (geçmiş siparişlerde kalır) tahmin edilmez; ürün listesi alınamadıysa (boş) süzme yapılmaz.
                if (live.Count > 0 && !live.ContainsKey(pid)) { removed++; continue; }
                var hist = Enumerable.Range(0, span).Select(i => daily.GetValueOrDefault(firstDay.AddDays(i))).ToList();
                string key = sku.StartsWith("HN-", StringComparison.OrdinalIgnoreCase) ? sku[3..].ToLowerInvariant() : sku != "" ? sku.ToLowerInvariant() : "id:" + pid;
                items.Add((key, name, UnitOf(name), hist, live.TryGetValue(pid, out var l) ? l.Stock : null));
            }
            if (removed > 0) notes.Add($"Satıştan kaldırılan {removed} ürün tahmine alınmadı.");
        }
        var rows = new List<ProductForecast>();
        foreach (var it in items)
        {
            if (it.History.Count < Forecaster.MinHistoryDays) { notes.Add($"{it.Name}: {Forecaster.Reason(it.History.Count)}"); continue; }
            rows.Add(f.Predict(it.Key, it.Name, it.Unit, it.History, origin, it.Stock));
        }
        if (rows.Count == 0) return new("yetersiz", "Hiçbir üründe en az 8 haftalık satış geçmişi yok.", null);
        var warnings = rows.Select(Forecaster.Overstock).Where(w => w != null).ToList();
        object Range((double Mean, double P10, double P90) s) => new { low = s.P10, mean = Math.Round(s.Mean, 1), high = s.P90 };
        return new("tamam", notes.Count > 0 ? string.Join(" ", notes.Take(3)) : null, new
        {
            origin = origin.ToString("yyyy-MM-dd"), tomorrow = origin.AddDays(1).ToString("yyyy-MM-dd"), synthetic, model = new { name = "forecast-hgb", version = f.Version, trainedUntil = f.TrainedUntil.ToString("yyyy-MM-dd") },
            note = "Aralık P10–P90'dır (gerçek satışın %80 olasılıkla içinde kalması hedeflenir). Tahmin yalnızca bilgidir; fiyat, stok ya da kampanya otomatik değişmez.",
            products = rows.OrderByDescending(r => r.Days[0].Mean).Take(15).Select(r =>
            {
                var d = r.Days[0]; var w = r.Sum(7);
                return new { r.Key, r.Name, r.Unit, method = r.Method, stock = r.Stock, tomorrow = new { low = d.P10, mean = Math.Round(d.Mean, 1), high = d.P90 }, week = Range(w),
                    sentence = Forecaster.Sentence(r, 0, "Yarın"), overstock = Forecaster.Overstock(r) };
            }),
            overstock = warnings,
        });
    }

    // ---------- Özet ----------
    public static List<string> Summary(Section q, Section d, object sales)
    {
        var lines = new List<string>();
        if (q.State == "tamam" || q.Data != null)
        {
            var j = JsonSerializer.SerializeToElement(q.Data, Web);
            var sig = j.GetProperty("signals").EnumerateArray().ToList();
            if (q.State == "tamam" && sig.Count > 0) lines.Add(sig[0].GetProperty("text").GetString()!);
            else if (q.State == "tamam") lines.Add("Soru eğilimlerinde bu hafta olağandışı bir artış yok.");
            var teach = sig.FirstOrDefault(s => s.GetProperty("needsTeaching").GetBoolean());
            if (teach.ValueKind == JsonValueKind.Object) lines.Add($"'{teach.GetProperty("name").GetString()}' sorularının %{teach.GetProperty("unansweredRate").GetDouble() * 100:0}'i cevapsız kalıyor; asistana öğretin.");
        }
        else if (q.Reason != null) lines.Add(q.Reason);
        if (d.State == "tamam")
        {
            var dj = JsonSerializer.SerializeToElement(d.Data, Web);
            var p = dj.GetProperty("products").EnumerateArray().FirstOrDefault();
            if (p.ValueKind == JsonValueKind.Object)
                lines.Add($"Yarın en yüksek talep beklenen ürün {p.GetProperty("name").GetString()}: {p.GetProperty("tomorrow").GetProperty("low").GetDouble():0}–{p.GetProperty("tomorrow").GetProperty("high").GetDouble():0} {p.GetProperty("unit").GetString()}.");
            int over = dj.GetProperty("overstock").GetArrayLength();
            if (over > 0) lines.Add($"{over} üründe stok, önümüzdeki 3 günün tahmini talebinin üstünde (fire riski).");
        }
        else if (d.Reason != null) lines.Add(d.Reason);
        var sj = JsonSerializer.SerializeToElement(sales, Web);
        if (sj.GetProperty("items").GetInt64() > 0) lines.Add($"Bu ay asistan önerisinden ya da sohbetten sonra alınan ürünler: {sj.GetProperty("items").GetInt64()} kalem, {(sj.GetProperty("totalKurus").GetInt64() / 100m).ToString("N2", Tr)} TL (nedensellik kanıtı değildir).");
        return lines.Take(5).ToList();
    }
}
