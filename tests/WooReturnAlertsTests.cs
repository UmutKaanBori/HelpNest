using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using HelpNestApp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

/// <summary>Eklenti seti Prompt 04: iade kötüye kullanımı uyarıları (fotoğraf tekrarı, iade oranı). Uyarılar karar vermez.</summary>
static class WooReturnAlertsTests
{
    /// <summary>Sahte sipariş kaynağı: her sipariş müşteriye ait, tamamlanmış; tamamlanma zamanı ayarlanabilir. Sipariş sayıları elle verilir.</summary>
    sealed class Orders(DateTime now) : IWooOrderSource
    {
        public Task MarkAutoApprovedAsync(long orderId, long returnId, long lineId, int quantity, CancellationToken ct = default) => Task.CompletedTask;
        public readonly Dictionary<long, (long Customer, DateTime Completed)> Map = [];
        public readonly Dictionary<long, int> CustomerOrders = [];
        public int StoreOrders = 100;
        public readonly List<string> Notes = [];
        public Task<WooOrderDetail> GetOrderDetailAsync(long customerId, long orderId, CancellationToken ct = default)
        {
            var (c, done) = Map.TryGetValue(orderId, out var v) ? v : (customerId, now.AddDays(-2));
            return Task.FromResult(new WooOrderDetail(orderId, orderId.ToString(), c, "completed", done.ToString("yyyy-MM-ddTHH:mm:ss"),
                [new WooOrderLine(orderId * 10 + 1, 55, "Domates (kg)", 2, 13980)]));
        }
        public Task AddOrderNoteAsync(long orderId, string note, bool customerNote, CancellationToken ct = default) { Notes.Add(note); return Task.CompletedTask; }
        public Task<(int Customer, int Store)> CountOrdersAsync(long customerId, CancellationToken ct = default) =>
            Task.FromResult((CustomerOrders.TryGetValue(customerId, out var n) ? n : 20, StoreOrders));
    }

