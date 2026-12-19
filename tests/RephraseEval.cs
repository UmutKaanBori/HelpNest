using System.Diagnostics;
using System.Text.Json;
using HelpNestApp;

/// <summary>
/// Prompt 08, bölüm 3 ölçümü: bilgi bankası soru setindeki (eval/kb) cevaplanabilir sorular için kaynak cümleyi NestLM'e doğallaştırtır,
/// korumalardan geçeni/geçmeyeni sayar, ek gecikmeyi ölçer ve elle kontrol/kör karşılaştırma için örnekleri yazar.
/// Kullanım: HELPNEST_LLM_URL=http://127.0.0.1:8080 dotnet run --project tests/IntegrationTests.csproj -- --rephrase-eval
/// LLM erişilemezse "beklemede" yazıp çıkar (uydurma sonuç üretmez). Çıktı: ml/nestlm/rephrase-results.json, rephrase-samples.jsonl
/// </summary>
static class RephraseEval
{
    public static int Run(string root)
    {
        string url = Environment.GetEnvironmentVariable("HELPNEST_LLM_URL") ?? "http://127.0.0.1:8080";
        ILLMProvider llm = new LlamaCppLlmProvider(url);
        var probe = llm.CompleteAsync("Kısa yanıt ver.", "Merhaba", [], new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token).GetAwaiter().GetResult();
        if (probe == null)
        {
            Console.WriteLine($"BEKLEMEDE: dil modeli sunucusuna ({url}) ulaşılamadı. nestlm-base-Q4_K_M.gguf dosyası ve llama-server olmadan doğallaştırma ölçülemez; sonuç uydurulmadı.");
            return 2;
        }
        var docs = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "eval", "kb", "docs.json")));
        var sentences = docs.EnumerateObject().ToDictionary(d => d.Name, d => d.Value.GetProperty("sentences").EnumerateArray().ToDictionary(s => s.GetProperty("id").GetString()!, s => s.GetProperty("text").GetString()!));
        var qs = File.ReadAllLines(Path.Combine(root, "eval", "kb", "questions.jsonl")).Where(l => l.Trim() != "").Select(l => JsonSerializer.Deserialize<JsonElement>(l))
            .Where(q => q.GetProperty("answerable").GetBoolean() && q.GetProperty("split").GetString() == "test").ToList();
        LlmStats.Reset();
        var samples = new List<object>(); var lat = new List<double>(); int same = 0, changed = 0;
        foreach (var q in qs)
        {
            string src = sentences[q.GetProperty("doc").GetString()!][q.GetProperty("answers")[0].GetString()!], question = q.GetProperty("question").GetString()!;
            var sw = Stopwatch.StartNew();
            var (outText, candidate, why) = Rephraser.ApplyDetailedAsync(llm, src, question).GetAwaiter().GetResult();
            lat.Add(sw.Elapsed.TotalMilliseconds);
            if (outText == src) same++; else changed++;
            samples.Add(new { question, original = src, rewritten = outText, used = outText != src, candidate, rejected = why });
        }
        var st = LlmStats.Snapshot(); lat.Sort();
        long Get(string k) => st.GetValueOrDefault(k);
        var result = new
        {
            note = "Elle kontrol: 'used' = true olan örneklerin tamamı okunup uydurma var mı işaretlenmeli (gerçek uydurma oranı budur). 40 örnekte kör karşılaştırma kullanıcının zamanını gerektirir.",
            n = qs.Count, attempts = Get("rephrase.attempts"), accepted = Get("rephrase.accepted"), rejected = Get("rephrase.rejected"), unreachable = Get("rephrase.unreachable"),
            rejectionRate = qs.Count == 0 ? 0 : Math.Round((double)Get("rephrase.rejected") / qs.Count, 3), extraLatencyMs = new { p50 = Math.Round(lat[lat.Count / 2], 0), p95 = Math.Round(lat[(int)(lat.Count * 0.95)], 0) },
            rejectedBy = st.Where(k => k.Key.StartsWith("rephrase.rejected.")).ToDictionary(k => k.Key["rephrase.rejected.".Length..], k => k.Value),
        };
        Directory.CreateDirectory(Path.Combine(root, "ml", "nestlm"));
        File.WriteAllText(Path.Combine(root, "ml", "nestlm", "rephrase-results.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        File.WriteAllLines(Path.Combine(root, "ml", "nestlm", "rephrase-samples.jsonl"), samples.Select(s => JsonSerializer.Serialize(s, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return 0;
    }
}
