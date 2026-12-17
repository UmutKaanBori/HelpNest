using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelpNestApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

/// <summary>
/// Prompt 10 uçtan uca smoke: çalışan HelpNest sunucusu, bu süreçte açılan sahte WooCommerce REST sunucusuna gerçek HTTP ile bağlanır.
/// Sunucu HELPNEST_WOO_SMOKE=ck_…:cs_… ortam değişkeniyle başlatılmadıysa atlanır (tarayıcı denemesi değildir).
/// </summary>
static class WooSmoke
{
    const string FakeUrl = "http://127.0.0.1:18893";

    public static async Task Run(HttpClient admin, byte[] policyPdf, Action<bool, string> check)
    {
        if (Environment.GetEnvironmentVariable("HELPNEST_WOO_SMOKE") is not { Length: > 0 })
        {
            Console.WriteLine("SKIP WooCommerce end-to-end smoke (HELPNEST_WOO_SMOKE not set for this run)");
            return;
        }
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(FakeUrl);
        builder.Logging.ClearProviders();
        var fake = builder.Build();
        int refunds = 0;
        bool signed = true;
        const string o101 = """{"id":101,"number":"101","status":"processing","total":"120.50","currency":"TRY","customer_id":7,"date_created_gmt":"2026-12-10T09:00:00"}""";
        const string o201 = """{"id":201,"number":"201","status":"on-hold","total":"999.99","currency":"TRY","customer_id":8,"date_created_gmt":"2026-12-11T09:00:00"}""";
        fake.Use(async (ctx, next) =>
        {
            signed &= ctx.Request.Query.ContainsKey("oauth_signature") && !ctx.Request.QueryString.Value!.Contains("cs_");
            if (ctx.Request.Path.Value!.Contains("/refunds")) refunds++;
            await next(ctx);
        });
        fake.MapGet("/wp-json/wc/v3/orders", (HttpRequest r) => Results.Text(r.Query["customer"] == "7" ? $"[{o101}]" : r.Query["customer"] == "8" ? $"[{o201}]" : "[]", "application/json"));
        fake.MapGet("/wp-json/wc/v3/orders/{id:long}", (long id) => id == 101 ? Results.Text(o101, "application/json") : id == 201 ? Results.Text(o201, "application/json") : Results.NotFound());
        fake.MapGet("/wp-json/wc/v3/products", () => Results.Text("[]", "application/json"));
        await fake.StartAsync();
        try
        {
            // Ayrı mağaza: diğer smoke adımlarını etkilemez.
            using var http = new HttpClient { BaseAddress = admin.BaseAddress };
            var reg = await (await http.PostAsJsonAsync("/api/auth/register", new { fullName = "Woo Owner", storeName = "Woo Smoke", username = "woo-" + Guid.NewGuid().ToString("N"), password = "test-password-123" }))
                .Content.ReadFromJsonAsync<JsonElement>();
            http.DefaultRequestHeaders.Authorization = new("Bearer", reg.GetProperty("token").GetString());
            using (var form = new MultipartFormDataContent()) { form.Add(new ByteArrayContent(policyPdf), "file", "policy.pdf"); (await http.PostAsync("/api/policies/pdf", form)).EnsureSuccessStatusCode(); }
            string key = (await http.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("store").GetProperty("widgetKey").GetString()!;
            var conn = await http.PostAsJsonAsync("/api/store/connection", new { connectorType = "woocommerce", apiBaseUrl = FakeUrl, credentialRef = "HELPNEST_WOO_SMOKE" });
            check(conn.IsSuccessStatusCode, "WooCommerce connection is saved for the pilot store");
            var level = await (await http.PutAsJsonAsync("/api/integrations/action-level", new { level = "order_read" })).Content.ReadFromJsonAsync<JsonElement>();
            check(level.GetProperty("actionLevel").GetString() == "order_read" && level.GetProperty("allowedTools").EnumerateArray().Any(t => t.GetString() == "get_order_status")
                  && level.GetProperty("allowedTools").EnumerateArray().All(t => t.GetString() != "request_return"),
                "owner raises the action level to order_read; request_return stays closed");
            var secrets = await (await http.PostAsync("/api/integrations/woocommerce/customer-link", null)).Content.ReadFromJsonAsync<JsonElement>();
            string linkSecret = secrets.GetProperty("linkSecret").GetString()!, hookSecret = secrets.GetProperty("webhookSecret").GetString()!;
            var link = await http.GetFromJsonAsync<JsonElement>("/api/integrations/woocommerce/customer-link");
            check(link.GetProperty("configured").GetBoolean() && !link.GetRawText().Contains(linkSecret), "customer link secret is shown once and never returned again");

            string Token() => WooCustomerAuth.Create(linkSecret, key, 7, "ali@example.com", DateTimeOffset.UtcNow.AddMinutes(9).ToUnixTimeSeconds(),
                Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
            string token = Token();
            var start = await (await http.PostAsJsonAsync("/api/widget/start", new { key, customerToken = token })).Content.ReadFromJsonAsync<JsonElement>();
            check(start.GetProperty("customer").GetBoolean(), "widget session binds the logged-in WooCommerce customer");
            var replay = await (await http.PostAsJsonAsync("/api/widget/start", new { key, customerToken = token })).Content.ReadFromJsonAsync<JsonElement>();
            check(!replay.GetProperty("customer").GetBoolean(), "replayed customer key starts a guest session");
            string ticket = start.GetProperty("ticketId").GetString()!;
            async Task<string> Say(string t, string message)
            {
                var r = await (await http.PostAsJsonAsync("/api/widget/chat", new { key, ticketId = t, message })).Content.ReadFromJsonAsync<JsonElement>();
                return r.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!;
            }
            string answer = await Say(ticket, "Siparişim nerede?");
            check(answer.Contains("#101") && answer.Contains("Hazırlanıyor") && !answer.Contains("#201"), $"'siparişim nerede' returns the customer's real order status over HTTP ({answer.Split('\n')[0]})");
            check(signed, "HelpNest called WooCommerce with OAuth-signed requests and no secret in the URL");
            string foreign = await Say(ticket, "201 numaralı siparişim nerede?");
            check(foreign.Contains("bulamadım") && !foreign.Contains("Beklemede"), "another customer's order number is 'not found' end to end");
            string guestTicket = replay.GetProperty("ticketId").GetString()!;
            check((await Say(guestTicket, "Siparişim nerede?")).Contains("giriş"), "guest widget session is asked to log in, no order data");
            string ret = await Say(ticket, "101 numaralı siparişi iade etmek istiyorum");
            check(ret.Contains("aktarılmak ister misiniz") && refunds == 0, "return request at order_read offers a handoff; no refund call");

            byte[] body = Encoding.UTF8.GetBytes("""{"id":101,"number":"101","status":"completed","customer_id":7}""");
            using var bad = new HttpRequestMessage(HttpMethod.Post, $"/api/integrations/woocommerce/webhook?key={key}") { Content = new ByteArrayContent(body) };
            bad.Headers.Add("X-WC-Webhook-Signature", "invalid");
            bad.Headers.Add("X-WC-Webhook-Topic", "order.updated");
            check((int)(await http.SendAsync(bad)).StatusCode == 401, "unsigned order webhook is rejected");
            using var good = new HttpRequestMessage(HttpMethod.Post, $"/api/integrations/woocommerce/webhook?key={key}") { Content = new ByteArrayContent(body) };
            good.Headers.Add("X-WC-Webhook-Signature", Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(hookSecret), body)));
            good.Headers.Add("X-WC-Webhook-Topic", "order.updated");
            good.Headers.Add("X-WC-Webhook-Delivery-ID", Guid.NewGuid().ToString("N"));
            var hook = await (await http.SendAsync(good)).Content.ReadFromJsonAsync<JsonElement>();
            check(hook.GetProperty("notified").GetInt32() >= 1, "signed order webhook updates the customer's open conversation");

            var audit = await http.GetFromJsonAsync<JsonElement>("/api/audit-log");
            var entries = audit.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("tool").GetString() + ":" + e.GetProperty("result").GetString()).ToList();
            check(entries.Contains("list_customer_orders:ok") && entries.Contains("get_order_status:not_found") && entries.Contains("request_return:denied")
                  && entries.Contains("bind_customer:denied") && entries.Contains("webhook:denied"), $"audit log shows tool calls, denials and webhook results ({entries.Count} entries)");
        }
        finally { await fake.StopAsync(); await fake.DisposeAsync(); }
    }
}