    static byte[] Jpeg(Image<Rgb24> img, int quality = 90) { using var ms = new MemoryStream(); img.SaveAsJpeg(ms, new JpegEncoder { Quality = quality }); return ms.ToArray(); }
    static byte[] Transform(byte[] src, Action<IImageProcessingContext> op, int quality = 90)
    {
        using var img = Image.Load<Rgb24>(src);
        img.Mutate(op);
        return Jpeg(img, quality);
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        // 1) Python ile eşitlik: ml/fraud/hashes.py'nin ürettiği özetler (parity.json) C#'ta bire bir aynı
        var parity = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "ml", "fraud", "parity.json")));
        int same = 0, total = 0;
        foreach (var p in parity.EnumerateArray())
        {
            var h = PhotoHash.Compute(File.ReadAllBytes(Path.Combine(root, p.GetProperty("file").GetString()!)));
            total++;
            if (h.DHash.ToString("x16") == p.GetProperty("dhash").GetString() && h.PHash.ToString("x16") == p.GetProperty("phash").GetString()
                && h.DHashMirror.ToString("x16") == p.GetProperty("dhash_mirror").GetString() && h.PHashMirror.ToString("x16") == p.GetProperty("phash_mirror").GetString())
                same++;
        }
        check(total == 3 && same == total, $"C# dHash/pHash (incl. mirror) equal the Python reference on {same}/{total} images");

        // 2) Dönüştürülmüş kopya yakalanıyor; farklı fotoğraf eşik altında kalıyor; SHA-256 tabanı yeniden sıkıştırmada başarısız
        byte[] p0 = File.ReadAllBytes(Path.Combine(root, "ml", "fraud", "parity", "p0.png"));
        byte[] p1 = File.ReadAllBytes(Path.Combine(root, "ml", "fraud", "parity", "p1.png"));
        byte[] p2 = File.ReadAllBytes(Path.Combine(root, "ml", "fraud", "parity", "p2.png"));
        var h0 = PhotoHash.Compute(p0);
        var copies = new Dictionary<string, byte[]>
        {
            ["yeniden boyut"] = Transform(p0, x => x.Resize(150, 0)),
            ["%10 kırpma"] = Transform(p0, x => { var s = x.GetCurrentSize(); x.Crop(new Rectangle(s.Width / 20, s.Height / 20, s.Width * 9 / 10, s.Height * 9 / 10)); }),
            ["JPEG kalite 40"] = Transform(p0, _ => { }, 40),
            ["parlaklık +%20"] = Transform(p0, x => x.Brightness(1.2f)),
            ["parlaklık −%20"] = Transform(p0, x => x.Brightness(0.8f)),
            ["yatay çevirme"] = Transform(p0, x => x.Flip(FlipMode.Horizontal)),
        };
        var dist = copies.ToDictionary(c => c.Key, c => PhotoHash.Distance(PhotoHash.Compute(c.Value), h0.PHash));
        check(dist.Values.All(d => d <= WooReturnAlerts.MaxHamming), "transformed copies are detected (pHash Hamming ≤ 12): " + string.Join(", ", dist.Select(d => $"{d.Key} {d.Value}")));
        int d1 = PhotoHash.Distance(PhotoHash.Compute(p1), h0.PHash), d2 = PhotoHash.Distance(PhotoHash.Compute(p2), h0.PHash);
        check(d1 > WooReturnAlerts.MaxHamming && d2 > WooReturnAlerts.MaxHamming, $"different synthetic tomato photos stay above the threshold (Hamming {d1}, {d2})");
        check(Convert.ToHexString(SHA256.HashData(p0)) != Convert.ToHexString(SHA256.HashData(copies["JPEG kalite 40"])), "SHA-256 baseline misses a re-encoded copy (why perceptual hashes are needed)");

        // 3) Beta alt sınırı: scipy.stats.beta.ppf başvuru değerleri (rate_results.json)
        var rr = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "ml", "fraud", "rate_results.json")));
        double worst = 0;
        foreach (var r in rr.GetProperty("scipy_beta_ppf_reference").EnumerateArray())
            worst = Math.Max(worst, Math.Abs(WooReturnAlerts.BetaQuantile(r[0].GetDouble(), r[1].GetDouble(), r[2].GetDouble()) - r[3].GetDouble()));
        check(worst < 1e-6, $"Beta quantile matches scipy reference values (max error {worst:E1})");

        // 4) Ampirik Bayes: az siparişli müşteride ham oran yanıltır, EB sinyal üretmez; gerçekten yüksek oranlı müşteride üretir
        var one = WooReturnAlerts.Rate(1, 1, 1000, 40);
        var many = WooReturnAlerts.Rate(8, 5, 1000, 40);
        var honest = WooReturnAlerts.Rate(30, 1, 1000, 40);
        check(!one.Flag && one.CustomerRaw == 1.0 && many.Flag && !honest.Flag && one.PosteriorLower < many.PosteriorLower,
            $"empirical Bayes: 1/1 return (raw 100%) not flagged (lower {one.PosteriorLower:0.000}), 5/8 flagged (lower {many.PosteriorLower:0.000}), 1/30 not flagged");

        // 5) Akış: talep oluşturma → özet kaydı ve uyarılar
        string dir = Path.Combine(root, ".test-runs", "wooalert-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        using var db = new StoreDb(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db"));
        db.Execute("CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT); INSERT INTO hn.stores VALUES(1,10,'HN-AAAA-BBBB-CCCC','A'),(2,20,'HN-DDDD-EEEE-FFFF','B'); CREATE TABLE hn.tickets(id TEXT PRIMARY KEY, store_id INTEGER, customer_name TEXT, state TEXT DEFAULT 'AI', escalation_reason TEXT, rating INTEGER, created_at TEXT, updated_at TEXT); CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY, ticket_id TEXT, sender TEXT, message TEXT, category TEXT, confidence REAL, created_at TEXT);");
        db.Initialize();
        var now = DateTime.UtcNow;
        var src = new Orders(now);
        var files = new LocalFileStore(Path.Combine(dir, "uploads"), "k"u8.ToArray());
        VisionAnalysis Analyze(byte[] _) => new(true, "", "rottentomato", 0.9, "tomato", "Domates", true, 0.9, 0.2,
            [], [new VisionProductScore("tomato", "Domates", 0.95, 0.9)], new ImageQuality(0.5, 0.2, 100, []), 5) { ModelVersion = "test-v1" };
        Task<long> Create(long store, long customer, long order, IReadOnlyList<byte[]> photos) =>
            WooReturns.CreateAsync(db, new(store, customer, order, order * 10 + 1, 1, "curuk", "çürük", photos, "hesabim", ""), src, Analyze, files, 14, DateTimeOffset.UtcNow);
        List<Dictionary<string, object?>> AlertsOf(long store, long id) => WooReturnAlerts.ForReturn(db, store, id);
        string StatusOf(long id) => db.Text("SELECT status FROM hn.woo_returns WHERE id=$p0", id);

        long a1 = await Create(1, 7, 500, [p0]);
        check(AlertsOf(1, a1).Count == 0 && db.Number("SELECT count(*) FROM hn.woo_return_photo_hashes WHERE return_id=$p0", a1) == 1,
            "a first return stores its photo hash and gets no alert");
        long a2 = await Create(1, 9, 600, [copies["JPEG kalite 40"]]);
        var al2 = AlertsOf(1, a2);
        var det2 = al2.Count == 1 ? JsonSerializer.Deserialize<JsonElement>(Convert.ToString(al2[0]["detail"])!) : default;
        check(al2.Count == 1 && (string)al2[0]["kind"]! == "foto_tekrari" && det2.GetProperty("otherReturnId").GetInt64() == a1
              && ((string)al2[0]["message"]!).Contains("#500") && ((string)al2[0]["message"]!).Contains("benzerlik %"),
            "a re-encoded copy in another customer's return raises a readable photo-repeat alert pointing to the earlier return");
        check(StatusOf(a1) == "inceleniyor" && StatusOf(a2) == "inceleniyor"
              && db.Text("SELECT suggestion_status FROM hn.woo_returns WHERE id=$p0", a2) == db.Text("SELECT suggestion_status FROM hn.woo_returns WHERE id=$p0", a1),
            "an alert does not change the return status or the model suggestion");
        await WooReturns.DecideAsync(db, 1, a2, true, "", false, "user:10", src);
        await WooReturns.DecideAsync(db, 1, a1, false, "Fotoğraf uymuyor", false, "user:10", src);
        check(StatusOf(a2) == "onaylandi" && StatusOf(a1) == "reddedildi", "flagged returns follow the same human decision transitions (approve/reject both possible)");

        long a3 = await Create(1, 11, 700, [p1, Transform(p1, x => x.Resize(200, 0))]);
        check(!AlertsOf(1, a3).Any(a => (string)a["kind"]! == "foto_tekrari"), "several similar photos inside one return are not counted as a repeat");
        long a4 = await Create(1, 11, 701, [Transform(p1, x => x.Brightness(1.15f))]);
        var al4 = AlertsOf(1, a4).Where(a => (string)a["kind"]! == "foto_tekrari").ToList();
        check(al4.Count == 1 && JsonSerializer.Deserialize<JsonElement>(Convert.ToString(al4[0]["detail"])!).GetProperty("sameCustomer").GetBoolean(),
            "the same customer reusing a photo on a different order is counted");

        long b1 = await Create(2, 7, 800, [p0]);
        check(!AlertsOf(2, b1).Any(a => (string)a["kind"]! == "foto_tekrari") && AlertsOf(1, b1).Count == 0,
            "store isolation: store A's photo does not match in store B (cross-store comparison is off)");

        // İade oranı + kısa aralık: 3 siparişte 3 iade (mağaza ortalaması düşük)
        src.CustomerOrders[13] = 3;
        await Create(1, 13, 900, [p2]);
        await Create(1, 13, 901, [Transform(p2, x => x.Crop(new Rectangle(0, 0, 200, 200)).Resize(64, 64))]);
        long c3 = await Create(1, 13, 902, [Jpeg(new Image<Rgb24>(64, 64, new Rgb24(40, 160, 40)))]);
        var kinds3 = AlertsOf(1, c3).Select(a => (string)a["kind"]!).ToList();
        var rateMsg = AlertsOf(1, c3).FirstOrDefault(a => (string)a["kind"]! == "iade_orani")?["message"] as string ?? "";
        check(kinds3.Contains("iade_orani") && rateMsg.Contains("3 siparişte 3 iade") && rateMsg.Contains("mağaza ortalaması %"),
            "unusual return rate gives a readable reason (\"3 siparişte 3 iade; mağaza ortalaması …\")");
        check(kinds3.Contains("kisa_aralik"), "many returns in a short time are a separate reason line");

        // Teslimden hemen sonra açılan talep
        src.Map[950] = (15, now.AddMinutes(-10));
        long q = await Create(1, 15, 950, [Jpeg(new Image<Rgb24>(64, 64, new Rgb24(200, 200, 30)))]);
        check(AlertsOf(1, q).Any(a => (string)a["kind"]! == "teslimden_hemen"), "a return opened minutes after completion gets a separate reason line");

        check(db.Number("SELECT count(*) FROM hn.woo_returns WHERE store_id=1") == 8, "all returns were created; alerts never block a return");

        // 6) Görünürlük: yalnızca sahip ve temsilci; müşteri listesi uyarı içermez
        check(WooReturnAlerts.VisibleTo("owner") && WooReturnAlerts.VisibleTo("agent") && !WooReturnAlerts.VisibleTo("viewer") && !WooReturnAlerts.VisibleTo(null) && !WooReturnAlerts.VisibleTo("customer"),
            "alerts are visible only to owner and agent roles");
        var cust = WooReturns.ListForCustomer(db, 1, 9);
        check(cust.All(r => r.Keys.All(k => !k.Contains("alert", StringComparison.OrdinalIgnoreCase))) && cust.All(r => r.Values.All(v => !(Convert.ToString(v) ?? "").Contains("benziyor"))),
            "the customer's return list contains no alert data");
        check(db.Rows("SELECT name FROM hn.sqlite_master WHERE type='table'").All(t => !Convert.ToString(t["name"])!.Contains("blacklist") && !Convert.ToString(t["name"])!.Contains("customer_profile")),
            "no customer profile or blacklist table exists");

        // 7) Geri bildirim: yerindeydi/yersizdi kaydı ve kesinlik
        long alertId = Convert.ToInt64(al2[0]["id"]);
        WooReturnAlerts.Feedback(db, 1, a2, alertId, true, "user:10");
        int wrongStore = 200;
        try { WooReturnAlerts.Feedback(db, 2, a2, alertId, false, "user:20"); } catch (StoreError e) { wrongStore = e.Status; }
        var prec = JsonSerializer.SerializeToElement(WooReturnAlerts.Precision(db, 1)).EnumerateArray().First(x => x.GetProperty("kind").GetString() == "foto_tekrari");
        check(wrongStore == 404 && Convert.ToInt64(AlertsOf(1, a2)[0]["feedback"]) == 1 && prec.GetProperty("rated").GetInt64() == 1 && prec.GetProperty("useful").GetInt64() == 1,
            "owner feedback (useful / not useful) is stored as a label and feeds the measured precision; other stores cannot rate it");

        // 8) Saklama: fotoğraflar silinince özetleri de silinir
        db.Execute("UPDATE hn.woo_returns SET decided_at=datetime('now','-200 days') WHERE id IN ($p0,$p1)", a1, a2);
        db.Execute("UPDATE hn.woo_returns SET refunded_at=datetime('now','-200 days') WHERE id=$p0", a2);
        WooReturns.DeleteExpiredPhotos(db, files, 180, DateTime.UtcNow);
        check(db.Number("SELECT count(*) FROM hn.woo_return_photo_hashes WHERE return_id IN ($p0,$p1)", a1, a2) == 0
              && db.Number("SELECT count(*) FROM hn.woo_return_photo_hashes WHERE return_id=$p0", a3) == 2,
            "photo hashes are deleted together with expired photos");

        // 9) Doğrusal tarama süresi: 5000 özet
        var rnd = new Random(4);
        var pool = Enumerable.Range(0, 5000).Select(_ => (ulong)rnd.NextInt64()).ToArray();
        var sw = Stopwatch.StartNew();
        int hits = 0;
        for (int rep = 0; rep < 20; rep++) foreach (var v in pool) if (PhotoHash.Distance(h0, v) <= WooReturnAlerts.MaxHamming) hits++;
        double ms = sw.Elapsed.TotalMilliseconds / 20;
        check(ms < 20, $"linear scan over 5000 stored hashes takes {ms:0.00} ms (no index needed)");
    }
}
