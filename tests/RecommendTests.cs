using System.Net;
using System.Text;
using System.Text.Json;
using HelpNestApp;

/// <summary>Eklenti seti Prompt 06: ürün arama (sorgu anlama, canlı fiyat), birlikte alınanlar, sepet belirteci, satış katkısı, bekletme grubu, gölge mod.</summary>
static class RecommendTests
{
    /// <summary>Sahte WooCommerce: ürün listesi (açıklamada bilerek yanlış fiyat) ve canlı fiyat/stok. Bütün istekler kaydedilir.</summary>
    internal sealed class FakeWoo(List<(CatalogProduct P, LiveProduct L)> cat) : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string u = req.RequestUri!.PathAndQuery;
            lock (Calls) Calls.Add(req.Method + " " + u);
            object body = "[]";
            if (u.Contains("/products?status=publish") && u.Contains("page=1"))
                body = cat.Select(c => new { id = c.P.Id, sku = "HN-" + c.P.Sku.ToUpperInvariant(), name = c.P.Name, short_description = $"<p>{c.P.Description}</p>",
                    description = c.P.Sku == "elma" ? "Kilosu bugün 9,90 TL!" : "", categories = new[] { new { name = c.P.Category } }, tags = c.P.Tags.Select(t => new { name = t }) });
            else if (u.Contains("/products?include="))
            {
                var ids = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query)["include"]!.Split(',').Select(long.Parse).ToHashSet();
                body = cat.Where(c => ids.Contains(c.P.Id)).Select(c => new { id = c.P.Id, name = c.P.Name, price = (c.L.PriceKurus / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                    stock_status = c.L.InStock ? "instock" : "outofstock", stock_quantity = c.L.Stock });
            }
            string json = body as string ?? JsonSerializer.Serialize(body);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        // 1) Sorgu anlama
        var a = ProductSearch.Parse("2 kilo domates");
        var b = ProductSearch.Parse("acı olmayan biber");
        var c = ProductSearch.Parse("50 TL altı meyve");
        var d = ProductSearch.Parse("çekirdeksiz üzüm");
        check(a.Quantity == 2 && a.Unit == "kg" && a.Text == "domates" && b.Negated.SequenceEqual(["aci"]) && b.Text == "biber" && c.MaxPriceKurus == 5000 && c.Text == "meyve"
              && d.Negated.Count == 0 && d.Text.Contains("cekirdeksiz"), "query understanding: quantity, negation, price limit (\"çekirdeksiz\" stays a feature)");

        // 2) Arama: yazım hatası, olumsuzluk, katalogda yok
        var cat = ProductEval.LoadCatalog(root);
        var index = new ProductSearch.Index(cat.Select(x => x.P).ToList(), EmbeddingModel.TryLoad(root, out _));
        string First(string q) => index.Search(ProductSearch.Parse(q)).Hits.FirstOrDefault()?.Product.Sku ?? "";
        check(First("domatez") == "domates" && First("mandelina") == "mandalina", "typos find the product (\"domatez\" → domates)");
        var pepper = index.Search(ProductSearch.Parse("acı olmayan biber")).Hits.Select(h => h.Product.Sku).ToList();
        check(pepper.FirstOrDefault() == "dolmalik-biber" && !pepper.Contains("sivri-biber"), "negation removes the hot pepper and keeps the mild one");
        check(index.Search(ProductSearch.Parse("deterjan")).Hits.Count == 0, "a product not in the catalog is not invented");

        // 3) Canlı fiyat: fiyat sınırı API fiyatıyla; stokta olmayan işaretli; canlı kaydı olmayan gösterilmez
        var live = cat.ToDictionary(x => x.P.Id, x => x.L);
        var elma = cat.First(x => x.P.Sku == "elma"); var portakal = cat.First(x => x.P.Sku == "portakal"); var mandalina = cat.First(x => x.P.Sku == "mandalina");
        live[elma.P.Id] = elma.L with { PriceKurus = 9990 };          // API'de elma 99,90 TL: "50 TL altı" listesine girmemeli
        live[portakal.P.Id] = portakal.L with { InStock = false };
        live.Remove(mandalina.P.Id);
        var q50 = ProductSearch.Parse("50 TL altı meyve");
        var (txt, shown) = ProductSearch.Render(q50, index.Search(q50, 50).Hits, null, live);
        check(shown.Count > 0 && shown.All(s => s.Live.PriceKurus <= 5000) && !shown.Any(s => s.Product.Sku == "elma") && !shown.Any(s => s.Product.Sku == "mandalina")
              && (!shown.Any(s => s.Product.Sku == "portakal") || txt.Contains("(stokta yok)")), "price limit uses the live API price; products without a live record are not shown");

