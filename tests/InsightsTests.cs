using System.Globalization;
using System.Text.Json;
using HelpNestApp;

/// <summary>Eklenti seti Prompt 07: soru eğilimleri, yorum analizi, talep tahmini ve İçgörüler özeti.</summary>
static class InsightsTests
{
    static bool Close(double a, double b, double rel = 1e-3, double abs = 1e-6) => Math.Abs(a - b) <= Math.Max(abs, rel * Math.Abs(b));

    /// <summary>Sahte WooCommerce sipariş listesi: son 120 gün, günde 3 sipariş; sayfa başına 100. İstekler kaydedilir.</summary>
    sealed class OrdersFake(DateTime today, int delayMs = 0) : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        public int DelayMs = delayMs;
        readonly List<(long Id, DateTime At, long Pid, double Qty)> orders = Enumerable.Range(0, 360).Select(i => ((long)i + 1, today.AddDays(-120 + i / 3).AddHours(9 + i % 3), (long)(1 + i % 2), (double)(1 + i % 4))).ToList();
        public double TotalQty => orders.Sum(o => o.Qty);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (DelayMs > 0) await Task.Delay(DelayMs, ct);
            var qs = System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query);
            lock (Calls) Calls.Add(req.RequestUri.PathAndQuery);
            object body = Array.Empty<object>();
            if (req.RequestUri.AbsolutePath.EndsWith("/orders"))
            {
                var after = DateTime.Parse(qs["after"]!, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
                int page = int.Parse(qs["page"] ?? "1"), per = int.Parse(qs["per_page"] ?? "10");
                body = orders.Where(o => o.At > after).Skip((page - 1) * per).Take(per).Select(o => new
                {
                    id = o.Id, date_created_gmt = o.At.ToString("yyyy-MM-ddTHH:mm:ss"), meta_data = new[] { new { key = "_helpnest_synthetic", value = "1" } },
                    line_items = new[] { new { product_id = o.Pid, quantity = o.Qty, sku = o.Pid == 1 ? "HN-DOMATES" : "HN-ELMA", name = o.Pid == 1 ? "Domates (kg)" : "Elma (kg)" } },
                });
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") };
        }
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        var reg = ModelRegistry.Load(root);
        foreach (var name in new[] { "forecast-hgb", "review-model" })
            check(reg.Active(name) is { } e && ModelRegistry.Verify(root, e, out _), $"model '{name}' is active in the registry and its SHA-256 verifies");

        // 1) Talep tahmini: öznitelikler, ONNX ortalama ve NB aralığı Python ile aynı
        var f = Forecaster.TryLoad(root, out var fs);
        check(f != null, "forecast model loads from the registry (" + fs + ")");
        var par = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "model", "forecast", "parity.json")));
        var start = DateOnly.Parse(par.GetProperty("start").GetString()!, CultureInfo.InvariantCulture);
        int featOk = 0, featN = 0, muOk = 0, ivOk = 0, n = 0;
        foreach (var s in par.GetProperty("samples").EnumerateArray())
        {
            var hist = s.GetProperty("history").EnumerateArray().Select(x => x.GetDouble()).ToList();
            int o = hist.Count - 1; var originDate = start.AddDays(s.GetProperty("origin_index").GetInt32());
            var xs = s.GetProperty("x").EnumerateArray().ToList(); var mus = s.GetProperty("mu").EnumerateArray().ToList(); var ivs = s.GetProperty("p10_p90").EnumerateArray().ToList();
            var rows = Enumerable.Range(1, 7).Select(h => f!.Features(hist, o, h, originDate)).ToList();
            var mu = f!.Mean(rows);
            for (int h = 0; h < 7; h++)
            {
                featN++; n++;
                if (xs[h].EnumerateArray().Select(v => v.GetDouble()).Zip(rows[h], (a, b) => Close(b, a, 1e-5, 1e-5)).All(x => x)) featOk++;
                if (Close(mu[h], mus[h].GetDouble(), 2e-3, 1e-4)) muOk++;
                var (lo, hi) = f.Interval(mus[h].GetDouble());
                if (lo == ivs[h][0].GetDouble() && hi == ivs[h][1].GetDouble()) ivOk++;
            }
        }
        check(featOk == featN, $"forecast features (lags, moving averages, holiday flags) equal the Python definition on {featOk}/{featN} rows");
        check(muOk == n, $"ONNX gradient-boosting mean matches Python predictions on {muOk}/{n} rows");
        check(ivOk == n, $"negative-binomial P10–P90 matches scipy on {ivOk}/{n} rows");
        check(Forecaster.Reason(30).Contains("8 haftalık") && Forecaster.Reason(60) == "", "forecast asks for at least 8 weeks of history and says why when missing");

        // 2) Stok fazlası uyarısı: karar sahibinde, otomatik değişiklik yok
        var hist2 = Enumerable.Repeat(8.0, 120).ToList();
        var pf = f!.Predict("domates", "Domates (kg)", "kg", hist2, new DateOnly(2025, 9, 1), 500);
        string? warn = Forecaster.Overstock(pf);
        check(warn != null && warn.Contains("önümüzdeki 3 günün") && warn.Contains("karar sizin") && Forecaster.Overstock(pf with { Stock = 5 }) == null, "overstock warning appears only when stock exceeds the next 3 days' demand and leaves the decision to the owner");
        check(pf.Days.All(d => d.P10 <= d.Mean && d.Mean <= d.P90) && pf.Days.Count == 7, "every forecast day is an interval (P10 ≤ most likely ≤ P90), seven days ahead");

        // 3) Artış tespiti: Python ile aynı p değeri ve karar
        var tp = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "ml", "trends", "parity.json")));
        double thr = tp.GetProperty("p_threshold").GetDouble(); string mode = tp.GetProperty("mode").GetString()!;
        int tOk = 0, tN = 0;
        foreach (var c in tp.GetProperty("cases").EnumerateArray())
        {
            var (flag, p, mean, _) = TrendMath.Detect(c.GetProperty("hist").EnumerateArray().Select(x => x.GetInt32()).ToList(), c.GetProperty("x").GetInt32(), thr, mode);
            tN++; if (flag == c.GetProperty("flag").GetBoolean() && Close(p, c.GetProperty("p").GetDouble(), 1e-4, 1e-9) && Close(mean, c.GetProperty("mean").GetDouble())) tOk++;
        }
        check(tOk == tN, $"spike detection (Poisson tail, min count, 1.5× rule) equals the Python reference on {tOk}/{tN} cases");
        check(QuestionTrends.SignalText("Kapıda ödeme", 13, 4) == "'Kapıda ödeme' soruları bu hafta 3,3 kat arttı (8 haftalık ortalama 4, bu hafta 13).", "signal sentence shows the numbers it is based on");

        // 4) Yorum analizi: Python ile aynı olasılıklar
        var rm = ReviewAnalyzer.TryLoad(root, out var rs);
        check(rm != null, "review model loads from the registry (" + rs + ")");
        var rp = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "ml", "reviews", "parity.json")));
        int rOk = 0, rN = 0;
        foreach (var c in rp.GetProperty("cases").EnumerateArray())
        {
            var (sent, top) = rm!.Probabilities(c.GetProperty("text").GetString()!);
            rN++;
            if (c.GetProperty("sentiment_proba").EnumerateObject().All(x => Close(sent[x.Name], x.Value.GetDouble(), 5e-3, 5e-3)) && c.GetProperty("topic_proba").EnumerateObject().All(x => Close(top[x.Name], x.Value.GetDouble(), 5e-3, 5e-3))) rOk++;
        }
        check(rOk == rN, $"review sentiment and topic probabilities equal Python on {rOk}/{rN} texts (model: {rm!.Kind})");
        var res = rm.Analyze("Domates çok tazeydi ama kurye geç getirdi.");
        check(res.Topics.Contains("tazelik_olgunluk") && res.Topics.Contains("kargo_teslimat"), "a review mentioning freshness and late delivery gets both topic labels");
        var masked = rm.Summarize([new ReviewIn(1, "Muz", "Muz ezik geldi 0532 111 22 33 numaralı telefonumdan arayın", DateTime.UtcNow.AddDays(-2), 1)], DateTime.UtcNow, new Dictionary<long, (int, int)>());
        check(masked.Count == 1 && masked[0].Examples.All(e => !e.Text.Contains("0532")), "review examples are PII-masked");

        // 5) Örnek veri akışı: aynı analizler sentetik girdiyle
        string dir = Path.Combine(root, ".test-runs", "insights-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        using var db = new StoreDb(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db"));
        db.Execute("CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT); INSERT INTO hn.stores VALUES(1,10,'HN-AAAA-BBBB-CCCC','A'); CREATE TABLE hn.tickets(id TEXT PRIMARY KEY, store_id INTEGER, customer_name TEXT, state TEXT DEFAULT 'AI', escalation_reason TEXT, rating INTEGER, created_at TEXT, updated_at TEXT); CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY, ticket_id TEXT, sender TEXT, message TEXT, category TEXT, confidence REAL, created_at TEXT);");
        db.Initialize();
        var today = DateTime.UtcNow.Date;
        var q = Insights.Questions(db, 1, root, true, today);
        var qj = JsonSerializer.SerializeToElement(q.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var sig = qj.GetProperty("signals").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        check(q.State == "tamam" && sig.Contains("Kapıda ödeme") && qj.GetProperty("signals").EnumerateArray().First(x => x.GetProperty("name").GetString() == "Kapıda ödeme").GetProperty("needsTeaching").GetBoolean(),
            $"sample questions: the injected 'Kapıda ödeme' spike is detected and offers 'teach the assistant' ({string.Join(", ", sig)})");
        var rv = await Insights.ReviewsAsync(db, 1, root, true, null, today, CancellationToken.None);
        var rj = JsonSerializer.SerializeToElement(rv.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var combined = rj.GetProperty("products").EnumerateArray().Where(p => p.GetProperty("combined").GetBoolean()).Select(p => p.GetProperty("product").GetString()).ToList();
        check(rv.State == "tamam" && combined.Count > 0 && rj.GetProperty("products")[0].GetProperty("sentence").GetString()!.Contains("son 30 günde"), $"sample reviews: a product with rising complaints and rising damage returns is marked as a stronger signal ({string.Join(", ", combined)})");
        var dm = await Insights.DemandAsync(db, 1, root, true, null, today, CancellationToken.None);
        var dj = JsonSerializer.SerializeToElement(dm.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var prods = dj.GetProperty("products").EnumerateArray().ToList();
        check(dm.State == "tamam" && prods.Count >= 8 && prods.All(p => p.GetProperty("tomorrow").GetProperty("low").GetDouble() <= p.GetProperty("tomorrow").GetProperty("high").GetDouble()) && prods.Any(p => p.GetProperty("sentence").GetString()!.StartsWith("Yarın ")),
            $"sample demand: next-day and weekly intervals for {prods.Count} products");
        var lines = Insights.Summary(q, rv, dm, Recommend.Report(db, 1, new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc)));
        check(lines.Count is >= 3 and <= 5 && lines.All(l => l.Length > 20 && l.Any(char.IsDigit)), $"weekly summary: {lines.Count} template sentences, each with measured numbers");
        // Veri yetersizliği: boş mağazada her bölüm açıkça söyler
        var q0 = Insights.Questions(db, 1, root, false, today);
        var rv0 = await Insights.ReviewsAsync(db, 1, root, false, null, today, CancellationToken.None);
        var dm0 = await Insights.DemandAsync(db, 1, root, false, null, today, CancellationToken.None);
        check(q0.State == "yetersiz" && q0.Reason!.Contains("40") && rv0.State == "yetersiz" && dm0.State == "yetersiz" && dm0.Data == null, "with no data every section says it is insufficient and why (no invented numbers)");

        // Satış özeti önbelleği (WooSalesCache): ilk açılışta tam çekim, sonra yalnızca son günler; özet HelpNest'te kalır.
        {
            var fake = new OrdersFake(today);
            var woo = new WooCommerceConnector("https://shop.test", "ck_t:cs_t", new HttpClient(fake));
            StoreDb Open() => new(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db"));
            await WooSalesCache.RefreshAsync(Open, 1, woo, today.AddDays(-150), CancellationToken.None);
            var c1 = WooSalesCache.Read(db, 1, today.AddDays(-150));
            int fullCalls = fake.Calls.Count;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            fake.DelayMs = 300;
            await WooSalesCache.RefreshAsync(Open, 1, woo, today.AddDays(-150), CancellationToken.None);
            long staleMs = sw.ElapsedMilliseconds;
            await WooSalesCache.Pending(1);
            fake.DelayMs = 0;
            var c2 = WooSalesCache.Read(db, 1, today.AddDays(-150));
            var second = fake.Calls.Skip(fullCalls).ToList();
            double Total((Dictionary<long, (string Sku, string Name, Dictionary<DateOnly, double> Daily)> Sales, bool Synthetic)? c) => c!.Value.Sales.Values.Sum(v => v.Daily.Values.Sum());
            check(c1 != null && c1.Value.Synthetic && Total(c1) == fake.TotalQty && fullCalls >= 3 && c2 != null && Total(c2) == fake.TotalQty
                  && second.Count == 1 && second[0].Contains("after=" + today.AddDays(-WooSalesCache.OverlapDays).ToString("yyyy-MM-dd")) && staleMs < 300,
                $"sales cache: with a summary on hand the request returns without waiting ({staleMs} ms) while it refreshes; first load pages through all orders ({fullCalls} calls), the next load re-reads only the last {WooSalesCache.OverlapDays} days ({second.Count} call) and totals match ({Total(c2)} = {fake.TotalQty})");
            WooSalesCache.Wait = TimeSpan.Zero;
            var slow = new OrdersFake(today, delayMs: 400);
            using (var db2 = new StoreDb(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db")))
            {
                db2.Execute("DELETE FROM hn.woo_sales_sync"); db2.Execute("DELETE FROM hn.woo_sales_daily");
            }
            var dmSlow = await Insights.DemandAsync(db, 1, root, false, new WooCommerceConnector("https://shop.test", "ck_t:cs_t", new HttpClient(slow)), today, CancellationToken.None, Open);
            WooSalesCache.Wait = TimeSpan.FromSeconds(12);
            check(dmSlow.State == "yetersiz" && dmSlow.Reason!.Contains("alınıyor"), "slow store: the insights request does not wait for the full order history and says it is being fetched");
            for (int i = 0; i < 100 && WooSalesCache.Read(db, 1, today.AddDays(-150)) == null; i++) await Task.Delay(100);
        }

        // 6) Kararlı kümeler: eval mesajlarıyla
        var emb = EmbeddingModel.TryLoad(root, out var es);
        check(emb != null, "embedding model available for cluster tests (" + es + ")");
        if (emb == null) return;
        // Niyet modelinin eğitim mesajlarından 6 konu, her biri 60 örnek (sabit tohum); yarısı ilk kurulum, yarısı sonraki haftalar.
        var all = File.ReadAllLines(Path.Combine(root, "ml", "intent", "data", "v1", "train.jsonl")).Select(l => JsonSerializer.Deserialize<JsonElement>(l))
            .Select(e => (Text: e.GetProperty("text").GetString()!, Intent: e.GetProperty("intent").GetString()!))
            .Where(m => m.Intent is "create_order" or "cancel_order" or "policy_question" or "change_address" or "product_price" or "create_return" && m.Text.Length >= 12).Distinct().ToList();
        var pick = new Random(3);
        var msgs = all.GroupBy(m => m.Intent).SelectMany(g => g.OrderBy(_ => pick.Next()).Take(60)).ToList();
        var rnd = new Random(5);
        void AddMsg(string text, DateTime at, bool unanswered = false)
        {
            string id = Guid.NewGuid().ToString("N")[..12];
            db.Execute("INSERT INTO hn.tickets(id,store_id,customer_name,created_at,updated_at) VALUES($p0,1,'x',$p1,$p1)", id, at.ToString("yyyy-MM-dd HH:mm:ss"));
            db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,category,confidence,created_at) VALUES($p0,'Müşteri',$p1,'',1,$p2)", id, text, at.ToString("yyyy-MM-dd HH:mm:ss"));
            db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,category,confidence,created_at) VALUES($p0,'NestAI',$p1,'',1,$p2)", id, unanswered ? "Bu sorunun cevabını belgelerde bulamadım." : "Tamam.", at.ToString("yyyy-MM-dd HH:mm:ss"));
        }
        var firstHalf = msgs.Where((m, i) => i % 2 == 0).ToList(); var secondHalf = msgs.Where((m, i) => i % 2 == 1).ToList();
        foreach (var m in firstHalf) AddMsg(m.Text, today.AddDays(-rnd.Next(8, 60)).AddHours(rnd.Next(24)));
        int added = QuestionTrends.Update(db, 1, emb);
        var centers = QuestionTrends.Centers(db, 1);
        check(added >= 40 && centers.Count is >= 3 and <= 8, $"clusters are built once from {added} masked messages ({centers.Count} fixed centers, names: {string.Join("; ", centers.Select(c => c.Name).Take(4))})");
        var before = centers.Select(c => c.Id).ToList();
        foreach (var m in secondHalf) AddMsg(m.Text, today.AddDays(-rnd.Next(8, 60)).AddHours(rnd.Next(24)));
        QuestionTrends.Update(db, 1, emb);
        var after = QuestionTrends.Centers(db, 1);
        int pend = (int)db.Number("SELECT count(*) FROM hn.qt_pending WHERE store_id=1");
        check(after.Select(c => c.Id).SequenceEqual(before) && after.Zip(centers, (a, b) => EmbeddingModel.Cosine(a.Vec, b.Vec) > 0.9999).All(x => x), $"new weeks do not move the centers: topics stay stable ({secondHalf.Count} new messages, {pend} unassigned)");
        check(pend <= secondHalf.Count * 0.35, $"most new in-domain messages join an existing topic ({secondHalf.Count - pend}/{secondHalf.Count})");
        var off = new[] { "hava bugün nasıl olacak", "futbol maçı kaçta başlıyor", "bana bir şiir yazar mısın", "bitcoin fiyatı ne kadar", "ders çalışmam için tavsiye ver" };
        var offVecs = emb.EmbedBatch(off.ToList(), query: true).ToList();
        int offAssigned = offVecs.Count(v => QuestionTrends.Nearest(after.Select(c => c.Vec).ToList(), v).Index >= 0);
        check(offAssigned <= 1, $"unrelated messages do not join a topic (assigned {offAssigned}/{off.Length}; cosine threshold {QuestionTrends.AssignCosine})");
        // Artış: son 7 günde bir kümeden bol mesaj → sinyal
        // Patlama: bir konunun merkezine gerçekten atanan (kosinüs ≥ eşik) 6 mesaj, son 5 günde 40 kez
        var cands = firstHalf.Where(m => m.Intent == "create_order").Take(40).ToList();
        var cvecs = emb.EmbedBatch(cands.Select(c => c.Text).ToList(), query: true);
        var cvec = after.Select(x => x.Vec).ToList();
        var idxs = cvecs.Select(v => QuestionTrends.Nearest(cvec, v).Index).ToList();
        int topCenter = idxs.Where(x => x >= 0).GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
        var assignable = cands.Where((c, k) => idxs[k] == topCenter).ToList();
        var burst = assignable.Take(6).ToList();
        for (int i = 0; i < 40; i++) AddMsg(burst[i % burst.Count].Text, today.AddDays(-rnd.Next(0, 5)).AddHours(rnd.Next(24)), unanswered: i % 3 != 0);
        QuestionTrends.Update(db, 1, emb);
        var (signals, summaries, insuff) = QuestionTrends.ForStore(db, 1, today);
        check(insuff == null && signals.Count >= 1 && signals[0].Ratio >= 2 && signals[0].Text.Contains("kat arttı") && summaries.Any(s => s.Last7 >= 30), $"a burst of questions raises a signal with its numbers ({signals.FirstOrDefault()?.Text})");
        QuestionTrends.Rename(db, 1, signals[0].ClusterId, "Sipariş verme soruları");
        check(QuestionTrends.Centers(db, 1).Any(c => c.Name == "Sipariş verme soruları" && c.Renamed), "the owner can rename a topic");
        check(db.Number("SELECT count(*) FROM hn.qt_pending WHERE text LIKE '%0532%'") == 0, "pending (unassigned) messages are stored masked only");
    }
}
