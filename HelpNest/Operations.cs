using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.AspNetCore.Routing;

namespace HelpNestApp;

/// <summary>
/// Prompt 11: metrikler. System.Diagnostics.Metrics ile tanımlanır; OTEL_EXPORTER_OTLP_ENDPOINT verilirse OpenTelemetry ile dışa aktarılır,
/// verilmezse dotnet-counters ile okunabilir. Etiketlerde mesaj içeriği veya kişisel veri yoktur.
/// </summary>
public static class HelpNestMetrics
{
    public const string MeterName = "HelpNest";
    static readonly Meter Meter = new(MeterName, "1.0");
    static readonly Histogram<double> RequestMs = Meter.CreateHistogram<double>("helpnest.http.request.duration", "ms", "İstek süresi");
    static readonly Counter<long> Errors = Meter.CreateCounter<long>("helpnest.http.errors", null, "5xx yanıt sayısı");
    static readonly Histogram<double> IntentConfidence = Meter.CreateHistogram<double>("helpnest.intent.confidence", null, "Niyet güveni dağılımı");
    static readonly Histogram<double> ModelMs = Meter.CreateHistogram<double>("helpnest.model.duration", "ms", "Model çıkarım süresi");
    static readonly Counter<long> Predictions = Meter.CreateCounter<long>("helpnest.model.predictions", null, "Model sürümü başına tahmin");
    static readonly Counter<long> Handoffs = Meter.CreateCounter<long>("helpnest.handoffs", null, "Temsilciye aktarım");
    static readonly Counter<long> Conversations = Meter.CreateCounter<long>("helpnest.chat.messages", null, "Sohbet mesajı");

    public static void Request(string route, int status, double ms)
    {
        var tags = new TagList { { "route", route }, { "status_class", status / 100 + "xx" } };
        RequestMs.Record(ms, tags);
        if (status >= 500) Errors.Add(1, tags);
    }
    public static void Intent(string model, string intent, double confidence, double ms)
    {
        IntentConfidence.Record(confidence, new TagList { { "model", model }, { "intent", intent } });
        ModelMs.Record(ms, new TagList { { "model", model } });
        Predictions.Add(1, new TagList { { "model", model } });
    }
    public static void Vision(string version, double confidence)
    {
        Predictions.Add(1, new TagList { { "model", "vision" }, { "version", version } });
        IntentConfidence.Record(confidence, new TagList { { "model", "vision" } });
    }
    public static void Handoff(string channel) => Handoffs.Add(1, new TagList { { "channel", channel } });
    public static void ChatMessage(string channel) => Conversations.Add(1, new TagList { { "channel", channel } });
}

