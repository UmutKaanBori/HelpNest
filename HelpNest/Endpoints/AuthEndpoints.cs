using System.Text.Json;

namespace HelpNestApp;

// Kimlik doğrulama: kayıt, giriş, oturum, iki adımlı doğrulama, SSO ve yerel demo oturumu.
sealed partial class HelpNestEndpoints
{
    void MapAuth()
    {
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
                    insUser.Parameters.AddWithValue("$p", PasswordHasher.Hash(password));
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

            if (!PasswordHasher.Verify(password, hash))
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

        // SSO: eklentinin aldığı 60 saniyelik tek kullanımlık belirteç bir kez panel oturumuna çevrilir.
        app.MapPost("/api/auth/sso", (JsonElement body, HttpRequest req) =>
        {
            long? userId;
            using (var sdb = new StoreDb(ManavDbPath(), dbPath)) userId = SiteConnect.ConsumeSso(sdb, StrProp(body, "token"), DateTimeOffset.UtcNow);
            if (userId == null) return Results.Json(new { detail = "Giriş bağlantısı geçersiz, kullanılmış veya süresi dolmuş." }, statusCode: 401);
            using var db = OpenDb();
            return Results.Ok(BuildUserSessionPayload(db, userId.Value, "sso"));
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
    }
}
