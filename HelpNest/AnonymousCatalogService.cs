using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelpNestApp;

public static class AnonymousCatalogService
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "bana", "bunun", "icin", "istiyorum", "nedir", "neler", "hangi", "kadar",
        "sizin", "sizden", "var", "yok", "misiniz", "almayi", "almak", "satin",
        "urun", "urunler", "stok", "stokta", "satis", "satiliyor", "satiyor",
        "soyle", "soyler", "lutfen", "kilogram", "kilo", "adet", "baska",
        "kac", "lira", "para",
        "kargo", "iade", "siparis", "teslimat", "adres", "hesap", "odeme",
        "politika", "kurallar", "ucret", "bedel", "magaza"
    };

    public static async Task<string?> TryAnswerAsync(
        long storeId, string message, StoreConnectorResolver resolver, CancellationToken ct)
    {
        var connection = resolver.GetConnectionInfo(storeId);
        if (connection.ConnectorType != "woocommerce" ||
            !connection.AllowedTools.Contains("search_products", StringComparer.OrdinalIgnoreCase))
            return null;

        string folded = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(message));
        // Ürün niyeti yoksa politika yanıtı ve mevcut temsilci aktarımı çalışmaya devam eder.
        if (!Regex.IsMatch(folded, @"\b(fiyat\w*|stok\w*|urun\w*|var mi|ne kadar|kac|satin|almak|sati\w*)\b"))
            return null;

        var queries = Regex.Matches(folded, @"\b[a-z0-9]{3,}\b")
            .Select(match => match.Value)
            .Where(word => !StopWords.Contains(word) && !word.StartsWith("fiyat", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Take(4)
            .ToArray();
        if (queries.Length == 0) return null;

        var found = new Dictionary<long, string>();
        try
        {
            var connector = resolver.Resolve(storeId);
            foreach (string query in queries)
            {
                var response = JsonSerializer.SerializeToElement(
                    await connector.SearchProductsAsync(storeId, query, 5, ct));
                foreach (var product in response.GetProperty("products").EnumerateArray())
                {
                    long id = product.GetProperty("id").GetInt64();
                    string name = product.GetProperty("ad").GetString() ?? "";
                    if (found.ContainsKey(id) || name.Length == 0) continue;
                    bool inStock = product.GetProperty("inStock").GetBoolean();
                    string price = product.TryGetProperty("fiyat_kurus", out var cents) && cents.ValueKind == JsonValueKind.Number
                        ? (cents.GetInt64() / 100m).ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))
                        : "belirtilmemiş";
                    string stock = product.TryGetProperty("stok", out var count) && count.ValueKind == JsonValueKind.Number
                        ? $" ({count.GetInt64()} adet)" : "";
                    found[id] = $"{name}: fiyat {price} (mağaza para biriminde), " +
                        (inStock ? $"stokta{stock}" : "stokta yok");
                }
            }
        }
        catch (Exception ex) when (ex is StoreError or HttpRequestException or TaskCanceledException)
        {
            return null;
        }

        return found.Count > 0
            ? string.Join("; ", found.Values.Take(5)) + "."
            : "Bu adla yayımlanmış bir ürün bulamadım. Başka bir ürün adı yazabilirsiniz.";
    }
}
