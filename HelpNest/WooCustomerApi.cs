using System.Text.Json;

namespace HelpNestApp;

/// <summary>
/// Prompt 10 uç noktaları: müşteri bağlantı gizli anahtarları, işlem seviyesi, denetim kaydı ve WooCommerce webhook'u.
/// Mağaza yalnızca oturumdan türetilir; webhook imzayla doğrulanır.
/// </summary>
public static class WooCustomerApi
{
    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, string helpnestDbPath, Func<HttpRequest, long?> ownerStore)
    {
        StoreConnectorResolver Resolver() => new(openStoreDb, helpnestDbPath);
        long Store(HttpRequest req) => ownerStore(req) ?? throw new StoreError(401, "Mağaza oturumu gerekli.");

        app.MapGet("/api/integrations/woocommerce/customer-link", (HttpRequest req) =>
        {
            long store = Store(req);
            var resolver = Resolver();
            var info = resolver.GetConnectionInfo(store);
            using var db = openStoreDb();
            string created = WooCustomerAuth.SecretsCreatedAt(db, store);
            return Results.Ok(new
            {
                configured = created != "",
                createdAt = created,
                connectorType = info.ConnectorType,
                actionLevel = resolver.GetActionLevel(store),
                allowedTools = info.AllowedTools,
                levels = ActionLevels.All,
                webhookPath = "/api/integrations/woocommerce/webhook?key=<widget-anahtarı>",
            });
        });

        // Gizli anahtarlar yalnızca üretildiği anda bir kez gösterilir; eklenti ayarlarına ve WooCommerce webhook ayarına girilir.
        app.MapPost("/api/integrations/woocommerce/customer-link", (HttpRequest req) =>
        {
            long store = Store(req);
            using var db = openStoreDb();
            var (link, hook) = WooCustomerAuth.RotateSecrets(db, store);
            AuditLog.Write(db, store, "owner", "panel", "rotate_customer_link_secret", "store:" + store, "ok");
            return Results.Ok(new { linkSecret = link, webhookSecret = hook, detail = "Bu anahtarlar yalnızca şimdi gösterilir. Eski anahtarla üretilen müşteri bağlantıları artık geçersiz." });
        });

        app.MapPut("/api/integrations/action-level", (JsonElement body, HttpRequest req) =>
        {
            long store = Store(req);
            string level = Resolver().SetActionLevel(store, CommerceTools.S(body, "level"));
            using var db = openStoreDb();
            AuditLog.Write(db, store, "owner", "panel", "set_action_level", "store:" + store, "ok", level);
            return Results.Ok(new { actionLevel = level, allowedTools = Resolver().GetConnectionInfo(store).AllowedTools });
        });

        app.MapGet("/api/audit-log", (HttpRequest req, int? limit) =>
        {
            long store = Store(req);
            using var db = openStoreDb();
            WooCustomerAuth.EnsureSchema(db);
            var returns = db.Rows("SELECT id, customer_ref customerRef, order_id orderId, status, platform_noted platformNoted, created_at createdAt FROM hn.return_requests WHERE store_id=$p0 ORDER BY id DESC LIMIT 100", store);
            return Results.Ok(new { entries = AuditLog.List(db, store, limit ?? 100), returnRequests = returns });
        });

        // WooCommerce → HelpNest sipariş olayı. Teslimat URL'si: /api/integrations/woocommerce/webhook?key=HN-…
        app.MapPost("/api/integrations/woocommerce/webhook", async (HttpRequest req) =>
        {
            string key = req.Query["key"].ToString().Trim();
            using var ms = new MemoryStream();
            await req.Body.CopyToAsync(ms);
            if (ms.Length > 1_000_000) return Results.StatusCode(413);
            byte[] raw = ms.ToArray();
            using var db = openStoreDb();
            long store = key == "" ? 0 : db.Number("SELECT coalesce((SELECT id FROM hn.stores WHERE widget_key=$p0),0)", key);
            string? secret = store > 0 ? WooCustomerAuth.Secret(db, store, "webhook_secret") : null;
            if (secret == null || !WooCustomerAuth.VerifyWebhook(secret, raw, req.Headers["X-WC-Webhook-Signature"].ToString()))
            {
                if (store > 0) AuditLog.Write(db, store, "system", "woocommerce", "webhook", "", "denied", "imza");
                return Results.Unauthorized();
            }
            string topic = req.Headers["X-WC-Webhook-Topic"].ToString();
            JsonElement payload;
            try { payload = JsonSerializer.Deserialize<JsonElement>(raw); }
            catch (JsonException) { return Results.Ok(new { ok = true, ignored = "ping" }); } // WooCommerce ilk kayıtta form gövdeli ping yollar.
            if (!topic.StartsWith("order.", StringComparison.Ordinal) || payload.ValueKind != JsonValueKind.Object)
                return Results.Ok(new { ok = true, ignored = topic });
            int notified = WooCustomerAuth.HandleOrderWebhook(db, store, req.Headers["X-WC-Webhook-Delivery-ID"].ToString(), payload, DateTimeOffset.UtcNow);
            long orderId = payload.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out var oid) ? oid : 0;
            AuditLog.Write(db, store, "system", "woocommerce", "webhook:" + topic, "order:" + orderId, notified < 0 ? "duplicate" : "ok", notified >= 0 ? $"{notified} görüşme bilgilendirildi" : "");
            return Results.Ok(new { ok = true, duplicate = notified < 0, notified = Math.Max(0, notified) });
        });
    }
}
