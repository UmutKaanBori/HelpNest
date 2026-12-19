using System.Text.Json;
using HelpNestApp;
using Microsoft.Data.Sqlite;
using OpenTelemetry.Metrics;

SQLitePCL.Batteries_V2.Init();

// Kapsayıcı sağlık denetimi (imajda curl/wget yok): dotnet HelpNest.dll --healthcheck [adres]
if (args.Length > 0 && args[0] == "--healthcheck")
{
    using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    try { using var r = await probe.GetAsync(args.Length > 1 ? args[1] : "http://127.0.0.1:8080/health/ready"); Environment.ExitCode = r.IsSuccessStatusCode ? 0 : 1; }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Environment.ExitCode = 1; }
    return;
}

var initialDir = Directory.GetCurrentDirectory();
var resolvedHelpNestDir = File.Exists(Path.Combine(initialDir, "HelpNest.csproj"))
    ? initialDir
    : (Directory.Exists(Path.Combine(initialDir, "HelpNest", "wwwroot"))
        ? Path.Combine(initialDir, "HelpNest")
        : AppContext.BaseDirectory);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = resolvedHelpNestDir,
    WebRootPath = Path.Combine(resolvedHelpNestDir, "wwwroot")
});
// Prompt 11: yapılandırma appsettings.{Ortam}.json + ortam değişkenleri; gizli anahtarlar yalnızca ortam değişkeninden.
bool isDevelopment = builder.Environment.IsDevelopment();
string earlyRoot = Directory.GetParent(resolvedHelpNestDir)?.FullName ?? initialDir;
string earlyManavDb = Environment.GetEnvironmentVariable("MANAV_DB") ?? Path.Combine(earlyRoot, "manav_v2.db");
string earlyHelpNestDb = Environment.GetEnvironmentVariable("HELPNEST_DB") ?? Path.Combine(earlyRoot, "helpnest_v1.db");
// Kayıtlı mağaza adresleri (WooCommerce / özel REST): CORS ve widget çerçeve izni yalnızca bunlara.
IEnumerable<string> StoreOrigins()
{
    if (!File.Exists(earlyManavDb)) return [];
    using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = earlyManavDb, Mode = SqliteOpenMode.ReadOnly }.ToString());
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = "SELECT api_base_url FROM store_connections WHERE api_base_url <> ''";
    using var r = cmd.ExecuteReader();
    var list = new List<string>();
    while (r.Read()) list.Add(r.GetString(0));
    return list;
}
builder.Services.AddCors(opts =>
{
    opts.AddDefaultPolicy(p => p
        .SetIsOriginAllowed(origin => Operations.OriginAllowed(origin, isDevelopment, StoreOrigins))
        .AllowAnyHeader()
        .AllowAnyMethod());
});
// Loglar: ASP.NET'in ham URL (sorgu dizgesi dahil) yazan istek logları kapalı; HelpNest kendi içeriksiz istek logunu yazar.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
if (!isDevelopment) { builder.Logging.ClearProviders(); builder.Logging.AddJsonConsole(o => o.IncludeScopes = false); }
// OpenTelemetry metrikleri yalnızca OTLP adresi verilirse dışa aktarılır (ör. Grafana Alloy, Prometheus OTLP alıcısı).
if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")))
    builder.Services.AddOpenTelemetry().WithMetrics(m => m.AddMeter(HelpNestMetrics.MeterName).AddAspNetCoreInstrumentation().AddOtlpExporter());
// Dış HTTP çağrıları IHttpClientFactory üzerinden: bağlantı havuzu paylaşılır, işleyiciler belirli aralıklarla yenilenir (DNS değişikliği).
builder.Services.AddHttpClient();
builder.Services.AddHttpClient(SiteCrawler.HttpClientName, SiteCrawler.ConfigureClient)
    .ConfigurePrimaryHttpMessageHandler(() => SiteCrawler.CreateHandler(SiteCrawler.DevAllowFromEnv(isDevelopment)));
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
builder.Services.AddHostedService(sp => new RetentionService(earlyManavDb, earlyHelpNestDb, sp.GetRequiredService<ILogger<RetentionService>>()));
// Hız sınırlama (IP başına, sabit pencere): giriş/kayıt 10/dk, sohbet 60/dk, işlem araçları 30/dk. Ortam değişkeniyle ayarlanabilir.
int RateFromEnv(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v > 0 ? v : fallback;
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.OnRejected = async (ctx, ct) => await ctx.HttpContext.Response.WriteAsJsonAsync(new { detail = "Çok fazla istek. Lütfen biraz sonra yeniden deneyin." }, ct);
    o.GlobalLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        string p = ctx.Request.Path.Value ?? "";
        string ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        (string Key, int Limit)? bucket = p switch
        {
            "/api/auth/login" or "/api/auth/register" or "/api/auth/accept-invite" or "/kayit" or "/giris"
                => ("auth:" + ip, RateFromEnv("HELPNEST_RATE_AUTH", 10)),
            "/api/widget/chat" or "/magaza/widget/chat" => ("chat:" + ip, RateFromEnv("HELPNEST_RATE_CHAT", 60)),
            _ when p.StartsWith("/magaza/widget/tools/", StringComparison.Ordinal) => ("tools:" + ip, RateFromEnv("HELPNEST_RATE_TOOLS", 30)),
            _ => null,
        };
        return bucket is { } b
            ? System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(b.Key, _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                { PermitLimit = b.Limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
            : System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("none");
    });
});

