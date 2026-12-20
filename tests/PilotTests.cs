using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using HelpNestApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

/// <summary>
/// Pilot mağaza (Manavınız) sınaması: çalışan HelpNest sunucusu, sahte WooCommerce REST sunucusu ve pilot sitenin kendi sayfalarıyla
/// müşterinin kullandığı sohbet ucu (/api/widget/chat) baştan sona denenir. Sorular ve beklenen cevap parçaları: eval/pilot/sorular.jsonl
/// ("dev" ayar yapılırken bakılan, "test" hataları bir kez görülmüş, "blind" ayardan sonra yazılmış bölüm). "Asistanı sına" ekranının da aynı cevabı verdiği denetlenir.
/// Kullanım: tools/pilot-test.ps1 (sunucuyu geçici veritabanıyla açar) ya da açık sunucuya karşı: dotnet run --project tests/IntegrationTests.csproj -- --pilot
/// </summary>
static class PilotTests
{
    const string FakeUrl = "http://127.0.0.1:18894";
    // Doğru cevap oranı için alt sınır: bunun altına düşen değişiklik hata sayılır.
    const double MinCorrect = 0.90;

    /// <summary>Pilot sitede "demo-manav" adımı Ödeme sayfasını demo bakiyeye göre değiştirir (tools/wp-dev/wp-kur.php); aynı metin buradan okunur.</summary>
    static string LivePaymentPage(string root)
    {
        string php = File.ReadAllText(Path.Combine(root, "tools", "wp-dev", "wp-kur.php"));
        int start = php.IndexOf("$html = '<h2>Ödeme yöntemleri</h2>'", StringComparison.Ordinal);
        if (start < 0) throw new Exception("wp-kur.php içinde pilot ödeme sayfası bulunamadı.");
        string block = php[start..php.IndexOf(';', php.IndexOf("kart bilgisi istenmez", start, StringComparison.Ordinal))];
        return string.Concat(Regex.Matches(block, "'([^']*)'").Select(m => m.Groups[1].Value));
    }

    /// <summary>"demo-manav" adımının SSS sayfasında değiştirdiği cümle (pilotta en az sipariş tutarı yoktur); desen ve yeni metin wp-kur.php'den okunur.</summary>
    static string LiveFaqPage(string root, string html)
    {
        string php = File.ReadAllText(Path.Combine(root, "tools", "wp-dev", "wp-kur.php"));
        var m = Regex.Match(php, @"preg_replace\( ""/(<p>En az sipariş.*?)/u"", '((?:[^'\\]|\\.)*)'");
        if (!m.Success) throw new Exception("wp-kur.php içinde pilot SSS değişikliği bulunamadı.");
        string live = Regex.Replace(html, m.Groups[1].Value.Replace("\\/", "/"), m.Groups[2].Value.Replace("\\'", "'"));
        return live != html ? live : throw new Exception("Pilot SSS değişikliği sayfaya uygulanamadı.");
    }

    /// <summary>Aynı adımın oluşturduğu "Kampanyalar ve Kuponlar" sayfası.</summary>
    static string LiveCampaignPage(string root)
    {
        string php = File.ReadAllText(Path.Combine(root, "tools", "wp-dev", "wp-kur.php"));
        int start = php.IndexOf("'<h2>Geçerli kuponlar</h2>'", StringComparison.Ordinal);
        if (start < 0) throw new Exception("wp-kur.php içinde kampanya sayfası bulunamadı.");
        return string.Concat(Regex.Matches(php[start..php.IndexOf("\n\t);", start, StringComparison.Ordinal)], @"'((?:[^'\\]|\\.)*)'").Select(m => m.Groups[1].Value.Replace("\\'", "'")));
    }

    public static IEnumerable<SitePageIn> Pages(string root, string shop)
    {
        foreach (var p in SiteKnowledgeApi.LoadDemoPages(root))
            yield return new SitePageIn("wp:" + p.Slug, shop + SiteKnowledgeApi.DemoPath(p), p.Title, p.Kind, p.Slug == "odeme-ve-fatura" ? LivePaymentPage(root) : p.Slug == "sss" ? LiveFaqPage(root, p.Html) : p.Html, p.NoIndex);
        yield return new SitePageIn("wp:kampanyalar-ve-kuponlar", shop + "/sayfa/kampanyalar-ve-kuponlar", "Kampanyalar ve Kuponlar", "page", LiveCampaignPage(root), false);
        // wp-kur.php'nin aynı adımda docs/kvkk/aydinlatma-metni.md dosyasından ürettiği sayfa.
        string md = File.ReadAllText(Path.Combine(root, "docs", "kvkk", "aydinlatma-metni.md"));
        string kvkk = string.Concat(Regex.Split(md.Trim(), @"\r?\n(?:\r?\n)+").Select(b => b.Trim()).Where(b => b != "" && b != "---" && !b.StartsWith("# "))
            .Select(b => "<p>" + Regex.Replace(System.Net.WebUtility.HtmlEncode(b), @"\*\*(.+?)\*\*", "<strong>$1</strong>") + "</p>"));
        yield return new SitePageIn("wp:gizlilik-ve-kvkk", shop + "/sayfa/gizlilik-ve-kvkk", "Gizlilik ve KVKK Aydınlatma", "page", kvkk, false);
    }

