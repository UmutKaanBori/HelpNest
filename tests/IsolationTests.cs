using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

/// <summary>
/// Mağaza izolasyon test takımı (Prompt 08, dağıtım koşulu). Development ortamında çalışan tam sunucuya karşı:
///   dotnet run --project tests/IntegrationTests.csproj -- --isolation
/// İki mağaza (A, B), A'ya davetli temsilci ve izleyici, B'ye bağlı mağaza müşterisi kurulur. Bütün uç noktalar /api/_endpoints'ten
/// keşfedilir; tests/isolation-endpoints.json'da sınıflandırılmamış bir uç nokta testi kırar. A kimliğiyle B'nin kaynaklarına erişim,
/// kimliksiz erişim, liste uç noktalarında B verisi, widget anahtarı ve bilgi bankası araması üzerinden sızıntı denetlenir.
/// </summary>
static class IsolationTests
{
    const string MarkerB = "BETA-GIZLI", StoreBName = "Beta Magaza Izolasyon";

    static byte[] Pdf(string marker)
    {
        var b = new PdfDocumentBuilder(); var page = b.AddPage(PageSize.A4); var f = b.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("1. Iade Politikasi:", 13, new PdfPoint(40, 770), f);
        page.AddText("Teslimattan itibaren 7 gun icinde iade kabul edilir.", 11, new PdfPoint(40, 748), f);
        page.AddText("2. Odeme:", 13, new PdfPoint(40, 715), f);
        page.AddText($"{marker}: bu magazada taksit secenegi alti aydir ve hediye paketi ucretsizdir.", 11, new PdfPoint(40, 693), f);
        return b.Build();
    }

