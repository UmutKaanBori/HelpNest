using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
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

var helpNestDir = resolvedHelpNestDir;
var projectRoot = Directory.GetParent(helpNestDir)?.FullName ?? initialDir;

var dbPath = Environment.GetEnvironmentVariable("HELPNEST_DB")
    ?? Path.Combine(projectRoot, "helpnest_v1.db");
var modelsDir = Environment.GetEnvironmentVariable("HELPNEST_MODELS_DIR")
    ?? Path.Combine(projectRoot, "helpnest_models");

Directory.CreateDirectory(modelsDir);

// Oturumlar kalıcıdır (auth_sessions, SHA-256 özetli); sunucu yeniden başlayınca düşmez. Bkz. Identity.cs.
var loginThrottle = new LoginThrottle();
var modelCache = new ConcurrentDictionary<long, TrainedStoreModel>();

SqliteConnection OpenDb()
{
    var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString());
    con.Open();
    using var pragma = con.CreateCommand();
    pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
    pragma.ExecuteNonQuery();
    return con;
}

string NowStr() => DateTime.Now.ToString("yyyy-MM-dd HH:mm");

string HashPassword(string password, string? saltHex = null)
{
    byte[] salt = saltHex != null
        ? Convert.FromHexString(saltHex)
        : RandomNumberGenerator.GetBytes(16);
    byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
        Encoding.UTF8.GetBytes(password),
        salt,
        100_000,
        HashAlgorithmName.SHA256,
        32);
    return $"{Convert.ToHexString(salt).ToLowerInvariant()}${Convert.ToHexString(hash).ToLowerInvariant()}";
}

bool VerifyPassword(string password, string stored)
{
    var parts = stored.Split('$');
    if (parts.Length != 2) return false;
    string computed = HashPassword(password, parts[0]);
    return CryptographicOperations.FixedTimeEquals(
        Encoding.ASCII.GetBytes(computed),
        Encoding.ASCII.GetBytes(stored));
}

string GenerateWidgetKey()
{
    string Seg() => Convert.ToHexString(RandomNumberGenerator.GetBytes(2));
    return $"HN-{Seg()}-{Seg()}-{Seg()}";
}

void InitDatabase()
{
    using var db = OpenDb();
    using var cmd = db.CreateCommand();
    cmd.CommandText = """
        CREATE TABLE IF NOT EXISTS users (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            full_name TEXT NOT NULL,
            username TEXT NOT NULL UNIQUE,
            password_hash TEXT NOT NULL,
            face_trained INTEGER NOT NULL DEFAULT 0,
            face_samples INTEGER NOT NULL DEFAULT 0,
            face_trained_at TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS stores (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            owner_id INTEGER NOT NULL UNIQUE,
            store_name TEXT NOT NULL,
            widget_key TEXT NOT NULL UNIQUE,
            model_trained_at TEXT NOT NULL DEFAULT '',
            model_accuracy REAL NOT NULL DEFAULT 0,
            model_samples INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS store_authorized_faces (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            store_id INTEGER NOT NULL,
            authorized_name TEXT NOT NULL,
            role_title TEXT NOT NULL DEFAULT '',
            embedding TEXT NOT NULL,
            samples INTEGER NOT NULL DEFAULT 1,
            created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS store_policies (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            store_id INTEGER NOT NULL,
            policy_key TEXT NOT NULL,
            title TEXT NOT NULL,
            policy_text TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            UNIQUE(store_id, policy_key)
        );
        CREATE TABLE IF NOT EXISTS store_faqs (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            store_id INTEGER NOT NULL,
            question TEXT NOT NULL,
            answer TEXT NOT NULL,
            sort_order INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS tickets (
            id TEXT PRIMARY KEY,
            store_id INTEGER NOT NULL,
            customer_name TEXT NOT NULL DEFAULT 'Mağaza Müşterisi',
            state TEXT NOT NULL DEFAULT 'AI',
            escalation_reason TEXT NOT NULL DEFAULT '',
            context_summary TEXT NOT NULL DEFAULT '',
            rating INTEGER,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ticket_messages (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            ticket_id TEXT NOT NULL,
            sender TEXT NOT NULL,
            message TEXT NOT NULL,
            category TEXT NOT NULL DEFAULT '',
            confidence REAL,
            created_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS widget_handoff_pending (
            ticket_id TEXT PRIMARY KEY,
            store_id INTEGER NOT NULL,
            reason TEXT NOT NULL,
            confidence REAL NOT NULL DEFAULT 0
        );
        """;
    cmd.ExecuteNonQuery();

    // Schema migrations for existing databases
    using (var checkCol = db.CreateCommand())
    {
        checkCol.CommandText = "PRAGMA table_info(tickets)";
        bool hasContextSummary = false;
        using (var r = checkCol.ExecuteReader())
        {
            while (r.Read())
            {
                if (string.Equals(r.GetString(1), "context_summary", StringComparison.OrdinalIgnoreCase))
                    hasContextSummary = true;
            }
        }
        if (!hasContextSummary)
        {
            using var alter = db.CreateCommand();
            alter.CommandText = "ALTER TABLE tickets ADD COLUMN context_summary TEXT NOT NULL DEFAULT ''";
            alter.ExecuteNonQuery();
        }
    }

    PdfKnowledgeService.EnsureSchema(db);
    PolicyRuleProposalService.EnsureSchema(db);
    Identity.EnsureSchema(db);
}

void SelectLocalDemoStoreIfUnset(long storeId)
{
    using var commerceDb = new StoreDb(ManavDbPath(), dbPath);
    commerceDb.Initialize();
    commerceDb.Execute("INSERT OR IGNORE INTO magaza_ayarlari(anahtar,deger) VALUES('demo_store_id',$p0)", storeId.ToString());
}

string ManavDbPath() => Environment.GetEnvironmentVariable("MANAV_DB") ?? Path.Combine(projectRoot, "manav_v2.db");

void ApplyExtractedRulesToCommercePolicy(long storeId, ExtractedCommerceRules rules)
{
    if (rules.ReturnDays == null && rules.FreeShippingKurus == null && rules.ShippingKurus == null
        && rules.ConfidenceThreshold == null && rules.ReturnsEnabled == null)
        return;

    using var commerceDb = new StoreDb(ManavDbPath(), dbPath);
    commerceDb.Initialize();
    var current = CommerceTools.Policy(commerceDb, storeId);
    int returnDays = rules.ReturnDays ?? current.ReturnDays;
    double threshold = rules.ConfidenceThreshold ?? current.Threshold;
    long freeShipping = rules.FreeShippingKurus ?? current.FreeShipping;
    long shipping = rules.ShippingKurus ?? current.Shipping;
    bool returnsEnabled = rules.ReturnsEnabled ?? current.ReturnsEnabled;

    commerceDb.Execute(
        """
        INSERT INTO commerce_policy VALUES($p0,$p1,$p2,$p3,$p4,$p5)
        ON CONFLICT(store_id) DO UPDATE SET
            return_days=excluded.return_days,
            threshold=excluded.threshold,
            free_shipping=excluded.free_shipping,
            shipping=excluded.shipping,
            returns_enabled=excluded.returns_enabled
        """,
        storeId, returnDays, threshold, freeShipping, shipping, returnsEnabled ? 1 : 0
    );
}

InitDatabase();

ILLMProvider llmProvider = string.Equals(Environment.GetEnvironmentVariable("HELPNEST_LLM_BACKEND"),
    "ollama", StringComparison.OrdinalIgnoreCase)
    ? new OllamaLlmProvider()
    : new LlamaCppLlmProvider();

List<PolicyInput> LoadStorePolicies(SqliteConnection db, long storeId)
{
    var list = new List<PolicyInput>();
    using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT policy_key, title, policy_text FROM store_policies WHERE store_id=$s ORDER BY id";
    cmd.Parameters.AddWithValue("$s", storeId);
    using var r = cmd.ExecuteReader();
    while (r.Read())
    {
        list.Add(new PolicyInput(r.GetString(0), r.GetString(1), r.GetString(2)));
    }
    return list;
}

List<FaqInput> LoadStoreFaqs(SqliteConnection db, long storeId)
{
    var list = new List<FaqInput>();
    using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT id, question, answer FROM store_faqs WHERE store_id=$s ORDER BY sort_order, id";
    cmd.Parameters.AddWithValue("$s", storeId);
    using var r = cmd.ExecuteReader();
    while (r.Read())
    {
        list.Add(new FaqInput(r.GetInt64(0), r.GetString(1), r.GetString(2)));
    }
    return list;
}

TrainedStoreModel TrainAndPersistStoreModel(SqliteConnection db, long storeId, string storeName)
{
    var policies = LoadStorePolicies(db, storeId);
    var faqs = LoadStoreFaqs(db, storeId);
    var trained = PolicyMlEngine.Train(storeId, storeName, policies, faqs, modelsDir);
    modelCache[storeId] = trained;

    using var up = db.CreateCommand();
    up.CommandText = """
        UPDATE stores
        SET model_trained_at=$t, model_accuracy=$a, model_samples=$n
        WHERE id=$id
        """;
    up.Parameters.AddWithValue("$t", trained.TrainedAt);
    up.Parameters.AddWithValue("$a", trained.TrainAccuracy);
    up.Parameters.AddWithValue("$n", trained.SampleCount);
    up.Parameters.AddWithValue("$id", storeId);
    up.ExecuteNonQuery();
    // Bilgi bankası cümle vektörleri arka planda hesaplanır; istek beklemez. Embedding yoksa yalnızca BM25 indeksi kurulur.
    KnowledgeService.QueueWarm(dbPath, storeId, projectRoot);
    return trained;
}

TrainedStoreModel? GetOrLoadStoreModel(SqliteConnection db, long storeId, string storeName)
{
    if (modelCache.TryGetValue(storeId, out var cached)) return cached;
    var disk = PolicyMlEngine.Load(storeId, modelsDir);
    if (disk != null)
    {
        modelCache[storeId] = disk;
        return disk;
    }
    return TrainAndPersistStoreModel(db, storeId, storeName);
}

object? BuildUserSessionPayload(SqliteConnection db, long userId, string authMethod, string? existingToken = null)
{
    using var cmd = db.CreateCommand();
    cmd.CommandText = """
        SELECT u.id, u.full_name, u.username, u.face_trained, u.face_samples, u.face_trained_at,
               s.id, s.store_name, s.widget_key, s.model_trained_at, s.model_accuracy, s.model_samples, m.role
        FROM users u
        JOIN store_members m ON m.user_id = u.id
        JOIN stores s ON s.id = m.store_id
        WHERE u.id = $id
        ORDER BY CASE m.role WHEN 'owner' THEN 0 WHEN 'agent' THEN 1 ELSE 2 END, s.id
        LIMIT 1
        """;
    cmd.Parameters.AddWithValue("$id", userId);
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return null;
    string role = r.GetString(12);
    string token = existingToken ?? Identity.CreateSession(db, userId, authMethod, "");
    return new
    {
        token,
        authMethod,
        role,
        user = new
        {
            id = r.GetInt64(0),
            fullName = r.GetString(1),
            username = r.GetString(2),
            faceTrained = r.GetInt32(3) == 1,
            faceSamples = r.GetInt32(4),
            faceTrainedAt = r.GetString(5)
        },
        store = new
        {
            id = r.GetInt64(6),
            storeName = r.GetString(7),
            widgetKey = r.GetString(8).StartsWith("PENDING-", StringComparison.Ordinal) ? "" : r.GetString(8),
            modelTrainedAt = r.GetString(9),
            modelAccuracy = r.GetDouble(10),
            modelSamples = r.GetInt32(11)
        }
    };
}

(long UserId, string AuthMethod, string Token)? RequireAuth(HttpRequest req)
{
    string header = req.Headers.Authorization.ToString();
    if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
    string token = header["Bearer ".Length..].Trim();
    using var db = OpenDb();
    var s = Identity.Validate(db, token);
    return s == null ? null : (s.Value.UserId, s.Value.Method, token);
}

// Mağaza bağlamı yalnızca doğrulanmış üyelikten türetilir (sahip, temsilci veya izleyici). Rol denetimi ara katmandadır.
(long StoreId, string StoreName, string WidgetKey)? GetStoreByOwner(SqliteConnection db, long userId)
{
    var m = Identity.MembershipOf(db, userId);
    return m == null ? null : (m.StoreId, m.StoreName, m.WidgetKey);
}

(long StoreId, string StoreName, string ModelTrainedAt, double ModelAccuracy)? GetStoreByKey(SqliteConnection db, string widgetKey)
{
    if (string.IsNullOrWhiteSpace(widgetKey)) return null;
    using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT id, store_name, model_trained_at, model_accuracy FROM stores WHERE widget_key=$k";
    cmd.Parameters.AddWithValue("$k", widgetKey.Trim());
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return null;
    return (r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetDouble(3));
}

string StrProp(JsonElement el, string name) =>
    el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

