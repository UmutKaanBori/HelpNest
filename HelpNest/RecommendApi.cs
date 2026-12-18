using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace HelpNestApp;

/// <summary>Prompt 06 uç noktaları: widget sepet olayı + öneri, sahip raporu, ayarlar (aç/kapat, bekletme grubu), yeniden eğitim (gölge mod).</summary>
public static class RecommendApi
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<long, object> TrainState = new();

    public static string? PythonPath(string root)
    {
        string? env = Environment.GetEnvironmentVariable("HELPNEST_PYTHON");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        string venv = Path.Combine(root, ".venv", "Scripts", "python.exe");
        return File.Exists(venv) ? venv : null;
    }

    /// <summary>Mağaza siparişleriyle yeniden eğitim: ürün kimlikleri CSV'ye yazılır, Python eğitir, gölge karşılaştırma kararı kaydedilir.</summary>
    public static async Task<string> RetrainAsync(StoreDb db, long store, WooCommerceConnector woo, string root, string dataDir, CancellationToken ct)
    {
        string py = PythonPath(root) ?? throw new StoreError(503, "Yeniden eğitim için Python bulunamadı (HELPNEST_PYTHON).");
        var baskets = await woo.ListOrderBasketsAsync(DateTime.UtcNow.AddMonths(-36), 50, ct);
        if (baskets.Count < 50) throw new StoreError(409, $"Yeniden eğitim için en az 50 sipariş gerekli (şu an {baskets.Count}).");
        var catalog = await ShopAssistant.CatalogAsync(db, store, woo, ct);
        string dir = Path.Combine(dataDir, "recommend"); Directory.CreateDirectory(dir);
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        string orders = Path.Combine(dir, $"store-{store}-{stamp}-orders.csv"), cats = Path.Combine(dir, $"store-{store}-{stamp}-catalog.csv"), outFile = Path.Combine(dir, $"store-{store}-{stamp}.json");
        await File.WriteAllLinesAsync(orders, new[] { "order_id,created_at,item" }.Concat(baskets.SelectMany(b => b.Products.Select(p =>
            $"{b.OrderId},{b.CreatedUtc:yyyy-MM-ddTHH:mm:ss},{KeyOf(catalog, p)}"))), ct);
        await File.WriteAllLinesAsync(cats, new[] { "item,category" }.Concat(catalog.Select(p => $"{KeyOf(catalog, p.Id)},\"{p.Category.Replace("\"", "")}\"")), ct);
        var model = Recommend.ForStore(db, store, root);
        string active = db.Text("SELECT coalesce((SELECT file FROM hn.rec_models WHERE store_id=$p0 AND status='active' ORDER BY id DESC LIMIT 1),'')", store);
        if (active == "" && ModelRegistry.Load(root).Active("recommend-assoc") is { } reg) active = Path.Combine(root, reg.File);
        var psi = new ProcessStartInfo(py) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = root };
        foreach (var a in new[] { Path.Combine(root, "ml", "recommend", "train.py"), "--orders", orders, "--catalog", cats, "--out", outFile }.Concat(active != "" ? ["--active", active] : Array.Empty<string>()))
            psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        string err = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        File.Delete(orders); File.Delete(cats);
        if (proc.ExitCode != 0 || !File.Exists(outFile)) throw new StoreError(500, "Eğitim başarısız: " + err[..Math.Min(300, err.Length)]);
        var output = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(outFile, ct));
        return Recommend.RegisterCandidate(db, store, outFile, output);
    }

    /// <summary>Yeniden eğitimde ürün anahtarı: SKU'su "HN-" ile başlayan üründe sentetik modelle aynı anahtar, değilse "id:N".</summary>
    static string KeyOf(List<CatalogProduct> catalog, long id)
    {
        var p = catalog.FirstOrDefault(x => x.Id == id);
        return p == null ? "id:" + id : Recommend.Keys(p.Id, p.Sku).First();
    }

    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, string root, string dataDir, Func<HttpRequest, (long UserId, long StoreId)?> caller,
        Func<long, IStoreConnector?> connector)
    {
        (long UserId, long StoreId) Who(HttpRequest req) => caller(req) ?? throw new StoreError(401, "HelpNest'e giriş yapın.");

        // ---- Widget: sohbetten sepete eklendi / öneri kabul / öneri ret ----
        app.MapPost("/api/widget/cart-event", async (JsonElement body, CancellationToken ct) =>
        {
            string key = CommerceTools.S(body, "key"), ticket = CommerceTools.S(body, "ticketId"), kind = CommerceTools.S(body, "kind");
            long productId = CommerceTools.N(body, "productId"), baseId = CommerceTools.N(body, "baseProductId");
            if (kind is not ("sohbet_sepet" or "oneri_kabul" or "oneri_red") || productId <= 0) throw new StoreError(400, "Geçersiz olay.");
            using var db = openStoreDb();
            long store = db.Number("SELECT coalesce((SELECT id FROM hn.stores WHERE widget_key=$p0),0)", key);
            if (store == 0 || db.Number("SELECT count(*) FROM hn.tickets WHERE id=$p0 AND store_id=$p1", ticket, store) == 0) throw new StoreError(404, "Destek oturumu bulunamadı.");
            string hash = Recommend.CustomerHash(store, WooCustomerAuth.BoundCustomer(db, store, ticket, DateTimeOffset.UtcNow) ?? 0);
            var (_, pct) = Recommend.Settings(db, store);
            string grp = Recommend.InHoldout(ticket, pct) ? "bekletme" : "oneri";
            Recommend.Log(db, store, ticket, hash, productId, kind, grp, baseId);
            if (kind != "sohbet_sepet" || connector(store) is not WooCommerceConnector woo) return Results.Ok(new { ok = true });
            try
            {
                var s = await ShopAssistant.SuggestAfterAddAsync(db, store, ticket, productId, hash, woo, root, ct);
                return Results.Ok(new { ok = true, suggestion = s == null ? null : new { text = s.Text, product = new { id = s.Product.Id, name = s.Product.Name, priceKurus = s.Product.PriceKurus, token = s.Product.Token, baseProductId = productId } } });
            }
            catch (Exception e) when (e is StoreError or HttpRequestException) { return Results.Ok(new { ok = true }); }
        });

        // ---- Sahip ----
        app.MapGet("/api/recommend/report", (string? month, HttpRequest req) =>
        {
            var o = Who(req);
            var start = DateTime.TryParseExact(month ?? "", "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var m)
                ? m : new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            using var db = openStoreDb();
            return Results.Ok(Recommend.Report(db, o.StoreId, start));
        });
        app.MapPut("/api/recommend/settings", (JsonElement body, HttpRequest req) =>
        {
            var o = Who(req);
            using var db = openStoreDb();
            Recommend.SaveSettings(db, o.StoreId, !(body.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.False), (int)CommerceTools.N(body, "holdoutPct"));
            AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "recommend_settings", "", "ok");
            return Results.Ok(new { ok = true });
        });
        app.MapGet("/api/recommend/models", (HttpRequest req) =>
        {
            var o = Who(req);
            using var db = openStoreDb();
            Recommend.EnsureSchema(db);
            var reg = ModelRegistry.Load(root).Active("recommend-assoc");
            return Results.Ok(new
            {
                global = reg == null ? null : new { reg.Version, reg.File },
                store = db.Rows("SELECT version, status, metrics_json metrics, created_at createdAt FROM hn.rec_models WHERE store_id=$p0 ORDER BY id DESC LIMIT 10", o.StoreId),
                training = TrainState.TryGetValue(o.StoreId, out var s) ? s : null, python = PythonPath(root) != null,
            });
        });
        app.MapPost("/api/recommend/retrain", (HttpRequest req) =>
        {
            var o = Who(req);
            if (connector(o.StoreId) is not WooCommerceConnector woo) throw new StoreError(409, "Yeniden eğitim WooCommerce bağlantısı gerektirir.");
            TrainState[o.StoreId] = new { state = "egitiliyor", at = DateTime.UtcNow.ToString("O") };
            _ = Task.Run(async () =>
            {
                try
                {
                    using var db = openStoreDb();
                    string status = await RetrainAsync(db, o.StoreId, woo, root, dataDir, CancellationToken.None);
                    TrainState[o.StoreId] = new { state = "bitti", result = status, at = DateTime.UtcNow.ToString("O") };
                    AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "recommend_retrain", "", "ok", status);
                }
                catch (Exception e) { TrainState[o.StoreId] = new { state = "hata", error = e.Message, at = DateTime.UtcNow.ToString("O") }; }
            });
            return Results.Accepted(value: new { state = "egitiliyor" });
        });

        // Haftalık zamanlanmış yeniden eğitim (Python ve WooCommerce bağlantısı olan mağazalar). HELPNEST_REC_WEEKLY=off ile kapanır.
        if (!string.Equals(Environment.GetEnvironmentVariable("HELPNEST_REC_WEEKLY"), "off", StringComparison.OrdinalIgnoreCase) && PythonPath(root) != null)
            _ = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
                while (await timer.WaitForNextTickAsync())
                {
                    try
                    {
                        using var db = openStoreDb();
                        Recommend.EnsureSchema(db);
                        foreach (var r in db.Rows("SELECT store_id FROM store_connections WHERE connector_type='woocommerce'"))
                        {
                            long store = Convert.ToInt64(r["store_id"]);
                            if (db.Number("SELECT count(*) FROM hn.rec_models WHERE store_id=$p0 AND created_at >= datetime('now','-7 days')", store) > 0) continue;
                            if (connector(store) is not WooCommerceConnector woo) continue;
                            try { Recommend.EnsureSchema(db); await RetrainAsync(db, store, woo, root, dataDir, CancellationToken.None); }
                            catch (StoreError e) { db.Execute("INSERT INTO hn.rec_models(store_id,version,status,file,metrics_json) VALUES($p0,'-','atlandi','',$p1)", store, JsonSerializer.Serialize(new { reason = e.Message })); }
                        }
                    }
                    catch (Exception e) { Console.Error.WriteLine("Haftalık öneri eğitimi: " + e.Message); }
                }
            });
    }
}
