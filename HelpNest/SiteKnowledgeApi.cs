using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>Prompt 05 uç noktaları: eklentiden itme (imzalı), sahip ekranı (öğrenilen sayfalar, çelişkiler, kapsam, asistanı sına) ve tarayıcı.</summary>
public static class SiteKnowledgeApi
{
    static readonly ConcurrentDictionary<long, object> CrawlState = new();

    /// <param name="Reason">Asistan cevaplayamadıysa neden (temsilciye aktarım önerisinin gerekçesi); cevapladıysa boş.</param>
    public sealed record Rehearsal(string Text, string Category, string Reason);
    /// <summary>Soruyu gerçek müşteri sohbetinde dener ve izini siler; widget uçları kurulurken atanır.</summary>
    public static Func<long, string, CancellationToken, Task<Rehearsal>>? Rehearse { get; set; }

    // Başlık ve HTML kırpılmadan alınır: içerik özeti eklentinin hesapladığıyla bayt bayt aynı olmalı.
    static string Raw(JsonElement p, string key) => p.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString()! : "";

    public static List<SitePageIn> ReadPages(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("pages", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new StoreError(400, "pages listesi gerekli.");
        if (arr.GetArrayLength() > SiteKnowledge.MaxPagesPerBatch) throw new StoreError(400, $"Bir istekte en fazla {SiteKnowledge.MaxPagesPerBatch} sayfa gönderilebilir.");
        return arr.EnumerateArray().Select(p => new SitePageIn(CommerceTools.S(p, "key"), CommerceTools.S(p, "url"), Raw(p, "title"),
            CommerceTools.S(p, "kind"), Raw(p, "html"), p.TryGetProperty("noindex", out var ni) && ni.ValueKind == JsonValueKind.True)).ToList();
    }

    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, string helpnestDbPath, string root, bool development,
        Func<HttpRequest, (long UserId, long StoreId)?> caller)
    {
        var httpClients = app.Services.GetRequiredService<IHttpClientFactory>();
        SiteLink Site(HttpContext ctx) => ctx.Items["helpnest.site"] as SiteLink ?? throw new StoreError(401, "İmzalı site isteği gerekli.");
        (long UserId, long StoreId) Who(HttpRequest req) => caller(req) ?? throw new StoreError(401, "HelpNest'e giriş yapın.");

        // ---- Eklentiden itme (imzalı kanal) ----
        app.MapGet("/api/site/v1/knowledge/excluded", (HttpContext ctx) =>
        {
            var site = Site(ctx);
            using var db = openStoreDb();
            return Results.Ok(new { keys = SiteKnowledge.ExcludedKeys(db, site.StoreId) });
        });
        app.MapPost("/api/site/v1/knowledge/manifest", (JsonElement body, HttpContext ctx) =>
        {
            var site = Site(ctx);
            if (!body.TryGetProperty("pages", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() > 5000)
                throw new StoreError(400, "pages listesi gerekli (en fazla 5000).");
            var list = arr.EnumerateArray().Select(p => (CommerceTools.S(p, "key"), CommerceTools.S(p, "hash"), CommerceTools.S(p, "url"), CommerceTools.S(p, "kind"))).ToList();
            using var db = openStoreDb();
            SiteKnowledge.SetOrigin(db, site.StoreId, site.SiteUrl, "eklenti");
            var need = SiteKnowledge.Manifest(db, site.StoreId, list, "eklenti");
            AuditLog.Write(db, site.StoreId, "system", "site:" + site.SiteId, "site_learn_manifest", "", "ok", $"{list.Count} sayfa, {need.Count} gerekli");
            return Results.Ok(new { need, excluded = SiteKnowledge.ExcludedKeys(db, site.StoreId) });
        });
        app.MapPost("/api/site/v1/knowledge/pages", (JsonElement body, HttpContext ctx) =>
        {
            var site = Site(ctx);
            var pages = ReadPages(body);
            using var db = openStoreDb();
            SiteKnowledge.SetOrigin(db, site.StoreId, site.SiteUrl, "eklenti");
            var results = pages.Select(p => SiteKnowledge.Upsert(db, site.StoreId, p, "eklenti")).ToList();
            KnowledgeService.QueueWarm(helpnestDbPath, site.StoreId, root);
            return Results.Ok(new { saved = results.Count(r => !r.Unchanged), unchanged = results.Count(r => r.Unchanged), results });
        });
        app.MapPost("/api/site/v1/knowledge/delete", (JsonElement body, HttpContext ctx) =>
        {
            var site = Site(ctx);
            if (!body.TryGetProperty("keys", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() > 500) throw new StoreError(400, "keys listesi gerekli.");
            using var db = openStoreDb();
            foreach (var k in arr.EnumerateArray()) SiteKnowledge.Delete(db, site.StoreId, k.GetString() ?? "");
            return Results.Ok(new { deleted = arr.GetArrayLength() });
        });

        // ---- Sahip ekranı ----
        app.MapGet("/api/site-knowledge", (HttpRequest req) =>
        {
            var o = Who(req);
            using var db = openStoreDb();
            return Results.Ok(new
            {
                origin = SiteKnowledge.StoreOrigin(db, o.StoreId),
                lastFullSync = db.Text("SELECT coalesce((SELECT last_full_sync FROM hn.site_origins WHERE store_id=$p0),'')", o.StoreId),
                pages = SiteKnowledge.Pages(db, o.StoreId),
                conflicts = SiteKnowledge.Conflicts(db, o.StoreId).Select(c => new { c.Topic, c.PdfValue, c.SiteValue, c.PdfSentence, c.SiteSentence, c.Url, c.PageTitle }),
                coverage = SiteKnowledge.Coverage(db, o.StoreId),
                crawl = CrawlState.TryGetValue(o.StoreId, out var s) ? s : null,
            });
        });
        app.MapPut("/api/site-knowledge/exclude", (JsonElement body, HttpRequest req) =>
        {
            var o = Who(req);
            using var db = openStoreDb();
            bool excluded = body.TryGetProperty("excluded", out var e) && e.ValueKind == JsonValueKind.True;
            SiteKnowledge.SetExcluded(db, o.StoreId, CommerceTools.S(body, "key"), excluded);
            AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "site_learn_exclude", CommerceTools.S(body, "key"), "ok", excluded ? "hariç" : "dahil");
            return Results.Ok(new { ok = true });
        });
        app.MapPost("/api/site-knowledge/test", async (JsonElement body, HttpRequest req, CancellationToken ct) =>
        {
            var o = Who(req);
            string q = CommerceTools.S(body, "question").Trim();
            if (q.Length is < 2 or > 500) throw new StoreError(400, "Soru 2–500 karakter olmalı.");
            using var db = openStoreDb();
            using var hn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnestDbPath }.ToString());
            hn.Open();
            var res = PolicyAnswerer.Answer(db, hn, o.StoreId, 0, q, root, AnswerabilityModel.TryLoad(root, out _), KnowledgeService.ModeFromEnv(), []);
            var r = res.Reply;
            if (Rehearse == null) throw new StoreError(503, "Sohbet henüz hazır değil; biraz sonra yeniden deneyin.");
            var chat = await Rehearse(o.StoreId, q, ct);
            bool answered = chat.Reason == "";
            // Kaynaklar yalnızca sohbetin verdiği cevap gerçekten sayfalardan geldiyse gösterilir (ürün listesine kargo sayfası kaynak yazılmaz).
            bool fromPages = answered && r is { Escalate: false } && r.Sources.Any(s => s.Quote != "" && chat.Text.Contains(s.Quote, StringComparison.Ordinal) || PolicyAnswerer.SourceLabel(r) == chat.Category);
            return Results.Ok(new
            {
                answered, text = chat.Text, category = chat.Category, reason = chat.Reason,
                sources = fromPages ? r!.Sources.Select(s => new { s.Title, s.Url, s.Quote }).ToList() : [],
            });
        });
        app.MapPost("/api/site-knowledge/crawl", (JsonElement body, HttpRequest req) =>
        {
            var o = Who(req);
            string url = CommerceTools.S(body, "url").Trim();
            var allow = SiteCrawler.DevAllowFromEnv(development);
            SiteCrawler crawler;
            using (var db = openStoreDb())
            {
                SiteKnowledge.SetOrigin(db, o.StoreId, url, "tarayici");
                crawler = new SiteCrawler(url, allow, http: httpClients.CreateClient(SiteCrawler.HttpClientName)) { SkipKeys = SiteKnowledge.ExcludedKeys(db, o.StoreId).ToHashSet() };
            }
            CrawlState[o.StoreId] = new { state = "taraniyor", url, at = DateTime.UtcNow.ToString("O") };
            _ = Task.Run(async () =>
            {
                try
                {
                    var r = await crawler.CrawlAsync();
                    using var db = openStoreDb();
                    var saved = r.Pages.Select(p => SiteKnowledge.Upsert(db, o.StoreId, p, "tarayici")).ToList();
                    SiteKnowledge.Manifest(db, o.StoreId, r.Pages.Select(p => (p.Key, "", p.Url, p.Kind)).ToList(), "tarayici");
                    KnowledgeService.QueueWarm(helpnestDbPath, o.StoreId, root);
                    CrawlState[o.StoreId] = new { state = "bitti", url, at = DateTime.UtcNow.ToString("O"), pages = saved.Count, learned = saved.Count(s => s.Status == "ogrenildi"),
                        skipped = r.Skips.Select(s => new { s.Url, s.Reason }) };
                    AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "site_learn_crawl", url, "ok", $"{saved.Count} sayfa, {r.Skips.Count} atlandı");
                }
                catch (Exception e) { CrawlState[o.StoreId] = new { state = "hata", url, at = DateTime.UtcNow.ToString("O"), error = e.Message }; }
            });
            return Results.Accepted(value: new { state = "taraniyor" });
        });
    }

    // ---------- Demo mağaza sayfaları (tools/wp-dev/demo/sayfalar), yalnızca mağaza portunda ----------
    public sealed record DemoPage(string Slug, string Title, string Kind, bool NoIndex, string Html);

    public static List<DemoPage> LoadDemoPages(string root)
    {
        string dir = Path.Combine(root, "tools", "wp-dev", "demo", "sayfalar");
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.html").OrderBy(f => f, StringComparer.Ordinal).Select(f =>
        {
            string text = File.ReadAllText(f);
            string Meta(string name) => Regex.Match(text, $@"<!--\s*{name}:\s*(.*?)\s*-->") is { Success: true } m ? m.Groups[1].Value : "";
            return new DemoPage(Path.GetFileNameWithoutExtension(f), Meta("baslik"), Meta("tur") is "post" ? "post" : "page", text.Contains("<!-- noindex -->"),
                Regex.Replace(text, @"<!--.*?-->\s*", "", RegexOptions.Singleline).Trim());
        }).ToList();
    }

    public static string DemoPath(DemoPage p) => (p.Kind == "post" ? "/blog/" : "/sayfa/") + p.Slug;

    public static void MapDemoShop(WebApplication app, string root, Func<int> shopPort)
    {
        app.Use(async (ctx, next) =>
        {
            if (ctx.Connection.LocalPort != shopPort() || !HttpMethods.IsGet(ctx.Request.Method)) { await next(ctx); return; }
            string path = ctx.Request.Path.Value ?? "";
            string origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
            if (path == "/robots.txt")
            {
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync($"User-agent: *\nDisallow: /sepet\nDisallow: /odeme\nDisallow: /hesabim\nDisallow: /magaza-yonetim\nDisallow: /api/\n\nSitemap: {origin}/sitemap.xml\n");
                return;
            }
            if (path == "/sitemap.xml")
            {
                ctx.Response.ContentType = "application/xml; charset=utf-8";
                var locs = new[] { "/" }.Concat(LoadDemoPages(root).Select(DemoPath)).Select(p => $"  <url><loc>{WebUtility.HtmlEncode(origin + p)}</loc></url>");
                await ctx.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n" + string.Join("\n", locs) + "\n</urlset>\n");
                return;
            }
            var m = Regex.Match(path, @"^/(sayfa|blog)/([a-z0-9\-]{1,80})/?$");
            if (m.Success && LoadDemoPages(root).FirstOrDefault(p => p.Slug == m.Groups[2].Value && (p.Kind == "post") == (m.Groups[1].Value == "blog")) is { } page)
            {
                ctx.Response.ContentType = "text/html; charset=utf-8";
                string t = WebUtility.HtmlEncode(page.Title);
                await ctx.Response.WriteAsync($"""
                    <!doctype html><html lang="tr"><head><meta charset="utf-8"><title>{t} · Manavınız</title>{(page.NoIndex ? "<meta name=\"robots\" content=\"noindex, nofollow\">" : "")}
                    <meta name="viewport" content="width=device-width, initial-scale=1"></head>
                    <body><header><nav><a href="/">Manavınız</a> · <a href="/sayfa/kargo-ve-teslimat">Kargo</a> · <a href="/sayfa/iade-ve-degisim">İade</a> · <a href="/sayfa/sss">SSS</a> · <a href="/sayfa/iletisim">İletişim</a></nav></header>
                    <main style="max-width:760px;margin:24px auto;padding:0 16px"><h1>{t}</h1>
                    {page.Html}
                    </main><footer style="max-width:760px;margin:24px auto;padding:0 16px;color:#666">Manavınız örnek bir mağazadır; bu sayfadaki bilgiler örnek içeriktir.</footer></body></html>
                    """);
                return;
            }
            await next(ctx);
        });
    }
}
