using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
namespace HelpNestApp;
/// <summary>
/// WordPress yönetim paneli için ek uç noktalar (mağaza sahibi oturumu; eklenti vekilinden de erişilir):
/// satış özeti ve asistanın katkısı, politika içeriği (belgeler, parçalar, öğrenilen kurallar), sık sorulan soru listesi,
/// mağaza başına dil modeli (NestLM) anahtarı ve kullanılan modellerin özeti. Hiçbiri WooCommerce'e yazmaz.
/// </summary>
public static class AdminApi
{
    static readonly ConcurrentDictionary<string, (DateTime At, object Body)> SalesCache = new();
    static readonly ConcurrentDictionary<string, Task<object>> SalesRunning = new();
    /// <summary>Bu süreden yeni özet yeniden okunmaz; eskisi hemen gösterilir ve arka planda yenilenir.</summary>
    static readonly TimeSpan SalesFresh = TimeSpan.FromSeconds(60);
    /// <summary>Elde özet yokken isteğin en uzun bekleyişi.</summary>
    static readonly TimeSpan SalesWait = TimeSpan.FromSeconds(3);

    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, Func<SqliteConnection> openHn, string root,
        Func<HttpRequest, (long UserId, long StoreId)?> caller, Func<long, IStoreConnector?> connector)
    {
        (long UserId, long StoreId) Who(HttpRequest req) => caller(req) ?? throw new StoreError(401, "HelpNest'e giriş yapın.");

        // ---- Satış özeti: WooCommerce siparişleri canlı okunur; asistanın katkısı veritabanındaki sohbet olaylarıyla eşleştirilir ----
        app.MapGet("/api/sales/summary", async (string? from, string? to, HttpRequest req, CancellationToken ct) =>
        {
            var o = Who(req);
            var (start, end) = Range(from, to, 30);
            string key = $"{o.StoreId}:{start:yyyyMMdd}:{end:yyyyMMdd}";
            bool have = SalesCache.TryGetValue(key, out var c);
            if (have && DateTime.UtcNow - c.At < SalesFresh) return Results.Ok(c.Body);
            if (connector(o.StoreId) is not WooCommerceConnector woo) throw new StoreError(409, "Satış özeti için WooCommerce bağlantısı gerekli.");
            // Siparişlerin hepsini okumak binlerce siparişte 15 sn'yi geçer. İstek WordPress eklentisinden gelir; tek iş yapabilen yerel PHP
            // sunucusu cevap gelene kadar bütün siteyi bekletir. Bu yüzden okuma arka planda sürer: eldeki özet hemen döner, yoksa kısa beklenir.
            var task = SalesRunning.GetOrAdd(key, k => Task.Run(async () =>
            {
                try
                {
                    var orders = await woo.ListOrdersForSalesAsync(start, end.AddDays(1), 20, CancellationToken.None);
                    using var db = openStoreDb();
                    // Webhook teslim edilemese bile (yerel kurulum, WP-Cron kapalı) katkı siparişler okunurken hesaplanır; Attribute tekrar çağrılabilir.
                    foreach (var ord in orders.Where(x => x.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String && Paid.Contains(s.GetString()!)))
                        Recommend.Attribute(db, o.StoreId, ord, DateTimeOffset.UtcNow);
                    object fresh = Summarize(db, o.StoreId, orders, start, end);
                    SalesCache[k] = (DateTime.UtcNow, fresh);
                    return fresh;
                }
                finally { SalesRunning.TryRemove(k, out _); }
            }));
            if (have) return Results.Ok(c.Body);
            await Task.WhenAny(task, Task.Delay(SalesWait, ct));
            if (!task.IsCompleted) throw new StoreError(503, "Satış özeti hazırlanıyor. Yaklaşık 20 saniye sonra sayfayı yenileyin.");
            var body = await task;
            return Results.Ok(body);
        });

        // ---- Politika içeriği: yüklenen belgeler, bilgi parçaları (metin), modelin çıkardığı kurallar ve uygulanan ticari kurallar ----
        app.MapGet("/api/policies/content", (HttpRequest req) =>
        {
            var o = Who(req);
            using var hn = openHn();
            var docs = PdfKnowledgeService.ListStoreDocuments(hn, o.StoreId);
            var chunks = new List<object>();
            using (var cmd = hn.CreateCommand())
            {
                cmd.CommandText = "SELECT document_id, page_number, section_title, chunk_text FROM store_policy_chunks WHERE store_id=$s ORDER BY document_id DESC, id LIMIT 400";
                cmd.Parameters.AddWithValue("$s", o.StoreId);
                using var r = cmd.ExecuteReader();
                while (r.Read()) chunks.Add(new { documentId = r.GetInt64(0), page = r.GetInt32(1), section = r.GetString(2), text = r.GetString(3) });
            }
            using var db = openStoreDb();
            var p = CommerceTools.Policy(db, o.StoreId);
            return Results.Ok(new
            {
                documents = docs.Select(d => new { id = d.Id, fileName = d.FileName, pages = d.PageCount, characters = d.CharCount, chunks = d.ChunkCount, uploadedAt = d.UploadedAt }),
                chunks,
                applied = new { returnDays = p.ReturnDays, freeShippingKurus = p.FreeShipping, shippingKurus = p.Shipping, returnsEnabled = p.ReturnsEnabled },
                proposals = PolicyRuleProposalService.List(hn, o.StoreId),
                site = SiteKnowledge.Pages(db, o.StoreId).Count,
            });
        });

        // ---- Sık sorulan sorular (mağazanın kendi cevapları): liste. Ekleme/düzenleme POST /api/faqs, silme DELETE /api/faqs/{id} ----
        app.MapGet("/api/faqs", (HttpRequest req) =>
        {
            var o = Who(req);
            using var hn = openHn();
            var list = new List<object>();
            using var cmd = hn.CreateCommand();
            cmd.CommandText = "SELECT id, question, answer, sort_order FROM store_faqs WHERE store_id=$s ORDER BY sort_order, id";
            cmd.Parameters.AddWithValue("$s", o.StoreId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new { id = r.GetInt64(0), question = r.GetString(1), answer = r.GetString(2), custom = r.GetInt64(3) == 99 });
            return Results.Ok(new { faqs = list });
        });

        // ---- Dil modeli (NestLM) mağaza anahtarı ----
        app.MapGet("/api/llm-settings", async (HttpRequest req, CancellationToken ct) =>
        {
            var o = Who(req);
            using var db = openStoreDb();
            return Results.Ok(await LlmState(db, o.StoreId, root, ct));
        });
        app.MapPut("/api/llm-settings", async (JsonElement body, HttpRequest req, CancellationToken ct) =>
        {
            var o = Who(req);
            bool enabled = body.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
            if (enabled && LlmSettings.FromEnv() == LlmMode.Off) throw new StoreError(409, "NestLM bu sunucuda kapalı (HELPNEST_LLM_MODE=off); mağaza ayarıyla açılamaz.");
            using var db = openStoreDb();
            LlmSettings.SaveForStore(db, o.StoreId, enabled ? LlmMode.Cascade | LlmMode.Rephrase : LlmMode.Off);
            AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "llm_settings", enabled ? "cascade+rephrase" : "off", "ok");
            return Results.Ok(await LlmState(db, o.StoreId, root, ct));
        });

        // ---- Kullanılan modellerin sade özeti ----
        app.MapGet("/api/models/overview", async (HttpRequest req, CancellationToken ct) =>
        {
            var o = Who(req);
            var reg = ModelRegistry.Load(root);
            using var db = openStoreDb();
            var llm = await LlmState(db, o.StoreId, root, ct);
            var items = Catalog.Select(m =>
            {
                var e = reg.Models.FirstOrDefault(x => x.Name == m.Name && x.Status == "active") ?? reg.Models.FirstOrDefault(x => x.Name == m.Name);
                bool ok = e != null && ModelRegistry.Verify(root, e, out _);
                string state = e == null ? "yok" : e.Status == "active" ? (ok ? "kullanımda" : "dosya doğrulanamadı") : e.Status == "shadow" ? "kullanılmıyor (yedek/deney)" : e.Status;
                return new { name = m.Name, title = m.Title, what = m.What, where = m.Where, state, version = e?.Version ?? "", metric = e?.Metrics is { } mt ? m.Metric(mt) : "ölçülmedi" };
            }).ToList();
            return Results.Ok(new { models = items, llm });
        });
    }

    static (DateTime Start, DateTime End) Range(string? from, string? to, int days)
    {
        static DateTime? D(string? s) => DateTime.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d.Date : null;
        var end = D(to) ?? DateTime.UtcNow.Date;
        var start = D(from) ?? end.AddDays(-(days - 1));
        if (start > end) (start, end) = (end, start);
        if ((end - start).TotalDays > 366) start = end.AddDays(-366);
        return (start, end);
    }

    static readonly HashSet<string> Paid = ["completed", "processing", "on-hold"];
    static long Kurus(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (long)Math.Round(d * 100) : 0;

    /// <summary>Satış özeti: ödenmiş/işlenen siparişler (tamamlandı, hazırlanıyor, beklemede); iptal, başarısız ve iade edilenler ayrı sayılır.</summary>
    public static object Summarize(StoreDb db, long store, List<JsonElement> orders, DateTime start, DateTime end)
    {
        var paid = new List<(long Id, DateTime At, long Total, JsonElement O)>();
        var status = new Dictionary<string, int>();
        bool synthetic = false;
        foreach (var o in orders)
        {
            string st = o.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "";
            status[st] = status.GetValueOrDefault(st) + 1;
            if (o.TryGetProperty("meta_data", out var md) && md.ValueKind == JsonValueKind.Array && md.EnumerateArray().Any(m => m.TryGetProperty("key", out var k) && k.GetString() == "_helpnest_synthetic")) synthetic = true;
            if (!Paid.Contains(st)) continue;
            DateTime.TryParse(o.TryGetProperty("date_created_gmt", out var dc) ? dc.GetString() : "", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at);
            paid.Add((o.GetProperty("id").GetInt64(), at, Kurus(o, "total"), o));
        }
        long revenue = paid.Sum(p => p.Total);
        var daily = Enumerable.Range(0, (int)(end - start).TotalDays + 1).Select(i => start.AddDays(i)).Select(d =>
        {
            var day = paid.Where(p => p.At.Date == d).ToList();
            return new { date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), orders = day.Count, revenueKurus = day.Sum(p => p.Total) };
        }).ToList();
        var top = paid.SelectMany(p => p.O.TryGetProperty("line_items", out var li) && li.ValueKind == JsonValueKind.Array ? li.EnumerateArray() : Enumerable.Empty<JsonElement>())
            .GroupBy(l => l.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "Ürün")
            .Select(g => new { name = g.Key, quantity = g.Sum(l => l.TryGetProperty("quantity", out var q) && q.TryGetDouble(out var qv) ? qv : 0), revenueKurus = g.Sum(l => Kurus(l, "total")) })
            .OrderByDescending(x => x.revenueKurus).Take(5).ToList();
        // Asistanın katkısı: dönemdeki ödenmiş siparişlerde sohbetten eklenen ya da öneriyle kabul edilen kalemler (veritabanı: hn.rec_attributions).
        var ids = paid.Select(p => p.Id).ToHashSet();
        var attr = Recommend.AttributionsFor(db, store, ids);
        long assistantKurus = attr.Sum(a => a.TotalKurus);
        return new
        {
            from = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            orders = paid.Count, revenueKurus = revenue, averageKurus = paid.Count == 0 ? 0 : revenue / paid.Count,
            cancelledOrFailed = status.Where(s => s.Key is "cancelled" or "failed").Sum(s => s.Value), refundedOrders = status.GetValueOrDefault("refunded"),
            pending = status.GetValueOrDefault("pending"), statuses = status, daily, topProducts = top, synthetic, truncated = orders.Count >= 2000,
            assistant = new
            {
                orders = attr.Select(a => a.OrderId).Distinct().Count(), items = attr.Count, revenueKurus = assistantKurus,
                share = revenue == 0 ? 0 : Math.Round((double)assistantKurus / revenue, 4),
                fromChat = attr.Where(a => a.Kind == "sohbet_sepet").Sum(a => a.TotalKurus), fromSuggestion = attr.Where(a => a.Kind == "oneri_kabul").Sum(a => a.TotalKurus),
                note = Recommend.CausalityNote,
            },
        };
    }

    static async Task<object> LlmState(StoreDb db, long store, string root, CancellationToken ct)
    {
        var mode = LlmSettings.ForStore(db, store);
        string url = Environment.GetEnvironmentVariable("HELPNEST_LLM_URL") ?? "http://127.0.0.1:8080";
        bool reachable = false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1.5) };
            using var res = await http.GetAsync(url.TrimEnd('/') + "/health", ct);
            reachable = res.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
        return new
        {
            enabled = mode != LlmMode.Off, mode = LlmSettings.Name(mode), serverOff = LlmSettings.FromEnv() == LlmMode.Off, storeSetting = LlmSettings.HasStoreSetting(db, store), serverDefault = LlmSettings.Name(LlmSettings.FromEnv()),
            reachable, backend = LlmSettings.Backend(root), stats = LlmStats.Snapshot(),
        };
    }

    sealed record ModelInfo(string Name, string Title, string What, string Where, Func<JsonElement, string> Metric);
    static double? Num(JsonElement e, params string[] path)
    {
        foreach (var p in path) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null; }
        return e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;
    }
    static string Pct(double? v) => v is { } x ? "%" + (x * 100).ToString("0.0", CultureInfo.GetCultureInfo("tr-TR")) : "—";
    static string F(double? v) => v is { } x ? x.ToString("0.000", CultureInfo.GetCultureInfo("tr-TR")) : "—";
    static readonly ModelInfo[] Catalog =
    [
        new("intent-lr", "Niyet modeli", "Müşteri mesajının ne istediğini seçer (sipariş durumu, iade, iptal, kural sorusu…).", "Sohbet: sipariş, iade ve iptal aracının seçimi (yalnızca bu model; NestLM işlem seçmez).",
            m => $"Doğruluk (geliştirme bölümü) {Pct(Num(m, "dev_accuracy"))}, makro F1 {F(Num(m, "dev_macro_f1"))}"),
        new("embedding-e5-small", "Anlamsal arama (e5)", "Cümleleri anlamına göre karşılaştırır; kelimesi tutmayan soruyu da doğru cümleye bağlar.", "Ürün arama, politika ve site sayfası cevapları, soru kümeleri.",
            _ => "Hazır model (MIT lisanslı), ayrıca ölçüm: ürün arama ve site öğrenme raporları"),
        new("answerability-lr", "Cevaplanabilirlik", "Bulunan cümle soruyu gerçekten cevaplıyor mu, karar verir; emin değilse uydurmak yerine temsilci teklif edilir.", "Politika ve site sayfası cevapları.",
            m => $"Cevabı olmayan soruya cevap verme {Pct(Num(m, "full", "dev_oof_unanswerable_answered"))} (geliştirme bölümü)"),
        new("handoff-risk", "Aktarım riski", "Görüşmenin temsilciye düşme olasılığını tahmin eder.", "Gelen kutusunda sıralama ve risk sütunu.",
            m => $"AUC {F(Num(m, "auc_model_test"))} (kural tabanı {F(Num(m, "auc_rule_test"))}), sentetik veri"),
        new("vision-produce", "Görsel iade modeli", "İade fotoğrafında ürünü ve bozulmayı tahmin eder; yalnızca öneri verir, kararı siz verirsiniz.", "İade talepleri: model önerisi ve gerekçesi.",
            _ => "Bağımsız test kümesi yok: doğruluk ölçülmedi"),
        new("recommend-assoc", "Birlikte alınanlar", "Sepete eklenen ürünün yanında sık alınan ürünü önerir.", "Sohbet: sepete eklemeden sonra tek öneri, \"yanına ne gider\".",
            m => $"Hit@3 {F(Num(m, "test", "model", "hit_at_3"))} (popülerlik tabanı {F(Num(m, "test", "popular", "hit_at_3"))}), sentetik veri"),
        new("forecast-hgb", "Talep tahmini", "Ürün başına 1–7 günlük satış adedini aralıkla tahmin eder.", "İçgörüler: yarının talebi ve stok fazlası uyarısı.",
            m => $"WAPE {F(Num(m, "test", "hgb", "wape"))} (mevsimsel naif {F(Num(m, "test", "naif", "wape"))}), sentetik veri"),
        new("review-model", "Yorum analizi", "Ürün yorumlarında duyguyu ve konuyu (tazelik, ezik, kargo…) bulur.", "İçgörüler: ürün başına olumsuz yorum özeti.",
            m => $"Duygu makro F1 {F(Num(m, "test", "sentiment_macro_f1"))} (sözlük {F(Num(m, "baseline_test", "sentiment_macro_f1"))}), konu F1 {F(Num(m, "test", "topic_micro_f1"))}, sentetik veri"),
        new("intent-e5", "Niyet modeli (e5, yedek)", "Niyet modelinin e5 tabanlı alternatifi.", "Varsayılan olarak kullanılmıyor (gölge); yalnızca deneyde açılır.",
            m => $"Makro F1 {F(Num(m, "oof_dev_macro_f1"))} (geliştirme bölümü)"),
    ];
}