    static WebApplication FakeShop(string root)
    {
        var cat = ProductEval.LoadCatalog(root);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(FakeUrl);
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapGet("/wp-json/wc/v3/orders", () => Results.Text("[]", "application/json"));
        app.MapGet("/wp-json/wc/v3/products", (HttpRequest r) =>
        {
            var ids = r.Query["include"].ToString() is { Length: > 0 } inc ? inc.Split(',').Select(long.Parse).ToHashSet() : null;
            int page = int.TryParse(r.Query["page"], out var pg) ? pg : 1;
            var list = page > 1 ? [] : cat.Where(c => ids == null || ids.Contains(c.P.Id)).ToList();
            return Results.Json(list.Select(c => new
            {
                id = c.P.Id, sku = "HN-" + c.P.Sku.ToUpperInvariant(), name = c.P.Name, short_description = $"<p>{c.P.Description}</p>", description = "", status = "publish",
                price = (c.L.PriceKurus / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), stock_status = c.L.InStock ? "instock" : "outofstock", stock_quantity = c.L.Stock,
                categories = new[] { new { name = c.P.Category } }, tags = c.P.Tags.Select(t => new { name = t }),
            }));
        });
        return app;
    }

    static string Short(string s) => s.Replace("\n", " / ") is { } t && t.Length > 170 ? t[..170] + "…" : s.Replace("\n", " / ");

