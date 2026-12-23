using System.Net;
using System.Text;
using System.Text.Json;
using HelpNestApp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;

/// <summary>Eklenti seti Prompt 03: WooCommerce fotoğraflı iade (öneri, sahip kararı, para hareketi yok, saklama).</summary>
static class WooReturnsTests
{
    /// <summary>Sahte WooCommerce: müşteri 7'nin siparişleri (tamamlanmış/eski/işleniyor), müşteri 8'in siparişi. Tüm istekler kaydedilir.</summary>
    sealed class Fake : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        public readonly List<string> Notes = [];
        public readonly List<string> Marks = [];
        readonly Dictionary<long, string> orders;
        public Fake(DateTime now)
        {
            string Done(int daysAgo) => now.AddDays(-daysAgo).ToString("yyyy-MM-ddTHH:mm:ss");
            string O(long id, long cust, string status, string completed) =>
                $$"""{"id":{{id}},"number":"{{id}}","status":"{{status}}","total":"139.80","currency":"TRY","customer_id":{{cust}},"date_created_gmt":"{{Done(10)}}","date_completed_gmt":{{(completed == "" ? "null" : "\"" + completed + "\"")}},"line_items":[{"id":{{id * 10 + 1}},"product_id":55,"name":"Domates (kg)","quantity":2,"total":"139.80"},{"id":{{id * 10 + 2}},"product_id":66,"name":"Ekmek","quantity":1,"total":"20.00"}]}""";
            orders = new()
            {
                [300] = O(300, 7, "completed", Done(1)), [301] = O(301, 7, "completed", Done(40)), [302] = O(302, 7, "processing", ""), [400] = O(400, 8, "completed", Done(1)),
            };
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string path = req.RequestUri!.AbsolutePath;
            lock (Calls) Calls.Add(req.Method + " " + path);
            if (req.Method == HttpMethod.Post && path.EndsWith("/notes")) { Notes.Add(path + " " + await req.Content!.ReadAsStringAsync(ct)); return new(HttpStatusCode.Created) { Content = new StringContent("{\"id\":1}") }; }
            if (req.Method == HttpMethod.Put && path.StartsWith("/wp-json/wc/v3/orders/")) { Marks.Add(await req.Content!.ReadAsStringAsync(ct)); return new(HttpStatusCode.OK) { Content = new StringContent("{\"id\":300}") }; }
            if (req.Method == HttpMethod.Get && path.StartsWith("/wp-json/wc/v3/orders/") && long.TryParse(path.Split('/').Last(), out var id) && orders.TryGetValue(id, out var json))
                return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            return new(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
        }
    }

    sealed class ImageSource(IWooOrderSource inner, byte[]? image) : IWooOrderSource
    {
        public Task<WooOrderDetail> GetOrderDetailAsync(long customerId, long orderId, CancellationToken ct = default) => inner.GetOrderDetailAsync(customerId, orderId, ct);
        public Task AddOrderNoteAsync(long orderId, string note, bool customerNote, CancellationToken ct = default) => inner.AddOrderNoteAsync(orderId, note, customerNote, ct);
        public Task<(int Customer, int Store)> CountOrdersAsync(long customerId, CancellationToken ct = default) => inner.CountOrdersAsync(customerId, ct);
        public Task MarkAutoApprovedAsync(long orderId, long returnId, long lineId, int quantity, CancellationToken ct = default) => inner.MarkAutoApprovedAsync(orderId, returnId, lineId, quantity, ct);
        public Task<byte[]?> ProductImageAsync(long productId, CancellationToken ct = default) => Task.FromResult(image);
    }

