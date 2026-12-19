using System.Net.Http.Json;
using System.Text.Json;
using HelpNestApp;
using Microsoft.Data.Sqlite;

/// <summary>Tek panel testleri (Prompt 07): mağaza izolasyonu, Gelen Kutusu durumları, kurulum sihirbazı, taslak önizleme, kümeleme, risk modeli.</summary>
static class PanelTests
{
    public static async Task Run(string root, string hn, HttpClient http, Action<bool, string> check)
    {
        using (var db = new SqliteConnection($"Data Source={hn}"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = """
                INSERT INTO tickets(id,store_id,customer_name,state,escalation_reason,created_at,updated_at) VALUES
                  ('pa1',1,'Ayşe','TEMSILCI','Müşteri insan desteği istedi',datetime('now'),datetime('now')),
                  ('pa2',1,'Ali','AI','',datetime('now'),datetime('now')),
                  ('pb1',2,'Başka Mağaza Müşterisi','TEMSILCI','gizli',datetime('now'),datetime('now'));
                INSERT INTO ticket_messages(ticket_id,sender,message,created_at,meta) VALUES
                  ('pa1','Müşteri','temsilciyle görüşmek istiyorum',datetime('now'),NULL),
                  ('pa1','NestAI','Müşteri temsilcisine aktarılmak ister misiniz?',datetime('now'),'{"intent":"human_request","confidence":0.97,"engine":"lr"}'),
                  ('pa2','Müşteri','muz kaç para',datetime('now'),NULL),
                  ('pb1','Müşteri','B mağazasının gizli konuşması',datetime('now'),NULL);
                """;
            c.ExecuteNonQuery();
        }
        async Task<(int Status, JsonElement Body)> Call(HttpMethod m, string path, long? store, object? body = null)
        {
            using var req = new HttpRequestMessage(m, path);
            if (store != null) req.Headers.Add("X-Panel-Store", store.ToString());
            if (body != null) req.Content = JsonContent.Create(body);
            using var res = await http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            return ((int)res.StatusCode, text.Length > 0 && text.TrimStart().StartsWith('{') ? JsonSerializer.Deserialize<JsonElement>(text) : default);
        }

        var (s0, _) = await Call(HttpMethod.Get, "/api/inbox", null);
        check(s0 == 401, "inbox requires an authenticated store member");
        var (s1, inbox) = await Call(HttpMethod.Get, "/api/inbox", 1);
        var ids = inbox.GetProperty("tickets").EnumerateArray().Select(t => t.GetProperty("id").GetString()).ToList();
        check(s1 == 200 && ids.Contains("pa1") && ids.Contains("pa2") && !ids.Contains("pb1"), "inbox lists only the caller's store conversations");
        // Arama bütün mesajlarda: "temsilciyle" yalnızca pa1'in İLK mesajında geçiyor (son mesaj asistanın), "gizli" başka mağazada.
        var (sq, found) = await Call(HttpMethod.Get, "/api/inbox?q=" + Uri.EscapeDataString("TEMSİLCİYLE görüşmek"), 1);
        var (sq2, foreignQ) = await Call(HttpMethod.Get, "/api/inbox?q=gizli", 1);
        check(sq == 200 && found.GetProperty("tickets").EnumerateArray().Any(t => t.GetProperty("id").GetString() == "pa1" && !t.GetProperty("lastMessage").GetString()!.Contains("görüşmek"))
              && sq2 == 200 && !foreignQ.GetProperty("tickets").EnumerateArray().Any(t => t.GetProperty("id").GetString() == "pb1"),
            "inbox search finds text in any message of the conversation (not only the last), case-insensitive in Turkish, within the caller's store only");
        check(inbox.GetProperty("tickets")[0].GetProperty("id").GetString() == "pa1"
              && inbox.GetProperty("tickets")[0].GetProperty("status").GetString() == "waiting", "waiting-for-agent conversations are listed first");
        var (s2, _) = await Call(HttpMethod.Get, "/api/inbox/pb1", 1);
        var (s3, _) = await Call(HttpMethod.Post, "/api/inbox/pb1/claim", 1);
        check(s2 == 404 && s3 == 404, "another store's conversation cannot be read or claimed");
        var (s4, detail) = await Call(HttpMethod.Get, "/api/inbox/pa1", 1);
        var ai = detail.GetProperty("messages").EnumerateArray().First(m => m.GetProperty("sender").GetString() == "NestAI");
        check(s4 == 200 && ai.GetProperty("meta").GetProperty("intent").GetString() == "human_request", "conversation detail shows each assistant reply's intent and confidence");
        var (s5, _) = await Call(HttpMethod.Post, "/api/inbox/pa2/claim", 1);
        var (_, after) = await Call(HttpMethod.Get, "/api/inbox/pa2", 1);
        check(s5 == 200 && after.GetProperty("state").GetString() == "TEMSILCI", "agent can claim an AI conversation from the panel");
        check(PanelApi.InboxStatus("TEMSILCI", true, false) == "agent" && PanelApi.InboxStatus("TEMSILCI", true, true) == "waiting"
              && PanelApi.InboxStatus("COZULDU", false, false) == "resolved" && PanelApi.InboxStatus("AI", false, true) == "ai", "inbox status mapping");

        // Kurulum sihirbazı: sıra zorunlu, ilerleme kalıcı, yarıda kalan kurulum kaldığı yerden devam eder.
        var (o1, _) = await Call(HttpMethod.Post, "/api/setup/test", 1);
        await Call(HttpMethod.Post, "/api/setup/start", 1);
        var (o2, _) = await Call(HttpMethod.Post, "/api/setup/connect", 1);
        var (_, mid) = await Call(HttpMethod.Get, "/api/setup", 1);
        check(o1 == 409 && o2 == 200 && mid.GetProperty("next").GetString() == "knowledge", "setup wizard enforces step order and resumes at the next unfinished step");
        using (var db = new SqliteConnection($"Data Source={hn}"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "INSERT INTO store_policy_chunks(store_id,document_id,chunk_index,page_number,section_key,section_title,chunk_text,vector_json,created_at) VALUES(1,77,0,1,'kargo','Kargo','Standart kargo ücreti 49,90 TL olarak uygulanır.','{}',datetime('now'))";
            c.ExecuteNonQuery();
        }
        foreach (var step in new[] { "knowledge", "test", "publish" }) await Call(HttpMethod.Post, $"/api/setup/{step}", 1);
        var (_, done) = await Call(HttpMethod.Get, "/api/setup", 1);
        check(done.GetProperty("steps").EnumerateArray().All(s => s.GetProperty("done").GetBoolean()) && done.GetProperty("setupMinutes").ValueKind == JsonValueKind.Number,
            "all four setup steps are stored and the setup duration is measured");
        var (_, other) = await Call(HttpMethod.Get, "/api/setup", 2);
        check(other.GetProperty("next").GetString() == "connect", "setup progress is per store");

        // Taslak önizleme müşteriye etki etmez: yayımlanmış indeks ve kayıtlı vektörler değişmez.
        var ans = AnswerabilityModel.TryLoad(root, out _);
        long Vectors() { using var db = new SqliteConnection($"Data Source={hn}"); db.Open(); KnowledgeService.EnsureSchema(db); using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM store_sentence_vectors"; return (long)c.ExecuteScalar()!; }
        long before = Vectors();
        var draft = KnowledgeService.DraftIndex("Kapıda nakit ödeme kabul edilir. Taslak kuralı: hafta sonu teslimat yapılır.", root, ans);
        var draftAnswer = KnowledgeService.Answer(draft, ans, "hafta sonu teslimat var mı", KnowledgeService.Mode.Off);
        using (var db = new SqliteConnection($"Data Source={hn}"))
        {
            db.Open();
            var published = KnowledgeService.Index(db, 1, root, ans);
            check(draftAnswer.Text.Contains("hafta sonu") && published != null && published.Sentences.All(s => !s.Text.Contains("Taslak")) && Vectors() - before <= published.Sentences.Count,
                "draft preview answers from the draft only; the published knowledge base is unchanged");
        }

        // Soru kümeleri: üç konu, en az 3 küme.
        var emb = EmbeddingModel.TryLoad(root, out var embStatus);
        if (emb == null) Console.WriteLine($"SKIP kümeleme testi: {embStatus}");
        else
        {
            string[] qs =
            [
                "taksit yapıyor musunuz", "kredi kartına taksit var mı", "kaç taksit seçeneği var", "taksitle ödeyebilir miyim",
                "hangi kargo firmasıyla gönderiyorsunuz", "kargo şirketiniz hangisi", "aras kargo mu yurtiçi mi", "hangi kargo ile geliyor",
                "fatura kesiyor musunuz", "kurumsal fatura alabilir miyim", "e-fatura gönderiyor musunuz", "şirket adına fatura",
            ];
            var (clusters, k, sil) = QuestionClustering.Cluster(qs.Select(q => (q, DateTime.UtcNow)).ToList(), emb, DateTime.UtcNow);
            bool pure = clusters.All(c => c.Examples.Select(e => Array.IndexOf(qs, e) / 4).Distinct().Count() == 1);
            check(clusters.Count >= 3 && pure, $"unanswered-question clustering finds {clusters.Count} topic clusters (k={k}, silhouette {sil})");
        }

        // Aktarım riski: Python ↔ C# eşitliği ve model > kural
        var risk = HandoffRiskModel.TryLoad(root);
        check(risk != null, "handoff-risk model loads from the registry");
        if (risk != null)
        {
            double maxDiff = File.ReadAllLines(Path.Combine(root, "ml", "handoff_risk", "parity.jsonl")).Select(l => JsonSerializer.Deserialize<JsonElement>(l))
                .Max(r => Math.Abs(risk.Probability(r.GetProperty("text").GetString()!) - r.GetProperty("prob").GetDouble()));
            check(maxDiff < 1e-3, $"handoff-risk Python ↔ C# parity (max diff {maxDiff:E1})");
            var m = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "ml", "handoff_risk", "metrics.json")));
            check(m.GetProperty("auc_model_test").GetDouble() > m.GetProperty("auc_rule_test").GetDouble(), "handoff-risk model AUC beats the keyword rule on the held-out split");
        }
    }
}
