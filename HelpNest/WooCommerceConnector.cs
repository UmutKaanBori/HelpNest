using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HelpNestApp;

// WooCommerce REST API'yi yalnızca sunucu tarafında kullanır; anahtarlar tarayıcıya gönderilmez.
public sealed class WooCommerceConnector : IStoreConnector
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly AuthenticationHeaderValue? _authorization;
    private readonly string _consumerKey;
    private readonly string _consumerSecret;

    public WooCommerceConnector(string baseUrl, string credentials, HttpClient? http = null)
    {
        _baseUrl = CustomRestConnector.ValidateAndNormalizeBaseUrl(baseUrl);
        var uri = new Uri(_baseUrl);
        if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
            throw new StoreError(400, "WooCommerce API anahtarları için HTTPS gereklidir.");

        var parts = credentials.Split(':', 2);
        if (parts.Length != 2 || !parts[0].StartsWith("ck_", StringComparison.Ordinal) ||
            !parts[1].StartsWith("cs_", StringComparison.Ordinal))
            throw new StoreError(400, "WooCommerce API anahtarları yapılandırılmamış.");

        _consumerKey = parts[0];
        _consumerSecret = parts[1];
        // WooCommerce HTTP üzerinde Basic yerine OAuth 1.0a imzası bekler.
        _authorization = uri.Scheme == Uri.UriSchemeHttps
            ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)))
            : null;
        _http = http ?? SharedHttp;
    }

    public string ConnectorType => "woocommerce";
    public StoreConnectorCapability Capabilities => StoreConnectorCapability.SearchProducts | StoreConnectorCapability.GetProductStock;

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        var url = new Uri(_baseUrl + "/wp-json/wc/v3/" + path);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            _authorization is null ? SignLocalGet(url) : url);
        if (_authorization is not null) request.Headers.Authorization = _authorization;
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.Content.Headers.ContentLength > 2_000_000)
            throw new StoreError(502, "WooCommerce yanıtı boyut sınırını aştı.");
        var raw = await response.Content.ReadAsStringAsync(ct);
        if (raw.Length > 2_000_000)
            throw new StoreError(502, "WooCommerce yanıtı boyut sınırını aştı.");
        if (!response.IsSuccessStatusCode)
            throw new StoreError(502, $"WooCommerce bağlantı hatası: HTTP {(int)response.StatusCode}.");
        try { return JsonSerializer.Deserialize<JsonElement>(raw); }
        catch (JsonException) { throw new StoreError(502, "WooCommerce geçersiz JSON döndürdü."); }
    }

    private Uri SignLocalGet(Uri url)
    {
        // WooCommerce'in RFC 3986 normalizasyonu ile aynı dizgeyi imzala; sırrı URL'ye ekleme.
        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            parameters[Uri.UnescapeDataString(parts[0])] =
                parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
        }
        parameters["oauth_consumer_key"] = _consumerKey;
        parameters["oauth_nonce"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        parameters["oauth_signature_method"] = "HMAC-SHA256";
        parameters["oauth_timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        var encodedPairs = parameters.Select(pair =>
            Uri.EscapeDataString(Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        string stringToSign = "GET&" + Uri.EscapeDataString(url.GetLeftPart(UriPartial.Path)) +
            "&" + string.Join("%26", encodedPairs);
        var signature = Convert.ToBase64String(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(_consumerSecret + "&"), Encoding.UTF8.GetBytes(stringToSign)));
        string query = string.Join("&", parameters.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        return new Uri(url.GetLeftPart(UriPartial.Path) + "?" + query +
            "&oauth_signature=" + Uri.EscapeDataString(signature));
    }

    private static object Product(JsonElement p)
    {
        long id = p.GetProperty("id").GetInt64();
        string name = p.GetProperty("name").GetString() ?? "";
        string priceText = p.TryGetProperty("price", out var price) && price.ValueKind == JsonValueKind.String
            ? price.GetString() ?? "" : "";
        long? priceKurus = decimal.TryParse(priceText, System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? checked((long)decimal.Round(parsed * 100, 0, MidpointRounding.AwayFromZero)) : null;
        string stockStatus = p.TryGetProperty("stock_status", out var status) ? status.GetString() ?? "" : "";
        long? stock = p.TryGetProperty("stock_quantity", out var quantity) && quantity.ValueKind == JsonValueKind.Number
            ? quantity.GetInt64() : null;
        return new { id, ad = name, fiyat_kurus = priceKurus, stok = stock,
            inStock = stockStatus == "instock", stockStatus };
    }

    public async Task<object> SearchProductsAsync(long storeId, string query, int limit = 20, CancellationToken ct = default)
    {
        int count = Math.Clamp(limit, 1, 50);
        var products = await GetAsync($"products?status=publish&per_page={count}&search={Uri.EscapeDataString(query.Trim())}", ct);
        if (products.ValueKind != JsonValueKind.Array) throw new StoreError(502, "WooCommerce ürün listesi geçersiz.");
        return new { storeId, query, count = products.GetArrayLength(), products = products.EnumerateArray().Select(Product).ToArray() };
    }

    public async Task<object> GetProductStockAsync(long storeId, long productId, CancellationToken ct = default)
    {
        if (productId <= 0) throw new StoreError(400, "Geçerli ürün kimliği gerekli.");
        var product = await GetAsync($"products/{productId}", ct);
        if (product.ValueKind != JsonValueKind.Object) throw new StoreError(502, "WooCommerce ürün yanıtı geçersiz.");
        return Product(product);
    }

    private Task<object> Unsupported(string operation) =>
        throw new UnsupportedConnectorOperationException(ConnectorType, operation);

    public Task<object> VerifyCustomerAsync(long storeId, long customerId, string? sessionToken = null, CancellationToken ct = default) => Unsupported(nameof(VerifyCustomerAsync));
    public Task<object> QuoteOrderAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default) => Unsupported(nameof(QuoteOrderAsync));
    public Task<object> CalculateShippingAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default) => Unsupported(nameof(CalculateShippingAsync));
    public Task<object> CreateOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(CreateOrderAsync));
    public Task<object> GetOrdersAsync(long storeId, long customerId, CancellationToken ct = default) => Unsupported(nameof(GetOrdersAsync));
    public Task<object> GetOrderItemsAsync(long storeId, long customerId, long orderId, CancellationToken ct = default) => Unsupported(nameof(GetOrderItemsAsync));
    public Task<object> CancelOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(CancelOrderAsync));
    public Task<object> ChangeAddressAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(ChangeAddressAsync));
    public Task<object> CreateReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(CreateReturnAsync));
    public Task<object> CancelReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(CancelReturnAsync));
    public Task<object> ProcessRefundAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(ProcessRefundAsync));
    public Task<object> GetEligibleCampaignsAsync(long storeId, long customerId, string context = "general", CancellationToken ct = default) => Unsupported(nameof(GetEligibleCampaignsAsync));
    public Task<object> RequestAccountDeletionAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(RequestAccountDeletionAsync));
}