        // 4) Mağaza akışı (sahte WooCommerce): canlı fiyat, belirteç, öneri, bekletme, red
        string dir = Path.Combine(root, ".test-runs", "rec-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        using var db = new StoreDb(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db"));
        db.Execute("CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT); INSERT INTO hn.stores VALUES(1,10,'HN-AAAA-BBBB-CCCC','A'); CREATE TABLE hn.tickets(id TEXT PRIMARY KEY, store_id INTEGER, customer_name TEXT, state TEXT DEFAULT 'AI', escalation_reason TEXT, rating INTEGER, created_at TEXT, updated_at TEXT); CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY, ticket_id TEXT, sender TEXT, message TEXT, category TEXT, confidence REAL, created_at TEXT);");
        db.Initialize();
        WooCustomerAuth.EnsureSchema(db);
        db.Execute("INSERT INTO hn.woo_link_secrets(store_id,link_secret,webhook_secret) VALUES(1,'baglanti-sirri','webhook-sirri')");
        var fake = new FakeWoo(cat);
        WooCommerceConnector.ResetBreakers();
        var woo = new WooCommerceConnector("https://shop.test", "ck_t:cs_t", new HttpClient(fake));
        ShopAssistant.ForgetCatalog(1);
        var reply = await ShopAssistant.SearchAsync(db, 1, "tk-1", "elma", woo, root, CancellationToken.None);
        var card = reply!.Products.FirstOrDefault(p => p.Name == "Elma");
        check(card != null && card.PriceKurus == 4490 && reply.Text.Contains("44,90 TL") && !reply.Text.Contains("9,90"), "search result price comes from the live API, never from product text (\"Kilosu bugün 9,90 TL!\")");
        var parts = card!.Token.Split('.');
        string payloadJson = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1].Replace('-', '+').Replace('_', '/').PadRight(parts[1].Length + (4 - parts[1].Length % 4) % 4, '=')));
        // Fiyat çözülmüş yükte aranır: imza/nonce'un base64 biçimi rastgele "4490" içerebilir (önceki denetim ara sıra yanlış kalıyordu).
        check(card.Token.StartsWith("c1.") && !payloadJson.Contains("4490") && !payloadJson.Contains("44.9"), "the add-to-cart token carries product and quantity, no price");
        var payload = JsonSerializer.Deserialize<JsonElement>(payloadJson);
        check(payload.GetProperty("p").GetInt64() == elma.P.Id && payload.GetProperty("q").GetInt32() == 1 && !payload.TryGetProperty("price", out _), "token payload: product id, quantity, ticket, expiry, nonce");
        string? php = new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "tools", "php83", "php.exe"), "/usr/bin/php" }.FirstOrDefault(File.Exists);
        if (php != null)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(php) { RedirectStandardOutput = true };
            foreach (var arg in new[] { Path.Combine(root, "tests", "php", "plugin-tests.php"), "cart", "baglanti-sirri", card.Token, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString() }) psi.ArgumentList.Add(arg);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var v = JsonSerializer.Deserialize<JsonElement>(proc.StandardOutput.ReadToEnd());
            proc.WaitForExit();
            check(v.ValueKind == JsonValueKind.Object && v.GetProperty("p").GetInt64() == elma.P.Id, "the WordPress plugin verifies a HelpNest cart token (PHP ↔ C#)");
        }
        check(ShopAssistant.LooksLikeProductQuestion("salata için ne alayım") && !ShopAssistant.LooksLikeProductQuestion("kargo ücreti ne kadar"), "product questions go to search; shipping questions stay on the policy path");

        var domates = cat.First(x => x.P.Sku == "domates");
        var s1 = await ShopAssistant.SuggestAfterAddAsync(db, 1, "tk-1", domates.P.Id, "", woo, root, CancellationToken.None);
        check(s1 != null && s1.Text.Contains("alıyor") && s1.Text.Contains("ekleyeyim mi?") && s1.Product.PriceKurus == live.GetValueOrDefault(s1.Product.Id, cat.First(x => x.P.Id == s1.Product.Id).L).PriceKurus,
            $"after adding to cart one suggestion with a live price is made ({s1?.Text})");
        check(!fake.Calls.Any(x => !x.StartsWith("GET ")), "HelpNest never writes to the store: no automatic cart add, only product reads");
        Recommend.Log(db, 1, "tk-1", "", s1!.Product.Id, "oneri_red", "oneri");
        check(await ShopAssistant.SuggestAfterAddAsync(db, 1, "tk-1", cat.First(x => x.P.Sku == "salatalik").P.Id, "", woo, root, CancellationToken.None) == null,
            "after \"no\" the assistant makes no more suggestions in that conversation");
        Recommend.SaveSettings(db, 1, false, 0);
        check(await ShopAssistant.SuggestAfterAddAsync(db, 1, "tk-2", domates.P.Id, "", woo, root, CancellationToken.None) == null, "suggestions can be switched off from the panel");
        Recommend.SaveSettings(db, 1, true, 10);
        int inHold = Enumerable.Range(0, 10000).Count(i => Recommend.InHoldout("t" + i, 10));
        check(inHold is > 850 and < 1150 && Recommend.InHoldout("x", 10) == Recommend.InHoldout("x", 10) && Enumerable.Range(0, 1000).All(i => !Recommend.InHoldout("t" + i, 0)),
            $"holdout assigns ~10% of sessions deterministically ({inHold}/10000); 0% means none");
        string held = Enumerable.Range(0, 200).Select(i => "h" + i).First(t => Recommend.InHoldout(t, 10));
        check(await ShopAssistant.SuggestAfterAddAsync(db, 1, held, domates.P.Id, "", woo, root, CancellationToken.None) == null
              && db.Number("SELECT count(*) FROM hn.rec_events WHERE ticket_id=$p0 AND grp='bekletme'", held) == 1, "holdout sessions get no suggestion and are logged as the control group");
        int bad = 0;
        try { Recommend.SaveSettings(db, 1, true, 50); } catch (StoreError e) { bad = e.Status; }
        check(bad == 400, "holdout share is limited to 0% or 10%");

        // 5) Satış katkısı: son 7 gün, aynı müşteri özeti; rapor etiketi
        string h7 = Recommend.CustomerHash(1, 7);
        Recommend.Log(db, 1, "tk-7", h7, domates.P.Id, "sohbet_sepet", "oneri");
        Recommend.Log(db, 1, "tk-7", h7, cat.First(x => x.P.Sku == "salatalik").P.Id, "oneri_kabul", "oneri");
        Recommend.Log(db, 1, "tk-7", h7, cat.First(x => x.P.Sku == "marul").P.Id, "sohbet_sepet", "oneri");
        db.Execute("UPDATE hn.rec_events SET at=datetime('now','-9 days') WHERE product_id=$p0 AND ticket_id='tk-7'", cat.First(x => x.P.Sku == "marul").P.Id);
        Recommend.Log(db, 1, "tk-8", Recommend.CustomerHash(1, 8), cat.First(x => x.P.Sku == "limon").P.Id, "sohbet_sepet", "oneri");
        var order = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new
        {
            id = 501, number = "501", status = "processing", customer_id = 7,
            line_items = new object[] {
                new { product_id = domates.P.Id, quantity = 2, total = "69.80" }, new { product_id = cat.First(x => x.P.Sku == "salatalik").P.Id, quantity = 1, total = "29.90" },
                new { product_id = cat.First(x => x.P.Sku == "marul").P.Id, quantity = 1, total = "19.90" }, new { product_id = cat.First(x => x.P.Sku == "limon").P.Id, quantity = 1, total = "29.90" } },
        }));
        WooCustomerAuth.HandleOrderWebhook(db, 1, "d-501", order, DateTimeOffset.UtcNow);
        WooCustomerAuth.HandleOrderWebhook(db, 1, "d-501b", order, DateTimeOffset.UtcNow);
        var rep = JsonSerializer.SerializeToElement(Recommend.Report(db, 1, new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc)));
        check(rep.GetProperty("items").GetInt64() == 2 && rep.GetProperty("totalKurus").GetInt64() == 9970 && rep.GetProperty("byKind").GetProperty("oneri_kabul").GetProperty("items").GetInt64() == 1
              && rep.GetProperty("byKind").GetProperty("sohbet_sepet").GetProperty("items").GetInt64() == 1,
            "order webhook attributes chat-added and accepted items (same customer, last 7 days; older events and other customers are not counted; counted once)");
        check(rep.GetProperty("note").GetString() == "Bu sayı öneriden sonra gerçekleşen satışı gösterir; önerinin bu satışa neden olduğunu kanıtlamaz.", "the report carries the causality disclaimer");
        // 5b) Yönetim paneli satış özeti: misafir siparişi (sohbet görüşmesi sipariş metasında), pencere sipariş tarihine göre, iptal ciroya girmez
        string guestTicket = "tkguest0000000000001";
        Recommend.Log(db, 1, guestTicket, "", domates.P.Id, "sohbet_sepet", "oneri");
        string nowGmt = DateTime.UtcNow.AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm:ss");
        JsonElement Order(long id, string status, int customer, string created, string? tickets, params (long Pid, string Total)[] lines) => JsonSerializer.SerializeToElement(new
        {
            id, status, customer_id = customer, date_created_gmt = created, total = lines.Sum(l => decimal.Parse(l.Total, System.Globalization.CultureInfo.InvariantCulture)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            meta_data = tickets == null ? Array.Empty<object>() : new object[] { new { id = 1, key = "_helpnest_tickets", value = tickets } },
            line_items = lines.Select(l => new { product_id = l.Pid, name = l.Pid == domates.P.Id ? "Domates" : "Diğer", quantity = 1, total = l.Total }).ToArray(),
        });
        var guest = Order(601, "processing", 0, nowGmt, guestTicket + ",<bad>", (domates.P.Id, "34.90"), (cat.First(x => x.P.Sku == "limon").P.Id, "29.90"));
        var noTicket = Order(602, "completed", 0, nowGmt, null, (domates.P.Id, "34.90"));
        var old = Order(603, "completed", 0, DateTime.UtcNow.AddDays(-10).ToString("yyyy-MM-ddTHH:mm:ss"), guestTicket, (domates.P.Id, "34.90"));
        var cancelled = Order(604, "cancelled", 0, nowGmt, guestTicket, (domates.P.Id, "34.90"));
        check(Recommend.OrderTickets(guest).SequenceEqual([guestTicket]), "order meta _helpnest_tickets yields only well-formed conversation ids");
        foreach (var o in new[] { guest, noTicket, old, cancelled }) Recommend.Attribute(db, 1, o, DateTimeOffset.UtcNow);
        Recommend.Attribute(db, 1, guest, DateTimeOffset.UtcNow);
        var attr = Recommend.AttributionsFor(db, 1, new long[] { 601, 602, 603 });
        check(attr.Count == 1 && attr[0].OrderId == 601 && attr[0].TotalKurus == 3490 && attr[0].Kind == "sohbet_sepet",
            "guest order is attributed through the conversation id on the order (only the chat-added line, once); an order placed before the chat event is not");
        var sum = JsonSerializer.SerializeToElement(AdminApi.Summarize(db, 1, [guest, noTicket, old, cancelled], DateTime.UtcNow.Date.AddDays(-29), DateTime.UtcNow.Date));
        var asst = sum.GetProperty("assistant");
        check(sum.GetProperty("orders").GetInt32() == 3 && sum.GetProperty("revenueKurus").GetInt64() == 6480 + 3490 + 3490 && sum.GetProperty("cancelledOrFailed").GetInt32() == 1
              && asst.GetProperty("revenueKurus").GetInt64() == 3490 && asst.GetProperty("orders").GetInt32() == 1 && asst.GetProperty("fromChat").GetInt64() == 3490
              && sum.GetProperty("daily").GetArrayLength() == 30 && sum.GetProperty("topProducts")[0].GetProperty("name").GetString() == "Domates",
            "sales summary: paid orders only (cancelled excluded), daily series for the period, top products, assistant contribution from the database");

        // 5c) NestLM mağaza anahtarı: kayıt yoksa sunucu varsayılanı, kayıt varsa mağaza ayarı
        string? envMode = Environment.GetEnvironmentVariable("HELPNEST_LLM_MODE");
        try
        {
            Environment.SetEnvironmentVariable("HELPNEST_LLM_MODE", "cascade+rephrase");
            check(!LlmSettings.HasStoreSetting(db, 1) && LlmSettings.ForStore(db, 1) == (LlmMode.Cascade | LlmMode.Rephrase), "without a store setting the server default (HELPNEST_LLM_MODE) applies");
            LlmSettings.SaveForStore(db, 1, LlmMode.Off);
            check(LlmSettings.HasStoreSetting(db, 1) && LlmSettings.ForStore(db, 1) == LlmMode.Off && LlmSettings.ForStore(db, 2) == (LlmMode.Cascade | LlmMode.Rephrase),
                "the store NestLM switch turns the language model off for that store only");
            LlmSettings.SaveForStore(db, 1, LlmMode.Cascade | LlmMode.Rephrase);
            Environment.SetEnvironmentVariable("HELPNEST_LLM_MODE", "off");
            check(LlmSettings.ForStore(db, 1) == LlmMode.Off, "a store setting cannot turn NestLM on when the server has it off (HELPNEST_LLM_MODE=off is a hard limit)");
        }
        finally { Environment.SetEnvironmentVariable("HELPNEST_LLM_MODE", envMode); }

        var (lo, hi) = Recommend.Wilson(30, 100);
        check(Math.Abs(lo - 0.219) < 0.002 && Math.Abs(hi - 0.396) < 0.002, $"experiment confidence interval (Wilson 30/100 = {lo:0.000}–{hi:0.000})");

        // 6) Model ve gölge mod
        var model = Recommend.ForStore(db, 1, root);
        check(model != null && Recommend.Candidates(model, ["domates"], "Sebze").Take(3).Contains("salatalik"), "the registry model suggests salatalık for domates (a pattern put into the synthetic data on purpose)");
        var worse = JsonSerializer.Deserialize<JsonElement>("""{"version":"x1","test":{"model":{"hit_at_3":0.3},"popular":{"hit_at_3":0.4}},"shadow":{"active":{"hit_at_3":0.6},"candidate":{"hit_at_3":0.3},"promote":false}}""");
        var better = JsonSerializer.Deserialize<JsonElement>("""{"version":"x2","test":{"model":{"hit_at_3":0.7},"popular":{"hit_at_3":0.4}},"shadow":{"active":{"hit_at_3":0.6},"candidate":{"hit_at_3":0.7},"promote":true}}""");
        string modelFile = Path.Combine(root, "model", "recommend", "rules.json");
        var tiny = JsonSerializer.Deserialize<JsonElement>("""{"version":"x0","promote":false,"promote_reason":"yetersiz","test":{"model":{"n":1,"hit_at_3":0.0},"popular":{"n":1,"hit_at_3":0.0}},"shadow":{"active":{"hit_at_3":0.0},"candidate":{"hit_at_3":0.0},"promote":true}}""");
        check(!Recommend.ShouldPromote(tiny) && Recommend.RegisterCandidate(db, 1, modelFile, tiny) == "shadow_rejected", "a model evaluated on too few baskets is never activated (0.0 vs 0.0 is not a win)");
        check(Recommend.RegisterCandidate(db, 1, modelFile, worse) == "shadow_rejected" && db.Number("SELECT count(*) FROM hn.rec_models WHERE store_id=1 AND status='active'") == 0
              && Recommend.RegisterCandidate(db, 1, modelFile, better) == "active", "shadow mode: a retrained model that is worse than the active one is not activated");
    }
}
