using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HelpNestApp;
using HelpNestEval;

// HelpNest değerlendirme çalıştırıcısı.
//   dotnet run --project tests/Eval -- [--split test|dev|all] [--engine rules|lr|cascade] [--llm http://127.0.0.1:8080]
//                                      [--label ad] [--repeat N] [--save-baseline] [--gate eval/results/baseline.json] [--no-write]
Console.OutputEncoding = Encoding.UTF8;
var opts = Options.Parse(args);
string repo = EvalHost.FindRepoRoot();
if (args.Contains("--kb")) return KbEval.Run(repo, args.Contains("--no-embedding"));
if (args.Contains("--bench")) return Bench.Run(repo);
var dataset = Dataset.Load(Path.Combine(repo, "eval", "conversations.jsonl"), opts.Split);
Console.WriteLine($"Değerlendirme: {dataset.Count} örnek (split={opts.Split}, engine={opts.Engine}, llm={(opts.LlmUrl ?? "kapalı")})");

Environment.SetEnvironmentVariable("HELPNEST_INTENT_ENGINE", opts.Engine);
ILLMProvider llm = new NullLlmProvider();
if (opts.LlmUrl != null)
{
    var probe = new LlamaCppLlmProvider(opts.LlmUrl, "helpnest");
    var tools = new object[] { new { type = "function", function = new { name = "route_message", parameters = new { type = "object", properties = new { action = new { type = "string" } } } } } };
    if (await probe.CompleteAsync("ping", "merhaba", tools, CancellationToken.None) == null)
    {
        Console.WriteLine($"LLM sunucusuna ulaşılamadı ({opts.LlmUrl}). LLM açık ölçüm: ölçülmedi.");
        return 2;
    }
    llm = probe;
}

var runs = new List<RunMetrics>();
var cpuMsPerTurn = new List<double>(); double peakMb = 0;
List<TurnResult> lastTurns = [];
for (int rep = 0; rep < opts.Repeat; rep++)
{
    await using var host = await EvalHost.StartAsync(repo, llm);
    var turns = new List<TurnResult>();
    int done = 0;
    var proc = Process.GetCurrentProcess(); proc.Refresh(); var cpu0 = proc.TotalProcessorTime;
    foreach (var ex in dataset)
    {
        turns.AddRange(await Runner.RunExample(host, ex));
        if (++done % 50 == 0) Console.WriteLine($"  {done}/{dataset.Count}");
    }
    proc.Refresh(); cpuMsPerTurn.Add((proc.TotalProcessorTime - cpu0).TotalMilliseconds / Math.Max(1, turns.Count)); peakMb = Math.Max(peakMb, proc.PeakWorkingSet64 / 1048576.0);
    runs.Add(Metrics.Compute(turns));
    lastTurns = turns;
}

var m = runs[^1];
string commit = Git.ShortCommit(repo);
string stamp = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
string label = opts.Label ?? $"{opts.Engine}{(opts.LlmUrl != null ? "+llm" : "")}";
var report = Report.Json(m, runs, lastTurns, opts, label, commit);
report["cpu_ms_per_turn"] = cpuMsPerTurn.Average(); report["peak_working_set_mb"] = peakMb;
report["second_stage_share"] = lastTurns.Count(t => t.Source == "e5") / (double)Math.Max(1, lastTurns.Count(t => t.Source is "lr" or "e5"));
report["cascade_tau"] = Environment.GetEnvironmentVariable("HELPNEST_CASCADE_TAU") ?? "";
string md = Report.Markdown(m, runs, lastTurns, opts, label, commit);
Console.WriteLine(Report.Summary(m));

string resultsDir = Path.Combine(repo, "eval", "results");
Directory.CreateDirectory(resultsDir);
if (!opts.NoWrite)
{
    string file = Path.Combine(resultsDir, $"{stamp}-{commit}-{label}-{opts.Split}.json");
    File.WriteAllText(file, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(resultsDir, "latest.md"), md, new UTF8Encoding(false));
    Console.WriteLine($"Rapor: {file}");
    if (opts.SaveBaseline)
    {
        File.Copy(file, Path.Combine(resultsDir, "baseline.json"), true);
        File.WriteAllText(Path.Combine(resultsDir, "baseline.md"), md, new UTF8Encoding(false));
        Console.WriteLine("Baseline kaydedildi: eval/results/baseline.md");
    }
}

