using System.Text.Json;

namespace HelpNestApp;

/// <summary>Prompt 07 uç noktaları: İçgörüler özeti, küme adını değiştirme, yeni küme önerisini kabul. Hiçbiri fiyat, stok ya da kampanya değiştirmez.</summary>
public static class InsightsApi
{
    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, string root, Func<HttpRequest, (long UserId, long StoreId)?> caller, Func<long, IStoreConnector?> connector)
    {
        (long UserId, long StoreId) Who(HttpRequest req) => caller(req) ?? throw new StoreError(401, "HelpNest'e giriş yapın.");

        app.MapGet("/api/insights", async (string? sample, HttpRequest req, CancellationToken ct) =>
        {
            var o = Who(req);
            bool useSample = sample == "1";
            using var db = openStoreDb();
            var woo = connector(o.StoreId) as WooCommerceConnector;
            var today = DateTime.UtcNow.Date;
            var q = Insights.Questions(db, o.StoreId, root, useSample, today);
            var r = await SafeAsync(() => Insights.ReviewsAsync(db, o.StoreId, root, useSample, woo, today, ct), "Yorumlar alınamadı");
            var d = await SafeAsync(() => Insights.DemandAsync(db, o.StoreId, root, useSample, woo, today, ct, openStoreDb), "Talep tahmini için sipariş verisi alınamadı");
            var sales = Recommend.Report(db, o.StoreId, new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc));
            var dj = d.Data == null ? default : JsonSerializer.SerializeToElement(d.Data);
            bool demandSynthetic = dj.ValueKind == JsonValueKind.Object && dj.TryGetProperty("synthetic", out var sy) && sy.GetBoolean();
            return Results.Ok(new
            {
                sample = useSample, synthetic = useSample || demandSynthetic,
                label = useSample ? "Örnek (sentetik) veri: gerçek mağaza verisi değildir." : demandSynthetic ? "Siparişler örnek (sentetik) veridir: WooCommerce'e aktarılan test siparişleri." : null,
                summary = Insights.Summary(q, r, d, sales), questions = q, reviews = r, demand = d, sales,
            });
        });
        app.MapPost("/api/insights/clusters/{id:long}/rename", (long id, JsonElement body, HttpRequest req) =>
        {
            var o = Who(req);
            using var db = openStoreDb();
            QuestionTrends.Rename(db, o.StoreId, id, CommerceTools.S(body, "name"));
            AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "insights_cluster_rename", "cluster:" + id, "ok");
            return Results.Ok(new { ok = true });
        });
        app.MapPost("/api/insights/clusters/accept-proposal", (HttpRequest req) =>
        {
            var o = Who(req);
            using var db = openStoreDb();
            long id = QuestionTrends.AcceptProposal(db, o.StoreId);
            AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "insights_cluster_add", "cluster:" + id, "ok");
            return Results.Ok(new { ok = true, id });
        });
    }

    static async Task<Insights.Section> SafeAsync(Func<Task<Insights.Section>> f, string message)
    {
        try { return await f(); }
        catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException) { return new("yetersiz", message + ": " + e.Message, null); }
    }
}