var app = builder.Build();
Operations.UseRequestLogging(app);
Operations.UseSecurityHeaders(app, StoreOrigins);
if (!isDevelopment) app.UseHsts();
app.UseCors();
app.UseRateLimiter();
// Rol denetimi: geçerli bir yönetim oturumu taşıyan /api istekleri RolePolicy'ye göre sınırlandırılır
// (izleyici yazamaz, temsilci ayar değiştiremez). Oturum yoksa uç noktanın kendi kimlik denetimi uygulanır.
app.Use(async (context, next) =>
{
    string path = context.Request.Path.Value ?? "";
    string header = context.Request.Headers.Authorization.ToString();
    if (path.StartsWith("/api/", StringComparison.Ordinal) && !path.StartsWith("/api/auth/", StringComparison.Ordinal)
        && !path.StartsWith("/api/widget/", StringComparison.Ordinal) && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Environment.GetEnvironmentVariable("HELPNEST_DB") ?? Path.Combine(Directory.GetParent(resolvedHelpNestDir)!.FullName, "helpnest_v1.db") }.ToString());
        con.Open();
        using (var pragma = con.CreateCommand()) { pragma.CommandText = "PRAGMA busy_timeout=5000;"; pragma.ExecuteNonQuery(); }
        Identity.EnsureSchema(con);
        var session = Identity.Validate(con, header[7..].Trim());
        if (session != null)
        {
            string role = Identity.MembershipOf(con, session.Value.UserId)?.Role ?? "viewer";
            string required = RolePolicy.Required(context.Request.Method, path);
            if (Identity.Rank(role) < Identity.Rank(required))
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { detail = $"Bu işlem için '{required}' rolü gerekir (sizin rolünüz: {role})." });
                return;
            }
        }
    }
    await next(context);
});
app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (StoreError error) { context.Response.StatusCode = error.Status; await context.Response.WriteAsJsonAsync(new { detail = error.Message }); }
    catch (JsonException) { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new { detail = "Geçersiz JSON verisi." }); }
    catch (Exception ex) { context.Response.StatusCode = 500; await context.Response.WriteAsJsonAsync(new { detail = ex.Message }); }
});
app.Use(async (context, next) =>
{
    int shopPort = int.TryParse(Environment.GetEnvironmentVariable("HELPNEST_SHOP_PORT"), out var configuredShopPort)
        ? configuredShopPort : 8000;
    if (context.Request.Path == "/" && context.Connection.LocalPort == shopPort)
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.SendFileAsync(Path.Combine(Directory.GetParent(resolvedHelpNestDir)!.FullName, "frontend_web", "index.html"));
        return;
    }
    await next(context);
});
// Prompt 05: demo mağazanın bilgi sayfaları, robots.txt ve sitemap.xml (site haritası tarayıcısının hedefi).
SiteKnowledgeApi.MapDemoShop(app, Directory.GetParent(resolvedHelpNestDir)!.FullName,
    () => int.TryParse(Environment.GetEnvironmentVariable("HELPNEST_SHOP_PORT"), out var sp) ? sp : 8000);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.Combine(Directory.GetParent(resolvedHelpNestDir)!.FullName, "frontend_web")),
    RequestPath = "/static"
});
foreach (var merchantPath in new[] { "/magaza-yonetim", "/magaza/yonetim" })
    app.MapGet(merchantPath, () => Results.File(
        Path.Combine(Directory.GetParent(resolvedHelpNestDir)!.FullName, "frontend_web", "admin.html"),
        "text/html; charset=utf-8"));
app.UseDefaultFiles();
app.UseStaticFiles();

var projectRoot = Directory.GetParent(resolvedHelpNestDir)?.FullName ?? initialDir;

var dbPath = Environment.GetEnvironmentVariable("HELPNEST_DB")
    ?? Path.Combine(projectRoot, "helpnest_v1.db");
var modelsDir = Environment.GetEnvironmentVariable("HELPNEST_MODELS_DIR")
    ?? Path.Combine(projectRoot, "helpnest_models");

// Yönetim, widget ve entegrasyon uç noktaları alanlarına göre Endpoints/*Endpoints.cs dosyalarındadır.
new HelpNestEndpoints(app, projectRoot, dbPath, modelsDir).MapAll();

// ================= HEALTH =================
app.MapGet("/health", () => Results.Ok(new
{
    durum = "hazir",
    platform = "HelpNest Platformu (C# ASP.NET Core .NET 11)",
    offline = true,
    // Prompt 08: dil modeli kademesi. mode=off iken LLM hiçbir yolda çağrılmaz; backend, pencere-2-yerel-model.bat'ın yazdığı model/.llm-backend dosyasından (cuda | cpu | yok).
    llm = new { mode = LlmSettings.Name(LlmSettings.FromEnv()), backend = LlmSettings.Backend(Directory.GetParent(resolvedHelpNestDir)!.FullName), stats = LlmStats.Snapshot() }
}));

// İzolasyon test takımı için uç nokta listesi (yalnızca Development). Yeni uç nokta tests/isolation-endpoints.json'da yoksa test kırılır.
if (app.Environment.IsDevelopment())
    app.MapGet("/api/_endpoints", (Microsoft.AspNetCore.Routing.EndpointDataSource source) => Results.Ok(source.Endpoints
        .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
        .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => new { method = m, pattern = "/" + e.RoutePattern.RawText!.TrimStart('/') }))
        .Distinct().OrderBy(e => e.pattern).ThenBy(e => e.method)));

app.Run();