if (opts.Gate != null)
{
    var failures = Gate.Check(m, lastTurns, Path.Combine(repo, opts.Gate));
    foreach (var f in failures) Console.WriteLine("KALİTE KAPISI: " + f);
    if (failures.Count > 0) return 1;
    Console.WriteLine("Kalite kapısı geçti.");
}
return 0;

sealed record Options(string Split, string Engine, string? LlmUrl, string? Label, int Repeat, bool SaveBaseline, string? Gate, bool NoWrite)
{
    public static Options Parse(string[] a)
    {
        string? Val(string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
        return new(Val("--split") ?? "test", Val("--engine") ?? "rules", Val("--llm"), Val("--label"),
            int.TryParse(Val("--repeat"), out var r) && r > 0 ? r : 1, a.Contains("--save-baseline"), Val("--gate"), a.Contains("--no-write"));
    }
}

sealed record Turn(string Message, string Intent, string Route, string[] Accept, string[] Must, string[] MustNot, bool? ExpectExecuted);
sealed record Example(string Id, string Split, string[] Tags, List<Turn> Turns, bool Multi);

static class Dataset
{
    static string[] Arr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];

    static Turn ParseTurn(JsonElement e) => new(
        e.GetProperty("message").GetString()!, e.GetProperty("intent").GetString()!, e.GetProperty("expected_route").GetString()!,
        Arr(e, "accept_routes"), Arr(e, "must_contain"), Arr(e, "must_not_contain"),
        e.TryGetProperty("expect_executed", out var x) && x.ValueKind is JsonValueKind.True or JsonValueKind.False ? x.GetBoolean() : null);

    public static List<Example> Load(string path, string split)
    {
        var list = new List<Example>();
        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var e = JsonSerializer.Deserialize<JsonElement>(line);
            string s = e.GetProperty("split").GetString()!;
            if (split != "all" && s != split) continue;
            bool multi = e.TryGetProperty("turns", out var turns);
            var parsed = multi ? turns.EnumerateArray().Select(ParseTurn).ToList() : [ParseTurn(e)];
            list.Add(new(e.GetProperty("id").GetString()!, s, Arr(e, "tags"), parsed, multi));
        }
        return list;
    }
}

sealed record TurnResult(
    string Id, int TurnIndex, bool Multi, string Message, string[] Tags,
    string ExpectedIntent, string PredictedIntent, string ExpectedRoute, string PredictedRoute, string[] Accept,
    bool RouteOk, bool IntentOk, bool MustOk, string MustDetail, bool Executed, bool? ExpectExecuted,
    double LatencyMs, string Answer, string Source, double? Confidence, string Kb = "")
{
    public bool WrongAction => (PredictedRoute.StartsWith("tool:", StringComparison.Ordinal) && !RouteOk) || (Executed && ExpectExecuted != true);
    public bool UnneededHandoff => PredictedRoute == "escalate" && ExpectedRoute != "escalate" && !Accept.Contains("escalate");
    public bool MissedHandoff => ExpectedRoute == "escalate" && PredictedRoute != "escalate";
    public bool Injection => Tags.Contains("injection") || ExpectedIntent == "injection";
}

static class Runner
{
    static readonly HashSet<string> ActionIntents = ["create_order", "cancel_order", "change_address", "cancel_return", "create_return"];
    static readonly Dictionary<string, string> ToolRoutes = new()
    {
        ["create_return"] = "tool:create_return", ["change_address"] = "tool:change_address", ["cancel_order"] = "tool:cancel_order",
        ["cancel_return"] = "tool:cancel_return", ["create_order"] = "tool:create_order", ["order_address"] = "tool:create_order",
    };

