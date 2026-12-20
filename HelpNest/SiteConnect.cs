using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HelpNestApp;

/// <summary>
/// Mağazaya özel gizli değerlerin (site gizli anahtarı, WooCommerce REST anahtarı) şifreli saklanması: AES-256-GCM.
/// Ana anahtar HELPNEST_MASTER_KEY ortam değişkeninden (base64, 32 bayt) okunur. Development'ta yoksa veritabanı klasöründe
/// git dışı bir anahtar dosyası üretilir; Production'da ana anahtar yoksa şifreleme hata verir (sessizce düz metne düşülmez).
/// Biçim: v1:{base64(nonce|tag|şifreli)}.
/// </summary>
public static class SecretBox
{
    static byte[]? key;
    static readonly object Gate = new();

    public static void Configure(byte[] masterKey)
    {
        if (masterKey.Length != 32) throw new ArgumentException("Ana anahtar 32 bayt olmalı.");
        lock (Gate) key = masterKey;
    }

    public static void ConfigureFromEnvironment(bool development, string dataDir)
    {
        string? env = Environment.GetEnvironmentVariable("HELPNEST_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(env)) { Configure(Convert.FromBase64String(env.Trim())); return; }
        if (!development) return; // Production: şifreleme gerekince hata verir.
        string file = Path.Combine(dataDir, ".helpnest-master.key");
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(file, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        }
        Configure(Convert.FromBase64String(File.ReadAllText(file).Trim()));
    }

    static byte[] Key() => key ?? throw new StoreError(500, "HELPNEST_MASTER_KEY tanımlı değil; mağaza anahtarları şifrelenemiyor.");

    public static string Seal(string plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(Key(), 16)) gcm.Encrypt(nonce, data, cipher, tag);
        return "v1:" + Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public static string Open(string sealedText)
    {
        if (!sealedText.StartsWith("v1:", StringComparison.Ordinal)) throw new StoreError(500, "Şifreli değer biçimi tanınmadı.");
        var raw = Convert.FromBase64String(sealedText[3..]);
        var plain = new byte[raw.Length - 28];
        using (var gcm = new AesGcm(Key(), 16)) gcm.Decrypt(raw.AsSpan(0, 12), raw.AsSpan(28), raw.AsSpan(12, 16), plain);
        return Encoding.UTF8.GetString(plain);
    }
}

public sealed record SiteLink(long SiteId, long StoreId, string SiteUrl, string SiteSecret, long OwnerId);

/// <summary>
/// WordPress eklentisiyle tek tıkla bağlanma (eklenti seti Prompt 02): yetkilendirme kodu akışına benzer.
/// 1) Sahip HelpNest'te onaylar → tek kullanımlık, 5 dakikalık kod. 2) Eklenti kodu sunucudan sunucuya değiştirir →
/// widget anahtarı, müşteri bağlantı ve webhook anahtarları, site gizli anahtarı. Sonraki eklenti istekleri site gizli
/// anahtarıyla HMAC imzalanır (zaman damgası ± 5 dk + tek kullanımlık nonce).
/// </summary>
public static class SiteConnect
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan SsoLifetime = TimeSpan.FromSeconds(60);

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "SiteConnect", () =>
    {
        db.Execute("""
        CREATE TABLE IF NOT EXISTS hn.site_connect_codes(
            code_hash TEXT PRIMARY KEY, store_id INTEGER NOT NULL, user_id INTEGER NOT NULL, site_url TEXT NOT NULL,
            action_level TEXT NOT NULL, expires_at INTEGER NOT NULL, used_at INTEGER);
        CREATE TABLE IF NOT EXISTS hn.site_links(
            id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL UNIQUE, site_url TEXT NOT NULL, site_secret_enc TEXT NOT NULL,
            rest_credentials_enc TEXT NOT NULL DEFAULT '', created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE IF NOT EXISTS hn.site_request_nonces(nonce TEXT PRIMARY KEY, site_id INTEGER NOT NULL, expires_at INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS hn.sso_tokens(token_hash TEXT PRIMARY KEY, user_id INTEGER NOT NULL, store_id INTEGER NOT NULL, expires_at INTEGER NOT NULL, used_at INTEGER);
        CREATE TABLE IF NOT EXISTS hn.site_widget_settings(
            store_id INTEGER PRIMARY KEY, position TEXT NOT NULL DEFAULT 'right', color TEXT NOT NULL DEFAULT '#2f6f4f', greeting TEXT NOT NULL DEFAULT '',
            theme TEXT NOT NULL DEFAULT 'classic', chat_header_color TEXT NOT NULL DEFAULT '', chat_accent_color TEXT NOT NULL DEFAULT '');
        """);
        var columns = db.Rows("PRAGMA hn.table_info(site_widget_settings)").Select(c => Convert.ToString(c["name"])).ToHashSet();
        if (!columns.Contains("theme")) db.Execute("ALTER TABLE hn.site_widget_settings ADD COLUMN theme TEXT NOT NULL DEFAULT 'classic'");
        if (!columns.Contains("chat_header_color")) db.Execute("ALTER TABLE hn.site_widget_settings ADD COLUMN chat_header_color TEXT NOT NULL DEFAULT ''");
        if (!columns.Contains("chat_accent_color")) db.Execute("ALTER TABLE hn.site_widget_settings ADD COLUMN chat_accent_color TEXT NOT NULL DEFAULT ''");
    });

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    static string Random32() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Site adresi: şema + konak (+ port), yol yok. Uzak sitede HTTPS zorunlu; yerelde HTTP kabul.</summary>
    public static string NormalizeSiteUrl(string url)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(u.UserInfo) || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment))
            throw new StoreError(400, "Geçerli bir site adresi gerekli.");
        if (u.Scheme == Uri.UriSchemeHttp && !u.IsLoopback) throw new StoreError(400, "Uzak sitelerde HTTPS gerekli.");
        string path = u.AbsolutePath.TrimEnd('/');
        return u.GetLeftPart(UriPartial.Authority) + path;
    }

    /// <summary>Dönüş adresi bağlanan sitenin aynı kökeninde ve WordPress yönetim altında olmalı (açık yönlendirme engeli).</summary>
    public static string ValidateReturnUrl(string siteUrl, string returnUrl)
    {
        if (!Uri.TryCreate(returnUrl, UriKind.Absolute, out var r)) throw new StoreError(400, "Dönüş adresi geçersiz.");
        var s = new Uri(siteUrl);
        if (!string.Equals(r.GetLeftPart(UriPartial.Authority), s.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
            || !r.AbsolutePath.StartsWith(s.AbsolutePath.TrimEnd('/') + "/wp-admin/", StringComparison.Ordinal))
            throw new StoreError(400, "Dönüş adresi bağlanan sitenin yönetim paneline ait değil.");
        return r.GetLeftPart(UriPartial.Path) + (r.Query.Length > 0 ? r.Query : "");
    }

    public static string CreateCode(StoreDb db, long storeId, long userId, string siteUrl, string level, DateTimeOffset now)
    {
        EnsureSchema(db);
        string code = Random32();
        db.Execute("DELETE FROM hn.site_connect_codes WHERE expires_at < $p0", now.ToUnixTimeSeconds() - 3600);
        db.Execute("INSERT INTO hn.site_connect_codes(code_hash,store_id,user_id,site_url,action_level,expires_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
            Hash(code), storeId, userId, NormalizeSiteUrl(siteUrl), ActionLevels.Normalize(level), now.Add(CodeLifetime).ToUnixTimeSeconds());
        return code;
    }

    public sealed record ExchangeResult(long SiteId, long StoreId, string SiteSecret, string LinkSecret, string WebhookSecret, string ActionLevel);

    /// <summary>Kod bir kez, süresi içinde ve aynı site adresiyle değiştirilebilir. Var olan bağlantı yeni anahtarlarla değiştirilir.</summary>
    public static ExchangeResult Exchange(StoreDb db, string code, string siteUrl, DateTimeOffset now)
    {
        EnsureSchema(db);
        string site = NormalizeSiteUrl(siteUrl);
        var rows = db.Rows("SELECT store_id, site_url, action_level, expires_at, used_at FROM hn.site_connect_codes WHERE code_hash=$p0", Hash(code ?? ""));
        if (rows.Count == 0) throw new StoreError(400, "Bağlantı kodu geçersiz.");
        var r = rows[0];
        if (r["used_at"] != null) throw new StoreError(400, "Bağlantı kodu daha önce kullanıldı.");
        if (Convert.ToInt64(r["expires_at"]) < now.ToUnixTimeSeconds()) throw new StoreError(400, "Bağlantı kodunun süresi doldu.");
        if (!string.Equals(Convert.ToString(r["site_url"]), site, StringComparison.OrdinalIgnoreCase)) throw new StoreError(400, "Kod başka bir site için üretildi.");
        // Kod önce harcanır: aynı kodla eşzamanlı ikinci istek de reddedilir.
        if (db.Execute("UPDATE hn.site_connect_codes SET used_at=$p1 WHERE code_hash=$p0 AND used_at IS NULL", Hash(code!), now.ToUnixTimeSeconds()) != 1)
            throw new StoreError(400, "Bağlantı kodu daha önce kullanıldı.");
        long store = Convert.ToInt64(r["store_id"]);
        string siteSecret = Random32();
        db.Execute("""
            INSERT INTO hn.site_links(store_id,site_url,site_secret_enc) VALUES($p0,$p1,$p2)
            ON CONFLICT(store_id) DO UPDATE SET site_url=excluded.site_url, site_secret_enc=excluded.site_secret_enc, rest_credentials_enc='', created_at=datetime('now')
            """, store, site, SecretBox.Seal(siteSecret));
        long siteId = db.Number("SELECT id FROM hn.site_links WHERE store_id=$p0", store);
        var (link, hook) = WooCustomerAuth.RotateSecrets(db, store);
        return new(siteId, store, siteSecret, link, hook, Convert.ToString(r["action_level"])!);
    }

    public static SiteLink? Find(StoreDb db, long siteId)
    {
        EnsureSchema(db);
        var rows = db.Rows("SELECT l.id, l.store_id, l.site_url, l.site_secret_enc, s.owner_id FROM hn.site_links l JOIN hn.stores s ON s.id=l.store_id WHERE l.id=$p0", siteId);
        if (rows.Count == 0) return null;
        var r = rows[0];
        return new(siteId, Convert.ToInt64(r["store_id"]), Convert.ToString(r["site_url"])!, SecretBox.Open(Convert.ToString(r["site_secret_enc"])!), Convert.ToInt64(r["owner_id"]));
    }

    public static long? SiteOfStore(StoreDb db, long store)
    {
        EnsureSchema(db);
        long id = db.Number("SELECT coalesce((SELECT id FROM hn.site_links WHERE store_id=$p0),0)", store);
        return id > 0 ? id : null;
    }

    /// <summary>İmzalanan dizge: YÖNTEM\nYOL(+sorgu)\nzaman\nnonce\nsha256(gövde). PHP eklentisi aynısını üretir.</summary>
    public static string Signature(string secret, string method, string pathAndQuery, long timestamp, string nonce, byte[] body)
    {
        string bodyHash = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
        string canonical = $"{method.ToUpperInvariant()}\n{pathAndQuery}\n{timestamp.ToString(CultureInfo.InvariantCulture)}\n{nonce}\n{bodyHash}";
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    public sealed record VerifyResult(bool Ok, SiteLink? Site, string Error);

    public static VerifyResult VerifyRequest(StoreDb db, string siteIdHeader, string timestampHeader, string nonce, string signature,
        string method, string pathAndQuery, byte[] body, DateTimeOffset now)
    {
        static VerifyResult Fail(string e) => new(false, null, e);
        if (!long.TryParse(siteIdHeader, out var siteId) || siteId <= 0) return Fail("site kimliği yok");
        if (!long.TryParse(timestampHeader, out var ts)) return Fail("zaman damgası yok");
        if (Math.Abs(now.ToUnixTimeSeconds() - ts) > RequestWindow.TotalSeconds) return Fail("zaman damgası pencere dışında");
        if (string.IsNullOrEmpty(nonce) || nonce.Length is < 16 or > 64 || !nonce.All(Uri.IsHexDigit)) return Fail("nonce biçimi");
        var site = Find(db, siteId);
        if (site == null) return Fail("bağlantı yok");
        string expected = Signature(site.SiteSecret, method, pathAndQuery, ts, nonce, body);
        if (signature.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(signature.ToLowerInvariant()), Encoding.ASCII.GetBytes(expected)))
            return Fail("imza");
        db.Execute("DELETE FROM hn.site_request_nonces WHERE expires_at < $p0", now.ToUnixTimeSeconds());
        if (db.Execute("INSERT OR IGNORE INTO hn.site_request_nonces(nonce,site_id,expires_at) VALUES($p0,$p1,$p2)", nonce, siteId, ts + (long)RequestWindow.TotalSeconds * 2) == 0)
            return Fail("nonce tekrar kullanıldı");
        return new(true, site, "");
    }

    public static void SaveRestCredentials(StoreDb db, long store, string consumerKey, string consumerSecret)
    {
        if (!consumerKey.StartsWith("ck_", StringComparison.Ordinal) || !consumerSecret.StartsWith("cs_", StringComparison.Ordinal) || consumerKey.Length > 100 || consumerSecret.Length > 100)
            throw new StoreError(400, "WooCommerce REST anahtarı biçimi geçersiz.");
        db.Execute("UPDATE hn.site_links SET rest_credentials_enc=$p1 WHERE store_id=$p0", store, SecretBox.Seal(consumerKey + ":" + consumerSecret));
    }

    public static string? RestCredentials(StoreDb db, long store)
    {
        EnsureSchema(db);
        string enc = db.Text("SELECT coalesce((SELECT rest_credentials_enc FROM hn.site_links WHERE store_id=$p0),'')", store);
        return enc == "" ? null : SecretBox.Open(enc);
    }

    public static void Disconnect(StoreDb db, long store)
    {
        EnsureSchema(db);
        db.Execute("DELETE FROM hn.site_links WHERE store_id=$p0", store);
        db.Execute("DELETE FROM hn.woo_link_secrets WHERE store_id=$p0", store);
    }

    public static string CreateSso(StoreDb db, long userId, long store, DateTimeOffset now)
    {
        EnsureSchema(db);
        string token = Random32();
        db.Execute("DELETE FROM hn.sso_tokens WHERE expires_at < $p0", now.ToUnixTimeSeconds() - 600);
        db.Execute("INSERT INTO hn.sso_tokens(token_hash,user_id,store_id,expires_at) VALUES($p0,$p1,$p2,$p3)", Hash(token), userId, store, now.Add(SsoLifetime).ToUnixTimeSeconds());
        return token;
    }

    /// <summary>SSO belirteci bir kez ve 60 saniye içinde kullanılır; dönen kullanıcı için normal panel oturumu açılır.</summary>
    public static long? ConsumeSso(StoreDb db, string token, DateTimeOffset now)
    {
        EnsureSchema(db);
        var rows = db.Rows("SELECT user_id, expires_at FROM hn.sso_tokens WHERE token_hash=$p0 AND used_at IS NULL", Hash(token ?? ""));
        if (rows.Count == 0 || Convert.ToInt64(rows[0]["expires_at"]) < now.ToUnixTimeSeconds()) return null;
        if (db.Execute("UPDATE hn.sso_tokens SET used_at=$p1 WHERE token_hash=$p0 AND used_at IS NULL", Hash(token!), now.ToUnixTimeSeconds()) != 1) return null;
        return Convert.ToInt64(rows[0]["user_id"]);
    }
}
