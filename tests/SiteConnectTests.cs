using System.Security.Cryptography;
using System.Text;
using HelpNestApp;

/// <summary>Eklenti seti Prompt 02: şifreli saklama, tek tıkla bağlanma kodu, imzalı site istekleri ve SSO güvenlik testleri.</summary>
static class SiteConnectTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        SecretBox.Configure(RandomNumberGenerator.GetBytes(32));
        string sealedText = SecretBox.Seal("ck_abc:cs_def");
        check(SecretBox.Open(sealedText) == "ck_abc:cs_def" && !sealedText.Contains("ck_abc") && SecretBox.Seal("x") != SecretBox.Seal("x"),
            "store secrets are sealed with AES-GCM (random nonce, no plaintext in the stored value)");
        var raw = Convert.FromBase64String(sealedText[3..]); raw[^1] ^= 1;
        bool tamperRejected = false;
        try { SecretBox.Open("v1:" + Convert.ToBase64String(raw)); } catch (CryptographicException) { tamperRejected = true; }
        check(tamperRejected, "tampered sealed value is rejected");

        string dir = Path.Combine(root, ".test-runs", "site-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        using var db = new StoreDb(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db"));
        db.Execute("""
            CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT);
            INSERT INTO hn.stores VALUES(1,10,'HN-AAAA-BBBB-CCCC','A'),(2,20,'HN-DDDD-EEEE-FFFF','B');
            CREATE TABLE hn.site_widget_settings(store_id INTEGER PRIMARY KEY, position TEXT NOT NULL, color TEXT NOT NULL, greeting TEXT NOT NULL);
            INSERT INTO hn.site_widget_settings VALUES(1,'left','#b45309','Hoş geldiniz!');
            """);
        db.Initialize();
        check(SiteConnectApi.WidgetSettings(db, 1) == new SiteConnectApi.WidgetAppearance("left", "#b45309", "Hoş geldiniz!")
              && SiteConnectApi.WidgetSettings(db, 2) == new SiteConnectApi.WidgetAppearance(),
            "existing widget appearance migrates to Classic without changing the location, launcher color or greeting");
        db.Execute("UPDATE hn.site_widget_settings SET theme='night',chat_header_color='#112233',chat_accent_color='#fefefe' WHERE store_id=1");
        check(SiteConnectApi.WidgetSettings(db, 1) is { Theme: "night", ChatHeaderColor: "#112233", ChatAccentColor: "#fefefe", Color: "#b45309" }
              && SiteConnectApi.WidgetSettings(db, 2) is { Theme: "classic", ChatHeaderColor: "", ChatAccentColor: "" },
            "chat theme and colors belong to the store and are independent of the launcher color");
        var now = DateTimeOffset.UtcNow;
        const string siteA = "http://127.0.0.1:8090", siteB = "https://b.example";

        // Dönüş adresi: yalnızca bağlanan sitenin /wp-admin/ altı.
        static bool Rejects(Action a) { try { a(); return false; } catch (StoreError) { return true; } }
        check(SiteConnect.ValidateReturnUrl(siteA, siteA + "/wp-admin/admin.php?page=helpnest").StartsWith(siteA + "/wp-admin/")
              && Rejects(() => SiteConnect.ValidateReturnUrl(siteA, "https://evil.example/wp-admin/x"))
              && Rejects(() => SiteConnect.ValidateReturnUrl(siteA, "http://127.0.0.1:8091/wp-admin/x"))
              && Rejects(() => SiteConnect.ValidateReturnUrl(siteA, siteA + "/wp-login.php")),
            "return URL must stay on the connecting site's wp-admin (no open redirect)");
        check(Rejects(() => SiteConnect.NormalizeSiteUrl("http://shop.example")) && SiteConnect.NormalizeSiteUrl("https://shop.example/") == "https://shop.example",
            "remote sites must use HTTPS; local HTTP is allowed");

        // Kod: tek kullanımlık, süreli, siteye bağlı.
        string code = SiteConnect.CreateCode(db, 1, 10, siteA, "order_read", now);
        check(Rejects(() => SiteConnect.Exchange(db, code, siteB, now)), "connect code issued for one site cannot be exchanged by another site");
        var ex = SiteConnect.Exchange(db, code, siteA, now);
        check(ex.StoreId == 1 && ex.ActionLevel == "order_read" && ex.SiteSecret.Length == 64 && WooCustomerAuth.Secret(db, 1, "link_secret") == ex.LinkSecret,
            "connect code exchange returns site, customer-link and webhook secrets for the approving store");
        check(Rejects(() => SiteConnect.Exchange(db, code, siteA, now)), "connect code cannot be reused");
        string old = SiteConnect.CreateCode(db, 1, 10, siteA, "catalog_only", now.AddMinutes(-10));
        check(Rejects(() => SiteConnect.Exchange(db, old, siteA, now)), "expired connect code is rejected");
        check(db.Text("SELECT site_secret_enc FROM hn.site_links WHERE store_id=1").StartsWith("v1:")
              && !db.Text("SELECT site_secret_enc FROM hn.site_links WHERE store_id=1").Contains(ex.SiteSecret),
            "site secret is stored encrypted");
        var exB = SiteConnect.Exchange(db, SiteConnect.CreateCode(db, 2, 20, siteB, "catalog_only", now), siteB, now);

        // İmzalı istek: zaman damgası penceresi, nonce tekrarı, başka sitenin anahtarı.
        byte[] body = Encoding.UTF8.GetBytes("{}");
        string Nonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        SiteConnect.VerifyResult Verify(long site, string secret, long ts, string nonce, string path = "/api/site/v1/status", byte[]? b = null) =>
            SiteConnect.VerifyRequest(db, site.ToString(), ts.ToString(), nonce, SiteConnect.Signature(secret, "GET", path, ts, nonce, b ?? body), "GET", path, body, now);
        long t0 = now.ToUnixTimeSeconds();
        string n1 = Nonce();
        var ok = Verify(ex.SiteId, ex.SiteSecret, t0, n1);
        check(ok.Ok && ok.Site!.StoreId == 1, "signed site request is accepted");
        check(Verify(ex.SiteId, ex.SiteSecret, t0, n1).Error == "nonce tekrar kullanıldı", "replayed site request (same nonce) is rejected");
        check(Verify(ex.SiteId, ex.SiteSecret, t0 - 600, Nonce()).Error == "zaman damgası pencere dışında", "site request with an old timestamp is rejected");
        check(Verify(ex.SiteId, exB.SiteSecret, t0, Nonce()).Error == "imza" && Verify(exB.SiteId, ex.SiteSecret, t0, Nonce()).Error == "imza",
            "one site's secret cannot sign requests for another store");
        check(Verify(ex.SiteId, ex.SiteSecret, t0, Nonce(), b: Encoding.UTF8.GetBytes("{\"x\":1}")).Error == "imza", "changing the body breaks the signature");
        var unsigned = SiteConnect.VerifyRequest(db, ex.SiteId.ToString(), t0.ToString(), Nonce(), "", "GET", "/api/site/v1/status", body, now);
        check(!unsigned.Ok, "unsigned site request is rejected");

        // REST anahtarı şifreli; bağlantı kesilince silinir.
        SiteConnect.SaveRestCredentials(db, 1, "ck_test1", "cs_test1");
        check(SiteConnect.RestCredentials(db, 1) == "ck_test1:cs_test1" && !db.Text("SELECT rest_credentials_enc FROM hn.site_links WHERE store_id=1").Contains("cs_test1"),
            "WooCommerce REST key is stored encrypted per store");
        check(Rejects(() => SiteConnect.SaveRestCredentials(db, 1, "abc", "def")), "malformed REST key is rejected");

        // SSO: 60 sn, tek kullanım.
        string sso = SiteConnect.CreateSso(db, 10, 1, now);
        check(SiteConnect.ConsumeSso(db, sso, now) == 10 && SiteConnect.ConsumeSso(db, sso, now) == null, "SSO link opens the panel once");
        string late = SiteConnect.CreateSso(db, 10, 1, now);
        check(SiteConnect.ConsumeSso(db, late, now.AddSeconds(61)) == null, "SSO link expires after 60 seconds");

        SiteConnect.Disconnect(db, 1);
        check(SiteConnect.Find(db, ex.SiteId) == null && SiteConnect.RestCredentials(db, 1) == null && WooCustomerAuth.Secret(db, 1, "link_secret") == null
              && !Verify(ex.SiteId, ex.SiteSecret, t0, Nonce()).Ok && SiteConnect.Find(db, exB.SiteId) != null,
            "disconnect deletes the site link, REST key and customer secrets; other stores are untouched");

        // PHP eklentisi aynı imzayı üretiyor mu (helpnest_request_signature ↔ SiteConnect.Signature)?
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        string? php = new[] { Environment.GetEnvironmentVariable("HELPNEST_PHP") }
            .Concat(pathDirs.SelectMany(d => new[] { Path.Combine(d, "php.exe"), Path.Combine(d, "php") }))
            .Concat([Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "tools", "php83", "php.exe"), "/usr/bin/php"])
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && File.Exists(x));
        if (php != null)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(php) { RedirectStandardOutput = true };
            foreach (var arg in new[] { Path.Combine(root, "tests", "php", "plugin-tests.php"), "sign", "sırr-ı", "POST", "/api/site/v1/proxy/api/inbox?status=waiting", "1766000000", "00ff00ff00ff00ff", "{\"a\":\"ç\"}" })
                psi.ArgumentList.Add(arg);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            string phpSig = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit();
            check(phpSig == SiteConnect.Signature("sırr-ı", "POST", "/api/site/v1/proxy/api/inbox?status=waiting", 1766000000, "00ff00ff00ff00ff", Encoding.UTF8.GetBytes("{\"a\":\"ç\"}")),
                "site request signature from the PHP plugin matches HelpNest");
        }
        else Console.WriteLine("SKIP PHP site signature compatibility (php not found)");

        // Vekil izin listesi: yalnızca listedeki panel uç noktaları.
        check(SiteConnectApi.ProxyAllowed("GET", "/api/inbox") && SiteConnectApi.ProxyAllowed("POST", "/api/tickets/abcdefgh12/reply")
              && !SiteConnectApi.ProxyAllowed("POST", "/api/team/invite") && !SiteConnectApi.ProxyAllowed("DELETE", "/api/face/reset")
              && !SiteConnectApi.ProxyAllowed("GET", "/api/inbox/../team"), "the plugin proxy only reaches an allow-list of panel endpoints");
    }
}