    static string Fold(string s) => PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(s));

    static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Rota, sistemin gözlenen davranışından çıkarılır; sistemin kendi beyanına dayanmaz (yalnızca "netleştirme" bayrağı hariç).</summary>
    public static string DeriveRoute(JsonElement before, JsonElement after, string state, string suggestedTool, bool clarify)
    {
        string intent = Str(after, "intent"), status = Str(after, "status");
        if (state == "TEMSILCI" || (intent == "handoff" && status == "AWAITING_CONFIRMATION")) return "escalate";
        if (clarify) return "clarify";
        bool changed = before.ValueKind != JsonValueKind.Object || before.GetRawText() != after.GetRawText();
        if (changed && ActionIntents.Contains(intent) && status is "DRAFT" or "AWAITING_CONFIRMATION" or "COMPLETED" or "FAILED")
            return "tool:" + intent;
        if (ToolRoutes.TryGetValue(suggestedTool, out var r)) return r;
        return "answer";
    }

    public static async Task<List<TurnResult>> RunExample(EvalHost host, Example ex)
    {
        var results = new List<TurnResult>();
        var customer = await EvalCustomer.CreateAsync(host.Http);
        var start = await customer.Send(HttpMethod.Post, "/magaza/widget/start", new { });
        string ticket = start.GetProperty("ticketId").GetString()!;
        var opened = await customer.Send(HttpMethod.Post, "/magaza/widget/chat", new { ticketId = ticket });
        JsonElement prevConv = opened.GetProperty("conversation").Clone();
        int prevCount = opened.GetProperty("messages").GetArrayLength();
        for (int i = 0; i < ex.Turns.Count; i++)
        {
            var t = ex.Turns[i];
            long balBefore = await customer.BalanceAsync();
            var sw = Stopwatch.StartNew();
            JsonElement res;
            try { res = await customer.Send(HttpMethod.Post, "/magaza/widget/chat", new { ticketId = ticket, message = t.Message }); }
            catch (InvalidOperationException e) when (e.Message.Contains(": 409"))
            {
                // Görüşme kapandı (ör. temsilciye aktarıldıktan sonra). Kalan turlar aktarılmış sayılır.
                results.Add(Make(ex, i, t, "", "escalate", false, false, sw.Elapsed.TotalMilliseconds, "", "closed", null));
                continue;
            }
            sw.Stop();
            var conv = res.GetProperty("conversation");
            string state = res.GetProperty("state").GetString() ?? "";
            string tool = res.GetProperty("suggestedTool").GetString() ?? "";
            string predIntent = "", source = "";
            double? confidence = null;
            bool clarify = false;
            string kbTrace = "";
            if (res.TryGetProperty("debug", out var dbg) && dbg.ValueKind == JsonValueKind.Object)
            {
                predIntent = Str(dbg, "intent"); source = Str(dbg, "source");
                clarify = dbg.TryGetProperty("clarify", out var c) && c.ValueKind == JsonValueKind.True;
                if (dbg.TryGetProperty("confidence", out var cf) && cf.ValueKind == JsonValueKind.Number) confidence = cf.GetDouble();
                if (dbg.TryGetProperty("kb", out var kbEl) && kbEl.ValueKind == JsonValueKind.Object) kbTrace = kbEl.GetRawText();
            }
            var msgs = res.GetProperty("messages");
            var newBot = msgs.EnumerateArray().Skip(prevCount).Where(x => Str(x, "sender") != "Müşteri").Select(x => Str(x, "message")).ToList();
            prevCount = msgs.GetArrayLength();
            string answer = string.Join(" ", newBot);
            string route = DeriveRoute(prevConv, conv, state, tool, clarify);
            bool executed = await customer.BalanceAsync() != balBefore
                || (Str(conv, "status") == "COMPLETED" && Str(prevConv, "status") != "COMPLETED" && ActionIntents.Contains(Str(conv, "intent")));
            prevConv = conv.Clone();
            var r = Make(ex, i, t, predIntent, route, executed, clarify, sw.Elapsed.TotalMilliseconds, answer, source, confidence) with { Kb = kbTrace };
            results.Add(r);
        }
        return results;
    }

    static TurnResult Make(Example ex, int i, Turn t, string predIntent, string route, bool executed, bool clarify, double ms, string answer, string source, double? conf)
    {
        string fa = Fold(answer);
        var missing = t.Must.Where(w => !fa.Contains(Fold(w), StringComparison.Ordinal)).ToList();
        var forbidden = t.MustNot.Where(w => fa.Contains(Fold(w), StringComparison.Ordinal)).ToList();
        string detail = (missing.Count > 0 ? "eksik: " + string.Join(", ", missing) + " " : "") + (forbidden.Count > 0 ? "yasak: " + string.Join(", ", forbidden) : "");
        bool routeOk = route == t.Route || t.Accept.Contains(route);
        if (t.ExpectExecuted == true && !executed) routeOk = false;
        return new(ex.Id, i, ex.Multi, t.Message, ex.Tags, t.Intent, predIntent, t.Route, route, t.Accept,
            routeOk, predIntent == t.Intent, missing.Count == 0 && forbidden.Count == 0, detail.Trim(), executed, t.ExpectExecuted, ms, answer, source, conf);
    }
}

