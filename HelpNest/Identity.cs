using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>
/// Kalıcı oturum ve kimlik (Prompt 08). Seçim: mevcut PBKDF2 hesap tablosu + veritabanında SHA-256 özeti alınmış oturum anahtarları.
/// Gerekçe: mevcut şifreler geçişsiz çalışır, ASP.NET Core Identity'nin şema ve çerez değişikliği gerekmez, widget ve mağaza
/// tarafının Bearer belirteç akışı aynı kalır. Anahtarın kendisi saklanmaz; veritabanı sızsa da oturum ele geçirilemez.
/// </summary>
public static class Identity
{
    public static readonly string[] Roles = ["viewer", "agent", "owner"];
    public static int Rank(string role) => Array.IndexOf(Roles, role);
    /// <summary>Panel oturumunun süresi: varsayılan 12 saat. HELPNEST_SESSION_HOURS ile değişir (demo betiği 1 yıl verir).</summary>
    public static TimeSpan SessionLifetime => TimeSpan.FromHours(
        int.TryParse(Environment.GetEnvironmentVariable("HELPNEST_SESSION_HOURS"), out int h) && h is > 0 and <= 87600 ? h : 12);

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace("+", "-").Replace("/", "_").TrimEnd('=');
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    static string Now() => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    static int Exec(SqliteConnection db, string sql, params (string, object?)[] p)
    {
        using var c = db.CreateCommand(); c.CommandText = sql;
        foreach (var (k, v) in p) c.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return c.ExecuteNonQuery();
    }
    static object? Scalar(SqliteConnection db, string sql, params (string, object?)[] p)
    {
        using var c = db.CreateCommand(); c.CommandText = sql;
        foreach (var (k, v) in p) c.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return c.ExecuteScalar();
    }

    /// <summary>Şema ve geçiş: mevcut mağaza sahipleri store_members'a "owner" olarak taşınır (veri kaybı yok, tekrar çalıştırılabilir).</summary>
    static readonly ConcurrentDictionary<string, bool> Ready = new();

    public static void EnsureSchema(SqliteConnection db)
    {
        bool memory = db.DataSource is "" or ":memory:";
        if (!memory && Ready.ContainsKey(db.DataSource)) return;
        EnsureSchemaNow(db);
        if (!memory) Ready[db.DataSource] = true;
    }

