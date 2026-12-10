using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelpNestApp;
using Microsoft.Data.Sqlite;

SQLitePCL.Batteries_V2.Init();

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
builder.Services.AddCors(opts =>
{
    opts.AddDefaultPolicy(p => p
        .AllowAnyOrigin()
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();
app.UseCors();
app.Use(async (context,next) =>
{
    try { await next(context); }
    catch (StoreError error) { context.Response.StatusCode=error.Status; await context.Response.WriteAsJsonAsync(new {detail=error.Message}); }
    catch (JsonException) { context.Response.StatusCode=400; await context.Response.WriteAsJsonAsync(new {detail="Geçersiz JSON verisi."}); }
});
app.Use(async (context,next) =>
{
    if(context.Request.Path=="/" && context.Connection.LocalPort==8000) { context.Response.ContentType="text/html; charset=utf-8"; await context.Response.SendFileAsync(Path.Combine(Directory.GetParent(resolvedHelpNestDir)!.FullName,"frontend_web","index.html")); return; }
    await next(context);
});
app.UseStaticFiles(new StaticFileOptions { FileProvider=new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.Combine(Directory.GetParent(resolvedHelpNestDir)!.FullName,"frontend_web")),RequestPath="/static" });
app.UseDefaultFiles();
app.UseStaticFiles();

var helpNestDir = resolvedHelpNestDir;
var projectRoot = Directory.GetParent(helpNestDir)?.FullName ?? initialDir;

var dbPath = Environment.GetEnvironmentVariable("HELPNEST_DB")
    ?? Path.Combine(projectRoot, "helpnest_v1.db");
var modelsDir = Environment.GetEnvironmentVariable("HELPNEST_MODELS_DIR") ?? Path.Combine(projectRoot, "helpnest_models");


Directory.CreateDirectory(modelsDir);

var sessions = new ConcurrentDictionary<string, (long UserId, string AuthMethod, DateTime ExpiresUtc)>();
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
        """;
    cmd.ExecuteNonQuery();
}

InitDatabase();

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

void SeedDefaultStoreContent(SqliteConnection db, long storeId, string storeName)
{
    var defaultPolicies = new (string Key, string Title, string Text)[]
    {
        ("iade", "İade Politikası",
         "Teslimattan itibaren 14 gün içinde fatura ibrazı gerekmeden iade talebi oluşturabilirsiniz. Hasarlı, ezik veya çürük ürünlerin fotoğrafını İade Talebi ekranından yüklediğinizde tutar kesintisiz olarak anında cüzdanınıza iade edilir."),
        ("iptal", "İptal Politikası",
         "Siparişiniz hazırlanma aşamasındayken ve kargoya/kuryeye teslim edilmeden önce ücretsiz iptal edilebilir. İptal edilen sipariş tutarı anında hesabınıza geri ödenir."),
        ("kargo_muafiyeti", "Kargo Ücreti Muafiyeti",
         "Standart teslimat ve kargo ücreti 49,90 TL'dir. 500 TL ve üzeri tüm siparişlerde kargo ücreti muafiyeti uygulanır ve teslimat tamamen ücretsizdir."),
        ("kampanyalar", "Kampanyalar",
         "Haftalık seçili taze meyve ve sebze ürünlerinde %15 sepet indirimi uygulanmaktadır. Ayrıca 750 TL ve üzeri alışverişlerde otomatik %10 sadakat indirimi tanımlanır."),
        ("adres_degisikligi", "Adres Değişikliği",
         "Siparişiniz kargoya çıkmadan önce teslimat adresinizi ücretsiz güncelleyebilirsiniz. Kargoya teslim edilmiş siparişlerde adres değişikliği için canlı müşteri temsilcimize bağlanabilirsiniz.")
    };

    string now = NowStr();
    foreach (var (key, title, text) in defaultPolicies)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO store_policies (store_id, policy_key, title, policy_text, updated_at)
            VALUES ($s, $k, $t, $p, $u)
            """;
        cmd.Parameters.AddWithValue("$s", storeId);
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$t", title);
        cmd.Parameters.AddWithValue("$p", text);
        cmd.Parameters.AddWithValue("$u", now);
        cmd.ExecuteNonQuery();
    }

    var defaultFaqs = new (string Q, string A, int Order)[]
    {
        ("İade işlemi için fatura gerekli mi?",
         "Hayır, fatura gerekmez. Siparişlerinizden ilgili ürünü seçip fotoğrafını yükleyerek 14 gün içinde kolayca iade başlatabilirsiniz.", 1),
        ("Kaç TL üzeri alışverişte kargo ücretsiz?",
         "500 TL ve üzeri tüm siparişlerinizde kargo ücreti muafiyeti geçerlidir; kargo tamamen ücretsizdir (500 TL altı 49,90 TL).", 2),
        ("Siparişimi nasıl iptal edebilirim?",
         "Siparişiniz kargoya teslim edilmeden önce iptal edebilirsiniz; ödediğiniz tutar kesintisiz şekilde anında bakiyenize aktarılır.", 3),
        ("Güncel kampanyalarınız nelerdir?",
         "Seçili mevsim ürünlerinde %15 indirim ve 750 TL üzeri sepetlerde ek %10 sadakat indirimi aktif olarak uygulanmaktadır.", 4),
        ("Teslimat adresimi siparişten sonra değiştirebilir miyim?",
         "Siparişiniz kargoya verilmeden önce adres değişikliği yapılabilir. Kargodaki siparişler için müşteri temsilcimiz yönlendirme sağlamaktadır.", 5)
    };

    foreach (var (q, a, ord) in defaultFaqs)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO store_faqs (store_id, question, answer, sort_order)
            VALUES ($s, $q, $a, $o)
            """;
        cmd.Parameters.AddWithValue("$s", storeId);
        cmd.Parameters.AddWithValue("$q", q);
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$o", ord);
        cmd.ExecuteNonQuery();
    }

    TrainAndPersistStoreModel(db, storeId, storeName);
}

object? BuildUserSessionPayload(SqliteConnection db, long userId, string authMethod, string? existingToken = null)
{
    using var cmd = db.CreateCommand();
    cmd.CommandText = """
        SELECT u.id, u.full_name, u.username, u.face_trained, u.face_samples, u.face_trained_at,
               s.id, s.store_name, s.widget_key, s.model_trained_at, s.model_accuracy, s.model_samples
        FROM users u
        JOIN stores s ON s.owner_id = u.id
        WHERE u.id = $id
        """;
    cmd.Parameters.AddWithValue("$id", userId);
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return null;

    string token = existingToken ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .Replace("+", "-").Replace("/", "_").TrimEnd('=');
    sessions[token] = (userId, authMethod, DateTime.UtcNow.AddHours(8));

    return new
    {
        token,
        authMethod,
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
            widgetKey = r.GetString(8),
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
    if (!sessions.TryGetValue(token, out var entry)) return null;
    if (entry.ExpiresUtc < DateTime.UtcNow)
    {
        sessions.TryRemove(token, out _);
        return null;
    }
    return (entry.UserId, entry.AuthMethod, token);
}

(long StoreId, string StoreName, string WidgetKey)? GetStoreByOwner(SqliteConnection db, long ownerId)
{
    using var cmd = db.CreateCommand();
    cmd.CommandText = "SELECT id, store_name, widget_key FROM stores WHERE owner_id=$u";
    cmd.Parameters.AddWithValue("$u", ownerId);
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return null;
    return (r.GetInt64(0), r.GetString(1), r.GetString(2));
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
    offline = true
}));

// ================= AUTHENTICATION =================
app.MapPost("/api/auth/register", (JsonElement body) =>
{
    string fullName = StrProp(body, "fullName").Trim();
    string storeName = StrProp(body, "storeName").Trim();
    string username = StrProp(body, "username").Trim().ToLowerInvariant();
    string password = StrProp(body, "password");

    if (fullName.Length < 2 || storeName.Length < 2)
        return Results.BadRequest(new { detail = "Ad soyad ve mağaza adı en az 2 karakter olmalıdır." });
    if (username.Length < 3)
        return Results.BadRequest(new { detail = "Kullanıcı adı veya e-posta en az 3 karakter olmalıdır." });
    if (password.Length < 6)
        return Results.BadRequest(new { detail = "Şifre en az 6 karakter olmalıdır." });

    using var db = OpenDb();
    using var check = db.CreateCommand();
    check.CommandText = "SELECT 1 FROM users WHERE username=$u";
    check.Parameters.AddWithValue("$u", username);
    if (check.ExecuteScalar() != null)
        return Results.BadRequest(new { detail = "Bu kullanıcı adı / e-posta zaten HelpNest'e kayıtlı." });

    long userId;
    long storeId;
    string widgetKey = GenerateWidgetKey();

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

    SeedDefaultStoreContent(db, storeId, storeName);
    var payload = BuildUserSessionPayload(db, userId, "password");
    return Results.Ok(payload);
});

app.MapPost("/api/auth/login", (JsonElement body) =>
{
    string username = StrProp(body, "username").Trim().ToLowerInvariant();
    string password = StrProp(body, "password");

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
        return Results.Json(new { detail = "Kullanıcı adı veya şifre hatalı." }, statusCode: 401);

    return Results.Ok(BuildUserSessionPayload(db, uid, "password"));
});

var faceService=new FaceService(projectRoot,dbPath);
faceService.Initialize();
app.Lifetime.ApplicationStopped.Register(faceService.Dispose);
app.MapPost("/api/auth/face-login", (JsonElement body) =>
{
    var match=faceService.Verify(body);
    using var db=OpenDb();
    return Results.Ok(new {session=BuildUserSessionPayload(db,match.UserId,"face_model"),confidence=match.Confidence,detail="Yüz doğrulandı."});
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
    if (auth != null) sessions.TryRemove(auth.Value.Token, out _);
    return Results.Ok(new { ok = true });
});

// ================= FACE RECOGNITION MODEL TRAINING =================
app.MapPost("/api/face/train", (JsonElement body,HttpRequest req) =>
{
    var auth=RequireAuth(req); if(auth==null) return Results.Unauthorized();
    return Results.Ok(faceService.Enroll(auth.Value.UserId,body));
});
app.MapDelete("/api/face/reset", (HttpRequest req) =>
{
    var auth=RequireAuth(req); if(auth==null) return Results.Unauthorized();
    faceService.Reset(auth.Value.UserId); return Results.Ok(new {ok=true});
});
// ================= HELPNEST DASHBOARD, POLICIES, FAQS & C# MODEL TRAINING =================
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

    long totalTickets = 0, aiResolved = 0, escalated = 0, activeQueue = 0, ratingCount = 0;
    double? avgRating = null;
    using (var scmd = db.CreateCommand())
    {
        scmd.CommandText = """
            SELECT
                COUNT(*),
                COUNT(CASE WHEN state='COZULDU' THEN 1 END),
                COUNT(CASE WHEN state IN ('TEMSILCI','KAPATILDI') THEN 1 END),
                COUNT(CASE WHEN state='TEMSILCI' THEN 1 END),
                AVG(rating),
                COUNT(rating)
            FROM tickets
            WHERE store_id=$s AND EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=tickets.id AND m.sender='Müşteri')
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
        }
    }

    var tickets = new List<object>();
    using (var tcmd = db.CreateCommand())
    {
        tcmd.CommandText = """
            SELECT id, customer_name, state, escalation_reason, rating, created_at, updated_at
            FROM tickets
            WHERE store_id=$s AND EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=tickets.id AND m.sender='Müşteri')
            ORDER BY CASE WHEN state='TEMSILCI' THEN 0 ELSE 1 END, updated_at DESC
            LIMIT 40
            """;
        tcmd.Parameters.AddWithValue("$s", storeId);
        using var r = tcmd.ExecuteReader();
        var rawTickets = new List<(string Id, string Customer, string State, string Reason, int? Rating, string Created, string Updated)>();
        while (r.Read())
        {
            rawTickets.Add((
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.IsDBNull(4) ? null : r.GetInt32(4),
                r.GetString(5),
                r.GetString(6)
            ));
        }
        r.Close();

        foreach (var t in rawTickets)
        {
            var msgs = new List<object>();
            using var mcmd = db.CreateCommand();
            mcmd.CommandText = """
                SELECT sender, message, category, confidence, created_at
                FROM ticket_messages
                WHERE ticket_id=$tid
                ORDER BY id
                """;
            mcmd.Parameters.AddWithValue("$tid", t.Id);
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

    return Results.Ok(new
    {
        store = new
        {
            id = storeId,
            storeName = st.Value.StoreName,
            widgetKey = st.Value.WidgetKey,
            modelTrainedAt,
            modelAccuracy,
            modelSamples
        },
        policies,
        faqs,
        stats = new
        {
            totalTickets,
            aiResolved,
            escalated,
            activeQueue,
            avgRating,
            ratingCount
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
    foreach (var item in arr.EnumerateArray())
    {
        string key = StrProp(item, "key").Trim();
        string title = StrProp(item, "title").Trim();
        string text = StrProp(item, "policyText").Trim();
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(title) || string.IsNullOrEmpty(text))
            continue;

        using var cmd = db.CreateCommand();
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
    var pred = PolicyMlEngine.Predict(model, question);
    return Results.Ok(new
    {
        escalate = pred.Escalate,
        reason = pred.Reason,
        categoryTitle = pred.CategoryTitle,
        answer = pred.Answer,
        confidence = pred.Confidence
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
        var curState = chk.ExecuteScalar()?.ToString();
        if (curState == null) return Results.NotFound(new { detail = "Görüşme bulunamadı." });
        if (curState == "KAPATILDI")
            return Results.Conflict(new { detail = "Kapatılmış görüşmeye yanıt yazılamaz." });
    }

    string now = NowStr();
    using (var ins = db.CreateCommand())
    {
        ins.CommandText = """
            INSERT INTO ticket_messages (ticket_id, sender, message, category, created_at)
            VALUES ($tid, 'Müşteri Temsilcisi', $m, 'Canlı Temsilci', $c)
            """;
        ins.Parameters.AddWithValue("$tid", ticketId);
        ins.Parameters.AddWithValue("$m", msg[..Math.Min(msg.Length, 2000)]);
        ins.Parameters.AddWithValue("$c", now);
        ins.ExecuteNonQuery();
    }

    using (var up = db.CreateCommand())
    {
        up.CommandText = "UPDATE tickets SET state='TEMSILCI', updated_at=$u WHERE id=$id";
        up.Parameters.AddWithValue("$u", now);
        up.Parameters.AddWithValue("$id", ticketId);
        up.ExecuteNonQuery();
    }

    return Results.Ok(new { ok = true });
});

app.MapPost("/api/tickets/{ticketId}/close", (string ticketId, HttpRequest req) =>
{
    var auth = RequireAuth(req);
    if (auth == null) return Results.Unauthorized();

    using var db = OpenDb();
    var st = GetStoreByOwner(db, auth.Value.UserId);
    if (st == null) return Results.NotFound();

    string now = NowStr();
    using var up = db.CreateCommand();
    up.CommandText = "UPDATE tickets SET state='KAPATILDI', updated_at=$u WHERE id=$id AND store_id=$s";
    up.Parameters.AddWithValue("$u", now);
    up.Parameters.AddWithValue("$id", ticketId);
    up.Parameters.AddWithValue("$s", st.Value.StoreId);
    if (up.ExecuteNonQuery() == 0)
        return Results.NotFound(new { detail = "Görüşme bulunamadı." });

    using var ins = db.CreateCommand();
    ins.CommandText = """
        INSERT INTO ticket_messages (ticket_id, sender, message, category, created_at)
        VALUES ($tid, 'Sistem', 'Görüşme HelpNest müşteri temsilcisi tarafından çözümlenerek kapatıldı.', 'Sistem', $c)
        """;
    ins.Parameters.AddWithValue("$tid", ticketId);
    ins.Parameters.AddWithValue("$c", now);
    ins.ExecuteNonQuery();

    return Results.Ok(new { ok = true });
});

// ================= PUBLIC STORE WIDGET API (KEY-AUTHENTICATED PER STORE) =================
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

    var faqs = LoadStoreFaqs(db, st.Value.StoreId)
        .Select(f => new { id = f.Id, question = f.Question, answer = f.Answer })
        .ToList();

    var policies = LoadStorePolicies(db, st.Value.StoreId)
        .Select(p => p.Title)
        .ToList();

    return Results.Ok(new
    {
        storeId = st.Value.StoreId,
        storeName = st.Value.StoreName,
        widgetKey = key,
        modelTrainedAt = st.Value.ModelTrainedAt,
        modelAccuracy = st.Value.ModelAccuracy,
        policyTopics = policies,
        faqs
    });
});

app.MapPost("/api/widget/start", (JsonElement body) =>
{
    string key = StrProp(body, "key").Trim();
    string customerName = StrProp(body, "customerName").Trim();
    if (string.IsNullOrEmpty(customerName)) customerName = "Mağaza Müşterisi";

    using var db = OpenDb();
    var st = GetStoreByKey(db, key);
    if (st == null)
        return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });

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
            VALUES ($tid, 'Politika Modeli', $msg, 'Karşılama', 1.0, $now)
            """;
        welcome.Parameters.AddWithValue("$tid", ticketId);
        welcome.Parameters.AddWithValue("$msg",
            $"Merhaba! {st.Value.StoreName} şirket politikalarına göre eğitilmiş HelpNest destek asistanıyım. En çok sorulan sorulara yukarıdan tıklayabilir veya İade, İptal, Kargo Ücreti Muafiyeti, Kampanyalar ve Adres Değişikliği konularında soru sorabilirsiniz.");
        welcome.Parameters.AddWithValue("$now", now);
        welcome.ExecuteNonQuery();
    }

    return Results.Ok(new { ticketId, state = "AI" });
});

app.MapPost("/api/widget/chat", (JsonElement body) =>
{
    string key = StrProp(body, "key").Trim();
    string ticketId = StrProp(body, "ticketId").Trim();
    using (var commerceDb=new StoreDb(Environment.GetEnvironmentVariable("MANAV_DB")??Path.Combine(projectRoot,"manav_v2.db"),dbPath))
    {
        if(commerceDb.Number("SELECT count(*) FROM customer_tickets WHERE ticket=$p0",ticketId)>0)
            return Results.Json(new {detail="Bu görüşme için müşteri oturumu gereklidir."},statusCode:403);
    }
    string message = StrProp(body, "message").Trim();
    string customerName = StrProp(body, "customerName").Trim();

    using var db = OpenDb();
    var st = GetStoreByKey(db, key);
    if (st == null)
        return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });

    string state = "";
    string escalationReason = "";
    int? rating = null;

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
        upName.CommandText = "UPDATE tickets SET customer_name=$c WHERE id=$id";
        upName.Parameters.AddWithValue("$c", customerName);
        upName.Parameters.AddWithValue("$id", ticketId);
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

    // 1. Clicked an FAQ item directly
    if (body.TryGetProperty("faqId", out var faqEl) && faqEl.ValueKind == JsonValueKind.Number)
    {
        if (state is "COZULDU" or "KAPATILDI")
            return Results.Conflict(new { detail = "Bu görüşme kapatılmıştır. Yeni görüşme başlatabilirsiniz." });

        long faqId = faqEl.GetInt64();
        var faq = LoadStoreFaqs(db, st.Value.StoreId).FirstOrDefault(f => f.Id == faqId);
        if (faq != null)
        {
            AddMsg("Müşteri", faq.Question, "Sık Sorulan Soru");
            AddMsg("Politika Modeli", faq.Answer, "En Çok Sorulan Sorular", 1.0);
            using var up = db.CreateCommand();
            up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
            up.Parameters.AddWithValue("$u", now);
            up.Parameters.AddWithValue("$id", ticketId);
            up.ExecuteNonQuery();
        }
    }
    // 2. Explicit escalation button
    else if (body.TryGetProperty("requestAgent", out var reqAg) && reqAg.ValueKind == JsonValueKind.True)
    {
        if (state == "AI")
        {
            state = "TEMSILCI";
            escalationReason = "Müşteri canlı temsilciye bağlanmak istedi.";
            AddMsg("Müşteri", "Müşteri temsilcisi ile görüşmek istiyorum.", "Temsilci Talebi");
            AddMsg("Sistem", "Talebiniz HelpNest platformundaki müşteri temsilcimize aktarıldı. Temsilcimiz konuşma geçmişinizi inceliyor, lütfen bekleyin...", "Temsilci Aktarımı");
            using var up = db.CreateCommand();
            up.CommandText = "UPDATE tickets SET state='TEMSILCI', escalation_reason=$r, updated_at=$u WHERE id=$id";
            up.Parameters.AddWithValue("$r", escalationReason);
            up.Parameters.AddWithValue("$u", now);
            up.Parameters.AddWithValue("$id", ticketId);
            up.ExecuteNonQuery();
        }
    }
    // 3. Free-text chat message
    else if (!string.IsNullOrEmpty(message))
    {
        if (state is "COZULDU" or "KAPATILDI")
            return Results.Conflict(new { detail = "Bu görüşme sonlandırıldı. Yeni görüşme başlatın." });

        string cleanMsg = message[..Math.Min(message.Length, 2000)];
        AddMsg("Müşteri", cleanMsg);

        if (state == "AI")
        {
            var model = GetOrLoadStoreModel(db, st.Value.StoreId, st.Value.StoreName);
            var pred = PolicyMlEngine.Predict(model, cleanMsg);

            if (!pred.Escalate)
            {
                AddMsg("Politika Modeli", $"{pred.Answer}\n(Politika: {pred.CategoryTitle} · Güven: %{Math.Round(pred.Confidence * 100)})", pred.CategoryTitle, pred.Confidence);
                using var up = db.CreateCommand();
                up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
                up.Parameters.AddWithValue("$u", now);
                up.Parameters.AddWithValue("$id", ticketId);
                up.ExecuteNonQuery();
            }
            else
            {
                state = "TEMSILCI";
                escalationReason = pred.Reason;
                AddMsg("Sistem",
                    $"Bu sorunu şirket politikası modelimiz tek başına çözemedi ({pred.Reason}). Konuşmanız HelpNest platformu üzerinden canlı müşteri temsilcimize yönlendirildi; temsilcimiz buradan size yanıt verecektir.",
                    "Temsilci Aktarımı",
                    pred.Confidence);

                using var up = db.CreateCommand();
                up.CommandText = "UPDATE tickets SET state='TEMSILCI', escalation_reason=$r, updated_at=$u WHERE id=$id";
                up.Parameters.AddWithValue("$r", escalationReason);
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

    // 4. Mark resolved
    if (body.TryGetProperty("resolved", out var resEl) && resEl.ValueKind == JsonValueKind.True && state == "AI")
    {
        state = "COZULDU";
        AddMsg("Sistem", "Müşteri sorununun şirket politikası modeli tarafından çözüldüğünü onayladı.", "Çözüldü");
        using var up = db.CreateCommand();
        up.CommandText = "UPDATE tickets SET state='COZULDU', updated_at=$u WHERE id=$id";
        up.Parameters.AddWithValue("$u", now);
        up.Parameters.AddWithValue("$id", ticketId);
        up.ExecuteNonQuery();
    }

    // 5. Rating (1..5)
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
        messages = allMessages
    });
});

// Standalone embeddable script if pasted into any external HTML page
app.MapGet("/widget.js", (HttpRequest req) =>
{
    string key = req.Query["key"].ToString().Trim();
    string host = $"{req.Scheme}://{req.Host}";
    string js = $$"""
    (() => {
      const KEY = {{JsonSerializer.Serialize(key)}};
      const HOST = {{JsonSerializer.Serialize(host)}};
      if (!KEY) { console.warn("HelpNest: Widget API anahtarı eksik."); return; }
      const btn = document.createElement("button");
      btn.textContent = "💬 Canlı Destek";
      Object.assign(btn.style, {position:"fixed",right:"20px",bottom:"20px",zIndex:9999,padding:"12px 18px",borderRadius:"999px",border:"0",background:"#1e1b4b",color:"#fff",fontWeight:"700",cursor:"pointer",boxShadow:"0 12px 28px rgba(0,0,0,.22)"});
      const box = document.createElement("iframe");
      box.src = `${HOST}/embed.html?key=${encodeURIComponent(KEY)}`;
      Object.assign(box.style, {position:"fixed",right:"20px",bottom:"76px",width:"min(380px,94vw)",height:"540px",border:"1px solid #cbd5e1",borderRadius:"18px",zIndex:9999,display:"none",background:"#fff",boxShadow:"0 20px 45px rgba(0,0,0,.2)"});
      btn.onclick = () => { box.style.display = box.style.display === "none" ? "block" : "none"; };
      document.body.append(btn, box);
    })();
    """;
    return Results.Content(js, "application/javascript; charset=utf-8");
});

StoreApi.Map(app,projectRoot,dbPath,req =>
{
    var auth=RequireAuth(req); if(auth==null) return null;
    using var db=OpenDb(); return GetStoreByOwner(db,auth.Value.UserId)?.StoreId;
});
app.MapPost("/api/policies/pdf",async (HttpRequest req)=>
{
    var auth=RequireAuth(req); if(auth==null) return Results.Unauthorized();
    using var db=OpenDb(); var st=GetStoreByOwner(db,auth.Value.UserId); if(st==null) return Results.NotFound();
    var form=await req.ReadFormAsync(); var file=form.Files.GetFile("file");
    if(file==null||file.Length==0||file.Length>10*1024*1024) throw new StoreError(400,"En fazla 10 MB PDF yükleyin.");
    using var buffer=new MemoryStream(); await file.CopyToAsync(buffer);
    string text;
    try { using var pdf=UglyToad.PdfPig.PdfDocument.Open(buffer.ToArray()); if(pdf.NumberOfPages>100) throw new StoreError(400,"PDF en fazla 100 sayfa olabilir."); text=string.Join("\n",pdf.GetPages().Select(p=>p.Text)); }
    catch(StoreError) { throw; } catch { throw new StoreError(400,"PDF okunamadı; metin içeren, şifresiz PDF yükleyin."); }
    if(text.Trim().Length<20||text.Length>200000) throw new StoreError(400,"PDF metni yetersiz veya çok uzun; taranmış belgeler OCR gerektirir.");
    string key="pdf_"+Guid.NewGuid().ToString("N");
    using var cmd=db.CreateCommand(); cmd.CommandText="INSERT INTO store_policies(store_id,policy_key,title,policy_text,updated_at) VALUES($s,$k,$t,$p,$d)";
    cmd.Parameters.AddWithValue("$s",st.Value.StoreId); cmd.Parameters.AddWithValue("$k",key); cmd.Parameters.AddWithValue("$t",Path.GetFileName(file.FileName)); cmd.Parameters.AddWithValue("$p",text); cmd.Parameters.AddWithValue("$d",NowStr()); cmd.ExecuteNonQuery();
    TrainAndPersistStoreModel(db,st.Value.StoreId,st.Value.StoreName);
    return Results.Ok(new {ok=true,characters=text.Length,detail="PDF politikası indekslendi. Parasal karar kurallarını İşlem Politikası alanında ayrıca doğrulayın."});
}).DisableAntiforgery();
app.Run();



