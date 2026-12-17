using System.Text.Json;
using HelpNestApp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

/// <summary>Görsel iade modeli MLOps testleri (Prompt 06): kapsam dışı, sıcaklık, eşik önerisi, kayıt defteri, gölge mod.</summary>
static class VisionTests
{
    static byte[] Jpeg(Func<int, int, Rgb24> pixel, int size = 320)
    {
        using var im = new Image<Rgb24>(size, size);
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) im[x, y] = pixel(x, y);
        using var m = new MemoryStream(); im.SaveAsJpeg(m); return m.ToArray();
    }

    public static void Run(string root, Action<bool, string> check)
    {
        // Sıcaklık: T=1 değiştirmez, T>1 dağılımı yumuşatır, sıra korunur.
        float[] p = [0.7f, 0.2f, 0.1f];
        var same = VisionMlOps.ApplyTemperature(p, 1);
        var soft = VisionMlOps.ApplyTemperature(p, 2);
        check(Math.Abs(same[0] - 0.7) < 1e-6 && soft[0] < 0.7 && soft[0] > soft[1] && Math.Abs(soft.Sum() - 1) < 1e-9, "temperature scaling softens probabilities and keeps the ranking");

        // Eşik önerisi: < 30 karar → öneri yok; yeterli kararda maliyet oranına göre eşik.
        var few = Enumerable.Range(0, 10).Select(i => (0.9, true)).ToList();
        check(!VisionMlOps.Suggest(few, 5, 0.8).Available, "threshold suggestion is withheld below 30 agent decisions");
        var rng = new Random(3);
        var many = Enumerable.Range(0, 60).Select(i => { bool ok = i % 2 == 0; return (ok ? 0.75 + rng.NextDouble() * 0.24 : 0.5 + rng.NextDouble() * 0.35, ok); }).ToList();
        var strict = VisionMlOps.Suggest(many, 20, 0.8);
        var lenient = VisionMlOps.Suggest(many, 0.2, 0.8);
        check(strict.Available && lenient.Available && strict.Threshold >= lenient.Threshold && strict.FalseApprovals <= lenient.FalseApprovals,
            $"higher false-approval cost suggests a stricter threshold ({lenient.Threshold} → {strict.Threshold})");

        if (!File.Exists(Path.Combine(root, "model", "best.onnx"))) { Console.WriteLine("SKIP görsel model testleri: best.onnx yok"); return; }
        using var vision = new VisionService(root);
        var gray = vision.Analyze(Jpeg((x, y) => new Rgb24(128, 128, 128)));
        var dark = vision.Analyze(Jpeg((x, y) => new Rgb24(8, 6, 5)));
        var noise = new Random(7);
        var random = vision.Analyze(Jpeg((x, y) => new Rgb24((byte)noise.Next(256), (byte)noise.Next(256), (byte)noise.Next(256))));
        check(gray.OutOfScope && dark.OutOfScope && dark.OodReasons.Any(r => r.Contains("karanlık")),
            $"blank and dark photos are flagged out of scope ({string.Join(" ", dark.OodReasons)})");
        check(VisionMlOps.DecisionInput(gray).Confidence == 0 && VisionMlOps.DecisionInput(dark).Confidence == 0 && VisionMlOps.DecisionInput(random).Confidence <= random.Confidence,
            "out-of-scope photos enter the refund rule with confidence 0, so no automatic approval");
        check(gray.ModelVersion == "1.0.0" && gray.Temperature > 0, "vision model is loaded through the registry with its calibration temperature");

        // Kayıt defteri uyuşmazlığı ve gölge mod: geçici kök dizin.
        string tmp = Path.Combine(root, ".test-runs", "vision-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(tmp, "model"));
        foreach (var f in new[] { "best.onnx", "best_classes.json" }) File.Copy(Path.Combine(root, "model", f), Path.Combine(tmp, "model", f));
        File.Copy(Path.Combine(tmp, "model", "best.onnx"), Path.Combine(tmp, "model", "best-candidate.onnx"));
        var reg = JsonSerializer.Deserialize<ModelRegistry>(File.ReadAllText(ModelRegistry.PathOf(root)))!;
        var active = reg.Active("vision-produce")!;
        void Write(params RegistryEntry[] e) => File.WriteAllText(ModelRegistry.PathOf(tmp), JsonSerializer.Serialize(new ModelRegistry { Models = [.. e] }));
        RegistryEntry Clone(string status, string file, string version, string sha) => new() { Name = active.Name, Version = version, Status = status, File = file, Sha256 = sha, Task = active.Task };
        Write(Clone("active", "model/best.onnx", "1.0.0", new string('0', 64)));
        using (var bad = new VisionService(tmp))
        {
            var r = bad.Analyze(Jpeg((x, y) => new Rgb24((byte)x, (byte)y, 90)));
            check(!r.ModelOk && VisionMlOps.DecisionInput(r).Confidence == 0, "vision model with a mismatching SHA-256 is not loaded; returns go to an agent");
        }
        Write(Clone("active", "model/best.onnx", "1.0.0", active.Sha256), Clone("shadow", "model/best-candidate.onnx", "1.1.0-aday", active.Sha256));
        using (var shadowed = new VisionService(tmp))
        {
            var r = shadowed.Analyze(Jpeg((x, y) => new Rgb24((byte)(x / 2 + 60), (byte)(y / 3 + 40), 30)));
            check(r.ModelOk && r.Shadow != null && r.Shadow.Version == "1.1.0-aday" && r.Shadow.Label == r.Label,
                "shadow model predicts on every analysis without changing the active decision");
        }
        var promoted = ModelRegistry.Promote(tmp, "vision-produce");
        var after = JsonSerializer.Deserialize<ModelRegistry>(File.ReadAllText(ModelRegistry.PathOf(tmp)))!;
        check(promoted.Version == "1.1.0-aday" && after.Active("vision-produce")!.Version == "1.1.0-aday"
              && after.Models.Single(m => m.Version == "1.0.0").Status == "retired", "promoting the shadow model retires the previous active model");
        try { ModelRegistry.Promote(tmp, "vision-produce"); check(false, "second promotion"); }
        catch (StoreError e) { check(e.Status == 404, "promotion without a shadow candidate is refused"); }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
