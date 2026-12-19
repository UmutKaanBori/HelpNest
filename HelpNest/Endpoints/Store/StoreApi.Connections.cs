using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

public static partial class StoreApi
{
    // Mağaza–HelpNest bağlantısı: widget bağlantısı ve mağaza bağlayıcı (WooCommerce / özel REST) ayarları.
    sealed partial class Routes
    {
        void MapConnections()
        {
            app.MapGet("/magaza/widget-durum", () =>
            {
                using var db = Open();
                if (db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_enabled'") == "0" ||
                    db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='helpnest_url'") == "")
                    return Results.Ok(new { connected = false });
                long store = CommerceTools.Store(db);
                if (store == 0) return Results.Ok(new { connected = false });
                var row = db.Rows("SELECT store_name,widget_key FROM hn.stores WHERE id=$p0", store).Single();
                using var hnConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnest }.ToString());
                hnConn.Open();
                int chunkCount = PdfKnowledgeService.CountStoreChunks(hnConn, store);
                return Results.Ok(new
                {
                    connected = true,
                    config = new
                    {
                        storeId = store,
                        storeName = row["store_name"],
                        widgetKey = row["widget_key"],
                        pdfChunkCount = chunkCount,
                        faqs = db.Rows("SELECT id,question,answer FROM hn.store_faqs WHERE store_id=$p0", store)
                    }
                });
            });

            app.MapGet("/api/merchant/widget-connection", (HttpRequest req) =>
            {
                _ = ownerStore(req) ?? throw new StoreError(401, "Mağaza yönetimi oturumu gerekli.");
                using var db = Open();
                string url = db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='helpnest_url'");
                string key = db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_api_key'");
                bool enabled = db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_enabled'") != "0" && key != "" && url != "";
                return Results.Ok(new { baseUrl = url, widgetKey = key, enabled, connected = enabled && CommerceTools.Store(db) > 0 });
            });

            app.MapPost("/api/merchant/widget-connection", async (JsonElement body, HttpRequest req, CancellationToken ct) =>
            {
                long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza yönetimi oturumu gerekli.");
                string url = CommerceTools.S(body, "baseUrl").TrimEnd('/');
                string key = CommerceTools.S(body, "widgetKey").ToUpperInvariant();
                bool enabled = body.TryGetProperty("enabled", out var enabledElement) && enabledElement.ValueKind == JsonValueKind.True;
                if (enabled && (url == "" || key == "")) throw new StoreError(400, "Widget için HelpNest adresi ve anahtar gerekli.");
                if (key != "" && !Regex.IsMatch(key, "^HN-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}$"))
                    throw new StoreError(400, "Geçerli bir widget anahtarı girin.");
                if (key != "")
                {
                    using var checkDb = Open();
                    if (checkDb.Text("SELECT widget_key FROM hn.stores WHERE id=$p0", owner) != key)
                        throw new StoreError(403, "Widget anahtarı bu mağazaya ait değil.");
                }
                if (url != "")
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || uri.AbsolutePath != "/" ||
                        (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
                        throw new StoreError(400, "HelpNest adresi HTTPS olmalı; HTTP yalnızca yerel sunucuda kullanılabilir.");
                }
                string storeName = "";
                if (enabled)
                {
                    using var client = httpClients.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(4);
                    try
                    {
                        using var response = await client.GetAsync(url + "/api/widget/config?key=" + Uri.EscapeDataString(key), ct);
                        if (!response.IsSuccessStatusCode) throw new StoreError(400, "HelpNest bağlantısı doğrulanamadı.");
                        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                        var config = document.RootElement;
                        if (CommerceTools.S(config, "widgetKey") != key || CommerceTools.N(config, "storeId") != owner)
                            throw new StoreError(403, "Widget anahtarı bu mağazaya ait değil.");
                        storeName = CommerceTools.S(config, "storeName");
                    }
                    catch (StoreError) { throw; }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                    { throw new StoreError(400, "HelpNest bağlantısı doğrulanamadı. Adresi ve sunucunun çalıştığını kontrol edin."); }
                }
                using var db = Open();
                db.Begin();
                db.Execute("INSERT INTO magaza_ayarlari VALUES('helpnest_url',$p0) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", url);
                db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_api_key',$p0) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", key);
                db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_enabled',$p0) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", enabled ? "1" : "0");
                db.Commit();
                return Results.Ok(new { connected = enabled, enabled, storeName });
            });

                    // Binding is owner-authenticated, not writable by arbitrary customers with a public key.
            app.MapPost("/api/store/bind-commerce", (HttpRequest req) =>
            {
                var store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                using var db = Open();
                db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_api_key',(SELECT widget_key FROM hn.stores WHERE id=$p0)) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", store);
                return Results.Ok(new { ok = true });
            });

            app.MapGet("/api/store/connection", (long? storeId, HttpRequest req) =>
            {
                var resolver = new StoreConnectorResolver(Open, helpnest);
                long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                long resolvedStore = storeId ?? owner;
                if (resolvedStore != owner)
                    throw new StoreError(403, "Başka bir mağazanın bağlantı bilgisine erişilemez.");
                var info = resolver.GetConnectionInfo(resolvedStore);
                return Results.Ok(new
                {
                    info.StoreId,
                    info.ConnectorType,
                    info.ApiBaseUrl,
                    info.CredentialRef,
                    info.Status,
                    info.AllowedTools,
                    info.LastTestedAt,
                    info.LastError
                });
            });

            app.MapPost("/api/store/connection", (JsonElement body, HttpRequest req) =>
            {
                var resolver = new StoreConnectorResolver(Open, helpnest);
                long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                long targetStore = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("storeId", out var sEl) && sEl.TryGetInt64(out var sVal) && sVal > 0
                    ? sVal
                    : owner;
                if (targetStore != owner)
                    throw new StoreError(403, "Başka bir mağazanın bağlantı ayarları değiştirilemez.");

                string connectorType = CommerceTools.S(body, "connectorType");
                string apiBaseUrl = CommerceTools.S(body, "apiBaseUrl");
                string credentialRef = CommerceTools.S(body, "credentialRef");
                string[]? allowedTools = null;
                if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("allowedTools", out var tEl) && tEl.ValueKind == JsonValueKind.Array)
                    allowedTools = tEl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();

                var updated = resolver.UpsertConnection(targetStore, connectorType, apiBaseUrl, credentialRef, allowedTools);
                return Results.Ok(new
                {
                    updated.StoreId,
                    updated.ConnectorType,
                    updated.ApiBaseUrl,
                    updated.CredentialRef,
                    updated.Status,
                    updated.AllowedTools,
                    updated.LastTestedAt,
                    updated.LastError
                });
            });

            app.MapPost("/api/store/connection/test", async (long? storeId, HttpRequest req, CancellationToken ct) =>
            {
                var resolver = new StoreConnectorResolver(Open, helpnest);
                long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
                long targetStore = storeId ?? owner;
                if (targetStore != owner)
                    throw new StoreError(403, "Başka bir mağazanın bağlantısı test edilemez.");
                var res = await resolver.TestConnectionAsync(targetStore, ct);
                return Results.Ok(res);
            });

            app.MapPost("/magaza/widget-bagla", () => Results.Json(new { detail = "Mağaza bağlantısını HelpNest yönetim panelinden yapın." }, statusCode: 403));
            app.MapDelete("/magaza/widget-bagla", () => Results.StatusCode(403));
        }
    }
}