    static byte[] Jpeg(Rgb24 color, bool withGps = false)
    {
        using var img = new Image<Rgb24>(96, 96, color);
        if (withGps)
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.GPSLatitudeRef, "N");
            exif.SetValue(ExifTag.Make, "HelpNestTestPhone");
            img.Metadata.ExifProfile = exif;
        }
        using var ms = new MemoryStream(); img.SaveAsJpeg(ms); return ms.ToArray();
    }

    static VisionAnalysis Analysis(double rot, double tomatoP, bool ood = false) => new(true, "", rot >= 0.5 ? "rottentomato" : "freshtomato", 0.9, "tomato", "Domates", rot >= 0.5, rot, 0.2,
        [], [new VisionProductScore("tomato", "Domates", tomatoP, rot)], new ImageQuality(0.5, 0.2, 100, []), 5)
    { OutOfScope = ood, OodReasons = ood ? ["fotoğraf çok karanlık"] : [], ModelVersion = "test-v1" };

    public static async Task Run(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, ".test-runs", "wooret-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        using var db = new StoreDb(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db"));
        db.Execute("CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT); INSERT INTO hn.stores VALUES(1,10,'HN-AAAA-BBBB-CCCC','A'); CREATE TABLE hn.tickets(id TEXT PRIMARY KEY, store_id INTEGER, customer_name TEXT, state TEXT DEFAULT 'AI', escalation_reason TEXT, rating INTEGER, created_at TEXT, updated_at TEXT); CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY, ticket_id TEXT, sender TEXT, message TEXT, category TEXT, confidence REAL, created_at TEXT);");
        db.Initialize();
        var now = DateTime.UtcNow;
        var fake = new Fake(now);
        WooCommerceConnector.ResetBreakers();
        var woo = new WooCommerceConnector("https://woo-returns.test", "ck_test:cs_test", new HttpClient(fake));
        var orders = new WooConnectorOrderSource(woo);
        var files = new LocalFileStore(Path.Combine(dir, "uploads"), "k"u8.ToArray());
        var queue = new Queue<VisionAnalysis>();
        VisionAnalysis Analyze(byte[] _) => queue.Count > 0 ? queue.Dequeue() : Analysis(0.9, 0.95);
        async Task<int> Status(Func<Task> f) { try { await f(); return 200; } catch (StoreError e) { return e.Status; } }
        WooReturns.CreateInput In(long order, long line, IReadOnlyList<byte[]> photos, string reason = "curuk", int qty = 1, long customer = 7) =>
            new(1, customer, order, line, qty, reason, "Domatesler çürük geldi, telefonum 0532 111 22 33", photos, "hesabim", "");

        // Ürün → sınıf
        check(WooReturns.SuggestClass("Domates (kg)") == "tomato" && WooReturns.SuggestClass("Salatalık") == "cucumber" && WooReturns.SuggestClass("Çilek 250 g") == "strawberry"
              && WooReturns.SuggestClass("Ekmek") == "" && WooReturns.SuggestClass("Elmalı turta") == "", "product names get a model class suggestion; unrelated products get none");
        WooReturns.SetClass(db, 1, 55, "Domates (kg)", "tomato");

        // 1) Fotoğraflı talep; EXIF silinir; açıklamadaki telefon maskelenir
        long id1 = await WooReturns.CreateAsync(db, In(300, 3001, [Jpeg(new Rgb24(200, 30, 30), withGps: true), Jpeg(new Rgb24(180, 40, 40))]), orders, Analyze, files, 14, DateTimeOffset.UtcNow);
        var saved = File.ReadAllBytes(Path.Combine(dir, "uploads", "1", WooReturns.Category, WooReturns.PhotoName(id1, 1)));
        using (var reloaded = Image.Load(saved))
            check((reloaded.Metadata.ExifProfile == null || reloaded.Metadata.ExifProfile.Values.Count == 0) && !Encoding.Latin1.GetString(saved).Contains("HelpNestTestPhone"), "EXIF (incl. GPS and camera make) is removed before the photo is stored");
        var row = db.Rows("SELECT status, suggestion_status, suggestion_damaged, model_version, description, photo_count, line_total_kurus FROM hn.woo_returns WHERE id=$p0", id1)[0];
        check((string)row["status"]! == "inceleniyor" && (string)row["suggestion_status"]! == "oneri" && Convert.ToInt64(row["suggestion_damaged"]) == 1
              && (string)row["model_version"]! == "test-v1" && Convert.ToInt64(row["photo_count"]) == 2 && !((string)row["description"]!).Contains("0532")
              && Convert.ToInt64(row["line_total_kurus"]) == 6990, "photo return is created with a stored model suggestion, model version and masked description");

        // 2) Güvenlik ve kurallar
        check(await Status(() => WooReturns.CreateAsync(db, In(400, 4001, [Jpeg(new Rgb24(1, 2, 3))]), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) == 404,
            "return for another customer's order is 'not found' (ownership checked with WooCommerce)");
        check(await Status(() => WooReturns.CreateAsync(db, In(301, 3011, [Jpeg(new Rgb24(1, 2, 3))]), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) == 409,
            "return after the return window is rejected");
        check(await Status(() => WooReturns.CreateAsync(db, In(302, 3021, [Jpeg(new Rgb24(1, 2, 3))]), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) == 409,
            "return for an order that is not completed is rejected");
        check(await Status(() => WooReturns.CreateAsync(db, In(300, 3001, [Jpeg(new Rgb24(1, 2, 3))]), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) == 409,
            "a second open return for the same order line is rejected");
        check(await Status(() => WooReturns.CreateAsync(db, In(300, 3002, [Encoding.UTF8.GetBytes("bu bir metin dosyası, .jpg değil")]), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) == 400,
            "a text file renamed to .jpg is rejected by content, not extension");
        check(await Status(() => WooReturns.CreateAsync(db, In(300, 3002, [Jpeg(new Rgb24(1, 2, 3)), Jpeg(new Rgb24(1, 2, 3)), Jpeg(new Rgb24(1, 2, 3)), Jpeg(new Rgb24(1, 2, 3))]), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) == 400
              && await Status(() => WooReturns.CreateAsync(db, In(300, 3002, [], "curuk"), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) == 400,
            "returns need 1–3 photos");
        check(await Status(() => WooReturns.CreateAsync(db, In(300, 3001, [Jpeg(new Rgb24(1, 2, 3))], qty: 5), orders, Analyze, files, 14, DateTimeOffset.UtcNow)) is 400 or 409,
            "quantity above the ordered amount is rejected");

        // 3) Kapsam dışı ürün: model çalışmaz
        long id2 = await WooReturns.CreateAsync(db, In(300, 3002, [Jpeg(new Rgb24(9, 9, 9))], "eksik"), orders, _ => throw new Exception("model çalışmamalı"), files, 14, DateTimeOffset.UtcNow);
        check(db.Text("SELECT suggestion_status FROM hn.woo_returns WHERE id=$p0", id2) == "model_yok"
              && JsonSerializer.Deserialize<JsonElement>(db.Text("SELECT suggestion_json FROM hn.woo_returns WHERE id=$p0", id2)).GetProperty("Reasons")[0].GetString()!.Contains("kapsamında değil"),
            "products not mapped to a model class get no model suggestion (human review only)");

        // 4) Birleştirme: kapsam içi fotoğraflarda en yüksek bozulma; hepsi kapsam dışıysa öneri yok
        queue.Clear();
        queue.Enqueue(Analysis(0.2, 0.9)); queue.Enqueue(Analysis(0.95, 0.4, ood: true)); queue.Enqueue(Analysis(0.7, 0.8));
        var merged = WooReturns.Suggest(_ => queue.Dequeue(), "tomato", [[1], [2], [3]]);
        check(merged.Status == "oneri" && merged.RotProbability == 0.7 && merged.Damaged == true && merged.ProductMatch == true && merged.Reasons.Any(r => r.Contains("kapsam dışı")),
            "multi-photo merge takes the max spoilage over in-scope photos and ignores out-of-scope ones");
        queue.Enqueue(Analysis(0.9, 0.9, ood: true));
        check(WooReturns.Suggest(_ => queue.Dequeue(), "tomato", [[1]]).Status == "kapsam_disi", "no suggestion when every photo is out of scope");

        // 5) Sahip kararı: ret gerekçesi zorunlu; onayda not, iade API'si yok
        check(await Status(() => WooReturns.DecideAsync(db, 1, id1, false, "", true, "user:10", orders)) == 400, "rejecting without a reason is not allowed");
        await WooReturns.DecideAsync(db, 1, id1, true, "", true, "user:10", orders);
        check(db.Text("SELECT status FROM hn.woo_returns WHERE id=$p0", id1) == "onaylandi" && fake.Notes.Count == 1 && fake.Notes[0].Contains("\"customer_note\":true")
              && fake.Notes[0].Contains("/orders/300/notes"), "approval adds one order note (customer e-mail on request) and sets the status");
        check(await Status(() => WooReturns.DecideAsync(db, 1, id1, false, "geç", true, "user:10", orders)) == 409, "a decided return cannot be decided again");
        await WooReturns.DecideAsync(db, 1, id2, false, "Fotoğrafta eksik ürün görülmüyor", false, "user:10", orders);
        check(db.Text("SELECT decision_reason FROM hn.woo_returns WHERE id=$p0", id2) == "Fotoğrafta eksik ürün görülmüyor"
              && (string)WooReturns.ListForCustomer(db, 1, 7).First(r => Convert.ToInt64(r["id"]) == id2)["decisionReason"]! == "Fotoğrafta eksik ürün görülmüyor",
            "rejection reason is stored and shown to the customer");
        check(!fake.Calls.Any(c => c.Contains("/refunds")) && fake.Calls.All(c => c.StartsWith("GET ") || c.EndsWith("/notes")),
            $"HelpNest never calls the WooCommerce refunds API; only order reads and notes ({fake.Calls.Count} calls)");
        check(db.Number("SELECT count(*) FROM vision_label_queue WHERE iade_id=$p0 AND label='rottentomato'", -id1) == 1,
            "owner decision with the model suggestion goes to the active-learning label queue");

        // 6) WooCommerce'te iade → iade edildi; uyuşma oranı
        check(WooReturns.MarkRefunded(db, 1, 300) == 1 && db.Text("SELECT status FROM hn.woo_returns WHERE id=$p0", id1) == "iade_edildi", "a WooCommerce refund marks the approved return as refunded");
        var agree = JsonSerializer.SerializeToElement(WooReturns.Agreement(db, 1));
        check(agree.GetProperty("decided").GetInt32() == 1 && agree.GetProperty("agree").GetInt32() == 1 && agree.GetProperty("withoutSuggestion").GetInt32() == 1,
            "agreement between model suggestion and owner decision is measured (model_yok returns are counted separately)");
        WooCustomerAuth.EnsureSchema(db);
        long id3 = await WooReturns.CreateAsync(db, In(300, 3002, [Jpeg(new Rgb24(5, 5, 5))], "ezik"), orders, Analyze, files, 14, DateTimeOffset.UtcNow);
        await WooReturns.DecideAsync(db, 1, id3, true, "", false, "user:10", orders);
        WooCustomerAuth.HandleOrderWebhook(db, 1, "d-r1", JsonSerializer.Deserialize<JsonElement>("""{"id":300,"status":"completed","customer_id":7,"refunds":[{"id":9,"total":"-20.00"}]}"""), DateTimeOffset.UtcNow);
        check(db.Text("SELECT status FROM hn.woo_returns WHERE id=$p0", id3) == "iade_edildi", "an order webhook carrying a refund marks approved returns as refunded");

        // 6b) Otomatik onay: yalnızca ürün eşleşir ve bozulma görülürse; para iadesi mağazada yapılır
        using (var adb = new StoreDb(Path.Combine(dir, "auto-store.db"), Path.Combine(dir, "auto-hn.db")))
        {
            adb.Execute("CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT); INSERT INTO hn.stores VALUES(1,10,'HN-AAAA-BBBB-CCCC','A'); CREATE TABLE hn.tickets(id TEXT PRIMARY KEY, store_id INTEGER);");
            adb.Initialize();
            VisionMlOps.EnsureSchema(adb);
            WooReturns.SetClass(adb, 1, 55, "Domates (kg)", "tomato");
            async Task<(long Id, string Status)> Auto(VisionAnalysis a, byte[] photo, string reason = "curuk", long order = 300, long line = 3001, long customer = 7)
            {
                long id = await WooReturns.CreateAsync(adb, In(order, line, [photo], reason, customer: customer), orders, _ => a, files, 14, DateTimeOffset.UtcNow);
                return (id, await WooReturns.TryAutoApproveAsync(adb, 1, id, orders));
            }
            void Close(long id) => adb.Execute("UPDATE hn.woo_returns SET status='reddedildi' WHERE id=$p0", id);
            byte[] Pattern(int seed)
            {
                var rnd = new Random(seed); using var img = new Image<Rgb24>(64, 64);
                for (int by = 0; by < 8; by++) for (int bx = 0; bx < 8; bx++) { byte v = (byte)rnd.Next(256); for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) img[bx * 8 + x, by * 8 + y] = new Rgb24(v, v, v); }
                using var ms = new MemoryStream(); img.SaveAsJpeg(ms); return ms.ToArray();
            }
            var fresh = await Auto(Analysis(0.1, 0.95), Pattern(1)); Close(fresh.Id);
            var mismatch = await Auto(Analysis(0.9, 0.2), Pattern(2)); Close(mismatch.Id);
            var outOfScope = await Auto(Analysis(0.9, 0.95, ood: true), Pattern(3)); Close(outOfScope.Id);
            var missing = await Auto(Analysis(0.9, 0.95), Pattern(4), "eksik"); Close(missing.Id);
            var unmapped = await Auto(Analysis(0.9, 0.95), Pattern(5), line: 3002); Close(unmapped.Id);
            var belowThreshold = await Auto(Analysis(0.65, 0.95), Pattern(7)); Close(belowThreshold.Id);
            check(belowThreshold.Status == "inceleniyor", "damage below the store's auto-approve threshold (default 0.8) waits for the owner");
            check(new[] { fresh, mismatch, outOfScope, missing, unmapped }.All(x => x.Status == "inceleniyor") && !fake.Calls.Any(c => c.StartsWith("PUT ")),
                "fresh, mismatching, out-of-scope, non-damage and unmapped returns still wait for the owner");
            var ok = await Auto(Analysis(0.9, 0.95), Pattern(6));
            check(ok.Status == "onaylandi" && adb.Text("SELECT decided_by FROM hn.woo_returns WHERE id=$p0", ok.Id) == "ai" && fake.Calls.Count(c => c == "PUT /wp-json/wc/v3/orders/300") == 1
                  && fake.Marks.Single().Contains($"{ok.Id}:3001:1") && !fake.Calls.Any(c => c.Contains("/refunds"))
                  && adb.Number("SELECT count(*) FROM hn.audit_log WHERE actor_type='system' AND actor_id='ai' AND tool='woo_return_approve'") == 1,
                "a damaged, matching photo is approved without the owner, audited as system/ai, and only marks the order");
            check(await WooReturns.TryAutoApproveAsync(adb, 1, ok.Id, orders) == "onaylandi" && fake.Marks.Count == 1, "a decided return is not auto-approved twice");
            check(JsonSerializer.SerializeToElement(WooReturns.Agreement(adb, 1)).GetProperty("agree").GetInt32() == 0
                  && adb.Number("SELECT count(*) FROM vision_label_queue WHERE iade_id=$p0", -ok.Id) == 0, "automatic approvals count neither as owner agreement nor as training labels");
            check(WooReturns.MarkRefunded(adb, 1, 300) == 1 && Convert.ToInt64(WooReturns.ListForCustomer(adb, 1, 7).First(r => Convert.ToInt64(r["id"]) == ok.Id)["autoApproved"]) == 1,
                "the store's refund closes the automatic approval and the customer list shows it");
            check(await Status(() => WooReturns.CreateAsync(adb, In(300, 3001, [Pattern(99)]), orders, _ => Analysis(0.9, 0.95), files, 14, DateTimeOffset.UtcNow)) == 409,
                "an already refunded order line cannot be returned a second time");
            var reused = await Auto(Analysis(0.9, 0.95), Pattern(6), order: 400, line: 4001, customer: 8);
            check(reused.Status == "inceleniyor", "a photo already used in another order's return is left to the owner");
            // Ürünün mağaza görseli: model onu da bozuk görüyorsa ya da müşteri onu yüklediyse para iadesi kararı sahibindir.
            adb.Execute("UPDATE hn.woo_returns SET status='reddedildi'");
            async Task<string> WithImage(byte[]? image, double catalogRot, int seed)
            {
                byte[] photo = Pattern(seed);
                long id = await WooReturns.CreateAsync(adb, In(300, 3001, [photo]), orders, _ => Analysis(0.9, 0.95), files, 14, DateTimeOffset.UtcNow);
                string status = await WooReturns.TryAutoApproveAsync(adb, 1, id, new ImageSource(orders, image), default, _ => Analysis(catalogRot, 0.95));
                Close(id);
                return status;
            }
            check(await WithImage(Pattern(21), 0.93, 20) == "inceleniyor", "if the model also sees the store's own product photo as rotten, the return waits for the owner");
            check(await WithImage(Pattern(22), 0.1, 22) == "inceleniyor", "the store's own product photo uploaded as evidence is not auto-approved");
            check(await WithImage([1, 2, 3], 0.1, 23) == "inceleniyor", "an unreadable product image leaves the decision to the owner");
            check(await WithImage(Pattern(24), 0.1, 25) == "onaylandi" && await WithImage(null, 0.1, 26) == "onaylandi", "a real defect photo is still approved at once when the store's product photo looks fresh or is missing");
            // Farklı ürün fotoğrafı güven eşiğinin üzerinde algılanırsa onaylanmaz ve kısa neden müşteriye gösterilir.
            var wrongProdAnalysis = new VisionAnalysis(true, "", "rottenbanana", 0.92, "banana", "Muz", true, 0.92, 0.2,
                [], [new VisionProductScore("banana", "Muz", 0.92, 0.92), new VisionProductScore("tomato", "Domates", 0.04, 0.1)], new ImageQuality(0.5, 0.2, 100, []), 5)
            { ModelVersion = "test-v1" };
            var wrongProd = await Auto(wrongProdAnalysis, Pattern(30));
            string wrongMsg = WooReturns.CustomerMessage(WooReturns.WithQuality(adb, 1, wrongProd.Id, wrongProd.Status));
            check(wrongProd.Status == "reddedildi" && wrongMsg.Contains("reddedildi") && wrongMsg.Contains("Beklenen ürün: Domates") && wrongMsg.Contains("algılanan ürün: Muz"),
                $"high-confidence wrong product photo is rejected with short reason ({wrongMsg})");
        }

        // 7) Saklama: karar + 180 gün sonra fotoğraflar silinir, kayıt kalır
        db.Execute("UPDATE hn.woo_returns SET refunded_at=datetime('now','-200 days') WHERE id=$p0", id1);
        int deleted = WooReturns.DeleteExpiredPhotos(db, files, 180, DateTime.UtcNow);
        check(deleted == 1 && !File.Exists(Path.Combine(dir, "uploads", "1", WooReturns.Category, WooReturns.PhotoName(id1, 1)))
              && File.Exists(Path.Combine(dir, "uploads", "1", WooReturns.Category, WooReturns.PhotoName(id3, 1)))
              && db.Number("SELECT count(*) FROM hn.woo_returns WHERE id=$p0 AND photos_deleted_at IS NOT NULL", id1) == 1,
            "return photos are deleted 180 days after the decision; the return record stays");
        var rep = RetentionJob.Run(db, files, Path.Combine(dir, "uploads"), new RetentionSettings(365, 180, 730), DateTime.UtcNow);
        check(rep.WooReturnPhotos == 0, "the daily retention job runs the WooCommerce photo cleanup (nothing left to delete)");
    }
}
