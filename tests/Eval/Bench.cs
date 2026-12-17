using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HelpNestApp;

namespace HelpNestEval;

/// <summary>
/// Sınıflandırıcı mikro ölçümü: mesaj başına çıkarım süresi (p50/p95), yükleme sonrası bellek artışı, model boyutu.
///   dotnet run --project tests/Eval -- --bench
/// Girdi: eval dev mesajları (3 tekrar). Çıktı: eval/results/bench.json
/// </summary>
public static class Bench
{
    public static int Run(string repo)
    {
        var texts = File.ReadAllLines(Path.Combine(repo, "eval", "conversations.jsonl"), Encoding.UTF8).Where(l => l.Trim().Length > 0)
            .Select(l => JsonSerializer.Deserialize<JsonElement>(l)).Where(e => e.GetProperty("split").GetString() == "dev")
            .Select(e => e.TryGetProperty("message", out var m) ? m.GetString()! : e.GetProperty("turns")[0].GetProperty("message").GetString()!).ToList();
        var result = new JsonObject { ["date"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), ["messages"] = texts.Count, ["repeats"] = 3,
            ["machine"] = $"{Environment.ProcessorCount} mantıksal çekirdek, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}" };

        long Mem() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); var p = Process.GetCurrentProcess(); p.Refresh(); return p.WorkingSet64; }
        void Measure(string name, Func<IIntentClassifier?> load, long sizeBytes)
        {
            long before = Mem();
            var c = load();
            if (c == null) { result[name] = new JsonObject { ["status"] = "yüklenemedi" }; return; }
            long after = Mem();
            c.Predict("ısınma");
            var lat = new List<double>();
            for (int r = 0; r < 3; r++)
                foreach (var t in texts) { var sw = Stopwatch.StartNew(); c.Predict(t); lat.Add(sw.Elapsed.TotalMilliseconds); }
            lat.Sort();
            double P(double q) => lat[(int)(q * (lat.Count - 1))];
            result[name] = new JsonObject { ["p50_ms"] = P(0.5), ["p95_ms"] = P(0.95), ["mean_ms"] = lat.Average(), ["ram_delta_mb"] = (after - before) / 1048576.0, ["model_bytes"] = sizeBytes };
            Console.WriteLine($"{name,-8} p50 {P(0.5):0.00} ms  p95 {P(0.95):0.00} ms  bellek +{(after - before) / 1048576.0:0} MB  boyut {sizeBytes / 1e6:0.0} MB");
        }
        long Size(params string[] files) => files.Sum(f => File.Exists(Path.Combine(repo, f)) ? new FileInfo(Path.Combine(repo, f)).Length : 0);
        Measure("lr", () => IntentModel.TryLoad(repo, out _), Size("model/intent/intent-lr-v1.json"));
        Measure("e5", () => E5IntentModel.TryLoad(repo, out _), Size("model/intent/intent-e5-v1.json", "model/embedding/multilingual-e5-small/model_int8.onnx", "model/embedding/multilingual-e5-small/tokenizer.json"));
        File.WriteAllText(Path.Combine(repo, "eval", "results", "bench.json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        return 0;
    }
}