// ================= HEALTH =================
app.MapGet("/health", () => Results.Ok(new
{
    durum = "hazir",
    platform = "HelpNest Platformu (C# ASP.NET Core .NET 11)",
    offline = true,
    // Prompt 08: dil modeli kademesi. mode=off iken LLM hiçbir yolda çağrılmaz; backend, pencere-2-yerel-model.bat'ın yazdığı model/.llm-backend dosyasından (cuda | cpu | yok).
    llm = new { mode = LlmSettings.Name(LlmSettings.FromEnv()), backend = LlmSettings.Backend(Directory.GetParent(resolvedHelpNestDir)!.FullName), stats = LlmStats.Snapshot() }
}));

// ================= KİMLİK DOĞRULAMA VE KAYIT (PDF POLİTİKA BİLGİ TABANI İLE) =================
app.MapPost("/api/auth/register", async (HttpRequest req) =>
{
    string fullName = "";
    string storeName = "";
    string username = "";
    string password = "";
    byte[]? pdfBytes = null;
    string pdfFileName = "magaza_politikasi.pdf";

    if (req.HasFormContentType)
    {
        var form = await req.ReadFormAsync(new Microsoft.AspNetCore.Http.Features.FormOptions
        {
            MultipartBodyLengthLimit = 25 * 1024 * 1024,
            ValueLengthLimit = 20 * 1024 * 1024
        });
        fullName = form["fullName"].ToString().Trim();
        storeName = form["storeName"].ToString().Trim();
        username = form["username"].ToString().Trim().ToLowerInvariant();
        password = form["password"].ToString();

        var pdfFile = form.Files.GetFile("policyPdf") ?? form.Files.GetFile("file");
        if (pdfFile != null && pdfFile.Length > 0)
        {
            pdfFileName = Path.GetFileName(pdfFile.FileName);
            using var ms = new MemoryStream();
            await pdfFile.CopyToAsync(ms);
            pdfBytes = ms.ToArray();
        }
    }
    else
    {
        using var doc = await JsonDocument.ParseAsync(req.Body);
        var body = doc.RootElement;
        fullName = StrProp(body, "fullName").Trim();
        storeName = StrProp(body, "storeName").Trim();
        username = StrProp(body, "username").Trim().ToLowerInvariant();
        password = StrProp(body, "password");

        string pdfB64 = StrProp(body, "policyPdfBase64").Trim();
        if (!string.IsNullOrEmpty(pdfB64))
        {
            try
            {
                pdfBytes = Convert.FromBase64String(pdfB64.Contains(',') ? pdfB64[(pdfB64.IndexOf(',') + 1)..] : pdfB64);
                string customName = StrProp(body, "policyPdfName").Trim();
                if (!string.IsNullOrEmpty(customName)) pdfFileName = Path.GetFileName(customName);
            }
            catch
            {
                return Results.BadRequest(new { detail = "Geçersiz PDF verisi." });
            }
        }
    }

    if (fullName.Length < 2 || storeName.Length < 2)
        return Results.BadRequest(new { detail = "Ad soyad ve mağaza adı en az 2 karakter olmalıdır." });
    if (username.Length < 3)
        return Results.BadRequest(new { detail = "Kullanıcı adı veya e-posta en az 3 karakter olmalıdır." });
    if (password.Length < 6)
        return Results.BadRequest(new { detail = "Şifre en az 6 karakter olmalıdır." });

    // Hesap kaydından önce PDF'in okunabilir olduğunu doğrula
    if (pdfBytes != null)
    {
        PdfKnowledgeService.ExtractPages(pdfBytes);
    }

    using var db = OpenDb();
    using (var check = db.CreateCommand())
    {
        check.CommandText = "SELECT 1 FROM users WHERE username=$u";
        check.Parameters.AddWithValue("$u", username);
        if (check.ExecuteScalar() != null)
            return Results.BadRequest(new { detail = "Bu kullanıcı adı / e-posta zaten HelpNest'e kayıtlı." });
    }

    long userId = 0;
    long storeId = 0;
    string widgetKey = pdfBytes == null ? "PENDING-" + Guid.NewGuid().ToString("N") : GenerateWidgetKey();

    try
    {
        using (var insUser = db.CreateCommand())
        {
            insUser.CommandText = """
                INSERT INTO users (full_name, username, password_hash, created_at)
                VALUES ($f, $u, $p, $c);
                SELECT last_insert_rowid();
                """;
            insUser.Parameters.AddWithValue("$f", fullName);
            insUser.Parameters.AddWithValue("$u", username);
            insUser.Parameters.AddWithValue("$p", HashPassword(password));
            insUser.Parameters.AddWithValue("$c", NowStr());
            userId = Convert.ToInt64(insUser.ExecuteScalar());
        }

        using (var insStore = db.CreateCommand())
        {
            insStore.CommandText = """
                INSERT INTO stores (owner_id, store_name, widget_key)
                VALUES ($o, $n, $k);
                SELECT last_insert_rowid();
                """;
            insStore.Parameters.AddWithValue("$o", userId);
            insStore.Parameters.AddWithValue("$n", storeName);
            insStore.Parameters.AddWithValue("$k", widgetKey);
            storeId = Convert.ToInt64(insStore.ExecuteScalar());
        }
        using (var insMember = db.CreateCommand())
        {
            insMember.CommandText = "INSERT OR IGNORE INTO store_members(store_id,user_id,role,created_at) VALUES($s,$u,'owner',$n)";
            insMember.Parameters.AddWithValue("$s", storeId);
            insMember.Parameters.AddWithValue("$u", userId);
            insMember.Parameters.AddWithValue("$n", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            insMember.ExecuteNonQuery();
        }

        // Yüklenen mağaza politika PDF'ini parçalayıp bilgi tabanına indeksle
        if (pdfBytes != null)
        {
            var indexed = PdfKnowledgeService.IndexPdfForStore(
                db, storeId, pdfFileName, pdfBytes, NowStr(), replaceExistingStoreKnowledge: true);
            await PolicyRuleProposalService.CreateAsync(db, storeId, indexed, llmProvider, req.HttpContext.RequestAborted);
        }

        TrainAndPersistStoreModel(db, storeId, storeName);
        SelectLocalDemoStoreIfUnset(storeId);
    }
    catch
    {
        // Rollback partially created user/store/knowledge records if face or PDF indexing throws
        if (storeId > 0)
        {
            using var cleanupStore = db.CreateCommand();
            cleanupStore.CommandText = """
                DELETE FROM store_policy_chunks WHERE store_id=$s;
                DELETE FROM store_policy_documents WHERE store_id=$s;
                DELETE FROM store_policies WHERE store_id=$s;
                DELETE FROM store_faqs WHERE store_id=$s;
                DELETE FROM store_authorized_faces WHERE store_id=$s;
                DELETE FROM stores WHERE id=$s;
                """;
            cleanupStore.Parameters.AddWithValue("$s", storeId);
            cleanupStore.ExecuteNonQuery();
        }
        if (userId > 0)
        {
            using var cleanupUser = db.CreateCommand();
            cleanupUser.CommandText = "DELETE FROM users WHERE id=$u";
            cleanupUser.Parameters.AddWithValue("$u", userId);
            cleanupUser.ExecuteNonQuery();
        }
        throw;
    }

    var payload = BuildUserSessionPayload(db, userId, "password");
    return Results.Ok(payload);
}).DisableAntiforgery();

app.MapPost("/api/auth/login", (JsonElement body, HttpRequest req) =>
{
    string username = StrProp(body, "username").Trim().ToLowerInvariant();
    string password = StrProp(body, "password");
    string ipKey = "ip:" + (req.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "?"), userKey = "u:" + username;
    // Başarısız girişlerde artan bekleme (kullanıcı adı ve IP için ayrı).
    if ((loginThrottle.Blocked(userKey) ?? loginThrottle.Blocked(ipKey)) is { } wait)
        return Results.Json(new { detail = $"Çok fazla hatalı deneme. {Math.Ceiling(wait.TotalSeconds)} sn sonra yeniden deneyin." }, statusCode: 429);
    using var db = OpenDb();
    using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT id, password_hash FROM users WHERE username=$u";
    cmd.Parameters.AddWithValue("$u", username);
    using var r = cmd.ExecuteReader();
    if (!r.Read())
        return Results.Json(new { detail = "Kullanıcı adı veya şifre hatalı." }, statusCode: 401);

    long uid = r.GetInt64(0);
    string hash = r.GetString(1);
    r.Close();

    if (!VerifyPassword(password, hash))
    {
        loginThrottle.Fail(userKey); loginThrottle.Fail(ipKey);
        return Results.Json(new { detail = "Kullanıcı adı veya şifre hatalı." }, statusCode: 401);
    }
    // İki adımlı doğrulama açıksa geçerli TOTP kodu gerekir.
    if (Identity.EnabledTotpSecret(db, uid) is { } totpSecret && !Identity.VerifyTotp(totpSecret, StrProp(body, "totp").Trim()))
    {
        loginThrottle.Fail(userKey);
        return Results.Json(new { detail = "İki adımlı doğrulama kodu gerekli veya hatalı.", totpRequired = true }, statusCode: 401);
    }
    loginThrottle.Succeed(userKey); loginThrottle.Succeed(ipKey);
    return Results.Ok(BuildUserSessionPayload(db, uid, "password"));
});

app.MapGet("/api/auth/me", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var payload = BuildUserSessionPayload(db, auth.Value.UserId, auth.Value.AuthMethod, auth.Value.Token);
    return payload != null ? Results.Ok(payload) : Results.Unauthorized();
});

app.MapPost("/api/auth/logout", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth != null) { using var db = OpenDb(); Identity.Revoke(db, auth.Value.Token); }
    return Results.Ok(new { ok = true });
});

// ================= HELPNEST PANEL, POLİTİKALAR, SSS VE C# MODEL EĞİTİMİ =================
app.MapGet("/api/dashboard", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();
    long storeId = st.Value.StoreId;

    var policies = LoadStorePolicies(db, storeId)
        .Select(p => new { key = p.Key, title = p.Title, policyText = p.PolicyText })
        .ToList();

    var faqs = LoadStoreFaqs(db, storeId)
        .Select(f => new { id = f.Id, question = f.Question, answer = f.Answer })
        .ToList();

    long totalTickets = 0, aiResolved = 0, escalated = 0, activeQueue = 0, ratingCount = 0, positiveRatings = 0;
    double? avgRating = null;
    using (var scmd = db.CreateCommand())
    {
        scmd.CommandText = """
            SELECT
                COUNT(*),
                COUNT(CASE WHEN state='COZULDU' AND escalation_reason='' AND NOT EXISTS
                    (SELECT 1 FROM ticket_messages rep WHERE rep.ticket_id=tickets.id AND rep.sender='Müşteri Temsilcisi') THEN 1 END),
                COUNT(CASE WHEN escalation_reason<>'' OR state IN ('TEMSILCI','KAPATILDI') OR EXISTS
                    (SELECT 1 FROM ticket_messages rep WHERE rep.ticket_id=tickets.id AND rep.sender='Müşteri Temsilcisi') THEN 1 END),
                COUNT(CASE WHEN state='TEMSILCI' THEN 1 END),
                AVG(rating),
                COUNT(rating),
                COUNT(CASE WHEN rating>=4 THEN 1 END)
            FROM tickets
            WHERE store_id=$s AND (state='TEMSILCI' OR EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=tickets.id AND m.sender='Müşteri'))
            """;
        scmd.Parameters.AddWithValue("$s", storeId);
        using var r = scmd.ExecuteReader();
        if (r.Read())
        {
            totalTickets = r.GetInt64(0);
            aiResolved = r.GetInt64(1);
            escalated = r.GetInt64(2);
            activeQueue = r.GetInt64(3);
            avgRating = r.IsDBNull(4) ? null : Math.Round(r.GetDouble(4), 2);
            ratingCount = r.GetInt64(5);
            positiveRatings = r.GetInt64(6);
        }
    }

    var tickets = new List<object>();
    using (var tcmd = db.CreateCommand())
    {
        tcmd.CommandText = """
            SELECT id, customer_name, state, escalation_reason, context_summary, rating, created_at, updated_at
            FROM tickets
            WHERE store_id=$s AND (state='TEMSILCI' OR EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=tickets.id AND m.sender='Müşteri'))
            ORDER BY CASE WHEN state='TEMSILCI' THEN 0 ELSE 1 END, updated_at DESC
            LIMIT 40
            """;
        tcmd.Parameters.AddWithValue("$s", storeId);
        using var r = tcmd.ExecuteReader();
        var rawTickets = new List<(string Id, string Customer, string State, string Reason, string ContextSummary, int? Rating, string Created, string Updated)>();
        while (r.Read())
        {
            rawTickets.Add((
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.IsDBNull(4) ? "" : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetInt32(5),
                r.GetString(6),
                r.GetString(7)
            ));
        }
        r.Close();

        foreach (var t in rawTickets)
        {
            // Temsilciye aktarılan görüşmelerde önceki AI sohbeti yerine yalnızca aktarım sebebi ve sonrası gösterilir.
            long handoffId = 0;
            using (var hcmd = db.CreateCommand())
            {
                hcmd.CommandText = "SELECT COALESCE(MAX(id), 0) FROM ticket_messages WHERE ticket_id=$tid AND category='handoff'";
                hcmd.Parameters.AddWithValue("$tid", t.Id);
                handoffId = Convert.ToInt64(hcmd.ExecuteScalar());
            }

            var msgs = new List<object>();
            using var mcmd = db.CreateCommand();
            mcmd.CommandText = handoffId > 0
                ? "SELECT sender, message, category, confidence, created_at FROM ticket_messages WHERE ticket_id=$tid AND id>=$hid ORDER BY id"
                : "SELECT sender, message, category, confidence, created_at FROM ticket_messages WHERE ticket_id=$tid ORDER BY id";
            mcmd.Parameters.AddWithValue("$tid", t.Id);
            if (handoffId > 0) mcmd.Parameters.AddWithValue("$hid", handoffId);
            using var mr = mcmd.ExecuteReader();
            while (mr.Read())
            {
                msgs.Add(new
                {
                    sender = mr.GetString(0),
                    message = mr.GetString(1),
                    category = mr.GetString(2),
                    confidence = mr.IsDBNull(3) ? (double?)null : mr.GetDouble(3),
                    createdAt = mr.GetString(4)
                });
            }
            tickets.Add(new
            {
                id = t.Id,
                customerName = t.Customer,
                state = t.State,
                escalationReason = t.Reason,
                contextSummary = t.ContextSummary,
                rating = t.Rating,
                createdAt = t.Created,
                updatedAt = t.Updated,
                messages = msgs
            });
        }
    }

    string modelTrainedAt = "";
    double modelAccuracy = 0;
    int modelSamples = 0;
    using (var mcmd = db.CreateCommand())
    {
        mcmd.CommandText = "SELECT model_trained_at, model_accuracy, model_samples FROM stores WHERE id=$id";
        mcmd.Parameters.AddWithValue("$id", storeId);
        using var mr = mcmd.ExecuteReader();
        if (mr.Read())
        {
            modelTrainedAt = mr.GetString(0);
            modelAccuracy = mr.GetDouble(1);
            modelSamples = mr.GetInt32(2);
        }
    }

    var policyDocuments = PdfKnowledgeService.ListStoreDocuments(db, storeId);
    int pdfChunkCount = PdfKnowledgeService.CountStoreChunks(db, storeId);

    return Results.Ok(new
    {
        store = new
        {
            id = storeId,
            storeName = st.Value.StoreName,
            widgetKey = st.Value.WidgetKey,
            modelTrainedAt,
            modelAccuracy,
            modelSamples,
            pdfChunkCount
        },
        policies,
        policyDocuments,
        faqs,
        stats = new
        {
            totalTickets,
            aiResolved,
            escalated,
            activeQueue,
            avgRating,
            ratingCount,
            satisfactionPercent = ratingCount > 0 ? Math.Round(100.0 * positiveRatings / ratingCount, 1) : (double?)null
        },
        tickets
    });
});

