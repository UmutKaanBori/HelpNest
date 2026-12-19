using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HelpNestApp;

public sealed class StoreConnectorResolver(Func<StoreDb> dbFactory, string helpnestDbPath)
{
    /// <summary>Tek tıkla bağlanan sitenin REST anahtarı ortam değişkeninde değil, şifreli olarak site bağlantısında durur.</summary>
    public const string SiteLinkCredentialRef = "HELPNEST_SITE_LINK";
    static readonly string[] DefaultAllowedTools =
    [
        "account", "orders", "get_order_items", "returns",
        "search_products", "get_product_stock", "get_eligible_campaigns",
        "quote_order", "create_order", "cancel_order", "change_address",
        "create_return", "cancel_return", "request_account_deletion"
    ];

    public void EnsureSchema()
    {
        using var db = dbFactory();
        EnsureSchema(db);
    }

    /// <summary>Şemayı kurulu bağlantıyla döndürür; her çağrıda ikinci bir bağlantı açılmaz.</summary>
    StoreDb Open()
    {
        var db = dbFactory();
        try { EnsureSchema(db); return db; }
        catch { db.Dispose(); throw; }
    }

    static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "StoreConnectorResolver", () =>
    {
        db.Execute("""
        CREATE TABLE IF NOT EXISTS store_connections(
            store_id INTEGER PRIMARY KEY,
            connector_type TEXT NOT NULL DEFAULT 'manav_local',
            api_base_url TEXT NOT NULL DEFAULT '',
            credential_ref TEXT NOT NULL DEFAULT '',
            allowed_tools_json TEXT NOT NULL DEFAULT '',
            last_tested_at TEXT NOT NULL DEFAULT '',
            last_error TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT (datetime('now'))
        );
        """);
        // Prompt 10: mağaza bazında işlem seviyesi; pilot varsayılanı catalog_only.
        if (!db.Rows("PRAGMA table_info(store_connections)").Any(c => Equals(c["name"], "action_level")))
            db.Execute("ALTER TABLE store_connections ADD COLUMN action_level TEXT NOT NULL DEFAULT 'catalog_only'");
    });

    public string GetActionLevel(long storeId)
    {
        using var db = Open();
        return ActionLevels.Normalize(db.Text("SELECT action_level FROM store_connections WHERE store_id=$p0", storeId));
    }

    /// <summary>İşlem seviyesini değiştirir; WooCommerce bağlantısında izinli araç listesi seviyeye göre yeniden yazılır.</summary>
    public string SetActionLevel(long storeId, string level)
    {
        string normalized = (level ?? "").Trim().ToLowerInvariant();
        if (!ActionLevels.All.Contains(normalized)) throw new StoreError(400, "İşlem seviyesi catalog_only, order_read veya return_request olmalı.");
        using var db = Open();
        db.Execute("INSERT INTO store_connections(store_id) VALUES($p0) ON CONFLICT(store_id) DO NOTHING", storeId);
        db.Execute("UPDATE store_connections SET action_level=$p0, updated_at=datetime('now') WHERE store_id=$p1", normalized, storeId);
        if (db.Text("SELECT connector_type FROM store_connections WHERE store_id=$p0", storeId) == "woocommerce")
            db.Execute("UPDATE store_connections SET allowed_tools_json=$p0 WHERE store_id=$p1", JsonSerializer.Serialize(ActionLevels.ToolsFor(normalized)), storeId);
        return normalized;
    }

    public StoreConnectionInfo GetConnectionInfo(long storeId)
    {
        using var db = Open();
        var rows = db.Rows(
            "SELECT store_id, connector_type, api_base_url, credential_ref, allowed_tools_json, last_tested_at, last_error FROM store_connections WHERE store_id=$p0",
            storeId);

        if (rows.Count == 0)
        {
            return new StoreConnectionInfo(
                StoreId: storeId,
                ConnectorType: "manav_local",
                StoreDomain: "",
                ApiBaseUrl: "",
                CredentialRef: "",
                Status: "connected",
                AllowedTools: DefaultAllowedTools,
                LastTestedAt: null,
                LastError: null
            );
        }

        var r = rows[0];
        string type = Convert.ToString(r["connector_type"]) ?? "manav_local";
        string baseUrl = Convert.ToString(r["api_base_url"]) ?? "";
        string credRef = Convert.ToString(r["credential_ref"]) ?? "";
        string toolsJson = Convert.ToString(r["allowed_tools_json"]) ?? "";
        string testedRaw = Convert.ToString(r["last_tested_at"]) ?? "";
        string errRaw = Convert.ToString(r["last_error"]) ?? "";

        string[] wooTools = ActionLevels.ToolsFor(GetActionLevel(storeId));
        IReadOnlyList<string> allowed = type == "woocommerce" ? wooTools : DefaultAllowedTools;
        if (!string.IsNullOrWhiteSpace(toolsJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<string[]>(toolsJson);
                // WooCommerce: kayıtlı liste işlem seviyesini aşamaz.
                if (parsed is { Length: > 0 }) allowed = type == "woocommerce" ? parsed.Intersect(wooTools, StringComparer.OrdinalIgnoreCase).ToArray() : parsed;
            }
            catch { }
        }

        DateTimeOffset? testedAt = DateTimeOffset.TryParse(testedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
            ? dt
            : null;

        string status = !string.IsNullOrWhiteSpace(errRaw) ? "error" : testedAt.HasValue ? "connected" : "not_tested";
        return new StoreConnectionInfo(
            StoreId: storeId,
            ConnectorType: type,
            StoreDomain: "",
            ApiBaseUrl: baseUrl,
            CredentialRef: credRef,
            Status: status,
            AllowedTools: allowed,
            LastTestedAt: testedAt,
            LastError: string.IsNullOrWhiteSpace(errRaw) ? null : errRaw
        );
    }

    public StoreConnectionInfo UpsertConnection(
        long storeId,
        string connectorType,
        string? apiBaseUrl,
        string? credentialRef,
        IEnumerable<string>? allowedTools)
    {
        if (storeId <= 0) throw new StoreError(400, "Geçerli bir storeId gereklidir.");
        EnsureSchema();

        string normalizedType = (connectorType ?? "manav_local").Trim().ToLowerInvariant();
        string[] wooTools = ActionLevels.ToolsFor(GetActionLevel(storeId));
        if (normalizedType is not ("manav_local" or "custom_rest" or "woocommerce"))
            throw new StoreError(400, "Desteklenmeyen connectorType.");

        string cleanUrl = "";
        if (normalizedType is "custom_rest" or "woocommerce")
            cleanUrl = CustomRestConnector.ValidateAndNormalizeBaseUrl(apiBaseUrl ?? "");
        if (normalizedType == "woocommerce" && new Uri(cleanUrl).Scheme != Uri.UriSchemeHttps && !new Uri(cleanUrl).IsLoopback)
            throw new StoreError(400, "WooCommerce API anahtarları için HTTPS gereklidir.");

        string cleanCredRef = (credentialRef ?? "").Trim();
        if (normalizedType == "woocommerce" &&
            (cleanCredRef.Length == 0 || !System.Text.RegularExpressions.Regex.IsMatch(cleanCredRef, "^[A-Z_][A-Z0-9_]*$")))
            throw new StoreError(400, "WooCommerce için geçerli bir sunucu ortam değişkeni adı gereklidir.");
        var tools = (allowedTools ?? (normalizedType == "woocommerce" ? wooTools : DefaultAllowedTools))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (tools.Length == 0) tools = normalizedType == "woocommerce" ? wooTools : DefaultAllowedTools;
        if (normalizedType == "woocommerce" && tools.Except(wooTools, StringComparer.OrdinalIgnoreCase).Any())
            throw new StoreError(400, "WooCommerce bağlantısında yalnızca işlem seviyesinin izin verdiği araçlar açılabilir (para iadesi, iptal ve sipariş oluşturma yok).");

        using var db = dbFactory();
        db.Execute("""
        INSERT INTO store_connections(store_id, connector_type, api_base_url, credential_ref, allowed_tools_json, last_tested_at, last_error, updated_at)
        VALUES($p0, $p1, $p2, $p3, $p4, '', '', datetime('now'))
        ON CONFLICT(store_id) DO UPDATE SET
            connector_type = excluded.connector_type,
            api_base_url = excluded.api_base_url,
            credential_ref = excluded.credential_ref,
            allowed_tools_json = excluded.allowed_tools_json,
            last_tested_at = '',
            last_error = '',
            updated_at = datetime('now')
        """, storeId, normalizedType, cleanUrl, cleanCredRef, JsonSerializer.Serialize(tools));

        return GetConnectionInfo(storeId);
    }

    public async Task<object> TestConnectionAsync(long storeId, CancellationToken ct = default)
    {
        var info = GetConnectionInfo(storeId);
        var now = DateTimeOffset.UtcNow;
        try
        {
            var connector = Resolve(storeId);
            await connector.SearchProductsAsync(storeId, "", 1, ct);

            using var db = dbFactory();
            db.Execute(
                "UPDATE store_connections SET last_tested_at=$p0, last_error='', updated_at=datetime('now') WHERE store_id=$p1",
                now.ToString("O", CultureInfo.InvariantCulture), storeId);

            return new { storeId, ok = true, connectorType = info.ConnectorType, testedAt = now };
        }
        catch (Exception ex)
        {
            using var db = dbFactory();
            db.Execute(
                "INSERT INTO store_connections(store_id, connector_type, api_base_url, credential_ref, allowed_tools_json, last_tested_at, last_error, updated_at) " +
                "VALUES($p0, $p1, $p2, $p3, $p4, $p5, $p6, datetime('now')) " +
                "ON CONFLICT(store_id) DO UPDATE SET last_tested_at=excluded.last_tested_at, last_error=excluded.last_error, updated_at=datetime('now')",
                storeId, info.ConnectorType, info.ApiBaseUrl, info.CredentialRef, JsonSerializer.Serialize(info.AllowedTools),
                now.ToString("O", CultureInfo.InvariantCulture), ex.Message);

            return new { storeId, ok = false, connectorType = info.ConnectorType, testedAt = now, error = ex.Message };
        }
    }

    public IStoreConnector Resolve(long storeId)
    {
        var info = GetConnectionInfo(storeId);
        if (info.ConnectorType == "woocommerce")
        {
            string? credentials;
            if (info.CredentialRef == SiteLinkCredentialRef) { using var sdb = dbFactory(); credentials = SiteConnect.RestCredentials(sdb, storeId); }
            else credentials = string.IsNullOrWhiteSpace(info.CredentialRef) ? null : Environment.GetEnvironmentVariable(info.CredentialRef);
            return new WooCommerceConnector(info.ApiBaseUrl, credentials ?? "");
        }
        if (info.ConnectorType == "custom_rest")
        {
            string? secret = null;
            if (!string.IsNullOrWhiteSpace(info.CredentialRef))
                secret = Environment.GetEnvironmentVariable(info.CredentialRef);

            return new CustomRestConnector(
                baseUrl: info.ApiBaseUrl,
                apiKey: secret,
                bearerToken: secret,
                capabilities: StoreConnectorCapability.All);
        }

        return new ManavConnector(dbFactory);
    }

    byte[] GetSigningKey()
    {
        string? envSecret = Environment.GetEnvironmentVariable("HELPNEST_WIDGET_SIGNING_KEY");
        if (!string.IsNullOrWhiteSpace(envSecret))
            return Encoding.UTF8.GetBytes(envSecret);

        using var db = dbFactory();
        var rows = db.Rows("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_hmac_secret'");
        if (rows.Count > 0 && !string.IsNullOrWhiteSpace(Convert.ToString(rows[0]["deger"])))
            return Encoding.UTF8.GetBytes(Convert.ToString(rows[0]["deger"])!);

        string generated = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) + ":" + Path.GetFullPath(helpnestDbPath);
        db.Execute(
            "INSERT INTO magaza_ayarlari(anahtar, deger) VALUES('widget_hmac_secret', $p0) ON CONFLICT(anahtar) DO NOTHING",
            generated);

        var again = db.Rows("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_hmac_secret'");
        string finalSecret = again.Count > 0 && !string.IsNullOrWhiteSpace(Convert.ToString(again[0]["deger"]))
            ? Convert.ToString(again[0]["deger"])!
            : generated;

        return Encoding.UTF8.GetBytes(finalSecret);
    }

    public string CreateCustomerWidgetToken(long storeId, long customerId, TimeSpan? ttl = null)
    {
        long expUnix = DateTimeOffset.UtcNow.Add(ttl ?? TimeSpan.FromHours(2)).ToUnixTimeSeconds();
        string payload = $"{storeId}:{customerId}:{expUnix}";
        string b64Payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
        using var hmac = new HMACSHA256(GetSigningKey());
        string sig = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
        return $"{b64Payload}.{sig}";
    }

    public bool TryVerifyCustomerWidgetToken(string? token, long expectedStoreId, out long customerId)
    {
        customerId = 0;
        if (string.IsNullOrWhiteSpace(token)) return false;

        var parts = token.Trim().Split('.', 2);
        if (parts.Length != 2) return false;

        string payload;
        try
        {
            payload = Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]));
        }
        catch
        {
            return false;
        }

        using var hmac = new HMACSHA256(GetSigningKey());
        byte[] expectedMac = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        byte[] providedMac;
        try
        {
            providedMac = Convert.FromHexString(parts[1]);
        }
        catch
        {
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(expectedMac, providedMac))
            return false;

        var segs = payload.Split(':');
        if (segs.Length != 3) return false;
        if (!long.TryParse(segs[0], out long tokenStoreId) || tokenStoreId != expectedStoreId) return false;
        if (!long.TryParse(segs[1], out long parsedCustomerId) || parsedCustomerId <= 0) return false;
        if (!long.TryParse(segs[2], out long expUnix) || expUnix < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return false;

        customerId = parsedCustomerId;
        return true;
    }
}