    public static async Task<int> Run(string root, string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        SQLitePCL.Batteries_V2.Init();
        string hnPath = Environment.GetEnvironmentVariable("HELPNEST_DB") ?? throw new Exception("HELPNEST_DB gerekli (sunucunun geçici veritabanı).");
        string storePath = Environment.GetEnvironmentVariable("MANAV_DB") ?? throw new Exception("MANAV_DB gerekli.");
        string adminUrl = Environment.GetEnvironmentVariable("HELPNEST_SMOKE_ADMIN_URL") ?? "http://127.0.0.1:5095";
        if (Path.GetFileName(hnPath) == "helpnest_v1.db") throw new Exception("Pilot sınaması gerçek veritabanında çalıştırılmaz; geçici veritabanı verin.");
        await using var fake = FakeShop(root);
        await fake.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(adminUrl), Timeout = TimeSpan.FromSeconds(60) };
        var reg = await (await http.PostAsJsonAsync("/api/auth/register", new { fullName = "Pilot", storeName = "Manavınız", username = "pilot-" + Guid.NewGuid().ToString("N"), password = "test-password-123" })).Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new("Bearer", reg.GetProperty("token").GetString());
        using (var form = new MultipartFormDataContent()) { form.Add(new ByteArrayContent(PdfKnowledgeService.BuildSamplePolicyPdf("Manavınız")), "file", "policy.pdf"); (await http.PostAsync("/api/policies/pdf", form)).EnsureSuccessStatusCode(); }
        var me = (await http.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("store");
        string key = me.GetProperty("widgetKey").GetString()!;
        (await http.PostAsJsonAsync("/api/store/connection", new { connectorType = "woocommerce", apiBaseUrl = FakeUrl, credentialRef = "HELPNEST_WOO_SMOKE" })).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/api/faqs", new { question = "Hediye kartı satıyor musunuz?", answer = "Şu an hediye kartı satışımız yok." })).EnsureSuccessStatusCode();
        using (var db = new StoreDb(storePath, hnPath))
        {
            long store = db.Number("SELECT id FROM hn.stores WHERE widget_key=$p0", key);
            SiteKnowledge.SetOrigin(db, store, FakeUrl + "/", "eklenti");
            foreach (var p in Pages(root, FakeUrl)) SiteKnowledge.Upsert(db, store, p, "eklenti");
            foreach (var c in SiteKnowledge.Conflicts(db, store)) Console.WriteLine($"ÇELİŞKİ {c.Topic}: PDF {c.PdfValue} ↔ site {c.SiteValue} ({c.PageTitle})");
        }
        string only = args.SkipWhile(a => a != "--split").Skip(1).FirstOrDefault() ?? "";
        bool verbose = args.Contains("--verbose");
        var questions = File.ReadAllLines(Path.Combine(root, "eval", "pilot", "sorular.jsonl")).Where(l => l.Trim() != "").Select(l => JsonSerializer.Deserialize<JsonElement>(l))
            .Where(q => only == "" || q.GetProperty("split").GetString() == only).ToList();

        async Task<string> Ask(string ticket, string message)
        {
            var r = await (await http.PostAsJsonAsync("/api/widget/chat", new { key, ticketId = ticket, message })).Content.ReadFromJsonAsync<JsonElement>();
            return r.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!;
        }
        async Task<string> Start() => (await (await http.PostAsJsonAsync("/api/widget/start", new { key })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticketId").GetString()!;
        static bool Declined(string a) => a.Contains("aktarılmak ister misiniz") || a.Contains("bulamadım");
        static string Verdict(JsonElement q, string a)
        {
            a = a.Replace(" · NestLM", "");   // kaynak etiketi; içindeki "tl" tutar sanılmasın
            var expect = q.GetProperty("expect").EnumerateArray().Select(e => e.GetString()!).ToList();
            if (q.GetProperty("forbid").EnumerateArray().Any(f => a.Contains(f.GetString()!, StringComparison.OrdinalIgnoreCase))) return "YANLIŞ";
            if (expect.Count == 0) return Declined(a) ? "doğru" : "UYDURMA";
            if (q.TryGetProperty("source", out var source) && !a.Contains(" → " + FakeUrl + source.GetString() + ")", StringComparison.Ordinal))
                return Declined(a) ? "CEVAPSIZ" : "KAYNAK HATASI";
            return expect.Any(e => a.Contains(e, StringComparison.OrdinalIgnoreCase)) ? "doğru" : Declined(a) ? "CEVAPSIZ" : "YANLIŞ";
        }

        await Ask(await Start(), "kargo ücreti ne kadar");   // ilk istek dizini kurar
        var rows = new (string Split, string Q, string V, string A, string Test)[questions.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, questions.Count), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, _) =>
        {
            var q = questions[i];
            string text = q.GetProperty("question").GetString()!;
            string a = await Ask(await Start(), text);
            var t = await (await http.PostAsJsonAsync("/api/site-knowledge/test", new { question = text })).Content.ReadFromJsonAsync<JsonElement>();
            rows[i] = (q.GetProperty("split").GetString()!, text, Verdict(q, a), a, t.TryGetProperty("text", out var tt) ? tt.GetString() ?? "" : t.GetRawText());
        });
        int failed = 0;
        void Check(bool ok, string label) { if (!ok) failed++; Console.WriteLine((ok ? "PASS " : "FAIL ") + label); }
        static string Plain(string s) => Regex.Replace(Regex.Replace(s, @"\n\(Kaynak: [^\n]*\)\s*$", ""), @"\s+", " ").Trim();
        foreach (var part in rows.GroupBy(r => r.Split))
        {
            string split = part.Key;
            foreach (var r in part.Where(r => verbose || r.V != "doğru" && split == "dev" || args.Contains("--show-test") && r.V != "doğru")) Console.WriteLine($"  [{split}] {r.V}: \"{r.Q}\" → {Short(r.A)}");
            int count = part.Count();
            int correct = part.Count(r => r.V == "doğru");
            double minimum = split == "knowledge" ? 1 : MinCorrect;
            Check(correct >= minimum * count && part.All(r => r.V is not ("UYDURMA" or "KAYNAK HATASI")), $"pilot questions ({split}): {correct}/{count} correct, {part.Count(r => r.V == "CEVAPSIZ")} unanswered, {part.Count(r => r.V == "YANLIŞ")} wrong, {part.Count(r => r.V == "UYDURMA")} invented, {part.Count(r => r.V == "KAYNAK HATASI")} wrong source");
        }
        var differ = rows.Where(r => Plain(r.A) != Plain(r.Test)).ToList();
        foreach (var r in differ.Take(verbose ? 100 : 5)) Console.WriteLine($"  [sına farklı] \"{r.Q}\" sohbet: {Short(Plain(r.A))} | sına: {Short(Plain(r.Test))}");
        Check(differ.Count == 0, $"\"Asistanı sına\" gives the same answer as the real chat ({rows.Length - differ.Count}/{rows.Length})");
        using (var db = new StoreDb(storePath, hnPath))
        {
            ConversationAgent.EnsureSchema(db);
            Check(db.Number("SELECT (SELECT count(*) FROM hn.tickets WHERE id LIKE 'sinama-%')+(SELECT count(*) FROM hn.ticket_messages WHERE ticket_id LIKE 'sinama-%')+(SELECT count(*) FROM hn.widget_handoff_pending WHERE ticket_id LIKE 'sinama-%')+(SELECT count(*) FROM agent_conversations WHERE ticket LIKE 'sinama-%')") == 0,
                "\"Asistanı sına\" leaves no ticket, message or pending handoff behind");
        }
        // Adres beklenmiyorken ve beklenirken araya giren soru: cevap verilir, sipariş/adres olarak kaydedilmez.
        string flow = await Start();
        await Ask(flow, "yeni sipariş vermek istiyorum");
        string mid = await Ask(flow, "kargo ücreti ne");
        Check(mid.Contains("49,90"), "a rule question in the middle of an order flow is answered, not captured: " + Short(mid));
        await fake.StopAsync();
        return failed == 0 ? 0 : 1;
    }
}
