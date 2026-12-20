using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>
/// Eklenti seti Prompt 02 uç noktaları:
/// - /baglan/woocommerce (sayfa) + POST /api/connect/approve (sahip onayı → tek kullanımlık kod)
/// - POST /api/connect/exchange (sunucudan sunucuya kod değişimi)
/// - /api/site/v1/... (site gizli anahtarıyla imzalı istekler): rest-key, disconnect, sso, widget ayarları ve
///   izin listesindeki panel API'lerine vekil (istek, mağaza sahibinin yetkisiyle mevcut uç noktaya yönlendirilir).
/// </summary>
public static class SiteConnectApi
{
    // Vekilin açabileceği panel uç noktaları (yöntem + yol kalıbı). Listede olmayan yol 404 döner.
    static readonly (string Method, Regex Path)[] ProxyAllow =
    [
        ("GET", new(@"^/api/inbox$")), ("GET", new(@"^/api/inbox/[A-Za-z0-9_\-]{8,64}$")),
        ("POST", new(@"^/api/inbox/[A-Za-z0-9_\-]{8,64}/claim$")),
        ("POST", new(@"^/api/tickets/[A-Za-z0-9_\-]{8,64}/(reply|close)$")),
        ("GET", new(@"^/api/reports$")), ("GET", new(@"^/api/reports/clusters$")),
        ("POST", new(@"^/api/faqs$")), ("GET", new(@"^/api/faqs$")), ("DELETE", new(@"^/api/faqs/\d{1,12}$")),
        ("GET", new(@"^/api/sales/summary$")), ("GET", new(@"^/api/policies/content$")), ("GET", new(@"^/api/policies/proposals$")), ("POST", new(@"^/api/policies/proposals/\d{1,12}/(approve|reject)$")),
        ("GET", new(@"^/api/llm-settings$")), ("PUT", new(@"^/api/llm-settings$")), ("GET", new(@"^/api/models/overview$")),
        ("GET", new(@"^/api/models$")), ("GET", new(@"^/api/ml/health$")),
        ("GET", new(@"^/api/dashboard$")),
        ("GET", new(@"^/api/policies/documents$")), ("POST", new(@"^/api/policies/pdf$")),
        ("GET", new(@"^/api/knowledge/index-status$")),
        ("GET", new(@"^/api/integrations/woocommerce/customer-link$")), ("PUT", new(@"^/api/integrations/action-level$")),
        ("GET", new(@"^/api/audit-log$")),
        ("GET", new(@"^/api/widget-settings$")), ("PUT", new(@"^/api/widget-settings$")),
        ("GET", new(@"^/api/woo-returns$")), ("GET", new(@"^/api/woo-returns/agreement$")), ("GET", new(@"^/api/woo-returns/\d{1,12}$")),
        ("GET", new(@"^/api/woo-returns/\d{1,12}/photos/[1-3]$")), ("POST", new(@"^/api/woo-returns/\d{1,12}/(approve|reject)$")),
        ("POST", new(@"^/api/woo-returns/\d{1,12}/alerts/\d{1,12}/feedback$")),
        ("GET", new(@"^/api/woo-returns/product-classes$")), ("PUT", new(@"^/api/woo-returns/product-classes$")),
        ("GET", new(@"^/api/insights$")), ("POST", new(@"^/api/insights/clusters/\d{1,12}/rename$")), ("POST", new(@"^/api/insights/clusters/accept-proposal$")),
        ("GET", new(@"^/api/recommend/report$")), ("PUT", new(@"^/api/recommend/settings$")), ("GET", new(@"^/api/recommend/models$")), ("POST", new(@"^/api/recommend/retrain$")),
        ("GET", new(@"^/api/site-knowledge$")), ("PUT", new(@"^/api/site-knowledge/exclude$")), ("POST", new(@"^/api/site-knowledge/test$")),
    ];

    public static bool ProxyAllowed(string method, string path) =>
        ProxyAllow.Any(a => a.Method == method && a.Path.IsMatch(path));

