using System.Diagnostics;

namespace HelpNestApp;

/// <summary>Prompt 11 uç noktaları: ayrıntılı hazır olma denetimi ve ML kayma (PSI) raporu.</summary>
public static class OpsApi
{
    static readonly HttpClient Probe = new() { Timeout = TimeSpan.FromSeconds(2) };

    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, string projectRoot, string uploadsRoot, Func<HttpRequest, long?> ownerStore)
    {
        // Veritabanı, dosya deposu ve model dosyaları zorunlu; LLM sunucusu isteğe bağlı (yanıt vermezse uygulama kurallarla çalışır).
        app.MapGet("/health/ready", async (CancellationToken ct) =>
        {
            var checks = new List<object>();
            bool ready = true;
            void Add(string name, bool ok, string detail, bool required, double ms)
            {
                checks.Add(new { name, ok, required, detail, ms = Math.Round(ms, 1) });
                if (required && !ok) ready = false;
            }
            var sw = Stopwatch.StartNew();
            try { using var db = openStoreDb(); db.Number("SELECT count(*) FROM hn.stores"); Add("veritabani", true, "iki SQLite dosyası açıldı", true, sw.Elapsed.TotalMilliseconds); }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException) { Add("veritabani", false, e.GetType().Name, true, sw.Elapsed.TotalMilliseconds); }
            sw.Restart();
            try
            {
                Directory.CreateDirectory(uploadsRoot);
                string probe = Path.Combine(uploadsRoot, ".ready-" + Guid.NewGuid().ToString("N"));
                await File.WriteAllBytesAsync(probe, [1], ct);
                File.Delete(probe);
                Add("dosya_deposu", true, "yazma ve silme", true, sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Add("dosya_deposu", false, e.GetType().Name, true, sw.Elapsed.TotalMilliseconds); }
            sw.Restart();
            // Niyet, cevaplanabilirlik ve görsel iade modeli zorunlu. Embedding (ayrı indirilir) ve yüz modelleri yoksa uygulama yedek yolla çalışır.
            string[] required = ["intent-lr", "answerability-lr", "vision-produce"];
            var models = ModelRegistry.Load(projectRoot).Models.Where(m => m.Status == "active").ToList();
            foreach (var group in models.GroupBy(m => required.Contains(m.Name)))
            {
                var failed = group.Where(m => !ModelRegistry.Verify(projectRoot, m, out _)).Select(m => m.Name).ToList();
                Add(group.Key ? "modeller_zorunlu" : "modeller_istege_bagli", failed.Count == 0,
                    failed.Count == 0 ? $"{group.Count()} model, SHA-256 doğrulandı" : "doğrulanamadı veya yok: " + string.Join(", ", failed), group.Key, sw.Elapsed.TotalMilliseconds);
            }
            string? llm = Environment.GetEnvironmentVariable("HELPNEST_LLM_URL");
            if (!string.IsNullOrWhiteSpace(llm))
            {
                sw.Restart();
                try { using var r = await Probe.GetAsync(llm.TrimEnd('/') + "/health", ct); Add("llm", r.IsSuccessStatusCode, "HTTP " + (int)r.StatusCode, false, sw.Elapsed.TotalMilliseconds); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Add("llm", false, "yanıt yok (kurallarla devam)", false, sw.Elapsed.TotalMilliseconds); }
            }
            return Results.Json(new { ready, checks }, statusCode: ready ? 200 : 503);
        });

        app.MapGet("/api/ml/drift", (HttpRequest req) =>
        {
            long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza oturumu gerekli.");
            using var db = openStoreDb();
            var results = DriftMonitor.Compute(db, store, DateTime.UtcNow);
            return Results.Ok(new
            {
                results,
                alert = results.Any(r => r.Level == "kayma"),
                thresholds = new { watch = DriftMonitor.WatchThreshold, alert = DriftMonitor.AlertThreshold, minSamples = DriftMonitor.MinSamples },
                note = "PSI, son 7 günün güven dağılımını önceki 28 günle karşılaştırır. Kayma tek başına hata demek değildir; örnek görüşmeleri inceleyin.",
            });
        });
    }
}
