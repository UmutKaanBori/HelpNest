using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>
/// HelpNest yönetim API'sinin uç noktaları. Eskiden Program.cs'teki üst düzey kodda duran uç noktalar alanlarına göre
/// Endpoints/*Endpoints.cs dosyalarına bölündü; hepsi bu sınıfın paylaşılan durumunu (veritabanı yolları, model önbelleği,
/// dil modeli sağlayıcısı) ve yardımcılarını kullanır. Program.cs yalnızca ara katmanları kurar ve <see cref="MapAll"/>'u çağırır.
/// </summary>
sealed partial class HelpNestEndpoints
{
    readonly WebApplication app;
    readonly string projectRoot;
    readonly string dbPath;
    readonly string modelsDir;
    readonly ILLMProvider llmProvider;

    // Oturumlar kalıcıdır (auth_sessions, SHA-256 özetli); sunucu yeniden başlayınca düşmez. Bkz. Identity.cs.
    readonly LoginThrottle loginThrottle = new();
    readonly ConcurrentDictionary<long, TrainedStoreModel> modelCache = new();

    public HelpNestEndpoints(WebApplication app, string projectRoot, string dbPath, string modelsDir)
    {
        this.app = app;
        this.projectRoot = projectRoot;
        this.dbPath = dbPath;
        this.modelsDir = modelsDir;
        Directory.CreateDirectory(modelsDir);
        InitDatabase();
        llmProvider = string.Equals(Environment.GetEnvironmentVariable("HELPNEST_LLM_BACKEND"),
            "ollama", StringComparison.OrdinalIgnoreCase)
            ? new OllamaLlmProvider()
            : new LlamaCppLlmProvider();
        // NestLM ısınması (yönlendirme yönergesi + araç şeması): sunucu dinlemeye başlayınca arka planda bir kez.
        var warmLlm = llmProvider;
        app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(() => ConversationAgent.WarmAsync(warmLlm)));
    }

    /// <summary>Bütün yönetim, widget ve entegrasyon uç noktalarını kaydeder.</summary>
    public void MapAll()
    {
        MapAuth();
        MapTeam();
        MapPanel();
        MapKnowledge();
        MapMl();
        MapWidget();
        MapIntegrations();
    }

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

        // Sık kullanılan sorgular için dizinler: panel gelen kutusu her talep için ticket_messages'ta birkaç alt sorgu çalıştırır,
        // canlı sohbet ve geçmiş ticket_id ile okur; dizin yokken her biri tüm tabloyu tarar.
        using (var idx = db.CreateCommand())
        {
            idx.CommandText = """
                CREATE INDEX IF NOT EXISTS idx_ticket_messages_ticket ON ticket_messages(ticket_id, id);
                CREATE INDEX IF NOT EXISTS idx_tickets_store ON tickets(store_id, created_at);
                CREATE INDEX IF NOT EXISTS idx_store_faqs_store ON store_faqs(store_id);
                """;
            idx.ExecuteNonQuery();
        }

        PdfKnowledgeService.EnsureSchema(db);
        PolicyRuleProposalService.EnsureSchema(db);
        Identity.EnsureSchema(db);
    }

    void SelectLocalDemoStoreIfUnset(long storeId)
    {
        using var commerceDb = new StoreDb(ManavDbPath(), dbPath);
        commerceDb.Execute("INSERT OR IGNORE INTO magaza_ayarlari(anahtar,deger) VALUES('demo_store_id',$p0)", storeId.ToString());
    }

    string ManavDbPath() => Environment.GetEnvironmentVariable("MANAV_DB") ?? Path.Combine(projectRoot, "manav_v2.db");

    void ApplyExtractedRulesToCommercePolicy(long storeId, ExtractedCommerceRules rules)
    {
        if (rules.ReturnDays == null && rules.FreeShippingKurus == null && rules.ShippingKurus == null
            && rules.ConfidenceThreshold == null && rules.ReturnsEnabled == null)
            return;

        using var commerceDb = new StoreDb(ManavDbPath(), dbPath);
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
}