    // Vekil istekleri için site başına bir panel oturumu (bellekte; bağlantı kesilince iptal edilir).
    static readonly ConcurrentDictionary<long, string> ProxySessions = new();
    static readonly HttpClient ProxyHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, string helpnestDbPath,
        Func<HttpRequest, (long UserId, long StoreId)?> caller)
    {
        SqliteConnection Hn()
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnestDbPath }.ToString());
            c.Open();
            using var p = c.CreateCommand(); p.CommandText = "PRAGMA busy_timeout=5000;"; p.ExecuteNonQuery();
            return c;
        }

        // Sahip onayı: oturum açmış kullanıcının mağazası için tek kullanımlık kod üretir ve eklentiye dönüş adresini verir.
        app.MapPost("/api/connect/approve", (JsonElement body, HttpRequest req) =>
        {
            var who = caller(req) ?? throw new StoreError(401, "HelpNest'e giriş yapın.");
            string site = SiteConnect.NormalizeSiteUrl(CommerceTools.S(body, "site"));
            string back = SiteConnect.ValidateReturnUrl(site, CommerceTools.S(body, "return"));
            string state = CommerceTools.S(body, "state");
            if (!Regex.IsMatch(state, "^[A-Za-z0-9_-]{16,128}$")) throw new StoreError(400, "state değeri geçersiz.");
            using var db = openStoreDb();
            string code = SiteConnect.CreateCode(db, who.StoreId, who.UserId, site, CommerceTools.S(body, "level"), DateTimeOffset.UtcNow);
            AuditLog.Write(db, who.StoreId, "owner", "user:" + who.UserId, "site_connect_approve", site, "ok");
            string sep = back.Contains('?') ? "&" : "?";
            return Results.Ok(new { redirect = $"{back}{sep}hn_code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}" });
        });

        // Sunucudan sunucuya kod değişimi. Gizli değerler yalnızca bu yanıtta, bir kez döner.
        app.MapPost("/api/connect/exchange", (JsonElement body, HttpRequest req) =>
        {
            using var db = openStoreDb();
            var r = SiteConnect.Exchange(db, CommerceTools.S(body, "code"), CommerceTools.S(body, "site_url"), DateTimeOffset.UtcNow);
            var resolver = new StoreConnectorResolver(openStoreDb, helpnestDbPath);
            resolver.UpsertConnection(r.StoreId, "woocommerce", SiteConnect.NormalizeSiteUrl(CommerceTools.S(body, "site_url")), StoreConnectorResolver.SiteLinkCredentialRef, null);
            resolver.SetActionLevel(r.StoreId, r.ActionLevel);
            string widgetKey = db.Text("SELECT widget_key FROM hn.stores WHERE id=$p0", r.StoreId);
            string storeName = db.Text("SELECT store_name FROM hn.stores WHERE id=$p0", r.StoreId);
            AuditLog.Write(db, r.StoreId, "system", "site:" + r.SiteId, "site_connect_exchange", "store:" + r.StoreId, "ok");
            if (ProxySessions.TryRemove(r.SiteId, out var old)) { using var hn = Hn(); Identity.Revoke(hn, old); }
            return Results.Ok(new
            {
                site_id = r.SiteId, site_secret = r.SiteSecret, link_secret = r.LinkSecret, webhook_secret = r.WebhookSecret,
                widget_key = widgetKey.StartsWith("PENDING", StringComparison.Ordinal) ? "" : widgetKey,
                store_name = storeName, action_level = r.ActionLevel, helpnest_url = $"{req.Scheme}://{req.Host}",
            });
        });

        // ---- İmzalı site istekleri ----
        // Gövde imzaya dahil olduğu için önce tamponlanır; doğrulanan site HttpContext.Items'a yazılır.
        app.Use(async (ctx, next) =>
        {
            string path = ctx.Request.Path.Value ?? "";
            if (!path.StartsWith("/api/site/v1/", StringComparison.Ordinal)) { await next(ctx); return; }
            ctx.Request.EnableBuffering();
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            if (ms.Length > 12 * 1024 * 1024) { ctx.Response.StatusCode = 413; return; }
            ctx.Request.Body.Position = 0;
            var h = ctx.Request.Headers;
            using var db = openStoreDb();
            var v = SiteConnect.VerifyRequest(db, h["X-HN-Site"].ToString(), h["X-HN-Timestamp"].ToString(), h["X-HN-Nonce"].ToString(),
                h["X-HN-Signature"].ToString(), ctx.Request.Method, path + ctx.Request.QueryString.Value, ms.ToArray(), DateTimeOffset.UtcNow);
            if (!v.Ok)
            {
                if (long.TryParse(h["X-HN-Site"].ToString(), out var sid) && sid > 0)
                {
                    long st = db.Number("SELECT coalesce((SELECT store_id FROM hn.site_links WHERE id=$p0),0)", sid);
                    if (st > 0) AuditLog.Write(db, st, "system", "site:" + sid, "site_request", path, "denied", v.Error);
                }
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { detail = "İmzalı site isteği doğrulanamadı: " + v.Error });
                return;
            }
            ctx.Items["helpnest.site"] = v.Site;
            ctx.Items["helpnest.store"] = v.Site!.StoreId;
            await next(ctx);
        });

        SiteLink Site(HttpContext ctx) => ctx.Items["helpnest.site"] as SiteLink ?? throw new StoreError(401, "İmzalı site isteği gerekli.");

        // Vekil: /api/site/v1/proxy/<panel yolu>. İzin listesindeki uç noktaya mağaza sahibinin oturumuyla, aynı sunucuya
        // yerel HTTP isteği olarak iletilir; rol denetimi, mağaza izolasyonu ve hız sınırı aynen uygulanır.
        app.Map("/api/site/v1/proxy/{**rest}", async (HttpContext ctx, string rest) =>
        {
            var site = Site(ctx);
            string target = "/" + rest;
            if (!ProxyAllowed(ctx.Request.Method, target)) return Results.Json(new { detail = "Bu panel işlemi eklentiye açık değil." }, statusCode: 404);
            string token = ProxySessions.GetOrAdd(site.SiteId, _ => { using var hn = Hn(); return Identity.CreateSession(hn, site.OwnerId, "site_link", "wordpress"); });
            using (var hn = Hn())
                if (Identity.Validate(hn, token) == null) { token = Identity.CreateSession(hn, site.OwnerId, "site_link", "wordpress"); ProxySessions[site.SiteId] = token; }
            int port = ctx.Connection.LocalPort;
            using var fwd = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), $"http://127.0.0.1:{port}{target}{ctx.Request.QueryString.Value}");
            fwd.Headers.Authorization = new("Bearer", token);
            if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
            {
                ctx.Request.Body.Position = 0;
                var ms = new MemoryStream(); await ctx.Request.Body.CopyToAsync(ms); ms.Position = 0;
                fwd.Content = new StreamContent(ms);
                if (ctx.Request.ContentType is { } ct) fwd.Content.Headers.TryAddWithoutValidation("Content-Type", ct);
            }
            using var res = await ProxyHttp.SendAsync(fwd, ctx.RequestAborted);
            var bytes = await res.Content.ReadAsByteArrayAsync(ctx.RequestAborted);
            ctx.Response.StatusCode = (int)res.StatusCode;
            ctx.Response.ContentType = res.Content.Headers.ContentType?.ToString() ?? "application/json";
            await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
            return Results.Empty;
        });

        app.MapPost("/api/site/v1/rest-key", (JsonElement body, HttpContext ctx) =>
        {
            var site = Site(ctx);
            using var db = openStoreDb();
            SiteConnect.SaveRestCredentials(db, site.StoreId, CommerceTools.S(body, "consumer_key"), CommerceTools.S(body, "consumer_secret"));
            AuditLog.Write(db, site.StoreId, "system", "site:" + site.SiteId, "site_rest_key", "store:" + site.StoreId, "ok");
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/site/v1/status", (HttpContext ctx) =>
        {
            var site = Site(ctx);
            using var db = openStoreDb();
            var resolver = new StoreConnectorResolver(openStoreDb, helpnestDbPath);
            string widgetKey = db.Text("SELECT widget_key FROM hn.stores WHERE id=$p0", site.StoreId);
            return Results.Ok(new
            {
                connected = true, store_name = db.Text("SELECT store_name FROM hn.stores WHERE id=$p0", site.StoreId),
                widget_key = widgetKey.StartsWith("PENDING", StringComparison.Ordinal) ? "" : widgetKey,
                policy_chunks = db.Number("SELECT count(*) FROM hn.store_policy_chunks WHERE store_id=$p0", site.StoreId),
                rest_key = SiteConnect.RestCredentials(db, site.StoreId) != null,
                action_level = resolver.GetActionLevel(site.StoreId),
                return_days = CommerceTools.Policy(db, site.StoreId).ReturnDays,
            });
        });

        app.MapPost("/api/site/v1/disconnect", (HttpContext ctx) =>
        {
            var site = Site(ctx);
            using var db = openStoreDb();
            AuditLog.Write(db, site.StoreId, "system", "site:" + site.SiteId, "site_disconnect", "store:" + site.StoreId, "ok");
            SiteConnect.Disconnect(db, site.StoreId);
            db.Execute("DELETE FROM store_connections WHERE store_id=$p0", site.StoreId);
            if (ProxySessions.TryRemove(site.SiteId, out var token)) { using var hn = Hn(); Identity.Revoke(hn, token); }
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/site/v1/sso", (HttpContext ctx) =>
        {
            var site = Site(ctx);
            using var db = openStoreDb();
            string token = SiteConnect.CreateSso(db, site.OwnerId, site.StoreId, DateTimeOffset.UtcNow);
            AuditLog.Write(db, site.StoreId, "owner", "site:" + site.SiteId, "sso_link", "", "ok");
            return Results.Ok(new { url = $"{ctx.Request.Scheme}://{ctx.Request.Host}/sso.html#t={token}", expires_in = (int)SiteConnect.SsoLifetime.TotalSeconds });
        });

        // Mağaza düğmesi ve sohbet görünümü aynı mağaza ayarında saklanır.
        app.MapGet("/api/widget-settings", (HttpRequest req) =>
        {
            var who = caller(req) ?? throw new StoreError(401, "Oturum gerekli.");
            using var db = openStoreDb();
            return Results.Ok(WidgetSettings(db, who.StoreId));
        });
        app.MapPut("/api/widget-settings", (JsonElement body, HttpRequest req) =>
        {
            var who = caller(req) ?? throw new StoreError(401, "Oturum gerekli.");
            string position = CommerceTools.S(body, "position") is "left" ? "left" : "right";
            string color = CommerceTools.S(body, "color");
            if (!Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$")) color = "#2f6f4f";
            string greeting = CommerceTools.S(body, "greeting").Trim();
            if (greeting.Length > 200) throw new StoreError(400, "Karşılama cümlesi en fazla 200 karakter olabilir.");
            string? theme = body.TryGetProperty("theme", out _) ? CommerceTools.S(body, "theme") : null;
            if (theme is not (null or "classic" or "airy" or "night")) throw new StoreError(400, "Geçerli bir sohbet teması seçin.");
            string? header = OptionalChatColor(body, "chatHeaderColor");
            string? accent = OptionalChatColor(body, "chatAccentColor");
            using var db = openStoreDb();
            SiteConnect.EnsureSchema(db);
            // Eski WordPress eklentisi yeni alanları göndermez. Bu durumda kayıtlı sohbet ayarlarını koru.
            db.Execute("""
                INSERT INTO hn.site_widget_settings(store_id,position,color,greeting,theme,chat_header_color,chat_accent_color)
                VALUES($p0,$p1,$p2,$p3,coalesce($p4,'classic'),coalesce($p5,''),coalesce($p6,''))
                ON CONFLICT(store_id) DO UPDATE SET position=excluded.position,color=excluded.color,greeting=excluded.greeting,
                theme=coalesce($p4,theme),chat_header_color=coalesce($p5,chat_header_color),chat_accent_color=coalesce($p6,chat_accent_color)
                """, who.StoreId, position, color, greeting, theme, header, accent);
            return Results.Ok(WidgetSettings(db, who.StoreId));
        });
    }

    static string? OptionalChatColor(JsonElement body, string field)
    {
        if (!body.TryGetProperty(field, out var value)) return null;
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } color
            && (color == "" || Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z"))) return color;
        throw new StoreError(400, "Sohbet rengini seçin veya tema rengini kullanın.");
    }

    public sealed record WidgetAppearance(string Position = "right", string Color = "#2f6f4f", string Greeting = "",
        string Theme = "classic", string ChatHeaderColor = "", string ChatAccentColor = "");

    public static WidgetAppearance WidgetSettings(StoreDb db, long store)
    {
        SiteConnect.EnsureSchema(db);
        var rows = db.Rows("SELECT position,color,greeting,theme,chat_header_color,chat_accent_color FROM hn.site_widget_settings WHERE store_id=$p0", store);
        if (rows.Count == 0) return new();
        var row = rows[0];
        return new((string)row["position"]!, (string)row["color"]!, (string)row["greeting"]!,
            (string)row["theme"]!, (string)row["chat_header_color"]!, (string)row["chat_accent_color"]!);
    }
}
