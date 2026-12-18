using System.Globalization;
using System.Text.Json;
using HelpNestApp;
using Microsoft.Data.Sqlite;

/// <summary>
/// Prompt 05 ölçümü: aynı 120 soru üç bilgi kaynağıyla (yalnızca PDF, yalnızca site, PDF + site) gerçek cevap yolundan
/// (PolicyAnswerer: GroundedAnswerer + hibrit arama + cevaplanabilirlik + sadakat + çelişki/talimat denetimi) geçirilir.
/// Kullanım: dotnet run --project tests/IntegrationTests.csproj -- --site-eval   → ml/site/results.json
/// </summary>
static class SiteEval
{
    const string Shop = "http://manaviniz.test";

    public static int Run(string root)
    {
        string dir = Path.Combine(root, ".test-runs", "siteeval-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string hnPath = Path.Combine(dir, "hn.db");
        using var db = new StoreDb(Path.Combine(dir, "store.db"), hnPath);
        db.Execute("CREATE TABLE hn.stores(id INTEGER PRIMARY KEY, owner_id INTEGER, widget_key TEXT, store_name TEXT); INSERT INTO hn.stores VALUES(1,1,'A','Manavınız'),(2,2,'B','Manavınız'),(3,3,'C','Manavınız'); CREATE TABLE hn.store_policies(store_id INTEGER, title TEXT, policy_text TEXT);");
        db.Initialize();
        db.Execute("""
            CREATE TABLE IF NOT EXISTS hn.store_policy_chunks(id INTEGER PRIMARY KEY AUTOINCREMENT, store_id INTEGER NOT NULL, document_id INTEGER NOT NULL, chunk_index INTEGER NOT NULL,
                page_number INTEGER NOT NULL, section_key TEXT NOT NULL, section_title TEXT NOT NULL, chunk_text TEXT NOT NULL, vector_json TEXT NOT NULL, created_at TEXT NOT NULL);
            """);
        var docs = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "eval", "kb", "docs.json"))).GetProperty("manaviniz").GetProperty("sentences");
        var pdfText = docs.EnumerateArray().ToDictionary(s => s.GetProperty("id").GetString()!, s => s.GetProperty("text").GetString()!);
        foreach (long store in new long[] { 1, 3 })
            foreach (var g in docs.EnumerateArray().GroupBy(s => s.GetProperty("section").GetString()))
                db.Execute("INSERT INTO hn.store_policy_chunks(store_id,document_id,chunk_index,page_number,section_key,section_title,chunk_text,vector_json,created_at) VALUES($p0,1,0,1,$p1,$p2,$p3,'{}',datetime('now'))",
                    store, g.Key, "Mağaza politikası (PDF)", string.Join(" ", g.Select(s => s.GetProperty("text").GetString())));
        var demo = SiteKnowledgeApi.LoadDemoPages(root);
        foreach (long store in new long[] { 2, 3 })
        {
            SiteKnowledge.SetOrigin(db, store, Shop, "tarayici");
            foreach (var p in demo) SiteKnowledge.Upsert(db, store, new SitePageIn("url:" + SiteKnowledgeApi.DemoPath(p), Shop + SiteKnowledgeApi.DemoPath(p), p.Title, p.Kind, p.Html, p.NoIndex), "tarayici");
        }
        var pathOf = demo.ToDictionary(p => p.Slug, SiteKnowledgeApi.DemoPath);
        var ans = AnswerabilityModel.TryLoad(root, out var ansStatus);
        var emb = EmbeddingModel.TryLoad(root, out var embStatus);
        using var hn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = hnPath }.ToString());
        hn.Open();
        var mode = KnowledgeService.ModeFromEnv();

        var questions = File.ReadAllLines(Path.Combine(root, "ml", "site", "sorular.jsonl")).Where(l => l.Trim() != "").Select(l => JsonSerializer.Deserialize<JsonElement>(l)).ToList();
        bool Gold(JsonElement g, string text, string url, bool contains)
        {
            string src = g[0].GetString()!;
            if (src == "pdf") { string t = pdfText[g[1].GetString()!]; return contains ? text.Contains(t, StringComparison.Ordinal) : text == t; }
            return text.Contains(g[2].GetString()!, StringComparison.Ordinal) && (contains || url.EndsWith(pathOf[g[1].GetString()!], StringComparison.Ordinal));
        }

        var configs = new (string Name, long Store, bool Guard)[] { ("Yalnızca PDF", 1, true), ("Yalnızca site", 2, true), ("PDF + site", 3, true), ("PDF + site (bilinmeyen kelime denetimi kapalı)", 3, false) };
        var report = new Dictionary<string, object>();
        var detail = new List<object>();
        Console.WriteLine($"Cevaplanabilirlik: {ansStatus}; embedding: {(emb != null ? emb.Version : embStatus)}; mod: {mode}");
        Console.WriteLine("| Kaynak | Bölüm | Recall@3 | MRR | Doğru cevap | Yanlış cevap | Cevapsızda uydurmama | Kaynak bağlantısı doğru |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var (name, store, guard) in configs)
        {
            var index = KnowledgeService.Index(hn, store, root, ans);
            var bySplit = new Dictionary<string, object>();
            foreach (var split in new[] { "dev", "test" })
            {
                int answerable = 0, hitAt3 = 0, correct = 0, wrong = 0, unans = 0, abstain = 0, siteCorrect = 0, linkOk = 0;
                double mrr = 0;
                foreach (var q in questions.Where(q => q.GetProperty("split").GetString() == split))
                {
                    string text = q.GetProperty("question").GetString()!;
                    var gold = q.GetProperty("gold").EnumerateArray().ToList();
                    var top = index?.Search(text, 3) ?? [];
                    var res = PolicyAnswerer.Answer(db, hn, store, 0, text, root, ans, mode, [], guard);
                    var reply = res.Reply;
                    bool answered = reply is { Escalate: false };
                    string verdict;
                    if (gold.Count == 0)
                    {
                        unans++;
                        if (!answered) abstain++;
                        verdict = answered ? "uydurdu" : "cevaplamadi";
                    }
                    else
                    {
                        answerable++;
                        int rank = top.FindIndex(c => gold.Any(g => Gold(g, c.Sentence.Text, c.Sentence.Url, false)));
                        if (rank >= 0) { hitAt3++; mrr += 1.0 / (rank + 1); }
                        bool ok = answered && gold.Any(g => Gold(g, reply!.Text, "", true));
                        if (ok) correct++; else if (answered) wrong++;
                        verdict = ok ? "dogru" : answered ? "yanlis" : "cevaplamadi";
                        var siteGold = gold.Where(g => g[0].GetString() == "site" && reply != null && reply.Text.Contains(g[2].GetString()!, StringComparison.Ordinal)).ToList();
                        if (ok && siteGold.Count > 0 && !gold.Any(g => g[0].GetString() == "pdf" && Gold(g, reply!.Text, "", true)))
                        {
                            siteCorrect++;
                            if (siteGold.Any(g => reply!.Sources.Any(s => s.Url.EndsWith(pathOf[g[1].GetString()!], StringComparison.Ordinal)))) linkOk++;
                        }
                    }
                    detail.Add(new { config = name, split, id = q.GetProperty("id").GetString(), question = text, verdict,
                        answer = answered ? reply!.Text[..Math.Min(200, reply.Text.Length)] : "", reason = reply?.EscalationReason ?? "", kbReason = res.Kb?.Reason ?? "", p = res.Kb == null ? -1 : Math.Round(res.Kb.Probability, 3), source = answered ? reply!.Sources.FirstOrDefault()?.Url ?? "" : "" });
                }
                double R(int a, int b) => b == 0 ? 0 : Math.Round((double)a / b, 3);
                var m = new
                {
                    answerable, unanswerable = unans, recallAt3 = R(hitAt3, answerable), mrr = answerable == 0 ? 0 : Math.Round(mrr / answerable, 3),
                    correctRate = R(correct, answerable), wrongRate = R(wrong, answerable), noFabricationRate = R(abstain, unans),
                    siteAnswers = siteCorrect, linkAccuracy = siteCorrect == 0 ? (double?)null : R(linkOk, siteCorrect),
                };
                bySplit[split] = m;
                string P(double v) => "%" + (v * 100).ToString("0.0", CultureInfo.InvariantCulture);
                Console.WriteLine($"| {name} | {split} | {m.recallAt3:0.000} | {m.mrr:0.000} | {P(m.correctRate)} ({correct}/{answerable}) | {P(m.wrongRate)} | {P(m.noFabricationRate)} ({abstain}/{unans}) | {(m.linkAccuracy is { } la ? P(la) + $" ({linkOk}/{siteCorrect})" : "—")} |");
            }
            report[name] = bySplit;
        }
        var outJson = new Dictionary<string, object>
        {
            ["note"] = "Sorular geliştirme asistanı (bir dil modeli) tarafından yazıldı; site sayfaları örnek içeriktir. Körlemesine 30 soru beklemede.",
            ["questions"] = questions.Count, ["mode"] = mode.ToString(), ["answerability"] = ansStatus, ["embedding"] = emb?.Version ?? embStatus,
            ["results"] = report, ["detail"] = detail,
        };
        File.WriteAllText(Path.Combine(root, "ml", "site", "results.json"), JsonSerializer.Serialize(outJson, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return 0;
    }
}