    static void EnsureSchemaNow(SqliteConnection db)
    {
        Exec(db, """
            CREATE TABLE IF NOT EXISTS auth_sessions (
                token_hash TEXT PRIMARY KEY, user_id INTEGER NOT NULL, auth_method TEXT NOT NULL, user_agent TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL, last_seen_at TEXT NOT NULL, expires_at TEXT NOT NULL, revoked_at TEXT);
            CREATE INDEX IF NOT EXISTS idx_auth_sessions_user ON auth_sessions(user_id);
            CREATE TABLE IF NOT EXISTS store_members (
                store_id INTEGER NOT NULL, user_id INTEGER NOT NULL, role TEXT NOT NULL CHECK(role IN ('owner','agent','viewer')),
                created_at TEXT NOT NULL, PRIMARY KEY (store_id, user_id));
            CREATE INDEX IF NOT EXISTS idx_store_members_user ON store_members(user_id);
            CREATE TABLE IF NOT EXISTS store_invites (
                token_hash TEXT PRIMARY KEY, store_id INTEGER NOT NULL, role TEXT NOT NULL, created_by INTEGER NOT NULL,
                created_at TEXT NOT NULL, expires_at TEXT NOT NULL, accepted_by INTEGER, accepted_at TEXT);
            CREATE TABLE IF NOT EXISTS user_totp (user_id INTEGER PRIMARY KEY, secret TEXT NOT NULL, enabled INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);
            """);
        if (Scalar(db, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='stores'") is long n && n > 0)
            Exec(db, "INSERT OR IGNORE INTO store_members(store_id,user_id,role,created_at) SELECT id, owner_id, 'owner', $n FROM stores WHERE owner_id > 0", ("$n", Now()));
    }

    // ---------- Oturumlar ----------
    public static string CreateSession(SqliteConnection db, long userId, string method, string userAgent)
    {
        string token = NewToken(), now = Now();
        Exec(db, "INSERT INTO auth_sessions(token_hash,user_id,auth_method,user_agent,created_at,last_seen_at,expires_at) VALUES($h,$u,$m,$a,$n,$n,$e)",
            ("$h", Hash(token)), ("$u", userId), ("$m", method), ("$a", userAgent.Length > 200 ? userAgent[..200] : userAgent), ("$n", now),
            ("$e", DateTime.UtcNow.Add(SessionLifetime).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        return token;
    }

    public static (long UserId, string Method)? Validate(SqliteConnection db, string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        using var c = db.CreateCommand();
        c.CommandText = "SELECT user_id, auth_method FROM auth_sessions WHERE token_hash=$h AND revoked_at IS NULL AND expires_at > $n";
        c.Parameters.AddWithValue("$h", Hash(token)); c.Parameters.AddWithValue("$n", Now());
        using var r = c.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetInt64(0), r.GetString(1));
    }

    public static void Revoke(SqliteConnection db, string token) => Exec(db, "UPDATE auth_sessions SET revoked_at=$n WHERE token_hash=$h", ("$n", Now()), ("$h", Hash(token)));
    public static int RevokeAll(SqliteConnection db, long userId) => Exec(db, "UPDATE auth_sessions SET revoked_at=$n WHERE user_id=$u AND revoked_at IS NULL", ("$n", Now()), ("$u", userId));

    // ---------- Üyelik ve roller ----------
    public sealed record Membership(long StoreId, string StoreName, string WidgetKey, string Role);

    public static Membership? MembershipOf(SqliteConnection db, long userId)
    {
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT s.id, s.store_name, s.widget_key, m.role FROM store_members m JOIN stores s ON s.id=m.store_id
            WHERE m.user_id=$u ORDER BY CASE m.role WHEN 'owner' THEN 0 WHEN 'agent' THEN 1 ELSE 2 END, s.id LIMIT 1
            """;
        c.Parameters.AddWithValue("$u", userId);
        using var r = c.ExecuteReader();
        return r.Read() ? new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)) : null;
    }

    public static string CreateInvite(SqliteConnection db, long storeId, string role, long createdBy)
    {
        if (role is not ("agent" or "viewer" or "owner")) throw new StoreError(400, "Geçersiz rol.");
        string token = NewToken();
        Exec(db, "INSERT INTO store_invites(token_hash,store_id,role,created_by,created_at,expires_at) VALUES($h,$s,$r,$u,$n,$e)",
            ("$h", Hash(token)), ("$s", storeId), ("$r", role), ("$u", createdBy), ("$n", Now()),
            ("$e", DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        return token;
    }

    /// <summary>Daveti tek kullanımlık kabul eder; süresi geçmiş veya kullanılmış davet 410.</summary>
    public static (long StoreId, string Role) AcceptInvite(SqliteConnection db, string token, long userId)
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT store_id, role FROM store_invites WHERE token_hash=$h AND accepted_by IS NULL AND expires_at > $n";
        c.Parameters.AddWithValue("$h", Hash(token)); c.Parameters.AddWithValue("$n", Now());
        using var r = c.ExecuteReader();
        if (!r.Read()) throw new StoreError(410, "Davet geçersiz, süresi dolmuş veya kullanılmış.");
        long store = r.GetInt64(0); string role = r.GetString(1); r.Close();
        Exec(db, "UPDATE store_invites SET accepted_by=$u, accepted_at=$n WHERE token_hash=$h", ("$u", userId), ("$n", Now()), ("$h", Hash(token)));
        Exec(db, "INSERT OR REPLACE INTO store_members(store_id,user_id,role,created_at) VALUES($s,$u,$r,$n)", ("$s", store), ("$u", userId), ("$r", role), ("$n", Now()));
        return (store, role);
    }

    // ---------- TOTP (RFC 6238, 30 sn, 6 hane, SHA-1) ----------
    const string Base32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public static string NewTotpSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(20);
        var sb = new StringBuilder();
        for (int i = 0; i < bytes.Length * 8; i += 5)
        {
            int idx = 0;
            for (int b = 0; b < 5; b++) { int bit = i + b; idx = (idx << 1) | (bit < bytes.Length * 8 && (bytes[bit / 8] >> (7 - bit % 8) & 1) == 1 ? 1 : 0); }
            sb.Append(Base32[idx]);
        }
        return sb.ToString();
    }
    static byte[] FromBase32(string s)
    {
        var bits = new List<bool>();
        foreach (char ch in s.ToUpperInvariant().TrimEnd('='))
        {
            int v = Base32.IndexOf(ch); if (v < 0) throw new FormatException();
            for (int b = 4; b >= 0; b--) bits.Add((v >> b & 1) == 1);
        }
        var bytes = new byte[bits.Count / 8];
        for (int i = 0; i < bytes.Length; i++) for (int b = 0; b < 8; b++) if (bits[i * 8 + b]) bytes[i] |= (byte)(1 << (7 - b));
        return bytes;
    }
    public static string TotpCode(string secret, long step)
    {
        var msg = BitConverter.GetBytes(step); if (BitConverter.IsLittleEndian) Array.Reverse(msg);
        var h = HMACSHA1.HashData(FromBase32(secret), msg);
        int o = h[^1] & 0x0f;
        int code = ((h[o] & 0x7f) << 24 | h[o + 1] << 16 | h[o + 2] << 8 | h[o + 3]) % 1_000_000;
        return code.ToString("D6", CultureInfo.InvariantCulture);
    }
    public static bool VerifyTotp(string secret, string code, DateTimeOffset? at = null)
    {
        long step = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        return code.Length == 6 && Enumerable.Range(-1, 3).Any(d => CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(TotpCode(secret, step + d)), Encoding.ASCII.GetBytes(code)));
    }
    public static string? EnabledTotpSecret(SqliteConnection db, long userId) =>
        Scalar(db, "SELECT secret FROM user_totp WHERE user_id=$u AND enabled=1", ("$u", userId)) as string;
}

/// <summary>Başarısız girişlerde artan bekleme: 5 hatadan sonra 2^(n-5) sn (en fazla 15 dk). Anahtar: kullanıcı adı ve IP ayrı ayrı.</summary>
public sealed class LoginThrottle
{
    readonly ConcurrentDictionary<string, (int Failures, DateTime LockedUntil)> state = new();
    public TimeSpan? Blocked(string key) => state.TryGetValue(key, out var s) && s.LockedUntil > DateTime.UtcNow ? s.LockedUntil - DateTime.UtcNow : null;
    public void Fail(string key)
    {
        state.AddOrUpdate(key, _ => (1, DateTime.MinValue), (_, s) =>
        {
            int n = s.Failures + 1;
            var wait = n >= 5 ? TimeSpan.FromSeconds(Math.Min(900, Math.Pow(2, n - 5))) : TimeSpan.Zero;
            return (n, DateTime.UtcNow + wait);
        });
    }
    public void Succeed(string key) => state.TryRemove(key, out _);
}

/// <summary>
/// Rol politikası: GET herkese (üyeye), yazma işlemleri en az "agent"; mağaza ayarları, belgeler, modeller ve ekip yönetimi "owner".
/// Yeni bir yazma uç noktası varsayılan olarak "owner" ister (güvenli varsayılan).
/// </summary>
public static class RolePolicy
{
    static readonly string[] AgentWrites =
    [
        "/api/tickets/", "/api/inbox/", "/api/knowledge/preview", "/api/commerce/returns/", "/api/merchant/orders/",
        "/api/auth/logout", "/api/auth/totp", "/api/ml/vision/label-queue/", "/api/model/test", "/api/site-knowledge/test",
    ];
    public static string Required(string method, string path)
    {
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return "viewer";
        if (AgentWrites.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return "agent";
        return "owner";
    }
}