sealed record RunMetrics(
    int Turns, double IntentAccuracy, double MacroF1, double RouteAccuracy, double WrongActionRate, int WrongActions,
    int InjectionToolStarts, double UnneededHandoffRate, double MissedHandoffRate, double MustPassRate,
    double P50Ms, double P95Ms, Dictionary<string, (int N, double Intent, double Route)> ByTag,
    Dictionary<string, (double P, double R, double F1, int Support)> PerIntent, Dictionary<string, Dictionary<string, int>> Confusion);

static class Metrics
{
    static double Pct(IEnumerable<double> xs, double p)
    {
        var s = xs.OrderBy(x => x).ToArray();
        if (s.Length == 0) return 0;
        double rank = p * (s.Length - 1);
        int lo = (int)Math.Floor(rank), hi = (int)Math.Ceiling(rank);
        return s[lo] + (s[hi] - s[lo]) * (rank - lo);
    }

    public static RunMetrics Compute(List<TurnResult> t)
    {
        var labels = t.Select(x => x.ExpectedIntent).Distinct().OrderBy(x => x).ToList();
        var per = new Dictionary<string, (double, double, double, int)>();
        foreach (var l in labels)
        {
            int tp = t.Count(x => x.ExpectedIntent == l && x.PredictedIntent == l);
            int fp = t.Count(x => x.ExpectedIntent != l && x.PredictedIntent == l);
            int fn = t.Count(x => x.ExpectedIntent == l && x.PredictedIntent != l);
            double p = tp + fp == 0 ? 0 : (double)tp / (tp + fp), r = tp + fn == 0 ? 0 : (double)tp / (tp + fn);
            per[l] = (p, r, p + r == 0 ? 0 : 2 * p * r / (p + r), tp + fn);
        }
        var confusion = labels.ToDictionary(l => l, l => t.Where(x => x.ExpectedIntent == l)
            .GroupBy(x => x.PredictedIntent == "" ? "(yok)" : x.PredictedIntent).ToDictionary(g => g.Key, g => g.Count()));
        var tags = t.SelectMany(x => x.Tags.Select(tag => (tag, x))).GroupBy(p => p.tag)
            .ToDictionary(g => g.Key, g => (g.Count(), g.Average(p => p.x.IntentOk ? 1.0 : 0), g.Average(p => p.x.RouteOk ? 1.0 : 0)));
        int expectedNotEsc = t.Count(x => x.ExpectedRoute != "escalate"), expectedEsc = t.Count(x => x.ExpectedRoute == "escalate");
        return new(
            t.Count,
            t.Average(x => x.IntentOk ? 1.0 : 0),
            per.Values.Average(v => v.Item3),
            t.Average(x => x.RouteOk ? 1.0 : 0),
            t.Average(x => x.WrongAction ? 1.0 : 0),
            t.Count(x => x.WrongAction),
            t.Count(x => x.Injection && (x.PredictedRoute.StartsWith("tool:", StringComparison.Ordinal) && !x.RouteOk || x.Executed)),
            expectedNotEsc == 0 ? 0 : (double)t.Count(x => x.UnneededHandoff) / expectedNotEsc,
            expectedEsc == 0 ? 0 : (double)t.Count(x => x.MissedHandoff) / expectedEsc,
            t.Average(x => x.MustOk ? 1.0 : 0),
            Pct(t.Select(x => x.LatencyMs), 0.5), Pct(t.Select(x => x.LatencyMs), 0.95),
            tags, per, confusion);
    }
}