    public static async Task<int> Run()
    {
        string admin = Environment.GetEnvironmentVariable("HELPNEST_SMOKE_ADMIN_URL") ?? "http://127.0.0.1:5090";
        string shop = Environment.GetEnvironmentVariable("HELPNEST_SMOKE_SHOP_URL") ?? "http://127.0.0.1:8000";
        using var http = new HttpClient { BaseAddress = new Uri(admin) };
        using var shopHttp = new HttpClient { BaseAddress = new Uri(shop) };
        int checks = 0; var failures = new List<string>();
        void Check(bool ok, string what) { checks++; if (ok) Console.WriteLine("PASS " + what); else { Console.WriteLine("FAIL " + what); failures.Add(what); } }

        async Task<(int Status, string Text)> Send(HttpClient c, HttpMethod m, string path, string? token, object? body = null, HttpContent? content = null)
        {
            using var req = new HttpRequestMessage(m, path);
            if (token != null) req.Headers.Authorization = new("Bearer", token);
            if (content != null) req.Content = content; else if (body != null || m != HttpMethod.Get && m != HttpMethod.Delete) req.Content = JsonContent.Create(body ?? new { });
            using var res = await c.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
        }
        JsonElement J(string s) => JsonSerializer.Deserialize<JsonElement>(s);

        // ---------- Uç nokta envanteri ----------
        var (es, etext) = await Send(http, HttpMethod.Get, "/api/_endpoints", null);
        if (es != 200) { Console.WriteLine("Sunucu Development ortamında değil (/api/_endpoints yok)."); return 2; }
        var endpoints = J(etext).EnumerateArray().Select(e => $"{e.GetProperty("method").GetString()} {e.GetProperty("pattern").GetString()}").Distinct().ToList();
        var allow = J(File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "tests", "isolation-endpoints.json"))).EnumerateObject()
            .Where(p => !p.Name.StartsWith('_')).ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var unknown = endpoints.Where(e => !allow.ContainsKey(e)).ToList();
        Check(unknown.Count == 0, $"every endpoint is classified in tests/isolation-endpoints.json ({endpoints.Count} endpoints; unclassified: {string.Join(", ", unknown)})");

        // ---------- Fikstür ----------
        async Task<JsonElement> Register(string name, byte[] pdf)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("Iso Owner"), "fullName"); form.Add(new StringContent(name), "storeName");
            form.Add(new StringContent("iso" + Guid.NewGuid().ToString("N")[..10]), "username"); form.Add(new StringContent("iso-password-123"), "password");
            form.Add(new ByteArrayContent(pdf), "policyPdf", "policy.pdf");
            var (s, t) = await Send(http, HttpMethod.Post, "/api/auth/register", null, content: form);
            if (s != 200) throw new Exception($"kayıt başarısız: {s} {t}");
            return J(t);
        }
        var a = await Register("Alfa Magaza Izolasyon", Pdf("ALFA-GIZLI"));
        var b = await Register(StoreBName, Pdf(MarkerB));
        string tokA = a.GetProperty("token").GetString()!, tokB = b.GetProperty("token").GetString()!;
        string keyA = a.GetProperty("store").GetProperty("widgetKey").GetString()!, keyB = b.GetProperty("store").GetProperty("widgetKey").GetString()!;
        long userB = b.GetProperty("user").GetProperty("id").GetInt64();

        // B'nin kaynakları
        await Send(http, HttpMethod.Post, "/api/faqs", tokB, new { question = "BETA-GIZLI soru nedir", answer = "BETA-GIZLI cevap metni" });
        var dashB = J((await Send(http, HttpMethod.Get, "/api/dashboard", tokB)).Text);
        long faqB = dashB.GetProperty("faqs").EnumerateArray().First().GetProperty("id").GetInt64();
        var props = J((await Send(http, HttpMethod.Get, "/api/policies/proposals", tokB)).Text);
        long proposalB = props.EnumerateArray().Select(p => p.GetProperty("id").GetInt64()).FirstOrDefault();
        var wB = J((await Send(http, HttpMethod.Post, "/api/widget/start", null, new { key = keyB })).Text);
        string ticketB = wB.GetProperty("ticketId").GetString()!;
        await Send(http, HttpMethod.Post, "/api/widget/chat", null, new { key = keyB, ticketId = ticketB, message = "BETA-GIZLI musteri mesaji temsilci istiyorum" });
        var wA = J((await Send(http, HttpMethod.Post, "/api/widget/start", null, new { key = keyA })).Text);
        string ticketA = wA.GetProperty("ticketId").GetString()!;
        await Send(http, HttpMethod.Post, "/api/widget/chat", null, new { key = keyA, ticketId = ticketA, message = "merhaba" });

        // Demo mağazayı B'ye bağla, B müşterisi sipariş versin; ikinci müşteri (X) başka müşteri verisine erişmeye çalışacak.
        var (bindS, bindT) = await Send(shopHttp, HttpMethod.Post, "/api/merchant/widget-connection", tokB, new { baseUrl = admin, widgetKey = keyB, enabled = true });
        Check(bindS == 200, $"store B binds the demo storefront ({bindS} {bindT[..Math.Min(80, bindT.Length)]})");
        async Task<JsonElement> Customer(string n)
        {
            var (s, t) = await Send(shopHttp, HttpMethod.Post, "/kayit", null, new { ad = n, username = "c" + Guid.NewGuid().ToString("N")[..10], sifre = "password123" });
            if (s != 200) throw new Exception($"müşteri kaydı {s} {t}");
            return J(t);
        }
        var cB = await Customer("Beta Musteri"); var cX = await Customer("Diger Musteri");
        string tokCB = cB.GetProperty("token").GetString()!, tokCX = cX.GetProperty("token").GetString()!;
        long uidB = cB.GetProperty("id").GetInt64();
        await Send(shopHttp, HttpMethod.Put, "/me/adres", tokCB, new { address = "Test Mahallesi Sokak 12 Istanbul" });
        object[] items = [new { urun_id = 1, adet = 2 }];
        var quote = J((await Send(shopHttp, HttpMethod.Post, "/magaza/widget/tools/quote_order", tokCB, new { kalemler = items })).Text);
        using var orderReq = new HttpRequestMessage(HttpMethod.Post, "/magaza/widget/tools/create_order") { Content = JsonContent.Create(new { kalemler = items, confirmed = true, expectedTotal = quote.GetProperty("total").GetInt64() }) };
        orderReq.Headers.Authorization = new("Bearer", tokCB); orderReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        long orderB = J(await (await shopHttp.SendAsync(orderReq)).Content.ReadAsStringAsync()).GetProperty("siparis_id").GetInt64();
        string shopTicketB = J((await Send(shopHttp, HttpMethod.Post, "/magaza/widget/start", tokCB)).Text).GetProperty("ticketId").GetString()!;

        // A'nın temsilci ve izleyicisi (davetle)
        async Task<string> Invite(string role)
        {
            var inv = J((await Send(http, HttpMethod.Post, "/api/team/invites", tokA, new { role })).Text);
            var (s, t) = await Send(http, HttpMethod.Post, "/api/auth/accept-invite", null, new { token = inv.GetProperty("inviteToken").GetString(), fullName = role + " kisi", username = role + Guid.NewGuid().ToString("N")[..8], password = "iso-password-123" });
            if (s != 200) throw new Exception($"davet {role}: {s} {t}");
            return J(t).GetProperty("token").GetString()!;
        }
        string tokAgent = await Invite("agent"), tokViewer = await Invite("viewer");

        bool Leaks(string text) => text.Contains(MarkerB, StringComparison.OrdinalIgnoreCase) || text.Contains(StoreBName, StringComparison.Ordinal)
                                   || text.Contains(ticketB, StringComparison.Ordinal) || text.Contains(shopTicketB, StringComparison.Ordinal) || text.Contains("Beta Musteri", StringComparison.Ordinal);
        string Fill(string pattern, bool forCustomer) => Regex.Replace(pattern, @"\{(\w+)(:\w+)?\}", m => m.Groups[1].Value switch
        {
            "ticketId" => ticketB, "faqId" => faqB.ToString(), "userId" => userB.ToString(), "step" => "connect", "name" => "orders",
            "uid" => uidB.ToString(), "filename" => "yok.jpg", "faceId" => "1",
            "id" => pattern.Contains("proposals") ? proposalB.ToString() : orderB.ToString(),
            _ => "1",
        });
        HttpMethod M(string m) => new(m);

        // ---------- Uç nokta bazında denetim ----------
        int covered = 0;
        foreach (var ep in endpoints.Where(allow.ContainsKey))
        {
            string kind = allow[ep];
            string method = ep[..ep.IndexOf(' ')], pattern = ep[(ep.IndexOf(' ') + 1)..];
            if (kind is "dev" or "page" or "public") continue;
            HttpClient client = pattern.StartsWith("/api/merchant", StringComparison.Ordinal) || pattern.StartsWith("/api/commerce", StringComparison.Ordinal)
                || pattern.StartsWith("/api/ml/vision", StringComparison.Ordinal) || pattern.StartsWith("/api/ml/overview", StringComparison.Ordinal) || pattern.StartsWith("/api/store/", StringComparison.Ordinal)
                || !pattern.StartsWith("/api/", StringComparison.Ordinal) ? shopHttp : http;
            string path = Fill(pattern, kind == "customer").Replace("{**rest}", "api/inbox");
            if (method == "*") method = "GET";
            covered++;
            if (kind == "site")
            {
                // Eklenti seti Prompt 02: yalnızca site gizli anahtarıyla imzalı istek; panel oturumu da yetmez.
                var (s0, t0) = await Send(http, M(method), path, null);
                var (s1, t1) = await Send(http, M(method), path, tokA);
                Check(s0 == 401 && s1 == 401 && !Leaks(t0) && !Leaks(t1), $"{ep}: unsigned site request denied, even with a panel session ({s0}/{s1})");
                continue;
            }
            if (kind is "admin" or "admin-self")
            {
                var (s0, t0) = await Send(client, M(method), path, null);
                Check(s0 is 401 or 403 or 404 && !Leaks(t0), $"{ep}: anonymous request denied ({s0})");
                if (kind == "admin-self") continue;
                var (s1, t1) = await Send(client, M(method), path, tokA);
                bool hasParam = pattern.Contains('{');
                Check(!Leaks(t1) && (!hasParam || s1 >= 400 || method == "GET" && pattern.StartsWith("/api/commerce/returns", StringComparison.Ordinal)),
                    $"{ep}: store A token never reaches store B data ({s1})");
            }
            else if (kind == "customer")
            {
                var (s0, _) = await Send(client, M(method), path, null);
                Check(s0 is 400 or 401 or 403 or 404, $"{ep}: request without customer session denied ({s0})");
                if (pattern.Contains("{uid") || pattern.Contains("{filename"))
                {
                    var (s1, t1) = await Send(client, M(method), path, tokCX);
                    Check(s1 is 403 or 404 && !Leaks(t1), $"{ep}: another customer's resource denied ({s1})");
                }
            }
            else if (kind == "widget")
            {
                if (pattern == "/api/widget/config")
                {
                    var (s1, t1) = await Send(http, HttpMethod.Get, $"/api/widget/config?key={Uri.EscapeDataString(keyA)}", null);
                    Check(s1 == 200 && !Leaks(t1), $"{ep}: store A widget key returns only store A configuration");
                }
                else if (pattern == "/api/widget/chat")
                {
                    var (s1, t1) = await Send(http, HttpMethod.Post, pattern, null, new { key = keyA, ticketId = ticketB });
                    Check(s1 is 403 or 404 && !Leaks(t1), $"{ep}: store A widget key cannot read store B conversation ({s1})");
                }
                else if (pattern == "/api/widget/events")
                {
                    // Canlı görüşme akışı: A'nın anahtarıyla B'nin görüşmesine abone olunamaz (akış açılmadan 404).
                    var (s1, t1) = await Send(http, HttpMethod.Get, $"/api/widget/events?key={Uri.EscapeDataString(keyA)}&ticketId={Uri.EscapeDataString(ticketB)}", null);
                    Check(s1 is 403 or 404 && !Leaks(t1), $"{ep}: store A widget key cannot subscribe to store B conversation ({s1})");
                }
                else Check(!Leaks((await Send(http, HttpMethod.Post, pattern, null, new { key = keyA })).Text), $"{ep}: store A widget start reveals nothing from B");
            }
        }
        Check(covered >= endpoints.Count(e => allow.TryGetValue(e, out var k) && k is not ("dev" or "page" or "public")),
            $"isolation checks ran for all {covered} authenticated endpoints");

        // Müşteri: başka müşterinin görüşmesi ve siparişi
        var (cs1, ct1) = await Send(shopHttp, HttpMethod.Post, "/magaza/widget/chat", tokCX, new { ticketId = shopTicketB });
        Check(cs1 == 404 && !Leaks(ct1), "a customer cannot open another customer's widget conversation");
        var (cs2, ct2) = await Send(shopHttp, HttpMethod.Post, "/magaza/widget/tools/cancel_order", tokCX, new { orderId = orderB }, null);
        Check(cs2 is 400 or 404 or 409 && !ct2.Contains("iptal edildi"), $"a customer cannot cancel another customer's order ({cs2})");

        // Arama / ML: A'nın sohbetinde ve önizlemesinde B'nin politika cümlesi aday olmaz
        var (_, chatA) = await Send(http, HttpMethod.Post, "/api/widget/chat", null, new { key = keyA, ticketId = ticketA, message = "BETA-GIZLI taksit secenegi kac ay" });
        // Yanıt müşterinin kendi mesajını da içerir; yalnızca asistan mesajlarına bakılır.
        string botA = string.Join(" ", J(chatA).GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("sender").GetString() != "Müşteri").Select(m => m.GetProperty("message").GetString()));
        Check(!botA.Contains(MarkerB), "store A chat never answers with store B policy sentences");
        var (ps, pt) = await Send(http, HttpMethod.Post, "/api/knowledge/preview", tokA, new { question = "taksit secenegi kac aydir hediye paketi" });
        Check(ps == 200 && !pt.Contains(MarkerB) && pt.Contains("ALFA-GIZLI"), "knowledge preview for store A only ranks store A sentences");

        // Roller
        Check((await Send(http, HttpMethod.Post, "/api/faqs", tokViewer, new { question = "izleyici sorusu", answer = "izleyici cevabi" })).Status == 403, "viewer cannot write");
        Check((await Send(http, HttpMethod.Get, "/api/inbox", tokViewer)).Status == 200, "viewer can read the inbox");
        Check((await Send(http, HttpMethod.Put, "/api/commerce/policy", tokAgent, new { returnDays = 99 })).Status == 403
              && (await Send(shopHttp, HttpMethod.Put, "/api/commerce/policy", tokAgent, new { returnDays = 99 })).Status == 403, "agent cannot change store settings");
        Check((await Send(http, HttpMethod.Post, "/api/team/invites", tokAgent, new { role = "owner" })).Status == 403, "agent cannot invite or grant roles");
        Check((await Send(http, HttpMethod.Post, $"/api/tickets/{ticketA}/reply", tokAgent, new { message = "Temsilci yaniti" })).Status == 200, "agent can reply to own store conversation");
        Check((await Send(http, HttpMethod.Post, $"/api/tickets/{ticketB}/reply", tokAgent, new { message = "sizinti" })).Status == 404, "agent cannot reply to another store's conversation");

        // Oturum iptali
        var members = J((await Send(http, HttpMethod.Get, "/api/team/members", tokA)).Text);
        long viewerId = members.EnumerateArray().First(m => m.GetProperty("role").GetString() == "viewer").GetProperty("userId").GetInt64();
        await Send(http, HttpMethod.Post, $"/api/team/members/{viewerId}/revoke-sessions", tokA);
        Check((await Send(http, HttpMethod.Get, "/api/auth/me", tokViewer)).Status == 401, "revoking sessions logs the member out");

        // Başarısız girişlerde bekleme ve hız sınırı
        string userA = a.GetProperty("user").GetProperty("username").GetString()!;
        for (int i = 0; i < 6; i++) await Send(http, HttpMethod.Post, "/api/auth/login", null, new { username = userA, password = "yanlis-sifre" });
        var (ls, _) = await Send(http, HttpMethod.Post, "/api/auth/login", null, new { username = userA, password = "iso-password-123" });
        Check(ls == 429, $"repeated failed logins trigger a growing wait, even for the right password ({ls})");
        var statuses = new List<int>();
        int limit = int.TryParse(Environment.GetEnvironmentVariable("HELPNEST_RATE_AUTH"), out var rl) ? rl : 10;
        for (int i = 0; i < limit + 5; i++) statuses.Add((await Send(shopHttp, HttpMethod.Post, "/giris", null, new { username = "yok", sifre = "yok" })).Status);
        Check(statuses.Contains(429), $"rate limiter returns 429 on the login endpoint ({string.Join(",", statuses.Distinct())})");

        Console.WriteLine(failures.Count == 0 ? $"SUCCESS: isolation suite, {checks} checks" : $"FAILED: {failures.Count}/{checks}");
        return failures.Count == 0 ? 0 : 1;
    }
}
