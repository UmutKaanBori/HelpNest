using System.Collections.Concurrent;
using System.Net.Http.Json;
using HelpNestApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

/// <summary>Prompt 11 testleri: içeriksiz istek logu, güvenlik başlıkları ve CORS, PSI kayma metriği, saklama işi.</summary>
static class OpsTests
{
    sealed class CaptureProvider(ConcurrentQueue<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string category) => new L(lines, category);
        public void Dispose() { }
        sealed class L(ConcurrentQueue<string> lines, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> f) => lines.Enqueue(category + ": " + f(state, e) + (e != null ? " " + e : ""));
        }
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        // ---------- 1) İstek logu: rota şablonu var; mesaj, e-posta, telefon, sorgu dizgesi ve yol değerleri yok ----------
        var lines = new ConcurrentQueue<string>();
        var b = WebApplication.CreateBuilder();
        b.WebHost.UseUrls("http://127.0.0.1:18894");
        b.Logging.ClearProviders();
        b.Logging.AddProvider(new CaptureProvider(lines));
        b.Logging.SetMinimumLevel(LogLevel.Trace);
        b.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        var app = b.Build();
        Operations.UseRequestLogging(app);
        Operations.UseSecurityHeaders(app, () => ["https://shop.example"]);
        app.MapPost("/api/widget/chat", async (HttpRequest r) => { using var sr = new StreamReader(r.Body); await sr.ReadToEndAsync(); return Results.Ok(new { ok = true }); });
        app.MapGet("/api/tickets/{ticketId}", (string ticketId) => Results.Ok(new { ticketId }));
        app.MapGet("/embed.html", () => Results.Text("<html></html>", "text/html"));
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:18894") };
            const string secret = "GIZLI-MESAJ-91 ali.veli@example.com 0532 123 45 67";
            (await http.PostAsJsonAsync("/api/widget/chat?email=ali.veli@example.com", new { message = secret })).EnsureSuccessStatusCode();
            (await http.GetAsync("/api/tickets/TICKET-SECRET-abc123")).EnsureSuccessStatusCode();
            await Task.Delay(100);
            string all = string.Join("\n", lines);
            check(all.Contains("POST /api/widget/chat 200") && all.Contains("GET /api/tickets/{ticketId} 200") && all.Contains("request="),
                "request log has method, route template, status and request id");
            check(!all.Contains("GIZLI") && !all.Contains("example.com") && !all.Contains("0532") && !all.Contains("TICKET-SECRET"),
                "request log contains no message text, e-mail, phone, query string or path values");

            var embed = await http.GetAsync("/embed.html");
            string embedCsp = embed.Headers.GetValues("Content-Security-Policy").First();
            var other = await http.GetAsync("/api/tickets/x");
            string otherCsp = other.Headers.GetValues("Content-Security-Policy").First();
            check(embedCsp.Contains("frame-ancestors 'self'") && embedCsp.Contains("https://shop.example") && otherCsp.EndsWith("frame-ancestors 'self'")
                  && other.Headers.GetValues("X-Content-Type-Options").First() == "nosniff",
                "widget page may be framed only by registered store origins; other pages only by HelpNest; nosniff is set");
        }
        finally { await app.StopAsync(); await app.DisposeAsync(); }
        Func<IEnumerable<string>> stores = () => ["https://shop.example"];
        check(Operations.OriginAllowed("https://shop.example", false, stores) && !Operations.OriginAllowed("https://evil.example", false, stores)
              && !Operations.OriginAllowed("http://127.0.0.1:9999", false, stores) && Operations.OriginAllowed("http://127.0.0.1:9999", true, stores),
            "CORS allows registered store origins (and loopback only in Development)");

        // ---------- 2) PSI ----------
        var rnd = new Random(42);
        var high = Enumerable.Range(0, 500).Select(_ => 0.85 + rnd.NextDouble() * 0.15).ToList();
        var high2 = Enumerable.Range(0, 500).Select(_ => 0.85 + rnd.NextDouble() * 0.15).ToList();
        var mid = Enumerable.Range(0, 500).Select(_ => 0.40 + rnd.NextDouble() * 0.30).ToList();
        double same = DriftMonitor.Psi(high, high2), shifted = DriftMonitor.Psi(high, mid);
        check(same < DriftMonitor.WatchThreshold && shifted > DriftMonitor.AlertThreshold && DriftMonitor.Level(shifted) == "kayma",
            $"PSI is near zero for the same distribution ({same:F3}) and flags a confidence drop ({shifted:F2})");

        string dir = Path.Combine(root, ".test-runs", "ops-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string storeFile = Path.Combine(dir, "store.db"), hnFile = Path.Combine(dir, "hn.db");
        using var db = new StoreDb(storeFile, hnFile);
        db.Execute("""
            CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, widget_key TEXT, store_name TEXT);
            INSERT INTO hn.stores VALUES(1,'k1','A');
            CREATE TABLE hn.tickets(id TEXT PRIMARY KEY, store_id INTEGER, customer_name TEXT, state TEXT DEFAULT 'AI', escalation_reason TEXT, rating INTEGER, created_at TEXT, updated_at TEXT);
            CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY, ticket_id TEXT, sender TEXT, message TEXT, category TEXT, confidence REAL, created_at TEXT, meta TEXT);
            """);
        db.Initialize();
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        string Ts(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss");
        db.Execute("INSERT INTO hn.tickets(id,store_id,state,created_at,updated_at) VALUES('d1',1,'AI',$p0,$p0)", Ts(now.AddDays(-30)));
        foreach (var (v, i) in high.Take(120).Select((v, i) => (v, i)))
            db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,created_at,meta) VALUES('d1','NestAI','x',$p0,json_object('confidence',$p1))", Ts(now.AddDays(-30).AddHours(i)), v);
        foreach (var (v, i) in mid.Take(60).Select((v, i) => (v, i)))
            db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,created_at,meta) VALUES('d1','NestAI','x',$p0,json_object('confidence',$p1))", Ts(now.AddDays(-3).AddHours(i)), v);
        var drift = DriftMonitor.Compute(db, 1, now);
        var intent = drift.First(d => d.Signal == "niyet_guveni");
        check(intent.ReferenceCount == 120 && intent.CurrentCount == 60 && intent.Level == "kayma" && drift.First(d => d.Signal == "gorsel_iade_guveni").Level == "yetersiz_veri",
            $"weekly drift is computed per store from stored intent confidences (PSI {intent.Psi}); too few vision samples are reported as such");

        // ---------- 3) Saklama işi ----------
        string uploads = Path.Combine(dir, "uploads");
        var files = new LocalFileStore(uploads, "k"u8.ToArray());
        db.Execute("""
            INSERT INTO hn.tickets(id,store_id,state,created_at,updated_at) VALUES
              ('old-closed',1,'COZULDU','2025-01-01 10:00','2025-01-01 10:00'),
              ('old-open',1,'AI','2025-01-01 10:00','2025-01-01 10:00'),
              ('new-closed',1,'KAPATILDI','2026-12-01 10:00','2026-12-01 10:00');
            INSERT INTO hn.ticket_messages(ticket_id,sender,message,created_at) VALUES('old-closed','Müşteri','eski','2025-01-01 10:00'),('old-open','Müşteri','açık','2025-01-01 10:00'),('new-closed','Müşteri','yeni','2026-12-01 10:00');
            INSERT INTO kullanicilar(ad,email,sifre) VALUES('R','r@test','x');
            INSERT INTO siparisler(kullanici_id,toplam_kurus,tarih,durum,store_id) VALUES(1,100,'2026-01-01','TESLIM',1);
            """);
        long order = db.Number("SELECT max(id) FROM siparisler");
        long product = db.Number("SELECT min(id) FROM urunler");
        db.Execute("INSERT INTO siparis_kalemleri(siparis_id,urun_id,adet,birim_fiyat_kurus) VALUES($p0,$p1,1,100)", order, product);
        long line = db.Number("SELECT max(id) FROM siparis_kalemleri");
        db.Execute("INSERT INTO iadeler(kalem_id,foto_yolu,ai_tahmin,guven,karar,aciklama,tarih) VALUES($p0,'old.jpg','x',0.9,'ONAYLANDI','',$p1),($p0,'new.jpg','x',0.9,'ONAYLANDI','',$p2),($p0,'legacy.jpg','x',0.9,'ONAYLANDI','',$p1)",
            line, Ts(now.AddDays(-200)), Ts(now.AddDays(-10)));
        await files.SaveAsync(1, "iade", "old.jpg", [1]);
        await files.SaveAsync(1, "iade", "new.jpg", [1]);
        File.WriteAllBytes(Path.Combine(uploads, "legacy.jpg"), [1]);
        AuditLog.Write(db, 1, "system", "", "test", "", "ok");
        db.Execute("UPDATE hn.audit_log SET created_at='2024-01-01T00:00:00.000Z'");
        AuditLog.Write(db, 1, "system", "", "test", "", "ok");
        var report = RetentionJob.Run(db, files, uploads, new RetentionSettings(365, 180, 730), now);
        check(db.Number("SELECT count(*) FROM hn.tickets WHERE id='old-closed'") == 0 && db.Number("SELECT count(*) FROM hn.ticket_messages WHERE ticket_id='old-closed'") == 0
              && db.Number("SELECT count(*) FROM hn.tickets WHERE id IN ('old-open','new-closed')") == 2,
            "retention deletes closed conversations older than 12 months and keeps open or recent ones");
        check(!File.Exists(Path.Combine(uploads, "1", "iade", "old.jpg")) && !File.Exists(Path.Combine(uploads, "legacy.jpg")) && File.Exists(Path.Combine(uploads, "1", "iade", "new.jpg"))
              && db.Number("SELECT count(*) FROM iadeler WHERE foto_yolu='new.jpg'") == 1 && db.Number("SELECT count(*) FROM iadeler WHERE foto_yolu IN ('old.jpg','legacy.jpg')") == 0
              && db.Number("SELECT count(*) FROM iadeler") == 3,
            "retention removes return photos older than 6 months (file and reference) but keeps the return record");
        check(report.AuditRows == 1 && db.Number("SELECT count(*) FROM hn.audit_log") == 1 && db.Number("SELECT count(*) FROM siparisler") == 1,
            "retention trims the audit log after 24 months and never touches orders");
    }
}
