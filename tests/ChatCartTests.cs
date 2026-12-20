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
    }
}
