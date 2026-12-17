using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HelpNestApp;

public sealed class RegistryEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("task")] public string Task { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("file")] public string File { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("size_bytes")] public long SizeBytes { get; set; }
    [JsonPropertyName("input")] public string Input { get; set; } = "";
    [JsonPropertyName("classes")] public List<string> Classes { get; set; } = [];
    [JsonPropertyName("calibration")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Calibration { get; set; }
    [JsonPropertyName("thresholds")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Thresholds { get; set; }
    [JsonPropertyName("metrics")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Metrics { get; set; }
    [JsonPropertyName("data_card")] public string DataCard { get; set; } = "";
    [JsonPropertyName("model_card")] public string ModelCard { get; set; } = "";
    [JsonPropertyName("created_at")] public string CreatedAt { get; set; } = "";
}

/// <summary>
/// model/registry.json: her modelin sürümü, dosyası, SHA-256 özeti, kalibrasyonu, metrikleri ve durumu (active/shadow/retired).
/// Uygulama bir modeli yüklemeden önce özeti doğrular; uyuşmazsa modeli yüklemez ve sağlık ekranında gösterir.
/// </summary>
public sealed class ModelRegistry
{
    [JsonPropertyName("schema")] public int Schema { get; set; } = 1;
    [JsonPropertyName("models")] public List<RegistryEntry> Models { get; set; } = [];

    static readonly Dictionary<string, (DateTime Stamp, ModelRegistry Registry)> Cache = [];
    static readonly Dictionary<string, (DateTime Stamp, bool Ok, string Status)> VerifyCache = [];
    static readonly object Gate = new();

    public static string PathOf(string root) => Path.Combine(root, "model", "registry.json");

    public static ModelRegistry Load(string root)
    {
        string path = PathOf(root);
        if (!File.Exists(path)) return new();
        var stamp = File.GetLastWriteTimeUtc(path);
        lock (Gate)
        {
            if (Cache.TryGetValue(path, out var c) && c.Stamp == stamp) return c.Registry;
            var reg = JsonSerializer.Deserialize<ModelRegistry>(File.ReadAllText(path)) ?? new();
            Cache[path] = (stamp, reg);
            return reg;
        }
    }

    public RegistryEntry? Active(string name) => Models.FirstOrDefault(m => m.Name == name && m.Status == "active");
    public RegistryEntry? Shadow(string name) => Models.FirstOrDefault(m => m.Name == name && m.Status == "shadow");

    /// <summary>Dosya var mı ve SHA-256 kayıtla aynı mı. Sonuç dosya değişene kadar önbelleklenir.</summary>
    public static bool Verify(string root, RegistryEntry entry, out string status)
    {
        string file = Path.Combine(root, entry.File);
        if (!System.IO.File.Exists(file)) { status = "dosya yok: " + entry.File; return false; }
        var stamp = System.IO.File.GetLastWriteTimeUtc(file);
        string key = file + "|" + entry.Sha256;
        lock (Gate)
            if (VerifyCache.TryGetValue(key, out var v) && v.Stamp == stamp) { status = v.Status; return v.Ok; }
        string actual;
        using (var s = System.IO.File.OpenRead(file)) actual = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
        bool ok = string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase);
        status = ok ? "özet doğrulandı" : $"özet uyuşmuyor (kayıt {entry.Sha256[..Math.Min(12, entry.Sha256.Length)]}…, dosya {actual[..12]}…)";
        lock (Gate) VerifyCache[key] = (stamp, ok, status);
        return ok;
    }

    /// <summary>Gölge (shadow) modeli etkinleştirir: önceki etkin model "retired" olur. Aday özeti doğrulanmadan değişiklik yapılmaz.</summary>
    public static RegistryEntry Promote(string root, string name)
    {
        lock (Gate)
        {
            string path = PathOf(root);
            var reg = JsonSerializer.Deserialize<ModelRegistry>(File.ReadAllText(path)) ?? new();
            var shadow = reg.Shadow(name) ?? throw new StoreError(404, "Etkinleştirilecek aday (shadow) model yok.");
            if (!Verify(root, shadow, out var status)) throw new StoreError(409, "Aday model doğrulanamadı: " + status);
            foreach (var m in reg.Models.Where(m => m.Name == name && m.Status == "active")) m.Status = "retired";
            shadow.Status = "active";
            File.WriteAllText(path, JsonSerializer.Serialize(reg, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Cache.Remove(path);
            return shadow;
        }
    }

    /// <summary>Sağlık ekranı için her modelin durumu.</summary>
    public static IEnumerable<object> Health(string root)
    {
        foreach (var m in Load(root).Models)
        {
            bool ok = Verify(root, m, out var status);
            yield return new { m.Name, m.Version, m.Task, m.Status, m.File, ok, verification = status };
        }
    }
}
