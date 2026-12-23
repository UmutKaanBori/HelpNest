using System.Net;
using System.Text;
using System.Text.Json;
using HelpNestApp;

/// <summary>Sohbetten sipariş: ilk kez alışveriş eden müşteri, sepetten çıkarma, vazgeçme, miktar/fiyat ayrımı, adres adımı ve temsilci isteği (sahte WooCommerce ile uçtan uca).</summary>
static class ChatCartTests
{
    sealed class Shop : HttpMessageHandler
    {
        public readonly List<JsonElement> Orders = [];
        /// <summary>Hiç alışveriş etmemiş müşteri: WooCommerce bütün adres alanlarını boş döndürür.</summary>
        public string Customer = """{"id":7,"email":"ali@example.com","billing":{"first_name":"","address_1":"","email":"","phone":""},"shipping":{"first_name":"","address_1":""}}""";
        const string Products = """
            [{"id":1,"name":"Domates (kg)","price":"24.90","stock_status":"instock","stock_quantity":500},{"id":2,"name":"Muz (kg)","price":"79.90","stock_status":"instock","stock_quantity":500},
             {"id":3,"name":"Elma (kg)","price":"44.90","stock_status":"instock","stock_quantity":500},{"id":4,"name":"Çilek (250 g)","price":"89.90","stock_status":"instock","stock_quantity":500},
             {"id":5,"name":"Patates (kg)","price":"19.90","stock_status":"instock","stock_quantity":500}]
            """;
        const string Order = """{"id":900,"number":"900","status":"processing","total":"74.80","currency":"TRY","customer_id":7,"date_created_gmt":"2026-12-20T09:00:00"}""";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            static HttpResponseMessage J(string s, HttpStatusCode c = HttpStatusCode.OK) => new(c) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
            string path = r.RequestUri!.AbsolutePath;
            if (path.EndsWith("/products")) return J(Products);
            if (path.EndsWith("/customers/7")) return J(Customer);
            if (r.Method == HttpMethod.Post && path.EndsWith("/orders"))
            {
                var body = JsonSerializer.Deserialize<JsonElement>(await r.Content!.ReadAsStringAsync(ct));
                // Gerçek WooCommerce gibi: boş e-posta geçersizdir.
                if (body.GetProperty("billing").TryGetProperty("email", out var e) && e.GetString() == "") return J("""{"code":"rest_invalid_param"}""", HttpStatusCode.BadRequest);
                Orders.Add(body);
                return J(Order, HttpStatusCode.Created);
            }
            return path.EndsWith("/orders/900") ? J(Order) : J("{}", HttpStatusCode.NotFound);
        }
    }

    sealed class NoLlm : ILLMProvider
    {
        public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken ct) => Task.FromResult<LlmReply?>(null);
        public async IAsyncEnumerable<string> StreamAsync(string system, string user, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { await Task.CompletedTask; yield break; }
    }

    /// <summary>NestLM her mesajı iptal sanıyor: kapanmış sepetin özeti dolaylı mesajı iptale çevirmemeli.</summary>
    sealed class CancelLlm : ILLMProvider
    {
        public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken ct) =>
            Task.FromResult<LlmReply?>(new LlmReply("", new LlmToolCall("route_message", JsonSerializer.SerializeToElement(new { action = "cancel_order" }))));
        public async IAsyncEnumerable<string> StreamAsync(string system, string user, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { await Task.CompletedTask; yield break; }
    }

    /// <summary>NestLM dolaylı ürün şikâyetini iade olarak sınıflandırıyor.</summary>
    sealed class ReturnLlm : ILLMProvider
    {
        public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken ct) =>
            Task.FromResult<LlmReply?>(new LlmReply("", new LlmToolCall("route_message", JsonSerializer.SerializeToElement(new { action = "return" }))));
        public async IAsyncEnumerable<string> StreamAsync(string system, string user, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { await Task.CompletedTask; yield break; }
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, ".test-runs", "chatcart-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        StoreDb Open() => new(Path.Combine(dir, "store.db"), Path.Combine(dir, "hn.db"));
        using var db = Open();
        db.Execute("CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT); INSERT INTO hn.stores VALUES(1,10,'HN-AAAA-BBBB-CCCC','Manavınız'); CREATE TABLE hn.tickets(id TEXT PRIMARY KEY, store_id INTEGER, state TEXT)");
        db.Initialize();
        var shop = new Shop();
        WooCommerceConnector.ResetBreakers();
        ShopAssistant.ForgetCatalog(1);
        var woo = new WooCommerceConnector("https://chatcart.test", "ck_t:cs_t", new HttpClient(shop));
        var agent = new ConversationAgent(Open, new NoLlm());
        int n = 0;
        // Her konuşma yeni bir görüşmedir; son cevap döner.
        async Task<(string Answer, bool Escalate)> Talk(params string[] messages)
        {
            string ticket = "tk-cart-" + ++n;
            (string, bool) last = ("", false);
            foreach (var m in messages)
            {
                var t = await agent.HandleWooCommerceAsync(db, 1, ticket, 7, m, woo, root, "Manavınız", CancellationToken.None);
                last = (t.Answer ?? "", t.Escalate);
            }
            return last;
        }

        // 1) İlk sipariş: kayıtlı adres ve fatura e-postası yok
        const string address = "Moda Mah. Test Sok. No 5 Kadıköy";
        var first = await Talk("1 kilo domates istiyorum", "yok", address, "evet");
        check(first.Answer.Contains("#900") && shop.Orders.Count == 1 && shop.Orders[0].GetProperty("billing").GetProperty("email").GetString() == "ali@example.com"
              && shop.Orders[0].GetProperty("shipping").GetProperty("address_1").GetString() == address,
            $"a first-time customer without a billing address can order in chat; the account e-mail is used ({first.Answer})");
        shop.Customer = """{"id":7,"email":"","billing":{"address_1":"","email":""},"shipping":{"address_1":""}}""";
        var noMail = await Talk("1 kilo domates istiyorum", "yok", address, "evet");
        check(noMail.Answer.Contains("#900") && !shop.Orders[^1].GetProperty("billing").TryGetProperty("email", out _), "an empty e-mail is never sent to WooCommerce");

        // 2) Sepetten çıkarma ve vazgeçme
        var removed = await Talk("2 kilo muz ve 1 kilo elma", "muzu çıkar");
        check(removed.Answer.Contains("1 kg Elma") && !removed.Answer.Contains("Muz"), $"\"muzu çıkar\" removes the product ({removed.Answer.Replace("\n", " / ")})");
        check((await Talk("3 kilo muz", "1 kilo muzu çıkar")).Answer.Contains("2 kg Muz"), "\"1 kilo muzu çıkar\" lowers the quantity");
        check((await Talk("3 kilo muz", "muzu çıkar")).Answer.Contains("ürün kalmadı"), "removing the last product empties the cart");
        var swap = await Talk("3 kilo muz", "muzu çıkar 2 kilo elma ekle");
        check(swap.Answer.Contains("2 kg Elma") && !swap.Answer.Contains("Muz"), $"remove and add work in one message ({swap.Answer.Replace("\n", " / ")})");
        var soft = await Talk("2 kilo çilek ve 1 kilo elma", "çileği sil");
        check(soft.Answer.Contains("Elma") && !soft.Answer.Contains("Çilek"), "softened product names (çileği) are recognised");
        var gaveUp = await Talk("1 kilo muz", "vazgeçtim");
        check(gaveUp.Answer.Contains("vazgeçtiniz") && !gaveUp.Answer.Contains("adres"), "\"vazgeçtim\" cancels an open cart instead of asking for an address");

        var other = await Talk("1 kilo muz", "elma istemiyorum", "sepetim");
        check(other.Answer.Contains("1 kg Muz"), $"refusing a product that is not in the cart keeps the cart ({other.Answer.Replace("\n", " / ")})");
        int before = shop.Orders.Count;
        await Talk("1 kilo muz", "yok", address, "muz çürük çıktı", "evet");
        check(shop.Orders.Count == before, "an \"evet\" after switching to a return never places the waiting order");

        // 2b) Birden fazla ürün farklı yazımlarla (bitişik birim, üleştirme, birimsiz sayı)
        foreach (var (m, want) in new[] {
            ("2kg muz 3kg elma", new[] { "2 kg Muz", "3 kg Elma" }), ("2şer kilo muz ve elma", new[] { "2 kg Muz", "2 kg Elma" }),
            ("ikişer kilo domates ve patates", new[] { "2 kg Domates", "2 kg Patates" }), ("1 elma 1 muz", new[] { "1 kg Elma", "1 kg Muz" }),
            ("1 kilo domates, 2 kilo patates ve 3 kilo muz", new[] { "1 kg Domates", "2 kg Patates", "3 kg Muz" }) })
        {
            var a = (await Talk(m)).Answer;
            check(want.All(a.Contains), $"several products in one message are all added (\"{m}\" → {a.Replace("\n", " / ")})");
        }
        check(KnowledgeRouting.IsShopping("1 elma 1 muz", ["Elma (kg)", "Muz (kg)"]) && KnowledgeRouting.IsShopping("elma ve muz alabilir miyim", ["Elma (kg)", "Muz (kg)"])
              && !KnowledgeRouting.IsShopping("elma kaç gün dayanır", ["Elma (kg)"]), "numbered or \"alabilir miyim\" product messages go to the cart, not to site pages");

        // 2c) Mağaza sepeti eşitlemesi: değişen her ürün için hedef miktar (0 = çıkar); vazgeçince ve sipariş verilince mağaza sepeti boşalır
        WooCustomerAuth.RotateSecrets(db, 1);
        static List<(long P, int Q, bool S)> Sync(WooAgentTurn t) => (t.CartSyncTokens ?? []).Select(x =>
        {
            string b64 = x.Split('.')[1].Replace('-', '+').Replace('_', '/'); b64 += new string('=', (4 - b64.Length % 4) % 4);
            var j = JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(b64));
            return (j.GetProperty("p").GetInt64(), j.GetProperty("q").GetInt32(), j.TryGetProperty("s", out var s) && s.GetInt32() == 1);
        }).ToList();
        string tkSync = "tk-sync";
        async Task<WooAgentTurn> Say(string m) => await agent.HandleWooCommerceAsync(db, 1, tkSync, 7, m, woo, root, "Manavınız", CancellationToken.None);
        var s1 = Sync(await Say("2 kilo muz ve 1 kilo elma"));
        check(s1.Count == 2 && s1.All(x => x.S) && s1.Contains((2, 2, true)) && s1.Contains((3, 1, true)), "added products are sent to the store cart as target quantities");
        var s2 = Sync(await Say("muzu çıkar"));
        check(s2.Count == 1 && s2[0] == (2, 0, true), "a removed product is taken out of the store cart (quantity 0)");
        var s3 = Sync(await Say("3 kilo elma"));
        check(s3.Count == 1 && s3[0] == (3, 3, true), "a changed quantity is set, not added on top");
        var s4 = Sync(await Say("vazgeçtim"));
        check(s4.Count == 1 && s4[0] == (3, 0, true), "giving up empties the store cart too");
        tkSync = "tk-sync-2";
        await Say("1 kilo domates"); await Say("yok"); await Say(address);
        var s5 = Sync(await Say("evet"));
        check(s5.Count == 1 && s5[0] == (1, 0, true), "after the chat order is placed its products leave the store cart (no double payment)");

        // 2c-2) Mağazada eklenen ürünler sohbet sepetinde görünür (tarayıcı yalnızca ürün ve miktar gönderir)
        string tkStore = "tk-store-1";
        async Task<WooAgentTurn> Shop(string m, params (long Id, int Qty)[] cart) =>
            await agent.HandleWooCommerceAsync(db, 1, tkStore, 7, m, woo, root, "Manavınız", CancellationToken.None, cart.ToDictionary(x => x.Id, x => x.Qty));
        var c1 = await Shop("sepetimde ne var", (2, 2), (3, 1));
        check(c1.Answer.Contains("2 kg Muz") && c1.Answer.Contains("1 kg Elma") && Sync(c1).Count == 0, $"products added in the shop are seen in the chat cart ({c1.Answer.Replace("\n", " / ")})");
        var c2 = await Shop("muzu çıkar", (2, 2), (3, 1));
        check(Sync(c2) is [(2, 0, true)] && c2.Answer.Contains("1 kg Elma"), "a product added in the shop can be removed from the chat");
        var c3 = await Shop("1 kilo daha elma", (3, 1));
        check(c3.Answer.Contains("2 kg Elma") && Sync(c3) is [(3, 2, true)], "\"1 kilo daha\" adds on top of the current quantity");
        await Shop("yok", (3, 2)); await Shop(address, (3, 2));
        var c4 = await Shop("evet", (3, 2), (2, 1));
        check(!c4.Answer.Contains("Siparişiniz alındı") && c4.Answer.Contains("1 kg Muz") && c4.Answer.Contains("değişmiş"), $"a shop cart changed during confirmation takes the approval back ({c4.Answer.Replace("\n", " / ")})");
        var c5 = await Shop("sepetimde ne var");
        check(c5.Answer.Contains("boş"), $"a cart emptied in the shop is empty in the chat too ({c5.Answer})");
        tkStore = "tk-store-2";
        var c6 = await Shop("2 kilo domates", (2, 1));
        check(c6.Answer.Contains("1 kg Muz") && c6.Answer.Contains("2 kg Domates") && Sync(c6) is [(1, 2, true)], "a new chat cart keeps what is already in the shop cart and sends only the difference");
        tkStore = "tk-store-3";
        check((await Shop("sepeti onaylıyorum", (2, 1), (999, 3))).Answer.Contains("eslimat adres") && Sync(await Shop("vazgeçtim", (2, 1), (999, 3))) is [(2, 0, true)],
            "the shop cart can be ordered from the chat; unknown products in the shop cart are left alone");
        check(WooChatCart.UsesStoreCart("sepet bos mu") && WooChatCart.UsesStoreCart("siparisi tamamla") && WooChatCart.UsesStoreCart("muzu cikar")
              && !WooChatCart.UsesStoreCart("sepet kac tl olursa kargo bedava") && !WooChatCart.UsesStoreCart("iade nasil yapilir"), "only cart messages take over the shop cart");

        // 2d) Süresi dolan müşteri bağı sayfa yenilenince taze anahtarla yenilenir; başka müşteriye bağlı görüşme devralınamaz
        var t0 = DateTimeOffset.UtcNow;
        WooCustomerAuth.Bind(db, 1, "tk-bind", 7, "h7", t0.AddHours(-3));
        check(WooCustomerAuth.BoundCustomer(db, 1, "tk-bind", t0) == null, "a customer binding expires after its lifetime");
        check(WooCustomerAuth.Rebind(db, 1, "tk-bind", 7, "h7", t0) && WooCustomerAuth.BoundCustomer(db, 1, "tk-bind", t0) == 7, "the same customer's fresh key renews the conversation binding");
        check(!WooCustomerAuth.Rebind(db, 1, "tk-bind", 8, "h8", t0) && WooCustomerAuth.BoundCustomer(db, 1, "tk-bind", t0) == 7, "another customer cannot take over a bound conversation");
        check(WooCustomerAuth.Rebind(db, 1, "tk-guest", 7, "h7", t0) && WooCustomerAuth.BoundCustomer(db, 1, "tk-guest", t0) == 7, "a guest conversation is bound after the customer logs in");

        // 2e) NestLM'in iptal kararı, mesajda iptal/vazgeçme yoksa uygulanmaz ("paketim hâlâ ortada yok" sipariş durumudur);
        // ürün adı geçen çok kelimeli dolaylı şikâyetler ("elmalar taş gibi çıkmış") de NestLM'e gider ve iade formunu açar.
        var prevMode = Environment.GetEnvironmentVariable("HELPNEST_LLM_MODE");
        Environment.SetEnvironmentVariable("HELPNEST_LLM_MODE", "cascade");
        try
        {
            var llmAgent = new ConversationAgent(Open, new CancelLlm());
            await llmAgent.HandleWooCommerceAsync(db, 1, "tk-nestlm", 7, "1 kilo muz", woo, root, "Manavınız", CancellationToken.None);
            await llmAgent.HandleWooCommerceAsync(db, 1, "tk-nestlm", 7, "vazgeçtim", woo, root, "Manavınız", CancellationToken.None);
            var lost = await llmAgent.HandleWooCommerceAsync(db, 1, "tk-nestlm", 7, "paketim hâlâ ortada yok", woo, root, "Manavınız", CancellationToken.None);
            check(!(lost.Answer ?? "").Contains("iptal etmek") && lost.Tool != "intent:cancel_order",
                $"an indirect \"where is my package\" never becomes a cancellation, even after an earlier \"vazgeçtim\" ({lost.Answer} / {lost.Tool})");

            var retAgent = new ConversationAgent(Open, new ReturnLlm());
            var indirect = await retAgent.HandleWooCommerceAsync(db, 1, "tk-nestlm-ret", 7, "elmalar taş gibi çıkmış", woo, root, "Manavınız", CancellationToken.None);
            check(indirect.Tool == "intent:create_return",
                $"a multi-word indirect complaint mentioning a product reaches NestLM and opens return ({indirect.Tool})");
        }
        finally { Environment.SetEnvironmentVariable("HELPNEST_LLM_MODE", prevMode); }

        // 3) Fiyat ve şikâyet sipariş değildir; miktar sessizce değişmez
        foreach (var m in new[] { "domates 24,90 değil miydi", "çilekler küflü çıktı paramı geri istiyorum", "elma için para iadesi istiyorum" })
            check(!(await Talk(m)).Answer.Contains("Sepetiniz"), $"a price question or complaint never opens a cart (\"{m}\")");
        var half = await Talk("yarım kilo domates");
        check(half.Answer.Contains("1 kg Domates") && half.Answer.Contains("yuvarladım"), $"a half kilo is rounded up and the customer is told ({half.Answer.Replace("\n", " / ")})");
        var many = await Talk("100 kilo elma");
        check(many.Answer.Contains("50 kg Elma") && many.Answer.Contains("en çok 50"), $"the chat quantity limit is stated, not applied silently ({many.Answer.Replace("\n", " / ")})");
        var grams = await Talk("500 gram çilek");
        var plain = await Talk("2 kilo domates");
        check(grams.Answer.Contains("2 250 g Çilek") && plain.Answer.Contains("2 kg Domates") && !plain.Answer.Contains("yuvarladım") && !grams.Answer.Contains("yuvarladım"),
            $"grams become the right number of packs; exact quantities carry no rounding note ({grams.Answer.Replace("\n", " / ")})");

        // 4) Adres adımı
        var notAddress = await Talk("1 kilo muz", "yok", "1 kilo patates");
        check(notAddress.Answer.Contains("1 kg Patates") && !notAddress.Answer.Contains("Teslimat adresi"), "a product written at the address step is added, not saved as the address");
        check((await Talk("1 kilo muz", "yok", "evet")).Answer.Contains("teslimat adresinizi"), "\"evet\" at the address step asks for the address again");
        check((await Talk("1 kilo muz", "yok", "Ankara polatlı")).Answer.Contains("Teslimat adresi: Ankara polatlı"), "a short asked-for address is still accepted");

        // 5) Temsilci isteği
        foreach (var m in new[] { "gerçek biriyle konuşmak istiyorum", "müdürünüzle görüşmek istiyorum", "beni bir insana bağlayın", "yetkili biriyle görüşebilir miyim", "temsilci" })
            check(ConversationAgent.WantsHuman(IntentRouter.Fold(m)), $"asking for a person is recognised (\"{m}\")");
        foreach (var m in new[] { "insanlar ne diyor", "biri muz biri elma olsun", "kuryeyle konuşabilir miyim", "siparişime nasıl ulaşırım" })
            check(!ConversationAgent.WantsHuman(IntentRouter.Fold(m)), $"other sentences are not a handoff request (\"{m}\")");
        var handoff = await Talk("1 kilo muz", "temsilciye bağlan", "evet");
        check(handoff.Escalate, $"confirming the handoff with an open cart hands over at once ({handoff.Answer})");

        // 6) Yönlendirme
        check(KnowledgeRouting.Tidy("kargo ucreti nekadr") == "kargo ucreti ne kadar" && KnowledgeRouting.Tidy("indirim kodu varmı") == "indirim kodu var mı"
              && KnowledgeRouting.Tidy("ürünleriniz tazemi") == "ürünleriniz taze mi" && KnowledgeRouting.Tidy("varmıştım") == "varmıştım", "common typos of question words are tidied, other words stay");
        check(KnowledgeRouting.IsCare("domatesi dolaba koyayım mı") && KnowledgeRouting.IsCare("mercimek çorbası nasıl yapılır") && KnowledgeRouting.IsCare("çorba kaç gün dayanır")
              && !KnowledgeRouting.IsCare("iade nasıl yapılır") && !KnowledgeRouting.IsCare("kart bilgilerimi saklıyor musunuz") && !KnowledgeRouting.IsCare("domates kaç para"), "storage and cooking questions are told apart from shop rules");
        string[] names = ["Domates (kg)", "Muz (kg)"];
        check(KnowledgeRouting.WantsProducts("50 tl altı meyve var mı", names) && !KnowledgeRouting.WantsProducts("200 liralık alsam kargo öder miyim", names), "a price limit is a product search; a shipping question is not");
        var cheapest = await ShopAssistant.SearchAsync(db, 1, "tk-cheap", "en ucuz ürün hangisi", woo, root, CancellationToken.None);
        check(cheapest is { Products.Count: > 0 } && cheapest.Products[0].Name.StartsWith("Patates"), $"\"en ucuz ürün hangisi\" lists the cheapest product first ({cheapest?.Text.Replace("\n", " / ")})");

        // 7) Tıkanmama ve adres/onay akışı
        var otherAddr = await Talk("başka adrese gelsin");
        check(otherAddr.Answer.Contains("Yeni teslimat adresinizi") && !otherAddr.Answer.Contains("temsilci"), $"\"başka adrese gelsin\" opens address update, not handoff ({otherAddr.Answer})");
        var wrongDel = await Talk("siparişim yanlış adrese gitmiş");
        check(wrongDel.Answer.Contains("temsilci"), $"past-tense wrong delivery still offers handoff ({wrongDel.Answer})");
        var escapeAddr = await Talk("adresimi değiştirmek istiyorum", "kargo ücreti ne kadar?");
        check(!escapeAddr.Answer.Contains("Yeni teslimat adresinizi"), $"asking a question escapes address draft without deadlock ({escapeAddr.Answer})");
        var rejectAddr = await Talk("adresimi değiştirmek istiyorum", "Atatürk Cad No 15 Çankaya Ankara", "hayır");
        check(rejectAddr.Answer.Contains("iptal"), $"\"hayır\" cancels pending address confirmation ({rejectAddr.Answer})");
        // Kayıtlı adresi olan müşteri sipariş onayında adres değiştirirse sepet korunur ve yeni adrese sipariş verilir.
        shop.Customer = """{"id":7,"email":"ali@example.com","billing":{"first_name":"Ali","address_1":"Eski Mahalle No 1","email":"ali@example.com","phone":""},"shipping":{"first_name":"Ali","address_1":"Eski Mahalle No 1"}}""";
        var keepCart = await Talk("2 kilo muz", "yok", "adresimi değiştirebilir miyim?", "Atatürk Bulvarı No 12 Çankaya Ankara", "evet");
        check(keepCart.Answer.Contains("Siparişiniz alındı") && shop.Orders[^1].GetProperty("shipping").GetProperty("address_1").GetString() == "Atatürk Bulvarı No 12 Çankaya Ankara",
            $"changing address during checkout preserves cart and uses new address ({keepCart.Answer})");
    }
}
