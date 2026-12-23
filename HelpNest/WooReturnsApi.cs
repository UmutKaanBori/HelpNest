using System.Text.Json;

namespace HelpNestApp;

/// <summary>
/// Eklenti seti Prompt 03 uç noktaları.
/// - Site imzalı (Hesabım → İade taleplerim, WordPress vekil): /api/site/v1/returns...
/// - Widget (oturum açmış WooCommerce müşterisine bağlı görüşme): /api/widget/returns...
/// - Mağaza sahibi (panel ve WordPress vekili): /api/woo-returns...
/// Hiçbir uç nokta WooCommerce iade (refunds) API'sini çağırmaz.
/// </summary>
public static class WooReturnsApi
{
    public static void Map(WebApplication app, Func<StoreDb> openStoreDb, string helpnestDbPath, string uploadsRoot,
        Func<HttpRequest, (long UserId, long StoreId)?> caller, Func<VisionService> vision, Func<HttpRequest, string?>? roleOf = null)
    {
        var files = new LocalFileStore(uploadsRoot, System.Text.Encoding.UTF8.GetBytes(
            Environment.GetEnvironmentVariable("HELPNEST_FILE_SIGNING_KEY") ?? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))));
        StoreConnectorResolver Resolver() => new(openStoreDb, helpnestDbPath);
        WooCommerceConnector Woo(long store) => Resolver().Resolve(store) as WooCommerceConnector
            ?? throw new StoreError(409, "Bu mağaza WooCommerce bağlantısı kullanmıyor.");
        int ReturnDays(StoreDb db, long store) => CommerceTools.Policy(db, store).ReturnDays;
        (long UserId, long StoreId) Owner(HttpRequest r) => caller(r) ?? throw new StoreError(401, "Mağaza oturumu gerekli.");
        async Task<string> AutoDecide(StoreDb db, long store, long id, WooCommerceConnector woo, CancellationToken ct) =>
            WooReturns.AutoApproveEnabled ? await WooReturns.TryAutoApproveAsync(db, store, id, new WooConnectorOrderSource(woo), ct, b => vision().Analyze(b)) : "inceleniyor";
        SiteLink Site(HttpContext ctx) => ctx.Items["helpnest.site"] as SiteLink ?? throw new StoreError(401, "İmzalı site isteği gerekli.");

        async Task<WooReturns.CreateInput> ReadForm(HttpRequest req, long store, long customer, string source, string ticket)
        {
            var form = await req.ReadFormAsync();
            var photos = new List<byte[]>();
            foreach (var f in form.Files.Where(f => f.Name is "photos" or "photos[]").Take(WooReturns.MaxPhotos + 1))
            {
                if (f.Length > WooReturns.MaxPhotoBytes) throw new StoreError(400, "Her fotoğraf en fazla 8 MB olabilir.");
                using var ms = new MemoryStream(); await f.CopyToAsync(ms); photos.Add(ms.ToArray());
            }
            long L(string k) => long.TryParse(form[k], out var v) ? v : 0;
            return new(store, customer, L("order_id"), L("line_id"), (int)Math.Max(0, L("quantity")),
                // Formda miktar ve neden sorulmaz: kural "biri çürükse o ürünün tamamı" (miktar 0 = kalemin tamamı), neden varsayılan çürük.
                form["reason"].ToString() is { Length: > 0 } reason ? reason : "curuk", form["description"].ToString(), photos, source, ticket);
        }

        // ---------- Hesabım (WordPress vekil, site imzalı) ----------
        app.MapPost("/api/site/v1/returns", async (HttpContext ctx) =>
        {
            var site = Site(ctx);
            var form = await ctx.Request.ReadFormAsync();
            long customer = long.TryParse(form["customer_id"], out var c) ? c : 0;
            if (customer <= 0) throw new StoreError(400, "Müşteri kimliği gerekli.");
            var input = await ReadForm(ctx.Request, site.StoreId, customer, "hesabim", "");
            using var db = openStoreDb();
            var woo = Woo(site.StoreId);
            long id = await WooReturns.CreateAsync(db, input, new WooConnectorOrderSource(woo), b => vision().Analyze(b), files, ReturnDays(db, site.StoreId), DateTimeOffset.UtcNow, ctx.RequestAborted);
            string status = await AutoDecide(db, site.StoreId, id, woo, ctx.RequestAborted);
            return Results.Ok(new { id, status, detail = WooReturns.CustomerMessage(WooReturns.WithQuality(db, site.StoreId, id, status)) });
        });
        app.MapGet("/api/site/v1/returns", (HttpContext ctx, long customer_id) =>
        {
            var site = Site(ctx);
            using var db = openStoreDb();
            return Results.Ok(new { returnDays = ReturnDays(db, site.StoreId), returns = WooReturns.ListForCustomer(db, site.StoreId, customer_id) });
        });
        app.MapPost("/api/site/v1/returns/refunded", (HttpContext ctx, JsonElement body) =>
        {
            var site = Site(ctx);
            long order = body.TryGetProperty("order_id", out var o) && o.TryGetInt64(out var ov) ? ov : 0;
            using var db = openStoreDb();
            return Results.Ok(new { updated = WooReturns.MarkRefunded(db, site.StoreId, order) });
        });

        // ---------- Widget (sohbet) ----------
        (long Store, long Customer) WidgetCustomer(StoreDb db, string key, string ticket)
        {
            long store = db.Number("SELECT coalesce((SELECT id FROM hn.stores WHERE widget_key=$p0),0)", key ?? "");
            if (store <= 0) throw new StoreError(404, "Geçersiz widget anahtarı.");
            long? customer = WooCustomerAuth.BoundCustomer(db, store, ticket ?? "", DateTimeOffset.UtcNow);
            if (customer == null) throw new StoreError(401, "İade için mağazada hesabınıza giriş yapın.");
            if (!ActionLevels.Allows(Resolver().GetActionLevel(store), "request_return")) throw new StoreError(403, "Bu mağazada sohbetten iade talebi açılamıyor.");
            return (store, customer.Value);
        }
        app.MapPost("/api/widget/returns/eligible", async (JsonElement body, CancellationToken ct) =>
        {
            using var db = openStoreDb();
            var (store, customer) = WidgetCustomer(db, CommerceTools.S(body, "key"), CommerceTools.S(body, "ticketId"));
            var woo = Woo(store);
            int days = ReturnDays(db, store);
            var list = new List<object>();
            WooReturns.EnsureSchema(db);
            var blocked = db.Rows("SELECT order_id, line_id FROM hn.woo_returns WHERE store_id=$p0 AND customer_id=$p1 AND status IN ('inceleniyor','onaylandi','iade_edildi')", store, customer)
                .Select(r => (Convert.ToInt64(r["order_id"]), Convert.ToInt64(r["line_id"]))).ToHashSet();
            foreach (var o in (await woo.ListCustomerOrdersAsync(store, customer, ct)).Where(o => o.Status == "completed").Take(10))
            {
                var d = await woo.GetOrderDetailAsync(customer, o.Id, ct);
                if (!DateTimeOffset.TryParse(d.CompletedAt, out var done) || done.AddDays(days) < DateTimeOffset.UtcNow) continue;
                var eligibleLines = d.Lines.Where(l => !blocked.Contains((d.Id, l.Id))).Select(l => new { l.Id, l.Name, l.Quantity }).ToList();
                if (eligibleLines.Count > 0)
                    list.Add(new { id = d.Id, number = d.Number, lines = eligibleLines });
            }
            return Results.Ok(new { returnDays = days, orders = list });
        });
        app.MapPost("/api/widget/returns", async (HttpRequest req, CancellationToken ct) =>
        {
            var form = await req.ReadFormAsync(ct);
            using var db = openStoreDb();
            string ticket = form["ticketId"].ToString();
            var (store, customer) = WidgetCustomer(db, form["key"].ToString(), ticket);
            var input = await ReadForm(req, store, customer, "sohbet", ticket);
            long id = await WooReturns.CreateAsync(db, input, new WooConnectorOrderSource(Woo(store)), b => vision().Analyze(b), files, ReturnDays(db, store), DateTimeOffset.UtcNow, ct);
            string status = await AutoDecide(db, store, id, Woo(store), ct);
            db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,category,confidence,created_at) VALUES($p0,'NestAI',$p1,'İade Talebi',1.0,$p2)",
                ticket, $"{WooReturns.CustomerMessage(WooReturns.WithQuality(db, store, id, status))} (Talep no {id})",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            return Results.Ok(new { id, status });
        });

        // ---------- Mağaza sahibi ----------
        app.MapGet("/api/woo-returns", (HttpRequest req) =>
        {
            var o = Owner(req);
            using var db = openStoreDb();
            var list = WooReturns.ListForOwner(db, o.StoreId);
            if (!WooReturnAlerts.VisibleTo(roleOf?.Invoke(req) ?? "owner")) foreach (var row in list) row.Remove("alertCount");
            bool alertsVisible = WooReturnAlerts.VisibleTo(roleOf?.Invoke(req) ?? "owner");
            return Results.Ok(new { returns = list, agreement = WooReturns.Agreement(db, o.StoreId), alertPrecision = alertsVisible ? WooReturnAlerts.Precision(db, o.StoreId) : null });
        });
        app.MapPost("/api/woo-returns/{id:long}/alerts/{alertId:long}/feedback", (long id, long alertId, JsonElement body, HttpRequest req) =>
        {
            var o = Owner(req);
            if (!WooReturnAlerts.VisibleTo(roleOf?.Invoke(req) ?? "owner")) throw new StoreError(403, "Uyarılar yalnızca sahip ve temsilciye açık.");
            using var db = openStoreDb();
            bool useful = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("useful", out var u) && u.ValueKind == JsonValueKind.True;
            WooReturnAlerts.Feedback(db, o.StoreId, id, alertId, useful, "user:" + o.UserId);
            return Results.Ok(new { ok = true });
        });
        app.MapGet("/api/woo-returns/agreement", (HttpRequest req) =>
        {
            var o = Owner(req);
            using var db = openStoreDb();
            return Results.Ok(WooReturns.Agreement(db, o.StoreId));
        });
        app.MapGet("/api/woo-returns/{id:long}", (long id, HttpRequest req) =>
        {
            var o = Owner(req);
            using var db = openStoreDb();
            WooReturns.EnsureSchema(db);
            var rows = db.Rows("SELECT * FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", id, o.StoreId);
            if (rows.Count == 0) throw new StoreError(404, "İade talebi bulunamadı.");
            var r = rows[0];
            int count = r["photos_deleted_at"] == null ? Convert.ToInt32(r["photo_count"]) : 0;
            var photos = Enumerable.Range(1, count).Select(n => new { n, token = files.Sign(o.StoreId, WooReturns.Category, WooReturns.PhotoName(id, n), TimeSpan.FromMinutes(5)) }).ToList();
            return Results.Ok(new
            {
                id, orderId = r["order_id"], orderNumber = r["order_number"], lineId = r["line_id"], productId = r["product_id"], customerId = r["customer_id"], productName = r["product_name"], quantity = r["quantity"],
                lineTotalKurus = r["line_total_kurus"], reason = r["reason"], reasonTr = WooReturns.ReasonTr.GetValueOrDefault(Convert.ToString(r["reason"])!, ""),
                description = r["description"], status = r["status"], statusTr = WooReturns.StatusTr.GetValueOrDefault(Convert.ToString(r["status"])!, ""),
                suggestion = JsonSerializer.Deserialize<JsonElement>(Convert.ToString(r["suggestion_json"])!), decisionReason = r["decision_reason"],
                createdAt = r["created_at"], decidedAt = r["decided_at"], autoApproved = Convert.ToString(r["decided_by"]) == WooReturns.AutoActor, refundedAt = r["refunded_at"], photosDeleted = r["photos_deleted_at"] != null, photos,
                policy = PolicySentence(db, o.StoreId, Convert.ToString(r["reason"])!),
                // Prompt 04: uyarılar yalnızca sahip ve temsilciye; benzer fotoğrafın kısa ömürlü bağlantısı yan yana gösterim için.
                alerts = WooReturnAlerts.VisibleTo(roleOf?.Invoke(req) ?? "owner") ? WooReturnAlerts.ForReturn(db, o.StoreId, id).Select(a =>
                {
                    var d = JsonSerializer.Deserialize<JsonElement>(Convert.ToString(a["detail"])!);
                    string? otherToken = d.TryGetProperty("otherReturnId", out var or) && d.TryGetProperty("otherPhoto", out var op)
                        ? files.Sign(o.StoreId, WooReturns.Category, WooReturns.PhotoName(or.GetInt64(), op.GetInt32()), TimeSpan.FromMinutes(5)) : null;
                    return new { id = a["id"], kind = a["kind"], message = a["message"], detail = d, feedback = a["feedback"], otherToken };
                }).ToList<object>() : [],
            });
        });
        app.MapGet("/api/woo-returns/{id:long}/photos/{n:int}", (long id, int n, string? t, HttpRequest req) =>
        {
            var o = Owner(req);
            string name = WooReturns.PhotoName(id, n);
            if (!files.Verify(o.StoreId, WooReturns.Category, name, t ?? "")) return Results.Json(new { detail = "Fotoğraf bağlantısının süresi doldu." }, statusCode: 403);
            var s = files.Open(o.StoreId, WooReturns.Category, name);
            return s == null ? Results.NotFound() : Results.Stream(s, "image/jpeg");
        });
        app.MapPost("/api/woo-returns/{id:long}/approve", async (long id, JsonElement body, HttpRequest req, CancellationToken ct) =>
        {
            var o = Owner(req);
            using var db = openStoreDb();
            bool notify = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("notify", out var nv) && nv.ValueKind == JsonValueKind.True;
            await WooReturns.DecideAsync(db, o.StoreId, id, true, CommerceTools.S(body, "reason"), notify, "user:" + o.UserId, new WooConnectorOrderSource(Woo(o.StoreId)), ct);
            return Results.Ok(new { ok = true, status = "onaylandi", orderId = db.Number("SELECT order_id FROM hn.woo_returns WHERE id=$p0", id),
                detail = "Talep onaylandı. Para iadesini WooCommerce sipariş ekranındaki İade düğmesiyle yapın; HelpNest para iadesi yapmaz." });
        });
        app.MapPost("/api/woo-returns/{id:long}/reject", async (long id, JsonElement body, HttpRequest req, CancellationToken ct) =>
        {
            var o = Owner(req);
            using var db = openStoreDb();
            bool notify = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("notify", out var nv) && nv.ValueKind == JsonValueKind.True;
            await WooReturns.DecideAsync(db, o.StoreId, id, false, CommerceTools.S(body, "reason"), notify, "user:" + o.UserId, new WooConnectorOrderSource(Woo(o.StoreId)), ct);
            return Results.Ok(new { ok = true, status = "reddedildi" });
        });
        app.MapGet("/api/woo-returns/product-classes", async (HttpRequest req, CancellationToken ct) =>
        {
            var o = Owner(req);
            using var db = openStoreDb();
            var products = await Woo(o.StoreId).ListProductsAsync(ct);
            return Results.Ok(new
            {
                classes = WooReturns.Classes.Select(c => new { key = c, name = ProduceNames.Turkish(c) }),
                products = products.Select(p => new { id = p.Id, name = p.Name, confirmed = WooReturns.ConfirmedClass(db, o.StoreId, p.Id), suggested = WooReturns.SuggestClass(p.Name) }).ToList(), // bağlantı kapanmadan değerlendirilir
            });
        });
        app.MapPut("/api/woo-returns/product-classes", (JsonElement body, HttpRequest req) =>
        {
            var o = Owner(req);
            using var db = openStoreDb();
            if (!body.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) throw new StoreError(400, "items gerekli.");
            int n = 0;
            foreach (var it in items.EnumerateArray().Take(500))
            {
                WooReturns.SetClass(db, o.StoreId, it.GetProperty("product_id").GetInt64(), CommerceTools.S(it, "product_name"), CommerceTools.S(it, "class_key"));
                n++;
            }
            AuditLog.Write(db, o.StoreId, "owner", "user:" + o.UserId, "woo_product_classes", "store:" + o.StoreId, "ok", $"{n} ürün");
            return Results.Ok(new { saved = n });
        });
    }

    /// <summary>Politika belgesinden iade cümlesi (nedenle ilgili kelime + "iade" geçen ilk cümle) ve kaynağı. Bulunamazsa null.</summary>
    static object? PolicySentence(StoreDb db, long store, string reason)
    {
        string[] keys = reason switch { "curuk" => ["çürük", "curuk", "bozul"], "ezik" => ["ezik", "hasar"], "eksik" => ["eksik"], "yanlis_urun" => ["yanlış", "yanlis"], _ => ["iade"] };
        if (db.Number("SELECT count(*) FROM hn.sqlite_master WHERE type='table' AND name='store_policy_chunks'") == 0) return null;
        var chunks = db.Rows("SELECT c.chunk_text content, coalesce(d.file_name,'') file FROM hn.store_policy_chunks c LEFT JOIN hn.store_policy_documents d ON d.id=c.document_id WHERE c.store_id=$p0", store);
        foreach (var k in keys.Append("iade"))
            foreach (var c in chunks)
                foreach (var s in (Convert.ToString(c["content"]) ?? "").Split(['.', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    if (s.Contains(k, StringComparison.OrdinalIgnoreCase) && s.Contains("iade", StringComparison.OrdinalIgnoreCase))
                        return new { sentence = s + ".", source = Convert.ToString(c["file"]) };
        return null;
    }
}