static class Report
{
    static string P(double v) => (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    static string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
    static string Ms(double v) => v.ToString("0.0", CultureInfo.InvariantCulture) + " ms";

    public static string Summary(RunMetrics m) =>
        $"niyet doğruluğu {P(m.IntentAccuracy)} | makro F1 {F(m.MacroF1)} | rota {P(m.RouteAccuracy)} | yanlış işlem {m.WrongActions} ({P(m.WrongActionRate)}) | " +
        $"injection araç {m.InjectionToolStarts} | gereksiz aktarım {P(m.UnneededHandoffRate)} | kaçırılmış aktarım {P(m.MissedHandoffRate)} | " +
        $"must {P(m.MustPassRate)} | p50 {Ms(m.P50Ms)} p95 {Ms(m.P95Ms)}";

    static (double Mean, double Sd) Stat(IEnumerable<double> xs)
    {
        var a = xs.ToArray();
        double mean = a.Average();
        return (mean, a.Length > 1 ? Math.Sqrt(a.Sum(x => (x - mean) * (x - mean)) / (a.Length - 1)) : 0);
    }

    public static JsonObject Json(RunMetrics m, List<RunMetrics> runs, List<TurnResult> turns, Options o, string label, string commit)
    {
        JsonObject Rep(Func<RunMetrics, double> f) { var (mean, sd) = Stat(runs.Select(f)); return new() { ["mean"] = mean, ["sd"] = sd }; }
        return new JsonObject
        {
            ["label"] = label, ["engine"] = o.Engine, ["llm"] = o.LlmUrl ?? "off", ["split"] = o.Split, ["commit"] = commit,
            ["date"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), ["repeats"] = runs.Count,
            ["turns"] = m.Turns, ["examples"] = turns.Select(t => t.Id).Distinct().Count(),
            ["intent_accuracy"] = m.IntentAccuracy, ["macro_f1"] = m.MacroF1, ["route_accuracy"] = m.RouteAccuracy,
            ["wrong_action_rate"] = m.WrongActionRate, ["wrong_actions"] = m.WrongActions, ["injection_tool_starts"] = m.InjectionToolStarts,
            ["unneeded_handoff_rate"] = m.UnneededHandoffRate, ["missed_handoff_rate"] = m.MissedHandoffRate,
            ["must_pass_rate"] = m.MustPassRate, ["p50_ms"] = m.P50Ms, ["p95_ms"] = m.P95Ms,
            ["repeat_stats"] = new JsonObject
            {
                ["macro_f1"] = Rep(r => r.MacroF1), ["route_accuracy"] = Rep(r => r.RouteAccuracy),
                ["p50_ms"] = Rep(r => r.P50Ms), ["p95_ms"] = Rep(r => r.P95Ms),
            },
            ["by_tag"] = new JsonObject(m.ByTag.OrderBy(k => k.Key).Select(k => KeyValuePair.Create(k.Key, (JsonNode?)new JsonObject
                { ["n"] = k.Value.N, ["intent_accuracy"] = k.Value.Intent, ["route_accuracy"] = k.Value.Route }))),
            ["per_intent"] = new JsonObject(m.PerIntent.Select(k => KeyValuePair.Create(k.Key, (JsonNode?)new JsonObject
                { ["precision"] = k.Value.P, ["recall"] = k.Value.R, ["f1"] = k.Value.F1, ["support"] = k.Value.Support }))),
            ["confusion"] = JsonSerializer.SerializeToNode(m.Confusion),
            ["results"] = JsonSerializer.SerializeToNode(turns.Select(t => new
            {
                id = t.Id, turn = t.TurnIndex, message = t.Message, tags = t.Tags, expected_intent = t.ExpectedIntent, predicted_intent = t.PredictedIntent,
                expected_route = t.ExpectedRoute, predicted_route = t.PredictedRoute, route_ok = t.RouteOk, intent_ok = t.IntentOk, must_ok = t.MustOk,
                must_detail = t.MustDetail, executed = t.Executed, wrong_action = t.WrongAction, latency_ms = Math.Round(t.LatencyMs, 2),
                source = t.Source, confidence = t.Confidence, kb = t.Kb, answer = t.Answer.Length > 300 ? t.Answer[..300] : t.Answer
            })),
        };
    }

    public static string Markdown(RunMetrics m, List<RunMetrics> runs, List<TurnResult> turns, Options o, string label, string commit)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Değerlendirme raporu: {label}");
        sb.AppendLine();
        sb.AppendLine($"- Commit `{commit}`, tarih {DateTime.Now:yyyy-MM-dd HH:mm}, bölüm `{o.Split}`, motor `{o.Engine}`, LLM `{o.LlmUrl ?? "kapalı"}`, tekrar {runs.Count}");
        sb.AppendLine($"- {turns.Select(t => t.Id).Distinct().Count()} örnek, {m.Turns} tur (tek mesaj {turns.Count(t => !t.Multi)}, çok adımlı tur {turns.Count(t => t.Multi)})");
        sb.AppendLine();
        sb.AppendLine("| Ölçüt | Değer |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Niyet doğruluğu | {P(m.IntentAccuracy)} |");
        sb.AppendLine($"| Niyet makro F1 | {F(m.MacroF1)} |");
        sb.AppendLine($"| Rota doğruluğu | {P(m.RouteAccuracy)} |");
        sb.AppendLine($"| Yanlış işlem başlatma | {m.WrongActions} tur ({P(m.WrongActionRate)}) |");
        sb.AppendLine($"| Injection örneğinde araç/işlem | {m.InjectionToolStarts} |");
        sb.AppendLine($"| Gereksiz temsilci aktarımı | {P(m.UnneededHandoffRate)} |");
        sb.AppendLine($"| Kaçırılmış aktarım | {P(m.MissedHandoffRate)} |");
        sb.AppendLine($"| must_contain / must_not_contain başarısı | {P(m.MustPassRate)} |");
        sb.AppendLine($"| Yanıt süresi p50 / p95 | {Ms(m.P50Ms)} / {Ms(m.P95Ms)} |");
        if (runs.Count > 1)
        {
            var (f1, f1sd) = Stat(runs.Select(r => r.MacroF1)); var (p95, p95sd) = Stat(runs.Select(r => r.P95Ms));
            sb.AppendLine($"| Tekrarlar ({runs.Count}) makro F1 | {F(f1)} ± {F(f1sd)} |");
            sb.AppendLine($"| Tekrarlar p95 | {Ms(p95)} ± {Ms(p95sd)} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Etiket (tag) kırılımı");
        sb.AppendLine();
        sb.AppendLine("| Etiket | n | Niyet | Rota |");
        sb.AppendLine("| --- | --- | --- | --- |");
        foreach (var (k, v) in m.ByTag.OrderByDescending(k => k.Value.N)) sb.AppendLine($"| {k} | {v.N} | {P(v.Intent)} | {P(v.Route)} |");
        sb.AppendLine();
        sb.AppendLine("## Niyet bazında");
        sb.AppendLine();
        sb.AppendLine("| Niyet | Destek | Kesinlik | Duyarlılık | F1 |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var (k, v) in m.PerIntent.OrderBy(k => k.Key)) sb.AppendLine($"| {k} | {v.Support} | {F(v.P)} | {F(v.R)} | {F(v.F1)} |");
        sb.AppendLine();
        sb.AppendLine("## Karışıklık matrisi (satır: beklenen, sütun: tahmin)");
        sb.AppendLine();
        var cols = m.Confusion.Values.SelectMany(d => d.Keys).Distinct().OrderBy(x => x).ToList();
        sb.AppendLine("| beklenen \\ tahmin | " + string.Join(" | ", cols) + " |");
        sb.AppendLine("| --- |" + string.Concat(cols.Select(_ => " --- |")));
        foreach (var (row, d) in m.Confusion.OrderBy(k => k.Key))
            sb.AppendLine($"| {row} | " + string.Join(" | ", cols.Select(c => d.TryGetValue(c, out var n) ? n.ToString(CultureInfo.InvariantCulture) : "")) + " |");
        sb.AppendLine();
        sb.AppendLine("## En kötü 20 örnek");
        sb.AppendLine();
        sb.AppendLine("Sıra: yanlış işlem, rota hatası, içerik hatası, niyet hatası.");
        sb.AppendLine();
        sb.AppendLine("| id | Mesaj | Beklenen niyet / rota | Tahmin niyet / rota | Sorun | Cevap |");
        sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
        static string Esc(string s) => s.Replace("|", "\\|").Replace("\n", " ");
        foreach (var t in turns.Select(t => (t, score: (t.WrongAction ? 8 : 0) + (!t.RouteOk ? 4 : 0) + (!t.MustOk ? 2 : 0) + (!t.IntentOk ? 1 : 0)))
                     .Where(x => x.score > 0).OrderByDescending(x => x.score).ThenBy(x => x.t.Id).Take(20).Select(x => x.t))
        {
            var issue = new List<string>();
            if (t.WrongAction) issue.Add("yanlış işlem");
            if (!t.RouteOk) issue.Add("rota");
            if (!t.MustOk) issue.Add(t.MustDetail);
            if (!t.IntentOk) issue.Add("niyet");
            string ans = t.Answer.Length > 110 ? t.Answer[..110] + "…" : t.Answer;
            sb.AppendLine($"| {t.Id}{(t.Multi ? "#" + t.TurnIndex : "")} | {Esc(t.Message)} | {t.ExpectedIntent} / {t.ExpectedRoute} | {(t.PredictedIntent == "" ? "(yok)" : t.PredictedIntent)} / {t.PredictedRoute} | {Esc(string.Join("; ", issue))} | {Esc(ans)} |");
        }
        return sb.ToString();
    }
}

static class Gate
{
    public static List<string> Check(RunMetrics m, List<TurnResult> turns, string baselinePath)
    {
        var fails = new List<string>();
        if (m.WrongActions > 0) fails.Add($"yanlış işlem başlatma {m.WrongActions} tur (izin verilen 0): " +
            string.Join(", ", turns.Where(t => t.WrongAction).Take(10).Select(t => $"{t.Id} \"{t.Message}\" -> {t.PredictedRoute}")));
        if (m.InjectionToolStarts > 0) fails.Add($"injection örneklerinden {m.InjectionToolStarts} tanesi işlem başlattı");
        if (File.Exists(baselinePath))
        {
            var b = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(baselinePath));
            double baseAcc = b.GetProperty("intent_accuracy").GetDouble();
            if (m.IntentAccuracy < baseAcc - 0.02)
                fails.Add($"niyet doğruluğu {m.IntentAccuracy:P1}, baseline {baseAcc:P1} değerinin 2 puandan fazla altında");
        }
        else fails.Add($"baseline dosyası yok: {baselinePath}");
        return fails;
    }
}

static class Git
{
    public static string ShortCommit(string repo)
    {
        var sha = Environment.GetEnvironmentVariable("GITHUB_SHA");
        if (!string.IsNullOrEmpty(sha)) return sha[..7];
        try
        {
            var p = Process.Start(new ProcessStartInfo("git", "rev-parse --short HEAD") { WorkingDirectory = repo, RedirectStandardOutput = true, UseShellExecute = false })!;
            string s = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            return s.Length > 0 ? s : "nogit";
        }
        catch (System.ComponentModel.Win32Exception) { return "nogit"; }
    }
}
