using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HelpNestApp;

/// <summary>
/// Dosya deposu sözleşmesi (Prompt 09): iade fotoğrafları, politika PDF'leri ve mağaza ML dosyaları mağaza önekiyle saklanır
/// (<c>{storeId}/{kategori}/{ad}</c>). Dosya yolu dışarıya verilmez; erişim imzalı ve süreli bağlantıyla olur.
/// Uygulamalar: <see cref="LocalFileStore"/> (geliştirme). S3 uyumlu depo (R2, MinIO, Azure Blob) bu sürümde yazılmadı.
/// </summary>
public interface IFileStore
{
    Task SaveAsync(long storeId, string category, string name, byte[] content, CancellationToken ct = default);
    Stream? Open(long storeId, string category, string name);
    bool Delete(long storeId, string category, string name);
    /// <summary>Süreli imzalı erişim belirteci: <c>exp.sig</c>.</summary>
    string Sign(long storeId, string category, string name, TimeSpan ttl);
    bool Verify(long storeId, string category, string name, string token);
}

public sealed class LocalFileStore(string root, byte[] signingKey) : IFileStore
{
    static string Safe(string part)
    {
        if (string.IsNullOrWhiteSpace(part) || part != Path.GetFileName(part) || part.Contains("..")) throw new StoreError(400, "Geçersiz dosya adı.");
        return part;
    }

    string PathOf(long storeId, string category, string name) =>
        Path.Combine(root, storeId.ToString(CultureInfo.InvariantCulture), Safe(category), Safe(name));

    public async Task SaveAsync(long storeId, string category, string name, byte[] content, CancellationToken ct = default)
    {
        var path = PathOf(storeId, category, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, ct);
    }

    /// <summary>Önekli yolda yoksa eski düz yerleşime (<c>uploads/{ad}</c>) bakılır; geçiş öncesi dosyalar okunmaya devam eder.</summary>
    public Stream? Open(long storeId, string category, string name)
    {
        var path = PathOf(storeId, category, name);
        if (File.Exists(path)) return File.OpenRead(path);
        var legacy = Path.Combine(root, Safe(name));
        return File.Exists(legacy) ? File.OpenRead(legacy) : null;
    }

    public bool Delete(long storeId, string category, string name)
    {
        var path = PathOf(storeId, category, name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    string Mac(long storeId, string category, string name, long exp) =>
        Convert.ToHexString(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes($"{storeId}|{category}|{name}|{exp}")))[..32].ToLowerInvariant();

    public string Sign(long storeId, string category, string name, TimeSpan ttl)
    {
        long exp = DateTimeOffset.UtcNow.Add(ttl).ToUnixTimeSeconds();
        return $"{exp}.{Mac(storeId, category, name, exp)}";
    }

    public bool Verify(long storeId, string category, string name, string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 2 || !long.TryParse(parts[0], out var exp) || exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[1]), Encoding.ASCII.GetBytes(Mac(storeId, category, name, exp)));
    }
}