app.MapPost("/api/store/regenerate-key", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    string newKey = GenerateWidgetKey();
    if (PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId) == 0)
        return Results.Conflict(new { detail = "Entegrasyon anahtarı için önce mağaza politikası PDF'ini yükleyin." });
    using var cmd = db.CreateCommand();
    cmd.CommandText = "UPDATE stores SET widget_key=$k WHERE id=$id";
    cmd.Parameters.AddWithValue("$k", newKey);
    cmd.Parameters.AddWithValue("$id", st.Value.StoreId);
    cmd.ExecuteNonQuery();

    return Results.Ok(new { widgetKey = newKey });
});

app.MapPost("/api/policies/save", (JsonElement body, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    if (!body.TryGetProperty("policies", out var arr) || arr.ValueKind != JsonValueKind.Array)
        return Results.BadRequest(new { detail = "Geçersiz politika verisi." });

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    string now = NowStr();
    using (var delManual = db.CreateCommand())
    {
        delManual.CommandText = "DELETE FROM store_policy_chunks WHERE store_id=$s AND document_id=0";
        delManual.Parameters.AddWithValue("$s", st.Value.StoreId);
        delManual.ExecuteNonQuery();
    }

    int manualIdx = 0;
    foreach (var item in arr.EnumerateArray())
    {
        string key = StrProp(item, "key").Trim();
        string title = StrProp(item, "title").Trim();
        string text = StrProp(item, "policyText").Trim();
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(title) || string.IsNullOrEmpty(text))
            continue;

        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO store_policies (store_id, policy_key, title, policy_text, updated_at)
                VALUES ($s, $k, $t, $p, $u)
                ON CONFLICT(store_id, policy_key)
                DO UPDATE SET title=excluded.title, policy_text=excluded.policy_text, updated_at=excluded.updated_at
                """;
            cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$t", title);
            cmd.Parameters.AddWithValue("$p", text);
            cmd.Parameters.AddWithValue("$u", now);
            cmd.ExecuteNonQuery();
        }

        // If store has no PDF chunks for this section, mirror manual policy edits into vector chunks
        using var chkChunk = db.CreateCommand();
        chkChunk.CommandText = "SELECT COUNT(*) FROM store_policy_chunks WHERE store_id=$s AND document_id>0 AND section_key=$k";
        chkChunk.Parameters.AddWithValue("$s", st.Value.StoreId);
        chkChunk.Parameters.AddWithValue("$k", key);
        if (Convert.ToInt32(chkChunk.ExecuteScalar()) == 0)
        {
            using var insChunk = db.CreateCommand();
            insChunk.CommandText = """
                INSERT INTO store_policy_chunks
                (store_id, document_id, chunk_index, page_number, section_key, section_title, chunk_text, vector_json, created_at)
                VALUES ($s, 0, $idx, 1, $k, $t, $p, '{}', $cr)
                """;
            insChunk.Parameters.AddWithValue("$s", st.Value.StoreId);
            insChunk.Parameters.AddWithValue("$idx", manualIdx++);
            insChunk.Parameters.AddWithValue("$k", key);
            insChunk.Parameters.AddWithValue("$t", title);
            insChunk.Parameters.AddWithValue("$p", text);
            insChunk.Parameters.AddWithValue("$cr", now);
            insChunk.ExecuteNonQuery();
        }
    }

    PdfKnowledgeService.RebuildStoreChunkVectors(db, st.Value.StoreId);
    var trained = TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);
    return Results.Ok(new
    {
        ok = true,
        trainedAt = trained.TrainedAt,
        sampleCount = trained.SampleCount,
        vocabularySize = trained.VocabularySize,
        epochs = trained.Epochs,
        finalLoss = trained.FinalLoss,
        trainAccuracy = trained.TrainAccuracy,
        durationMs = trained.DurationMs
    });
});

app.MapPost("/api/model/train", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    var trained = TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);
    return Results.Ok(new
    {
        ok = true,
        trainedAt = trained.TrainedAt,
        sampleCount = trained.SampleCount,
        vocabularySize = trained.VocabularySize,
        epochs = trained.Epochs,
        finalLoss = trained.FinalLoss,
        trainAccuracy = trained.TrainAccuracy,
        durationMs = trained.DurationMs
    });
});

app.MapPost("/api/model/test", (JsonElement body, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    string question = StrProp(body, "question").Trim();
    if (string.IsNullOrEmpty(question))
        return Results.BadRequest(new { detail = "Test sorusu girin." });

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    var model = GetOrLoadStoreModel(db, st.Value.StoreId, st.Value.StoreName);
    var pred = PdfKnowledgeService.AnswerFromStoreKnowledge(db, st.Value.StoreId, st.Value.StoreName, model, question);
    return Results.Ok(new
    {
        escalate = pred.Escalate,
        reason = pred.Reason,
        categoryTitle = pred.CategoryTitle,
        answer = pred.Answer,
        confidence = pred.Confidence,
        explain = PolicyMlEngine.Explain(model, question)
    });
});

app.MapPost("/api/faqs", (JsonElement body, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    string question = StrProp(body, "question").Trim();
    string answer = StrProp(body, "answer").Trim();
    if (question.Length < 4 || answer.Length < 4)
        return Results.BadRequest(new { detail = "Soru ve cevap en az 4 karakter olmalıdır." });

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    using var cmd = db.CreateCommand();
    if (body.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.GetInt64() > 0)
    {
        cmd.CommandText = "UPDATE store_faqs SET question=$q, answer=$a WHERE id=$id AND store_id=$s";
        cmd.Parameters.AddWithValue("$id", idEl.GetInt64());
        cmd.Parameters.AddWithValue("$q", question);
        cmd.Parameters.AddWithValue("$a", answer);
        cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
        cmd.ExecuteNonQuery();
    }
    else
    {
        cmd.CommandText = "INSERT INTO store_faqs (store_id, question, answer, sort_order) VALUES ($s, $q, $a, 99)";
        cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
        cmd.Parameters.AddWithValue("$q", question);
        cmd.Parameters.AddWithValue("$a", answer);
        cmd.ExecuteNonQuery();
    }

    TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);
    return Results.Ok(new { ok = true });
});

app.MapDelete("/api/faqs/{faqId:long}", (long faqId, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    using var cmd = db.CreateCommand();
    cmd.CommandText = "DELETE FROM store_faqs WHERE id=$id AND store_id=$s";
    cmd.Parameters.AddWithValue("$id", faqId);
    cmd.Parameters.AddWithValue("$s", st.Value.StoreId);
    if (cmd.ExecuteNonQuery() == 0)
        return Results.NotFound(new { detail = "SSS kaydı bulunamadı." });

    TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);
    return Results.Ok(new { ok = true });
});

// ================= CUSTOMER REPRESENTATIVE (MÜŞTERİ TEMSİLCİSİ) ACTIONS =================
app.MapPost("/api/tickets/{ticketId}/reply", (string ticketId, JsonElement body, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    string msg = StrProp(body, "message").Trim();
    if (string.IsNullOrEmpty(msg))
        return Results.BadRequest(new { detail = "Yanıt metni boş olamaz." });

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    using (var chk = db.CreateCommand())
    {
        chk.CommandText = "SELECT state FROM tickets WHERE id=$id AND store_id=$s";
        chk.Parameters.AddWithValue("$id", ticketId);
        chk.Parameters.AddWithValue("$s", st.Value.StoreId);
        var cur = chk.ExecuteScalar() as string;
        if (cur == null) return Results.NotFound(new { detail = "Talep bulunamadı." });
        if (cur is not ("AI" or "TEMSILCI"))
            return Results.Conflict(new { detail = "Kapanmış görüşmeye yanıt gönderilemez." });
    }

    string now = NowStr();
    using (var ins = db.CreateCommand())
    {
        ins.CommandText = """
            INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
            VALUES ($tid, 'Müşteri Temsilcisi', $msg, 'agent', 1.0, $c)
            """;
        ins.Parameters.AddWithValue("$tid", ticketId);
        ins.Parameters.AddWithValue("$msg", msg);
        ins.Parameters.AddWithValue("$c", now);
        ins.ExecuteNonQuery();
    }

    using (var up = db.CreateCommand())
    {
        up.CommandText = "UPDATE tickets SET state='TEMSILCI', updated_at=$u WHERE id=$id AND store_id=$s";
        up.Parameters.AddWithValue("$u", now);
        up.Parameters.AddWithValue("$id", ticketId);
        up.Parameters.AddWithValue("$s", st.Value.StoreId);
        up.ExecuteNonQuery();
    }

    TicketEvents.Publish(st.Value.StoreId, ticketId);
    return Results.Ok(new { ok = true });
});

// Bilgi bankası önizleme ("yayımlamadan önce dene"): ilk 3 aday cümle, skorlar, cevaplanabilirlik ve asistanın cevabı.
// draftText verilirse yayımlanmış belge yerine yalnızca taslak üzerinde çalışır; hiçbir şey kaydedilmez, müşteriye etkisi yoktur.
app.MapPost("/api/knowledge/preview", (JsonElement body, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    string question = StrProp(body, "question").Trim();
    string draft = StrProp(body, "draftText");
    if (question.Length is 0 or > 500) return Results.BadRequest(new { detail = "Soru 1–500 karakter olmalıdır." });
    if (draft.Length > 200_000) return Results.BadRequest(new { detail = "Taslak metin çok uzun." });
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();
    var ans = AnswerabilityModel.TryLoad(projectRoot, out var ansStatus);
    var index = draft.Length > 0 ? KnowledgeService.DraftIndex(draft, projectRoot, ans) : KnowledgeService.Index(db, st.Value.StoreId, projectRoot, ans);
    var result = KnowledgeService.Answer(index, ans, question, KnowledgeService.Mode.Strict);
    return Results.Ok(new
    {
        source = draft.Length > 0 ? "draft" : "published",
        embedding = index?.UsesEmbedding ?? false,
        answerabilityModel = ansStatus,
        candidates = result.Candidates.Select(c => new { text = c.Sentence.Text, section = c.Sentence.Section, page = c.Sentence.Page, bm25 = c.Bm25, cosine = c.Cosine, score = c.Fused, rank = c.Rank }),
        probability = result.Probability,
        threshold = result.Threshold,
        answered = result.Answered,
        answer = result.Answered ? result.Text : "Bu sorunun cevabını belgede bulamadım; müşteriye temsilciye aktarım önerilir.",
        reason = result.Reason,
    });
});

// ================= EKİP: davet, rol, üyelikten çıkarma, oturum iptali (yalnızca sahip; RolePolicy) =================
app.MapPost("/api/team/invites", (JsonElement body, HttpRequest req) =>
{
    var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
    string role = StrProp(body, "role");
    string token = Identity.CreateInvite(db, st.Value.StoreId, role, a.Value.UserId);
    // E-posta servisi seçilmediği için bağlantı panelde gösterilir (Prompt 11'de e-posta servisi kararı).
    return Results.Ok(new { inviteToken = token, inviteUrl = $"{req.Scheme}://{req.Host}/#davet={token}", role, expiresInDays = 7 });
});
app.MapPost("/api/auth/accept-invite", (JsonElement body) =>
{
    string token = StrProp(body, "token"), fullName = StrProp(body, "fullName").Trim(), username = StrProp(body, "username").Trim().ToLowerInvariant(), password = StrProp(body, "password");
    if (fullName.Length < 2 || username.Length < 3 || password.Length < 8)
        return Results.BadRequest(new { detail = "Ad, kullanıcı adı (≥ 3) ve şifre (≥ 8) gerekli." });
    using var db = OpenDb();
    using var tx = db.BeginTransaction();
    long userId;
    using (var ins = db.CreateCommand())
    {
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO users(full_name, username, password_hash, created_at) VALUES($f,$u,$p,$c); SELECT last_insert_rowid();";
        ins.Parameters.AddWithValue("$f", fullName); ins.Parameters.AddWithValue("$u", username);
        ins.Parameters.AddWithValue("$p", HashPassword(password)); ins.Parameters.AddWithValue("$c", NowStr());
        try { userId = Convert.ToInt64(ins.ExecuteScalar()); }
        catch (SqliteException) { return Results.Conflict(new { detail = "Bu kullanıcı adı kullanılıyor." }); }
    }
    try { Identity.AcceptInvite(db, token, userId); }
    catch (StoreError e) { tx.Rollback(); return Results.Json(new { detail = e.Message }, statusCode: e.Status); }
    tx.Commit();
    return Results.Ok(BuildUserSessionPayload(db, userId, "password"));
});
app.MapGet("/api/team/members", (HttpRequest req) =>
{
    var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
    using var c = db.CreateCommand();
    c.CommandText = """
        SELECT u.id, u.full_name, u.username, m.role, m.created_at,
          (SELECT count(*) FROM auth_sessions s WHERE s.user_id=u.id AND s.revoked_at IS NULL AND s.expires_at > datetime('now')) active_sessions,
          EXISTS(SELECT 1 FROM user_totp t WHERE t.user_id=u.id AND t.enabled=1) totp
        FROM store_members m JOIN users u ON u.id=m.user_id WHERE m.store_id=$s ORDER BY m.created_at
        """;
    c.Parameters.AddWithValue("$s", st.Value.StoreId);
    using var r = c.ExecuteReader();
    var list = new List<object>();
    while (r.Read()) list.Add(new { userId = r.GetInt64(0), name = r.GetString(1), username = r.GetString(2), role = r.GetString(3), since = r.GetString(4), activeSessions = r.GetInt64(5), totp = r.GetInt64(6) == 1 });
    return Results.Ok(list);
});
IResult? MemberGuard(SqliteConnection db, long storeId, long targetUser, out string currentRole)
{
    currentRole = "";
    using var c = db.CreateCommand();
    c.CommandText = "SELECT role FROM store_members WHERE store_id=$s AND user_id=$u";
    c.Parameters.AddWithValue("$s", storeId); c.Parameters.AddWithValue("$u", targetUser);
    if (c.ExecuteScalar() is not string role) return Results.NotFound(new { detail = "Üye bulunamadı." });
    currentRole = role;
    return null;
}
long OwnerCount(SqliteConnection db, long storeId)
{
    using var c = db.CreateCommand();
    c.CommandText = "SELECT count(*) FROM store_members WHERE store_id=$s AND role='owner'";
    c.Parameters.AddWithValue("$s", storeId);
    return (long)c.ExecuteScalar()!;
}
app.MapPut("/api/team/members/{userId:long}", (long userId, JsonElement body, HttpRequest req) =>
{
    var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
    if (MemberGuard(db, st.Value.StoreId, userId, out var current) is { } miss) return miss;
    string role = StrProp(body, "role");
    if (Identity.Rank(role) < 0) return Results.BadRequest(new { detail = "Geçersiz rol." });
    if (current == "owner" && role != "owner" && OwnerCount(db, st.Value.StoreId) <= 1) return Results.Conflict(new { detail = "Mağazanın en az bir sahibi kalmalı." });
    using var c = db.CreateCommand();
    c.CommandText = "UPDATE store_members SET role=$r WHERE store_id=$s AND user_id=$u";
    c.Parameters.AddWithValue("$r", role); c.Parameters.AddWithValue("$s", st.Value.StoreId); c.Parameters.AddWithValue("$u", userId);
    c.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});
app.MapDelete("/api/team/members/{userId:long}", (long userId, HttpRequest req) =>
{
    var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
    if (MemberGuard(db, st.Value.StoreId, userId, out var current) is { } miss) return miss;
    if (current == "owner" && OwnerCount(db, st.Value.StoreId) <= 1) return Results.Conflict(new { detail = "Mağazanın en az bir sahibi kalmalı." });
    using var c = db.CreateCommand();
    c.CommandText = "DELETE FROM store_members WHERE store_id=$s AND user_id=$u";
    c.Parameters.AddWithValue("$s", st.Value.StoreId); c.Parameters.AddWithValue("$u", userId);
    c.ExecuteNonQuery();
    Identity.RevokeAll(db, userId);
    return Results.Ok(new { ok = true });
});
app.MapPost("/api/team/members/{userId:long}/revoke-sessions", (long userId, HttpRequest req) =>
{
    var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, a.Value.UserId); if (st == null) return Results.NotFound();
    if (MemberGuard(db, st.Value.StoreId, userId, out _) is { } miss) return miss;
    return Results.Ok(new { revoked = Identity.RevokeAll(db, userId) });
});
// İki adımlı doğrulama (TOTP, isteğe bağlı): kur → kodla doğrula → açık.
app.MapPost("/api/auth/totp/setup", (HttpRequest req) =>
{
    var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
    using var db = OpenDb();
    string secret = Identity.NewTotpSecret();
    using var c = db.CreateCommand();
    c.CommandText = "INSERT OR REPLACE INTO user_totp(user_id,secret,enabled,created_at) VALUES($u,$s,0,$n)";
    c.Parameters.AddWithValue("$u", a.Value.UserId); c.Parameters.AddWithValue("$s", secret); c.Parameters.AddWithValue("$n", NowStr());
    c.ExecuteNonQuery();
    return Results.Ok(new { secret, otpauth = $"otpauth://totp/HelpNest:{a.Value.UserId}?secret={secret}&issuer=HelpNest" });
});
app.MapPost("/api/auth/totp/enable", (JsonElement body, HttpRequest req) =>
{
    var a = RequireAuth(req); if (a == null) return Results.Unauthorized();
    using var db = OpenDb();
    using var c = db.CreateCommand();
    c.CommandText = "SELECT secret FROM user_totp WHERE user_id=$u";
    c.Parameters.AddWithValue("$u", a.Value.UserId);
    if (c.ExecuteScalar() is not string secret) return Results.BadRequest(new { detail = "Önce kurulum yapın." });
    if (!Identity.VerifyTotp(secret, StrProp(body, "code").Trim())) return Results.BadRequest(new { detail = "Kod hatalı." });
    using var u = db.CreateCommand();
    u.CommandText = "UPDATE user_totp SET enabled=1 WHERE user_id=$u";
    u.Parameters.AddWithValue("$u", a.Value.UserId);
    u.ExecuteNonQuery();
    return Results.Ok(new { enabled = true });
});

// Tek HelpNest paneli (Gelen Kutusu, kurulum, ekip, raporlar, modeller): mağaza yalnızca oturumdan türetilir.
PanelApi.Map(app, projectRoot, OpenDb, req =>
{
    var a = RequireAuth(req);
    if (a == null) return null;
    using var db = OpenDb();
    var st = GetStoreByOwner(db, a.Value.UserId);
    return st == null ? null : new PanelApi.Caller(st.Value.StoreId, a.Value.UserId, st.Value.StoreName);
});

// Bilgi bankası arama indeksi durumu (arka plan işi): panel PDF yüklendikten sonra "İndeksleniyor…" gösterir.
app.MapGet("/api/knowledge/index-status", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    return st == null ? Results.NotFound() : Results.Ok(KnowledgeService.IndexStatus(st.Value.StoreId));
});

// Model sağlık ekranı: kayıt defterindeki her modelin özet doğrulaması.
app.MapGet("/api/ml/health", (HttpRequest req) =>
{
    if (RequireAuth(req) == null) return Results.Unauthorized();
    EmbeddingModel.TryLoad(projectRoot, out var emb);
    AnswerabilityModel.TryLoad(projectRoot, out var ans);
    IntentModel.TryLoad(projectRoot, out var intent);
    return Results.Ok(new { models = ModelRegistry.Health(projectRoot).ToList(), intent, embedding = emb, answerability = ans,
        retrievalFallback = emb.StartsWith("hazır") ? "hibrit (BM25 + embedding)" : "yalnızca BM25" });
});

// Temsilcinin niyet etiketi (veri çarkı): mesaj kişisel veriden arındırılarak intent_feedback tablosuna yazılır.
app.MapPost("/api/tickets/{ticketId}/intent-feedback", (string ticketId, JsonElement body, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();
    try
    {
        return IntentFeedback.Record(db, st.Value.StoreId, ticketId, StrProp(body, "intent"), auth.Value.UserId)
            ? Results.Ok(new { ok = true })
            : Results.NotFound(new { detail = "Talep bulunamadı." });
    }
    catch (StoreError e) { return Results.Json(new { detail = e.Message }, statusCode: e.Status); }
});

app.MapPost("/api/tickets/{ticketId}/close", (string ticketId, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    string now = NowStr();
    using (var up = db.CreateCommand())
    {
        up.CommandText = "UPDATE tickets SET state='COZULDU', updated_at=$u WHERE id=$id AND store_id=$s";
        up.Parameters.AddWithValue("$u", now);
        up.Parameters.AddWithValue("$id", ticketId);
        up.Parameters.AddWithValue("$s", st.Value.StoreId);
        if (up.ExecuteNonQuery() == 0)
            return Results.NotFound(new { detail = "Talep bulunamadı." });
    }

    using (var ins = db.CreateCommand())
    {
        ins.CommandText = """
            INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
            VALUES ($tid, 'Sistem', 'Görüşme müşteri temsilcisi tarafından çözümlenerek kapatıldı.', 'system', 1.0, $c)
            """;
        ins.Parameters.AddWithValue("$tid", ticketId);
        ins.Parameters.AddWithValue("$c", now);
        ins.ExecuteNonQuery();
    }

    TicketEvents.Publish(st.Value.StoreId, ticketId);
    return Results.Ok(new { ok = true });
});

// Yalnızca tamamlanmış (çözülmüş/kapatılmış) görüşmeler mesajları ve ajan durumuyla birlikte silinebilir.
app.MapDelete("/api/tickets/{ticketId}", (string ticketId, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    using (var chk = db.CreateCommand())
    {
        chk.CommandText = "SELECT state FROM tickets WHERE id=$id AND store_id=$s";
        chk.Parameters.AddWithValue("$id", ticketId);
        chk.Parameters.AddWithValue("$s", st.Value.StoreId);
        var cur = chk.ExecuteScalar() as string;
        if (cur == null) return Results.NotFound(new { detail = "Görüşme bulunamadı." });
        if (cur is not ("COZULDU" or "KAPATILDI"))
            return Results.Conflict(new { detail = "Yalnızca tamamlanmış görüşmeler silinebilir." });
    }

    using (var commerceDb = new StoreDb(ManavDbPath(), dbPath))
    {
        commerceDb.Initialize();
        if (commerceDb.Number("SELECT count(*) FROM iadeler WHERE ticket_id=$p0 AND karar='INCELEMEDE'", ticketId) > 0)
            return Results.Conflict(new { detail = "Bu görüşmeye bağlı incelemedeki iade var; önce iadeyi sonuçlandırın." });
        commerceDb.Execute("DELETE FROM agent_conversations WHERE ticket=$p0", ticketId);
        commerceDb.Execute("DELETE FROM customer_tickets WHERE ticket=$p0", ticketId);
    }

    using var tx = db.BeginTransaction();
    using (var del = db.CreateCommand())
    {
        del.Transaction = tx;
        del.CommandText = "DELETE FROM ticket_messages WHERE ticket_id=$id; DELETE FROM tickets WHERE id=$id AND store_id=$s;";
        del.Parameters.AddWithValue("$id", ticketId);
        del.Parameters.AddWithValue("$s", st.Value.StoreId);
        del.ExecuteNonQuery();
    }
    tx.Commit();
    TicketEvents.Publish(st.Value.StoreId, ticketId);
    return Results.Ok(new { ok = true });
});

// ================= PUBLIC STORE WIDGET API (KEY-AUTHENTICATED PER STORE, AUTOMATIC HANDOFF ONLY) =================
// Prompt 10: WooCommerce mağazalarında doğrulanmış müşterinin sipariş soruları için niyet modeli (yalnızca araç seçimi; cevap bağlayıcı verisinden).
// İşlem aracı (sipariş/iade/iptal) seçimi yalnızca yerel lr modeliyle yapılır; NestLM bu yolda kullanılmaz (hızlı, deterministik, testli).
IntentModel? widgetIntentModel = IntentModel.TryLoad(projectRoot, out _);
app.MapGet("/api/widget/config", (HttpRequest req) =>
{
    string key = req.Query["key"].ToString().Trim();
    using var db = OpenDb();
    var st = GetStoreByKey(db, key);
    if (st == null)
    {
        return Results.NotFound(new
        {
            detail = "Geçersiz Widget API Anahtarı. Önce HelpNest platformuna kayıt olup mağazanıza özel üretilen anahtarı girin."
        });
    }

    if (PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId) == 0)
        return Results.Conflict(new { detail = "Mağaza politikası PDF'i yüklenmeden widget bağlantısı açılamaz." });

    var faqs = LoadStoreFaqs(db, st.Value.StoreId)
        .Select(f => new { id = f.Id, question = f.Question, answer = f.Answer })
        .ToList();

    var policies = LoadStorePolicies(db, st.Value.StoreId)
        .Select(p => p.Title)
        .ToList();

    int pdfChunkCount = PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId);

    return Results.Ok(new
    {
        storeId = st.Value.StoreId,
        storeName = st.Value.StoreName,
        widgetKey = key,
        modelTrainedAt = st.Value.ModelTrainedAt,
        modelAccuracy = st.Value.ModelAccuracy,
        pdfChunkCount,
        policyTopics = policies,
        faqs
    });
});

app.MapPost("/api/widget/start", (JsonElement body) =>
{
    string key = StrProp(body, "key").Trim();
    if (string.IsNullOrEmpty(key)) key = StrProp(body, "widgetKey").Trim();
    string customerName = StrProp(body, "customerName").Trim();
    if (string.IsNullOrEmpty(customerName)) customerName = "Mağaza Müşterisi";

    using var db = OpenDb();
    var st = GetStoreByKey(db, key);
    if (st == null)
        return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });

    // Prompt 10: WordPress eklentisinin ürettiği imzalı müşteri anahtarı (≤ 10 dk, tek kullanımlık). Geçersizse görüşme misafir kalır.
    string customerToken = StrProp(body, "customerToken").Trim();
    CustomerTokenCheck? customerCheck = null;
    if (customerToken != "")
    {
        using var linkDb = new StoreDb(ManavDbPath(), dbPath);
        var connectorType = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath).GetConnectionInfo(st.Value.StoreId).ConnectorType;
        customerCheck = connectorType == "woocommerce"
            ? WooCustomerAuth.Verify(linkDb, st.Value.StoreId, key, customerToken, DateTimeOffset.UtcNow)
            : new CustomerTokenCheck(false, 0, "", "mağaza WooCommerce bağlantısı kullanmıyor");
        if (!customerCheck.Ok)
            AuditLog.Write(linkDb, st.Value.StoreId, "customer", "misafir", "bind_customer", "", "denied", customerCheck.Error);
    }

    var topics = LoadStorePolicies(db, st.Value.StoreId).Select(p => p.Title).Distinct().Take(5).ToList();
    string topicLine = topics.Count > 0
        ? $"Mağazamızın yüklenen politika bilgi tabanına ({string.Join(", ", topics)}) göre sorularınızı yanıtlayabilirim."
        : "Mağaza politikaları ve işleyiş kuralları hakkında sorunuzu yazabilirsiniz.";
    // WooCommerce mağazasında karşılama yetenekleri sayar (ürün, kargo, iade, sipariş); PDF bölüm adları müşteriye gösterilmez.
    if (new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath).GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
        topicLine = WidgetSmallTalk.Capabilities;

    string ticketId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
        .Replace("+", "-").Replace("/", "_").TrimEnd('=');
    string now = NowStr();

    using (var ins = db.CreateCommand())
    {
        ins.CommandText = """
            INSERT INTO tickets (id, store_id, customer_name, state, created_at, updated_at)
            VALUES ($id, $s, $c, 'AI', $now, $now)
            """;
        ins.Parameters.AddWithValue("$id", ticketId);
        ins.Parameters.AddWithValue("$s", st.Value.StoreId);
        ins.Parameters.AddWithValue("$c", customerName);
        ins.Parameters.AddWithValue("$now", now);
        ins.ExecuteNonQuery();
    }

    using (var welcome = db.CreateCommand())
    {
        welcome.CommandText = """
            INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
            VALUES ($tid, 'NestAI', $msg, 'Karşılama', 1.0, $now)
            """;
        welcome.Parameters.AddWithValue("$tid", ticketId);
        string greeting;
        using (var gdb = new StoreDb(ManavDbPath(), dbPath))
            greeting = JsonSerializer.SerializeToElement(SiteConnectApi.WidgetSettings(gdb, st.Value.StoreId)).GetProperty("greeting").GetString() ?? "";
        welcome.Parameters.AddWithValue("$msg", greeting != "" ? greeting : $"Merhaba! {st.Value.StoreName} destek asistanıyım. {topicLine}");
        welcome.Parameters.AddWithValue("$now", now);
        welcome.ExecuteNonQuery();
    }

    bool carried = false;
    if (customerCheck is { Ok: true })
    {
        using var linkDb = new StoreDb(ManavDbPath(), dbPath);
        WooCustomerAuth.Bind(linkDb, st.Value.StoreId, ticketId, customerCheck.CustomerId, customerCheck.EmailHash, DateTimeOffset.UtcNow);
        AuditLog.Write(linkDb, st.Value.StoreId, "customer", "woo:" + customerCheck.CustomerId, "bind_customer", "ticket:" + ticketId, "ok");
    }
    else if (customerCheck == null && StrProp(body, "continueFrom").Trim() is { Length: >= 16 } previous)
    {
        // "Yeni" düğmesi: imzalı anahtar tek kullanımlık; giriş yapmış müşterinin yeni görüşmesi önceki görüşmenin bağını (süresi uzamadan) devralır.
        using var linkDb = new StoreDb(ManavDbPath(), dbPath);
        if (WooCustomerAuth.CarryOver(linkDb, st.Value.StoreId, previous, ticketId, DateTimeOffset.UtcNow) is { } carriedId)
        {
            carried = true;
            AuditLog.Write(linkDb, st.Value.StoreId, "customer", "woo:" + carriedId, "bind_customer", "ticket:" + ticketId, "ok", "yeni görüşme, önceki bağ devralındı");
        }
    }
    return Results.Ok(new { ticketId, state = "AI", customer = customerCheck is { Ok: true } || carried,
        customerError = customerCheck is { Ok: false } ? "Müşteri doğrulaması geçersiz veya süresi dolmuş; görüşme misafir olarak başladı." : null });
});

var WidgetAnswerability = new Lazy<AnswerabilityModel?>(() => AnswerabilityModel.TryLoad(projectRoot, out _));
// Canlı görüşme (SSE): görüşme değişince widget'a "changed" olayı gider, widget sohbeti /api/widget/chat ile yeniden çeker.
// Olay mesaj içeriği taşımaz; erişim kuralları /api/widget/chat ile aynıdır (geçerli anahtar + bu mağazanın görüşmesi).
app.MapGet("/api/widget/events", (string? key, string? ticketId, CancellationToken ct) =>
{
    key = (key ?? "").Trim(); ticketId = (ticketId ?? "").Trim();
    if (key == "" || ticketId == "") return Results.BadRequest(new { detail = "Anahtar ve görüşme gerekli." });
    using (var commerceDb = new StoreDb(ManavDbPath(), dbPath))
    {
        commerceDb.Initialize();
        if (commerceDb.Number("SELECT count(*) FROM customer_tickets WHERE ticket=$p0", ticketId) > 0)
            return Results.Json(new { detail = "Bu görüşme için müşteri oturumu gereklidir." }, statusCode: 403);
    }
    using var db = OpenDb();
    var st = GetStoreByKey(db, key);
    if (st == null) return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });
    using (var chk = db.CreateCommand())
    {
        chk.CommandText = "SELECT count(*) FROM tickets WHERE id=$id AND store_id=$s";
        chk.Parameters.AddWithValue("$id", ticketId);
        chk.Parameters.AddWithValue("$s", st.Value.StoreId);
        if (Convert.ToInt64(chk.ExecuteScalar()) == 0) return Results.NotFound(new { detail = "Destek oturumu bulunamadı." });
    }
    return TypedResults.ServerSentEvents(TicketEvents.Stream(st.Value.StoreId, ticketId, ct));
});

app.MapPost("/api/widget/chat", async (JsonElement body, CancellationToken ct) =>
{
    string key = StrProp(body, "key").Trim();
    if (string.IsNullOrEmpty(key)) key = StrProp(body, "widgetKey").Trim();
    string ticketId = StrProp(body, "ticketId").Trim();

    if (!string.IsNullOrEmpty(ticketId))
    {
        using var commerceDb = new StoreDb(ManavDbPath(), dbPath);
        commerceDb.Initialize();
        if (commerceDb.Number("SELECT count(*) FROM customer_tickets WHERE ticket=$p0", ticketId) > 0)
            return Results.Json(new { detail = "Bu görüşme için müşteri oturumu gereklidir." }, statusCode: 403);
    }

    string message = StrProp(body, "message").Trim();
    string customerName = StrProp(body, "customerName").Trim();

    using var db = OpenDb();
    var st = GetStoreByKey(db, key);
    if (st == null)
        return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });

    if (string.IsNullOrEmpty(ticketId))
        return Results.BadRequest(new { detail = "Geçerli bir destek oturumu (ticketId) gerekli." });

    string state = "";
    string escalationReason = "";
    int? rating = null;
    string? widgetAction = null;
    string? smartAnswer = null;
    List<ShopAssistant.ProductCard>? widgetProducts = null;

    using (var tcmd = db.CreateCommand())
    {
        tcmd.CommandText = "SELECT state, escalation_reason, rating FROM tickets WHERE id=$id AND store_id=$s";
        tcmd.Parameters.AddWithValue("$id", ticketId);
        tcmd.Parameters.AddWithValue("$s", st.Value.StoreId);
        using var r = tcmd.ExecuteReader();
        if (!r.Read())
            return Results.NotFound(new { detail = "Destek oturumu bulunamadı." });
        state = r.GetString(0);
        escalationReason = r.GetString(1);
        rating = r.IsDBNull(2) ? null : r.GetInt32(2);
    }

    string now = NowStr();
    if (!string.IsNullOrEmpty(customerName))
    {
        using var upName = db.CreateCommand();
        upName.CommandText = "UPDATE tickets SET customer_name=$c WHERE id=$id AND store_id=$s";
        upName.Parameters.AddWithValue("$c", customerName);
        upName.Parameters.AddWithValue("$id", ticketId);
        upName.Parameters.AddWithValue("$s", st.Value.StoreId);
        upName.ExecuteNonQuery();
    }

    void AddMsg(string sender, string text, string category = "", double? conf = null)
    {
        using var m = db.CreateCommand();
        m.CommandText = """
            INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
            VALUES ($tid, $sender, $msg, $cat, $conf, $now)
            """;
        m.Parameters.AddWithValue("$tid", ticketId);
        m.Parameters.AddWithValue("$sender", sender);
        m.Parameters.AddWithValue("$msg", text);
        m.Parameters.AddWithValue("$cat", category);
        m.Parameters.AddWithValue("$conf", (object?)conf ?? DBNull.Value);
        m.Parameters.AddWithValue("$now", now);
        m.ExecuteNonQuery();
    }

    // 1. Clicked a store FAQ chip directly
    if (body.TryGetProperty("faqId", out var faqEl) && faqEl.ValueKind == JsonValueKind.Number)
    {
        if (state is "COZULDU" or "KAPATILDI")
            return Results.Conflict(new { detail = "Bu görüşme kapatılmıştır. Yeni görüşme başlatabilirsiniz." });

        long faqId = faqEl.GetInt64();
        var faq = LoadStoreFaqs(db, st.Value.StoreId).FirstOrDefault(f => f.Id == faqId);
        if (faq != null)
        {
            AddMsg("Müşteri", faq.Question, "Sık Sorulan Soru");
            AddMsg("NestAI", faq.Answer, "En Çok Sorulan Sorular", 1.0);
            using var up = db.CreateCommand();
            up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
            up.Parameters.AddWithValue("$u", now);
            up.Parameters.AddWithValue("$id", ticketId);
            up.ExecuteNonQuery();
        }
    }
    // 2. Serbest metin: temsilci aktarımı için müşterinin açık onayı gerekir.
    else if (!string.IsNullOrEmpty(message))
    {
        if (state is "COZULDU" or "KAPATILDI")
            return Results.Conflict(new { detail = "Bu görüşme sonlandırıldı. Yeni görüşme başlatın." });

        string cleanMsg = message[..Math.Min(message.Length, 2000)];
        AddMsg("Müşteri", cleanMsg);

        if (state == "AI")
        {
            string folded = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(cleanMsg));
            string pendingReason = "";
            double pendingConfidence = 0;
            using (var pending = db.CreateCommand())
            {
                pending.CommandText = "SELECT reason,confidence FROM widget_handoff_pending WHERE ticket_id=$id AND store_id=$s";
                pending.Parameters.AddWithValue("$id", ticketId);
                pending.Parameters.AddWithValue("$s", st.Value.StoreId);
                using var pendingRow = pending.ExecuteReader();
                if (pendingRow.Read()) { pendingReason = pendingRow.GetString(0); pendingConfidence = pendingRow.GetDouble(1); }
            }
            bool acceptedHandoff = pendingReason != "" && folded is ("evet" or "onayliyorum" or "onayla" or "tamam");
            bool declinedHandoff = pendingReason != "" && folded is ("hayir" or "istemiyorum" or "vazgectim" or "gerek yok");
            if (pendingReason != "")
            {
                // Evet/hayır dışında yeni bir soru gelirse teklif düşer ve soru normal akışta cevaplanır;
                // aynı teklifi tekrarlamak müşteriyi kilitliyordu.
                if (!acceptedHandoff && !declinedHandoff) pendingReason = "";
                using var clearPending = db.CreateCommand();
                clearPending.CommandText = "DELETE FROM widget_handoff_pending WHERE ticket_id=$id AND store_id=$s";
                clearPending.Parameters.AddWithValue("$id", ticketId);
                clearPending.Parameters.AddWithValue("$s", st.Value.StoreId);
                clearPending.ExecuteNonQuery();
            }
            bool humanRequested = folded.Contains("temsilci") || folded.Contains("canli destek") || folded.Contains("insanla gorus");
            // Selamlama, "neler yapabilirsin", teşekkür, sepet içeriği ve para/injection talepleri: sabit, kaynaksız cevap (hiçbir araç çalışmaz).
            string? quick = humanRequested || pendingReason != "" ? null : WidgetSmallTalk.Reply(cleanMsg);
            string? productMiss = null;
            // Prompt 10: WooCommerce mağazasında sipariş/iade sorusu. Müşteri kimliği yalnızca bağlı imzalı anahtardan gelir;
            // misafir ve catalog_only mağazada kişisel araç çalışmaz. Bağlayıcı yanıt vermezse uydurulmaz, aktarım önerilir.
            // Selamlama ve teşekkür mesajlarına doğrudan yanıt ver; bilgi tabanına/temsilciye düşürme.
            var msgWords = folded.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool isGreeting = msgWords.Length <= 4 && System.Text.RegularExpressions.Regex.IsMatch(folded, @"^(merhaba|selam\w*|iyi gunler|gunaydin|iyi aksamlar|hey|slm)\b");
            bool isThanks = msgWords.Length <= 5 && System.Text.RegularExpressions.Regex.IsMatch(folded, @"\b(tesekkur\w*|sagol\w*|eyvallah)\b");
            // Sipariş oluşturma ("yeni sipariş", "2 kilo elma"): ürün arama/sepet kartına yönlendir.
            bool wantsNewOrder = !humanRequested && pendingReason == ""
                && (ShopAssistant.LooksLikeProductQuestion(cleanMsg)
                    || ConversationAgent.HasWord(folded, "siparis") && ConversationAgent.HasWord(folded, "yeni", "olustur", "vermek", "baslat"));

            var widgetResolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
            // WooCommerce widget sohbetini Manavınız ile aynı ConversationAgent beyni üzerinden çalıştır.
            WooAgentTurn? wooAgentTurn = null;
            // Sabit cevaplı mesajlar (selamlama, para/talimat isteği…) ConversationAgent'a ve dil modeline hiç gitmez.
            if (pendingReason == "" && quick == null && widgetResolver.GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
            {
                try
                {
                    if (widgetResolver.Resolve(st.Value.StoreId) is WooCommerceConnector agentWoo)
                    {
                        using var agentDb = new StoreDb(ManavDbPath(), dbPath);
                        long agentUid = WooCustomerAuth.BoundCustomer(agentDb, st.Value.StoreId, ticketId, DateTimeOffset.UtcNow) ?? 0;
                        var widgetAgent = new ConversationAgent(() => new StoreDb(ManavDbPath(), dbPath), llmProvider);
                        wooAgentTurn = await widgetAgent.HandleWooCommerceAsync(
                            agentDb, st.Value.StoreId, ticketId, agentUid, cleanMsg, agentWoo, projectRoot, st.Value.StoreName, ct);
                        if (wooAgentTurn.Handled && wooAgentTurn.Products != null)
                            widgetProducts = wooAgentTurn.Products;
                    }
                }
                catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
            }
            AssistantReply? orderReply = null;
            if (wooAgentTurn is not { Handled: true } && !humanRequested && !isGreeting && !isThanks && pendingReason == "" && quick == null && widgetResolver.GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
            {
                using var toolDb = new StoreDb(ManavDbPath(), dbPath);
                IStoreConnector? wooConnector = null;
                try { wooConnector = widgetResolver.Resolve(st.Value.StoreId); } catch (StoreError) { }
                orderReply = wooConnector == null ? null : await CustomerOrderAssistant.TryHandleAsync(toolDb, st.Value.StoreId, ticketId, cleanMsg,
                    widgetIntentModel, wooConnector, widgetResolver.GetActionLevel(st.Value.StoreId), DateTimeOffset.UtcNow, ct);
            }
            // Anonim widget yalnızca mağazanın canlı, salt okuma kataloğunu sorgular.
            // Prompt 06: anlamsal ürün arama (BM25 + e5), canlı fiyat/stok ve "Sepete ekle" belirteçleri. Politika sözcüğü içeren soru ürün aramasına gitmez.
            // Kısa, kural sözcüğü içermeyen mesaj ("domates", "2 kilo domates") de ürün aramasına gider; sonuç boşsa kural cevabına düşülür.
            if (wooAgentTurn is not { Handled: true } && !humanRequested && !isGreeting && !isThanks && pendingReason == "" && orderReply == null && quick == null && (wantsNewOrder || ShopAssistant.MaybeProductName(cleanMsg))
                && widgetResolver.GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
            {
                try
                {
                    if (widgetResolver.Resolve(st.Value.StoreId) is WooCommerceConnector shopWoo)
                    {
                        using var shopDb = new StoreDb(ManavDbPath(), dbPath);
                        var smart = ShopAssistant.LooksLikeFreshnessQuestion(cleanMsg)
                            ? await ShopAssistant.FreshnessAsync(shopDb, db, st.Value.StoreId, ticketId, cleanMsg, shopWoo, projectRoot, WidgetAnswerability.Value, ct)
                            : await ShopAssistant.SearchAsync(shopDb, st.Value.StoreId, ticketId, cleanMsg, shopWoo, projectRoot, ct);
                        if (smart is { Miss: true }) productMiss = ShopAssistant.LooksLikeProductQuestion(cleanMsg) ? smart.Text : null;   // yalnız ürün adına benzeyen kısa mesajda "bulamadım" denmez; kural yolu sürer
                        else if (smart != null)
                        {
                            smartAnswer = smart.Text; widgetProducts = smart.Products;
                            // Tazelik bilgisi mağaza sayfalarında yoksa aktarım teklifi (evet/hayır) bekler; "taze" iddiası kurulmaz.
                            if (smart.OfferHandoff)
                            {
                                using var offer = db.CreateCommand();
                                offer.CommandText = "INSERT INTO widget_handoff_pending(ticket_id,store_id,reason,confidence) VALUES($id,$s,$r,$c) ON CONFLICT(ticket_id) DO UPDATE SET reason=excluded.reason,confidence=excluded.confidence";
                                offer.Parameters.AddWithValue("$id", ticketId); offer.Parameters.AddWithValue("$s", st.Value.StoreId);
                                offer.Parameters.AddWithValue("$r", "Tazelik bilgisi mağaza sayfalarında yok"); offer.Parameters.AddWithValue("$c", 0.5);
                                offer.ExecuteNonQuery();
                            }
                        }
                    }
                }
                catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
            }
            string? catalogAnswer = smartAnswer ?? (humanRequested || pendingReason != "" || orderReply != null || quick != null || productMiss != null || ShopAssistant.LooksLikePolicyQuestion(cleanMsg) ? null : await AnonymousCatalogService.TryAnswerAsync(
                st.Value.StoreId, cleanMsg, widgetResolver, ct));
            if (orderReply?.Tool == "return_form") widgetAction = "return_form";
            // Prompt 05: mağaza site sayfalarını öğrendiyse politika sorusu ortak cevaplayıcıdan (PDF + site, hibrit arama,
            // cevaplanabilirlik, sadakat, çelişki ve talimat denetimi). Cevap yoksa eski akış aynen sürer.
            PolicyPrediction? sitePred = null;
            if (wooAgentTurn is not { Handled: true } && !humanRequested && !isGreeting && !isThanks && pendingReason == "" && orderReply == null && catalogAnswer == null && quick == null)
            {
                using var kbDb = new StoreDb(ManavDbPath(), dbPath);
                if (SiteKnowledge.HasContent(kbDb, st.Value.StoreId))
                {
                    var res = PolicyAnswerer.Answer(kbDb, db, st.Value.StoreId, 0, cleanMsg, projectRoot, WidgetAnswerability.Value, KnowledgeService.ModeFromEnv(), []);
                    if (res.Reply is { Escalate: false } ok)
                    {
                        // NestLM (HELPNEST_LLM_MODE içinde rephrase): yalnızca kaynak cümleden oluşan cevap doğallaştırılır; Rephraser.Check
                        // yeni sayı/olgu ya da ters anlam bulursa özgün cümle kalır. Bu yolda NestLM işlem aracı (sipariş/iade/iptal) seçmez.
                        string okText = ok.Text;
                        if (LlmSettings.FromEnv().HasFlag(LlmMode.Rephrase) && ok.Kind == "policy_question" && ok.Sources.Count > 0 && !okText.Contains('\n') && !Rephraser.ScopeSensitive(okText)
                            && okText == string.Join(' ', ok.Sources.Select(s => s.Quote)))
                            okText = await Rephraser.ApplyAsync(llmProvider, okText, cleanMsg, ct);
                        // Şikâyet sorusu ("ürün ezik gelirse"): kural cevabına fotoğraflı iade için giriş bağlantısı ya da iade yolu eklenir (yalnızca metin).
                        string? returnHint = CustomerOrderAssistant.ReturnHint(kbDb, st.Value.StoreId, ticketId, cleanMsg, DateTimeOffset.UtcNow);
                        sitePred = new PolicyPrediction(false, "", PolicyAnswerer.SourceLabel(ok), returnHint == null ? okText : okText + " " + returnHint, res.Kb?.Probability ?? 1.0);
                    }
                    else if (res.Reply is { Escalate: true } esc && (esc.EscalationReason.StartsWith("Çelişki", StringComparison.Ordinal) || esc.EscalationReason.StartsWith("Güvenlik", StringComparison.Ordinal)))
                        sitePred = new PolicyPrediction(true, esc.EscalationReason, "Temsilci", esc.Text, 1.0);
                }
            }
            PolicyPrediction PdfOrMiss()
            {
                var pdf = PdfKnowledgeService.AnswerFromStoreKnowledge(db, st.Value.StoreId, st.Value.StoreName, GetOrLoadStoreModel(db, st.Value.StoreId, st.Value.StoreName), cleanMsg);
                // Ürün araması boş döndüyse ve belgelerde de cevap yoksa "bulamadım" cevabı verilir (temsilci teklifi yerine).
                return pdf.Escalate && productMiss != null ? new PolicyPrediction(false, "", "Canlı Ürün Kataloğu", productMiss, 1.0) : pdf;
            }
            var pred = quick != null ? new PolicyPrediction(false, "", "NestAI", quick, 1.0)
                : wooAgentTurn is { Handled: true }
                ? new PolicyPrediction(wooAgentTurn.Escalate, wooAgentTurn.EscalationReason ?? "", wooAgentTurn.Category, wooAgentTurn.Answer, 1.0)
                : sitePred != null ? sitePred : orderReply != null
                ? new PolicyPrediction(orderReply.Escalate, orderReply.Reason, orderReply.Category, orderReply.Answer, 1.0)
                : acceptedHandoff
                ? new PolicyPrediction(true, pendingReason, "Temsilci", "", pendingConfidence)
                : declinedHandoff
                    ? new PolicyPrediction(false, "", "Temsilci", "Aktarımı iptal ettim. Buradan yardımcı olmaya devam edebilirim.", 1.0)
                : pendingReason != ""
                    ? new PolicyPrediction(false, "", "Temsilci", "Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır yazabilirsiniz.", 1.0)
                : isGreeting
                    ? new PolicyPrediction(false, "", "Karşılama", $"Merhaba! {st.Value.StoreName} destek asistanıyım. Ürün arama, sepete ekleme, sipariş durumu, iade ve kargo konularında yardımcı olabilirim.", 1.0)
                : isThanks
                    ? new PolicyPrediction(false, "", "Karşılama", "Rica ederim. Başka bir sorunuz olursa buradayım.", 1.0)
                : humanRequested
                ? new PolicyPrediction(true, "Müşteri açıkça insan desteği istedi", "Temsilci", "", 1.0)
                : catalogAnswer != null
                    ? new PolicyPrediction(false, "", "Canlı Ürün Kataloğu", catalogAnswer, 1.0)
                : PdfOrMiss();

            // Katı korumalar nedeniyle temsilciye düşecek mesajları önce NestLM + ConversationAgent akışıyla yanıtlamayı dene.
            // Kural/destek sorusunda (gizlilik, fatura, iletişim…) ürün listesi gösterilmez; yalnızca kural sinyali olmayan mesajda ürün araması denenir.
            if (pred.Escalate && !acceptedHandoff && !humanRequested && orderReply == null && quick == null && !ShopAssistant.LooksLikePolicyQuestion(cleanMsg))
            {
                if (widgetResolver.Resolve(st.Value.StoreId) is WooCommerceConnector fallbackWoo)
                {
                    try
                    {
                        using var shopDb = new StoreDb(ManavDbPath(), dbPath);
                        var smart = await ShopAssistant.SearchAsync(shopDb, st.Value.StoreId, ticketId, cleanMsg, fallbackWoo, projectRoot, ct);
                        if (smart != null && smart.Products.Count > 0)
                        {
                            widgetProducts = smart.Products;
                            pred = new PolicyPrediction(false, "", "Canlı Ürün Kataloğu", smart.Text, 0.9);
                        }
                    }
                    catch { }
                }
            }
            // Serbest NestLM cevabı yalnızca dil modeli kademesi açıkken (HELPNEST_LLM_MODE içinde cascade), mağaza belgesinden en az bir parça bulunduysa
            // ve cevap sadakat (kaynakta olmayan sayı/tutar/süre yok), talimat ve bağlantı denetiminden geçerse kullanılır; aksi hâlde temsilci teklifi kalır.
            if (pred.Escalate && !acceptedHandoff && !humanRequested && orderReply == null && LlmSettings.FromEnv().HasFlag(LlmMode.Cascade))
            {
                var chunkRows = PdfKnowledgeService.SearchChunks(db, st.Value.StoreId, cleanMsg, topK: 3).ToList();
                var chunks = chunkRows
                    .Select(c => $"[{c.SectionTitle}] {c.ChunkText}")
                    .ToArray();
                string context = chunks.Length > 0 ? string.Join("\n", chunks) : "Mağaza adı: " + st.Value.StoreName;
                string sys = $"Sen {st.Value.StoreName} mağazasının Türkçe müşteri destek asistanı NestAI'sın. " +
                             "Müşteriye nazik, kısa ve net Türkçe yanıt ver. Verilen mağaza bilgilerini kullan; sipariş/iade işlemi gerekiyorsa hesabına giriş yapmasını veya ilgili ifadeyi yazmasını söyle.";
                var llmReply = await llmProvider.CompleteAsync(sys, $"Mağaza bilgisi:\n{context}\n\nMüşteri mesajı: {cleanMsg}", [], ct);
                string free = llmReply?.Content?.Trim() ?? "";
                if (chunks.Length > 0 && free.Length is > 0 and <= 600 && !free.Contains("http", StringComparison.OrdinalIgnoreCase) && !SiteKnowledge.LooksLikeInstruction(free)
                    && Faithfulness.Check(free, chunkRows.Select(c => c.ChunkText), null, out _) && Rephraser.Grounded(free, chunkRows.Select(c => c.ChunkText)))
                    pred = new PolicyPrediction(false, "", "NestLM (mağaza belgelerinden)", free, 0.85);
            }

            if (pred.Escalate && !acceptedHandoff)
            {
                using var queue = db.CreateCommand();
                queue.CommandText = "INSERT INTO widget_handoff_pending(ticket_id,store_id,reason,confidence) VALUES($id,$s,$r,$c) ON CONFLICT(ticket_id) DO UPDATE SET reason=excluded.reason,confidence=excluded.confidence";
                queue.Parameters.AddWithValue("$id", ticketId);
                queue.Parameters.AddWithValue("$s", st.Value.StoreId);
                queue.Parameters.AddWithValue("$r", pred.Reason);
                queue.Parameters.AddWithValue("$c", pred.Confidence);
                queue.ExecuteNonQuery();
                pred = new PolicyPrediction(false, "", "Temsilci", (orderReply is { Escalate: true } ? orderReply.Answer + " " : humanRequested ? "Sizi bir müşteri temsilcisine bağlayabilirim. " : "Bu soruyu güvenle yanıtlayamadım. ")
                    + "Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır yazabilirsiniz.", 1.0);
            }

            if (!pred.Escalate)
            {
                AddMsg(
                    "NestAI",
                    $"{pred.Answer}\n(Kaynak: {pred.CategoryTitle} · Güven: %{Math.Round(pred.Confidence * 100)})",
                    pred.CategoryTitle,
                    pred.Confidence
                );
                using var up = db.CreateCommand();
                up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
                up.Parameters.AddWithValue("$u", now);
                up.Parameters.AddWithValue("$id", ticketId);
                up.ExecuteNonQuery();
            }
            else
            {
                state = "TEMSILCI";
                HelpNestMetrics.Handoff("widget");
                escalationReason = pred.Reason;
                int chunkCount = PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId);
                var recent = new List<string>();
                using (var history = db.CreateCommand())
                {
                    history.CommandText = "SELECT sender,message FROM ticket_messages WHERE ticket_id=$id ORDER BY id DESC LIMIT 8";
                    history.Parameters.AddWithValue("$id", ticketId);
                    using var rows = history.ExecuteReader();
                    while (rows.Read()) recent.Add($"{rows.GetString(0)}: {rows.GetString(1)}");
                }
                recent.Reverse();
                string contextSummary =
                    $"Kanal: Harici Widget ({st.Value.StoreName}) | PDF Bilgi Tabanı: {chunkCount} parça | " +
                    $"Güven Skoru: %{Math.Round(pred.Confidence * 100)} | Son Müşteri Sorusu: \"{cleanMsg}\" | " +
                    $"Otomatik Aktarım Nedeni: {pred.Reason} | Son konuşma: {string.Join(" | ", recent)[..Math.Min(1200, string.Join(" | ", recent).Length)]}";

                AddMsg(
                    "Sistem",
                    $"Onayınızla görüşmeniz müşteri temsilcisine aktarıldı ({pred.Reason}).",
                    "Otomatik Temsilci Aktarımı",
                    pred.Confidence
                );

                using var up = db.CreateCommand();
                up.CommandText = """
                    UPDATE tickets
                    SET state='TEMSILCI', escalation_reason=$r, context_summary=$cs, updated_at=$u
                    WHERE id=$id
                    """;
                up.Parameters.AddWithValue("$r", escalationReason);
                up.Parameters.AddWithValue("$cs", contextSummary);
                up.Parameters.AddWithValue("$u", now);
                up.Parameters.AddWithValue("$id", ticketId);
                up.ExecuteNonQuery();
            }
        }
        else
        {
            using var up = db.CreateCommand();
            up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
            up.Parameters.AddWithValue("$u", now);
            up.Parameters.AddWithValue("$id", ticketId);
            up.ExecuteNonQuery();
        }
    }

    // 3. Mark resolved by customer
    if (body.TryGetProperty("resolved", out var resEl) && resEl.ValueKind == JsonValueKind.True && state == "AI")
    {
        state = "COZULDU";
        AddMsg("Sistem", "Müşteri sorununun mağaza bilgi tabanı asistanı tarafından çözüldüğünü onayladı.", "Çözüldü");
        using var up = db.CreateCommand();
        up.CommandText = "UPDATE tickets SET state='COZULDU', updated_at=$u WHERE id=$id";
        up.Parameters.AddWithValue("$u", now);
        up.Parameters.AddWithValue("$id", ticketId);
        up.ExecuteNonQuery();
    }

    // 4. Rating (1..5)
    if (body.TryGetProperty("rating", out var rateEl) && rateEl.ValueKind == JsonValueKind.Number)
    {
        int rVal = rateEl.GetInt32();
        if (rVal is >= 1 and <= 5)
        {
            rating = rVal;
            using var up = db.CreateCommand();
            up.CommandText = "UPDATE tickets SET rating=$r WHERE id=$id";
            up.Parameters.AddWithValue("$r", rVal);
            up.Parameters.AddWithValue("$id", ticketId);
            up.ExecuteNonQuery();
        }
    }

    // Müşteri bir şey yaptıysa (mesaj, SSS, çözüldü, puan) panel anında haberdar olur; boş yoklama olay üretmez.
    if (!string.IsNullOrEmpty(message) || body.TryGetProperty("faqId", out _) || body.TryGetProperty("resolved", out _) || body.TryGetProperty("rating", out _))
        TicketEvents.Publish(st.Value.StoreId, ticketId);

    var allMessages = new List<object>();
    using (var mcmd = db.CreateCommand())
    {
        mcmd.CommandText = """
            SELECT sender, message, category, confidence, created_at
            FROM ticket_messages
            WHERE ticket_id=$tid
            ORDER BY id
            """;
        mcmd.Parameters.AddWithValue("$tid", ticketId);
        using var mr = mcmd.ExecuteReader();
        while (mr.Read())
        {
            allMessages.Add(new
            {
                sender = mr.GetString(0),
                message = mr.GetString(1),
                category = mr.GetString(2),
                confidence = mr.IsDBNull(3) ? (double?)null : mr.GetDouble(3),
                createdAt = mr.GetString(4)
            });
        }
    }

    return Results.Ok(new
    {
        ticketId,
        state,
        rating,
        escalationReason,
        action = widgetAction,
        products = widgetProducts?.Select(p => new { id = p.Id, name = p.Name, priceKurus = p.PriceKurus, inStock = p.InStock, quantity = p.Quantity, token = p.Token }),
        messages = allMessages
    });
});

// Standalone embeddable script
app.MapGet("/widget.js", (HttpRequest req) =>
{
    string key = req.Query["key"].ToString().Trim();
    string host = $"{req.Scheme}://{req.Host}";
    // Eklenti seti Prompt 02: mağazanın widget görünümü (konum ve renk). Anahtar geçersizse varsayılan görünüm.
    string side = "right", color = "#2f6f4f";
    using (var wdb = new StoreDb(ManavDbPath(), dbPath))
    {
        long wStore = wdb.Number("SELECT coalesce((SELECT id FROM hn.stores WHERE widget_key=$p0),0)", key);
        if (wStore > 0 && SiteConnectApi.WidgetSettings(wdb, wStore) is { } ws)
        {
            var wj = JsonSerializer.SerializeToElement(ws);
            side = wj.GetProperty("position").GetString() == "left" ? "left" : "right";
            color = wj.GetProperty("color").GetString() ?? color;
        }
    }
    string js = $$"""
    (() => {
      const KEY = {{JsonSerializer.Serialize(key)}};
      const HOST = {{JsonSerializer.Serialize(host)}};
      if (!KEY) { console.warn("HelpNest: Widget API anahtarı eksik."); return; }
      const btn = document.createElement("button");
      btn.textContent = "Destek";
      btn.setAttribute("aria-label", "Destek sohbetini aç");
      Object.assign(btn.style, {position:"fixed",{{side}}:"20px",bottom:"20px",zIndex:9999,padding:"11px 18px",borderRadius:"999px",border:"0",background:{{JsonSerializer.Serialize(color)}},color:"#fff",fontWeight:"600",font:"600 15px system-ui,sans-serif",cursor:"pointer",boxShadow:"0 6px 18px rgba(0,0,0,.18)"});
      const box = document.createElement("iframe");
      // Prompt 10: WordPress eklentisi oturum açmış müşteri için sunucuda imzalı, ≤ 10 dk geçerli anahtar yazar (window.HelpNestCustomer.token).
      const CT = (window.HelpNestCustomer && typeof window.HelpNestCustomer.token === "string") ? window.HelpNestCustomer.token : "";
      // Sohbet çerçevesi ilk tıklamada yüklenir: sayfa açılışını yavaşlatmaz.
      // Prompt 06: sayfanın kökeni, sepete ekleme mesajının hedef kökeni olarak çerçeveye verilir (postMessage).
      const SRC = `${HOST}/embed.html?key=${encodeURIComponent(KEY)}&po=${encodeURIComponent(location.origin)}` + (CT ? `#ct=${encodeURIComponent(CT)}` : "");
      Object.assign(box.style, {position:"fixed",bottom:"76px",border:"1px solid #cbd5e1",borderRadius:"18px",zIndex:9999,display:"none",background:"#fff",boxShadow:"0 20px 45px rgba(0,0,0,.2)",boxSizing:"border-box"});
      // Dar ekranda (≤ 480 px) pencere iki kenardan 8 px boşlukla tam genişlik ve ekran yüksekliğine sığar; geniş ekranda 380 × 540 px.
      const SIDE = {{JsonSerializer.Serialize(side)}};
      const place = () => {
        const h = `min(540px, ${Math.max(320, window.innerHeight - 92)}px)`;
        if (window.innerWidth <= 480) Object.assign(box.style, {left:"8px",right:"auto",width:`${window.innerWidth - 16}px`,height:h});   // iframe "auto" genişlikte 300 px kalır, bu yüzden açık genişlik
        else Object.assign(box.style, {left:SIDE === "left" ? "20px" : "auto",right:SIDE === "right" ? "20px" : "auto",width:"380px",height:h});
      };
      place(); window.addEventListener("resize", place);
      btn.onclick = () => { if (!box.src) box.src = SRC; box.style.display = box.style.display === "none" ? "block" : "none"; };
      document.body.append(btn, box);
    })();
    """;
    return Results.Content(js, "application/javascript; charset=utf-8");
});

// ================= PDF POLICY KNOWLEDGE BASE ENDPOINTS =================
app.MapGet("/api/policies/sample-pdf", (string? store) =>
{
    string label = string.IsNullOrWhiteSpace(store) ? "Örnek Mağaza" : store.Trim();
    byte[] bytes = PdfKnowledgeService.BuildSamplePolicyPdf(label);
    return Results.File(bytes, "application/pdf", "ornek_magaza_politikalari.pdf");
});

app.MapGet("/api/policies/documents", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();
    return Results.Ok(new
    {
        chunkCount = PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId),
        documents = PdfKnowledgeService.ListStoreDocuments(db, st.Value.StoreId)
    });
});

app.MapPost("/api/policies/pdf", async (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    var form = await req.ReadFormAsync();
    var file = form.Files.GetFile("file") ?? form.Files.GetFile("policyPdf");
    if (file == null || file.Length == 0 || file.Length > 10 * 1024 * 1024)
        throw new StoreError(400, "En fazla 10 MB boyutunda geçerli bir PDF yükleyin.");

    bool replaceExisting = string.Equals(form["replace"].ToString(), "true", StringComparison.OrdinalIgnoreCase);

    using var buffer = new MemoryStream();
    await file.CopyToAsync(buffer);
    var indexed = PdfKnowledgeService.IndexPdfForStore(
        db,
        st.Value.StoreId,
        file.FileName,
        buffer.ToArray(),
        NowStr(),
        replaceExistingStoreKnowledge: replaceExisting
    );

    // İlk PDF işlendiğinde entegrasyon anahtarını etkinleştir; kayıt aşamasında bağlantı kurulamaz.
    using (var activate = db.CreateCommand())
    {
        activate.CommandText = "UPDATE stores SET widget_key=$key WHERE id=$id AND widget_key LIKE 'PENDING-%'";
        activate.Parameters.AddWithValue("$key", GenerateWidgetKey());
        activate.Parameters.AddWithValue("$id", st.Value.StoreId);
        activate.ExecuteNonQuery();
    }

    long proposalId = await PolicyRuleProposalService.CreateAsync(db, st.Value.StoreId, indexed, llmProvider, req.HttpContext.RequestAborted);
    var trained = TrainAndPersistStoreModel(db, st.Value.StoreId, st.Value.StoreName);

    return Results.Ok(new
    {
        ok = true,
        documentId = indexed.DocumentId,
        fileName = indexed.FileName,
        pageCount = indexed.PageCount,
        chunkCount = indexed.ChunkCount,
        characters = indexed.TotalCharacters,
        extractedRules = indexed.ExtractedRules,
        proposalId,
        trainAccuracy = trained.TrainAccuracy,
        detail = $"PDF ayrıştırıldı ({indexed.PageCount} sayfa, {indexed.ChunkCount} bilgi parçası) ve mağaza vektör bilgi tabanına aktarıldı."
    });
}).DisableAntiforgery();

app.MapGet("/api/policies/proposals", (HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var store = GetStoreByOwner(db, auth.Value.UserId);
    return store == null ? Results.NotFound() : Results.Ok(PolicyRuleProposalService.List(db, store.Value.StoreId));
});

app.MapPost("/api/policies/proposals/{id:long}/approve", (long id, JsonElement body, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var store = GetStoreByOwner(db, auth.Value.UserId);
    if (store == null) return Results.NotFound();
    var proposal = PolicyRuleProposalService.Get(db, store.Value.StoreId, id);
    if (proposal == null) return Results.NotFound();
    if (proposal.Value.Status != "PENDING") return Results.Conflict(new { detail = "Kural önerisi artık beklemede değil." });
    bool acceptConflicts = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("acceptConflicts", out var flag) && flag.ValueKind == JsonValueKind.True;
    if (proposal.Value.Uncertainty.Contains("çelişen", StringComparison.OrdinalIgnoreCase) && !acceptConflicts)
        return Results.Conflict(new { detail = "Çelişen kuralları inceleyin; kabul ediyorsanız acceptConflicts=true gönderin." });
    var rules = proposal.Value.Rules;
    // LLM güven eşiği kalibre edilmeden parasal iade kararına bağlanmaz.
    ApplyExtractedRulesToCommercePolicy(store.Value.StoreId,
        new ExtractedCommerceRules(rules.ReturnDays, rules.FreeShippingKurus, rules.ShippingKurus, null, rules.ReturnsEnabled));
    PolicyRuleProposalService.SetStatus(db, store.Value.StoreId, id, "PENDING", "APPROVED");
    return Results.Ok(new { ok = true, proposalId = id, status = "APPROVED", confidenceThresholdApplied = false });
});

app.MapPost("/api/policies/proposals/{id:long}/reject", (long id, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();
    using var db = OpenDb();
    var store = GetStoreByOwner(db, auth.Value.UserId);
    if (store == null) return Results.NotFound();
    PolicyRuleProposalService.SetStatus(db, store.Value.StoreId, id, "PENDING", "REJECTED");
    return Results.Ok(new { ok = true, proposalId = id, status = "REJECTED" });
});

// ================= LOCAL E-COMMERCE STOREFRONT & COMMERCE TOOLS API =================
StoreApi.Map(app, projectRoot, dbPath, req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    return GetStoreByOwner(db, auth.Value.UserId)?.StoreId;
}, llmProvider: llmProvider);

// Eklenti seti Prompt 02: WordPress eklentisiyle tek tıkla bağlanma, imzalı site istekleri, vekil, SSO.
SecretBox.ConfigureFromEnvironment(app.Environment.IsDevelopment(), Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
InsightsApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), projectRoot, req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
}, store =>
{
    var resolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
    try { return resolver.GetConnectionInfo(store).ConnectorType == "woocommerce" ? resolver.Resolve(store) : null; } catch (StoreError) { return null; }
});
RecommendApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), projectRoot, Path.GetDirectoryName(Path.GetFullPath(ManavDbPath()))!, req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
}, store =>
{
    var resolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
    try { return resolver.GetConnectionInfo(store).ConnectorType == "woocommerce" ? resolver.Resolve(store) : null; } catch (StoreError) { return null; }
});
SiteKnowledgeApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, projectRoot, app.Environment.IsDevelopment(), req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
});
SiteConnectApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
});
// Eklenti seti Prompt 03: WooCommerce fotoğraflı iade (öneri modeli, sahip kararı; para iadesi yok).
var wooVision = new Lazy<VisionService>(() => new VisionService(projectRoot));
WooReturnsApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ManavDbPath()))!, "uploads"), req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    return st == null ? null : (auth.Value.UserId, st.Value.StoreId);
}, () => wooVision.Value, req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    return Identity.MembershipOf(db, auth.Value.UserId)?.Role;
});
app.MapGet("/baglan/woocommerce", () => Results.File(Path.Combine(app.Environment.WebRootPath, "baglan.html"), "text/html; charset=utf-8"));
// SSO: eklentinin aldığı 60 saniyelik tek kullanımlık belirteç bir kez panel oturumuna çevrilir.
app.MapPost("/api/auth/sso", (JsonElement body, HttpRequest req) =>
{
    long? userId;
    using (var sdb = new StoreDb(ManavDbPath(), dbPath)) userId = SiteConnect.ConsumeSso(sdb, StrProp(body, "token"), DateTimeOffset.UtcNow);
    if (userId == null) return Results.Json(new { detail = "Giriş bağlantısı geçersiz, kullanılmış veya süresi dolmuş." }, statusCode: 401);
    using var db = OpenDb();
    return Results.Ok(BuildUserSessionPayload(db, userId.Value, "sso"));
});

// Prompt 11: hazır olma denetimi ve ML kayma raporu.
OpsApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), projectRoot, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ManavDbPath()))!, "uploads"), req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    return GetStoreByOwner(db, auth.Value.UserId)?.StoreId;
});

// Prompt 10: WooCommerce müşteri bağlantısı, işlem seviyesi, denetim kaydı ve webhook.
WooCustomerApi.Map(app, () => new StoreDb(ManavDbPath(), dbPath), dbPath, req =>
{
    var auth = RequireAuth(req);
    if (auth == null) return null;
    using var db = OpenDb();
    return GetStoreByOwner(db, auth.Value.UserId)?.StoreId;
});

app.MapPost("/api/merchant/demo-session", (HttpRequest req) =>
{
    // Yerel demo kolaylığı yalnızca Development ortamında (baslat.bat ASPNETCORE_ENVIRONMENT=Development ayarlar).
    if (!app.Environment.IsDevelopment()) return Results.NotFound();
    int shopPort = int.TryParse(Environment.GetEnvironmentVariable("HELPNEST_SHOP_PORT"), out var configuredShopPort)
        ? configuredShopPort : 8000;
    string host = req.Host.Host;
    string origin = req.Headers.Origin.ToString();
    string fetchSite = req.Headers["Sec-Fetch-Site"].ToString();
    bool localHost = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1" || host == "[::1]";
    bool localClient = req.HttpContext.Connection.RemoteIpAddress is { } ip && System.Net.IPAddress.IsLoopback(ip);
    bool sameOrigin = origin.Length == 0 || origin.Equals($"{req.Scheme}://{req.Host}", StringComparison.OrdinalIgnoreCase);
    if (!localHost || !localClient || req.HttpContext.Connection.LocalPort != shopPort || !sameOrigin || fetchSite == "cross-site")
        return Results.StatusCode(403);

    string storeFile = Environment.GetEnvironmentVariable("MANAV_DB") ?? Path.Combine(projectRoot, "manav_v2.db");
    using var storeDb = new StoreDb(storeFile, dbPath);
    long storeId = storeDb.Number("SELECT CAST(deger AS INTEGER) FROM magaza_ayarlari WHERE anahtar='demo_store_id'");
    if (storeId == 0) storeId = CommerceTools.Store(storeDb);
    if (storeId == 0 && storeDb.Number("SELECT COUNT(*) FROM hn.stores") == 1)
        storeId = storeDb.Number("SELECT id FROM hn.stores LIMIT 1");
    if (storeId <= 0)
        return Results.Json(new { detail = "Yerel yönetim için tek bir HelpNest mağazası bağlı olmalı." }, statusCode: 409);
    long ownerId = storeDb.Number("SELECT owner_id FROM hn.stores WHERE id=$p0", storeId);
    using var db = OpenDb();
    return Results.Ok(BuildUserSessionPayload(db, ownerId, "local_demo"));
});

// İzolasyon test takımı için uç nokta listesi (yalnızca Development). Yeni uç nokta tests/isolation-endpoints.json'da yoksa test kırılır.
if (app.Environment.IsDevelopment())
    app.MapGet("/api/_endpoints", (Microsoft.AspNetCore.Routing.EndpointDataSource source) => Results.Ok(source.Endpoints
        .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
        .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => new { method = m, pattern = "/" + e.RoutePattern.RawText!.TrimStart('/') }))
        .Distinct().OrderBy(e => e.pattern).ThenBy(e => e.method)));
// Sunucu açılışında bağlı WooCommerce mağazalarının ürün kataloğunu arka planda önbelleğe al (ilk sohbet yanıtını hızlandırır).
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    try
    {
        var resolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
        using var db = new StoreDb(ManavDbPath(), dbPath);
        if (db.Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='store_connections'") == 0) return;
        foreach (var row in db.Rows("SELECT store_id FROM store_connections WHERE connector_type='woocommerce'"))
        {
            long sid = Convert.ToInt64(row["store_id"]);
            if (resolver.Resolve(sid) is WooCommerceConnector woo)
                await ShopAssistant.CatalogAsync(db, sid, woo, app.Lifetime.ApplicationStopping);
        }
    }
    catch { /* Ön ısıtma isteğe bağlıdır; mağaza kapalıysa ilk soruda denenir. */ }
}));

app.Run();