/// <summary>Güvenlik başlıkları, kayıtlı alan adlarıyla CORS ve içerik loglamayan istek günlüğü.</summary>
public static class Operations
{
    static readonly HashSet<string> StaticOrigins = new(StringComparer.OrdinalIgnoreCase);
    static (DateTime At, HashSet<string> Origins) storeOrigins = (DateTime.MinValue, new(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// İzinli kökenler: HELPNEST_CORS_ORIGINS (virgülle), mağazaların kayıtlı WooCommerce/REST adresleri ve geliştirmede yerel adresler.
    /// </summary>
    public static bool OriginAllowed(string origin, bool development, Func<IEnumerable<string>> storeUrls)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (development && uri.IsLoopback) return true;
        if (StaticOrigins.Count == 0)
            foreach (var o in (Environment.GetEnvironmentVariable("HELPNEST_CORS_ORIGINS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                StaticOrigins.Add(o.TrimEnd('/'));
        if (StaticOrigins.Contains(uri.GetLeftPart(UriPartial.Authority))) return true;
        if (DateTime.UtcNow - storeOrigins.At > TimeSpan.FromSeconds(60))
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var u in storeUrls())
                    if (Uri.TryCreate(u, UriKind.Absolute, out var s)) set.Add(s.GetLeftPart(UriPartial.Authority));
            }
            catch (Exception) { /* Bağlantı tablosu yoksa yalnızca sabit liste geçerli. */ }
            storeOrigins = (DateTime.UtcNow, set);
        }
        return storeOrigins.Origins.Contains(uri.GetLeftPart(UriPartial.Authority));
    }

    public static string FrameAncestors(bool development, Func<IEnumerable<string>> storeUrls)
    {
        OriginAllowed("http://invalid.local", development, storeUrls); // önbelleği tazeler
        var list = StaticOrigins.Concat(storeOrigins.Origins).Distinct(StringComparer.OrdinalIgnoreCase);
        return "'self'" + (development ? " http://localhost:* http://127.0.0.1:*" : "") + string.Concat(list.Select(o => " " + o));
    }

    /// <summary>
    /// Güvenlik başlıkları. CSP'de 'unsafe-inline' var: mevcut sayfalar satır içi betik ve stil kullanıyor (ayrı dosyalara taşınınca kaldırılmalı).
    /// Widget sayfası (embed.html) yalnızca kayıtlı mağaza kökenlerinde çerçevelenebilir; diğer sayfalar yalnızca HelpNest'in kendisinde.
    /// </summary>
    public static void UseSecurityHeaders(WebApplication app, Func<IEnumerable<string>> storeUrls)
    {
        bool dev = app.Environment.IsDevelopment();
        app.Use(async (ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                var h = ctx.Response.Headers;
                h["X-Content-Type-Options"] = "nosniff";
                h["Referrer-Policy"] = "strict-origin-when-cross-origin";
                h["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=()";
                h["Cross-Origin-Opener-Policy"] = "same-origin";
                string path = ctx.Request.Path.Value ?? "";
                string ancestors = path.StartsWith("/embed.html", StringComparison.OrdinalIgnoreCase) ? FrameAncestors(dev, storeUrls) : "'self'";
                if (!path.StartsWith("/widget.js", StringComparison.OrdinalIgnoreCase))
                    h["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
                        $"media-src 'self' blob:; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors {ancestors}";
                if (!dev && ctx.Request.IsHttps) h["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
                return Task.CompletedTask;
            });
            await next(ctx);
        });
    }

    /// <summary>
    /// İstek günlüğü: yöntem, rota şablonu (ham yol değil: yolda görüşme kimliği gibi değerler olabilir), durum, süre, istek kimliği,
    /// varsa mağaza kimliği. Sorgu dizgesi, gövde, başlıklar ve mesaj içeriği hiçbir zaman yazılmaz.
    /// </summary>
    public static void UseRequestLogging(WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("HelpNest.Request");
        app.Use(async (ctx, next) =>
        {
            var sw = Stopwatch.StartNew();
            int status = 500;
            try { await next(ctx); status = ctx.Response.StatusCode; }
            finally
            {
                sw.Stop();
                string route = ctx.GetEndpoint() is RouteEndpoint re ? "/" + (re.RoutePattern.RawText ?? "").TrimStart('/') : StaticPath(ctx.Request.Path.Value);
                string store = ctx.Items.TryGetValue("helpnest.store", out var s) ? Convert.ToString(s, CultureInfo.InvariantCulture) ?? "" : "";
                HelpNestMetrics.Request(route, status, sw.Elapsed.TotalMilliseconds);
                logger.LogInformation("{Method} {Route} {Status} {ElapsedMs} ms request={RequestId} store={StoreId}",
                    ctx.Request.Method, route, status, Math.Round(sw.Elapsed.TotalMilliseconds, 1), ctx.TraceIdentifier, store);
            }
        });
    }

    // Statik dosyalar için yalnızca uzantı tipi; bilinmeyen yollar tek etiket altında toplanır (yol içeriği loglanmaz).
    static string StaticPath(string? path)
    {
        string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
        return ext is ".js" or ".css" or ".html" or ".png" or ".svg" or ".ico" or ".json" ? "static" + ext : "unmatched";
    }
}

/// <summary>
/// Prompt 11 ML izleme: Population Stability Index. Kova sınırları [0,1] aralığında eşit genişlikte; boş kovaya 1e-4 eklenir.
/// Yorum (yaygın kullanılan eşikler): &lt; 0,10 kararlı, 0,10–0,25 izlenmeli, &gt; 0,25 kayma.
/// </summary>
public static class DriftMonitor
{
    public const double WatchThreshold = 0.10, AlertThreshold = 0.25;
    public const int MinSamples = 30;

    public static double Psi(IReadOnlyCollection<double> reference, IReadOnlyCollection<double> current, int bins = 10)
    {
        if (reference.Count == 0 || current.Count == 0) return double.NaN;
        double[] Dist(IReadOnlyCollection<double> xs)
        {
            var d = new double[bins];
            foreach (var x in xs) d[Math.Clamp((int)(Math.Clamp(x, 0, 1) * bins), 0, bins - 1)]++;
            for (int i = 0; i < bins; i++) d[i] = Math.Max(d[i] / xs.Count, 1e-4);
            return d;
        }
        var r = Dist(reference); var c = Dist(current);
        double psi = 0;
        for (int i = 0; i < bins; i++) psi += (c[i] - r[i]) * Math.Log(c[i] / r[i]);
        return psi;
    }

    public static string Level(double psi) => double.IsNaN(psi) ? "yetersiz_veri" : psi > AlertThreshold ? "kayma" : psi > WatchThreshold ? "izlenmeli" : "kararli";

    public sealed record DriftResult(string Signal, int ReferenceCount, int CurrentCount, double? Psi, string Level, string Window);

    static DriftResult Result(string signal, List<double> reference, List<double> current, string window)
    {
        if (reference.Count < MinSamples || current.Count < MinSamples)
            return new(signal, reference.Count, current.Count, null, "yetersiz_veri", window);
        double psi = Psi(reference, current);
        return new(signal, reference.Count, current.Count, Math.Round(psi, 4), Level(psi), window);
    }

    /// <summary>Son 7 gün, önceki 28 günle karşılaştırılır (mağaza bazında): niyet güveni ve görsel iade modeli güveni.</summary>
    public static IReadOnlyList<DriftResult> Compute(StoreDb db, long store, DateTime nowUtc)
    {
        string cur = nowUtc.AddDays(-7).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string refStart = nowUtc.AddDays(-35).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string window = "son 7 gün / önceki 28 gün";
        List<double> Values(string sql, params object?[] args) => db.Rows(sql, args).Select(r => Convert.ToDouble(r["v"], CultureInfo.InvariantCulture)).ToList();
        const string intentSql = """
            SELECT CAST(json_extract(m.meta,'$.confidence') AS REAL) v FROM hn.ticket_messages m JOIN hn.tickets t ON t.id=m.ticket_id
            WHERE t.store_id=$p0 AND json_valid(m.meta) AND json_extract(m.meta,'$.confidence') IS NOT NULL AND m.created_at >= $p1 AND m.created_at < $p2
            """;
        var intentRef = Values(intentSql, store, refStart, cur);
        var intentCur = Values(intentSql, store, cur, "9999");
        const string visionSql = """
            SELECT i.guven v FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id
            WHERE s.store_id=$p0 AND i.tarih >= $p1 AND i.tarih < $p2
            """;
        var visionRef = Values(visionSql, store, refStart, cur);
        var visionCur = Values(visionSql, store, cur, "9999");
        return [Result("niyet_guveni", intentRef, intentCur, window), Result("gorsel_iade_guveni", visionRef, visionCur, window)];
    }
}

public sealed record RetentionSettings(int TicketDays, int ReturnPhotoDays, int AuditDays)
{
    static int Env(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v > 0 ? v : fallback;
    /// <summary>Varsayılanlar: kapalı görüşmeler 12 ay, iade fotoğrafları 6 ay, denetim kaydı 24 ay. Ortam değişkeniyle değiştirilir.</summary>
    public static RetentionSettings FromEnvironment() => new(
        Env("HELPNEST_RETENTION_TICKET_DAYS", 365), Env("HELPNEST_RETENTION_PHOTO_DAYS", 180), Env("HELPNEST_RETENTION_AUDIT_DAYS", 730));
}

public sealed record RetentionReport(int Tickets, int Messages, int Photos, int AuditRows, int Nonces, int WooReturnPhotos = 0);

/// <summary>Saklama süresi dolan verinin silinmesi (Prompt 11). Ledger ve sipariş tutarları yasal saklama nedeniyle bu işin kapsamı dışında.</summary>
public static class RetentionJob
{
    public static RetentionReport Run(StoreDb db, IFileStore files, string uploadsRoot, RetentionSettings s, DateTime nowUtc)
    {
        string F(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string ticketCut = F(nowUtc.AddDays(-s.TicketDays)), photoCut = F(nowUtc.AddDays(-s.ReturnPhotoDays)), auditCut = F(nowUtc.AddDays(-s.AuditDays));
        WooCustomerAuth.EnsureSchema(db);
        AuditLog.EnsureSchema(db);
        db.Begin();
        // Yalnızca kapanmış ve son güncellemesi süreyi aşmış görüşmeler; açık görüşmeye dokunulmaz.
        const string oldTickets = "SELECT id FROM hn.tickets WHERE state IN ('COZULDU','KAPATILDI') AND coalesce(updated_at, created_at) < $p0";
        int messages = db.Execute($"DELETE FROM hn.ticket_messages WHERE ticket_id IN ({oldTickets})", ticketCut);
        db.Execute($"DELETE FROM hn.widget_customer_bindings WHERE ticket_id IN ({oldTickets})", ticketCut);
        if (db.Number("SELECT count(*) FROM hn.sqlite_master WHERE type='table' AND name='widget_handoff_pending'") > 0)
            db.Execute($"DELETE FROM hn.widget_handoff_pending WHERE ticket_id IN ({oldTickets})", ticketCut);
        if (db.Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='customer_tickets'") > 0)
            db.Execute($"DELETE FROM customer_tickets WHERE ticket IN ({oldTickets})", ticketCut);
        int tickets = db.Execute("DELETE FROM hn.tickets WHERE state IN ('COZULDU','KAPATILDI') AND coalesce(updated_at, created_at) < $p0", ticketCut);
        var photos = db.Rows("""
            SELECT i.id, i.foto_yolu, s.store_id FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id
            WHERE i.foto_yolu <> '' AND i.tarih < $p0
            """, photoCut);
        db.Execute("UPDATE iadeler SET foto_yolu='' WHERE foto_yolu <> '' AND tarih < $p0", photoCut);
        int audit = db.Execute("DELETE FROM hn.audit_log WHERE created_at < $p0", auditCut.Replace(' ', 'T'));
        int nonces = db.Execute("DELETE FROM hn.woo_link_nonces WHERE expires_at < $p0", new DateTimeOffset(nowUtc, TimeSpan.Zero).ToUnixTimeSeconds());
        db.Execute("DELETE FROM hn.woo_webhook_deliveries WHERE received_at < $p0", F(nowUtc.AddDays(-30)));
        db.Commit();
        // Dosyalar veritabanı işlemi tamamlandıktan sonra silinir (silme başarısız olursa kayıt yine de fotoğrafsız kalır).
        foreach (var p in photos)
        {
            string name = Convert.ToString(p["foto_yolu"]) ?? "";
            if (name == "" || Path.GetFileName(name) != name) continue;
            try { files.Delete(Convert.ToInt64(p["store_id"]), "iade", name); File.Delete(Path.Combine(uploadsRoot, name)); }
            catch (IOException) { }
        }
        // WooCommerce iade fotoğrafları: talep sonuçlandıktan sonra aynı süre (varsayılan 180 gün) saklanır.
        int woo = WooReturns.DeleteExpiredPhotos(db, files, s.ReturnPhotoDays, nowUtc);
        return new(tickets, messages, photos.Count, audit, nonces, woo);
    }
}

/// <summary>Günde bir çalışan saklama işi. HELPNEST_RETENTION_ENABLED=0 ile kapatılır.</summary>
public sealed class RetentionService(string manavDb, string helpnestDb, ILogger<RetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Environment.GetEnvironmentVariable("HELPNEST_RETENTION_ENABLED") == "0") return;
        string uploads = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manavDb))!, "uploads");
        var files = new LocalFileStore(uploads, System.Text.Encoding.UTF8.GetBytes("retention-only"));
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        do
        {
            try
            {
                using var db = new StoreDb(manavDb, helpnestDb);
                var r = RetentionJob.Run(db, files, uploads, RetentionSettings.FromEnvironment(), DateTime.UtcNow);
                logger.LogInformation("Saklama işi: {Tickets} görüşme, {Messages} mesaj, {Photos} fotoğraf, {Audit} denetim kaydı silindi", r.Tickets, r.Messages, r.Photos, r.AuditRows);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException)
            {
                logger.LogWarning("Saklama işi çalışamadı: {Error}", e.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
