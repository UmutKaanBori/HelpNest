using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;



namespace HelpNestApp;

// Harici REST API sunan mağazalar için HTTP adaptörü.
public sealed class CustomRestConnector : IStoreConnector
{
    static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    readonly string _baseUrl;
    readonly string _apiKey;
    readonly string _bearerToken;

    public CustomRestConnector(string baseUrl, string? apiKey = null, string? bearerToken = null, StoreConnectorCapability capabilities = StoreConnectorCapability.All)
    {
        _baseUrl = ValidateAndNormalizeBaseUrl(baseUrl);
        _apiKey = (apiKey ?? "").Trim();
        _bearerToken = (bearerToken ?? "").Trim();
        Capabilities = capabilities;
    }

    public string ConnectorType => "custom_rest";
    public StoreConnectorCapability Capabilities { get; }

    public static string ValidateAndNormalizeBaseUrl(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new StoreError(400, "Mağaza API adresi boş olamaz.");

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new StoreError(400, "Mağaza API adresi geçerli bir http veya https URL olmalıdır.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new StoreError(400, "API adresinde kullanıcı bilgisi (user:pass) bulunamaz.");

        if (!IsAllowedHost(uri.Host))
            throw new StoreError(400, "Güvenlik politikası gereği dahili/yerel ağ adreslerine bağlanılamaz.");

        return uri.ToString().TrimEnd('/');
    }

    static bool IsAllowedHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        if (IPAddress.TryParse(host, out var ip))
        {
            if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
                return ip.Equals(IPAddress.Loopback) || ip.Equals(IPAddress.IPv6Loopback);

            byte[] bytes = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                // 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16 (metadata/link-local), 0.0.0.0
                if (bytes[0] == 10 || bytes[0] == 127 || bytes[0] == 0) return false;
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
                if (bytes[0] == 192 && bytes[1] == 168) return false;
                if (bytes[0] == 169 && bytes[1] == 254) return false;
            }
            return true;
        }

        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    void EnsureCapability(StoreConnectorCapability cap, string operationName)
    {
        if (!((IStoreConnector)this).Supports(cap))
            throw new UnsupportedConnectorOperationException(ConnectorType, operationName);
    }

    HttpRequestMessage BuildRequest(HttpMethod method, string relativePath, object? body = null, string? idempotencyKey = null, long? customerId = null, string? sessionToken = null)
    {
        string path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        var req = new HttpRequestMessage(method, _baseUrl + path);

        if (!string.IsNullOrEmpty(_apiKey))
            req.Headers.TryAddWithoutValidation("X-Store-Api-Key", _apiKey);
        if (!string.IsNullOrEmpty(_bearerToken))
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _bearerToken);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
            req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (customerId.HasValue && customerId.Value > 0)
            req.Headers.TryAddWithoutValidation("X-Customer-Id", customerId.Value.ToString());
        if (!string.IsNullOrWhiteSpace(sessionToken))
            req.Headers.TryAddWithoutValidation("X-Customer-Session", sessionToken);

        if (body != null)
        {
            string json = body is JsonElement je ? je.GetRawText() : JsonSerializer.Serialize(body);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return req;
    }

    async Task<object> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        string raw = await resp.Content.ReadAsStringAsync(cts.Token);
        if (raw.Length > 2_000_000)
            throw new StoreError(502, "Dış mağaza yanıtı boyut sınırını aştı.");

        if (!resp.IsSuccessStatusCode)
        {
            int code = (int)resp.StatusCode;
            string detail = string.IsNullOrWhiteSpace(raw) ? resp.ReasonPhrase ?? "Dış mağaza hatası" : raw;
            throw new StoreError(code >= 400 && code <= 599 ? code : 502, $"Dış mağaza hatası ({code}): {detail}");
        }

        if (string.IsNullOrWhiteSpace(raw))
            return new { ok = true };

        try
        {
            return JsonSerializer.Deserialize<JsonElement>(raw);
        }
        catch
        {
            return new { ok = true, raw };
        }
    }

    public Task<object> SearchProductsAsync(long storeId, string query, int limit = 20, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.SearchProducts, nameof(SearchProductsAsync));
        string q = Uri.EscapeDataString((query ?? "").Trim());
        int safeLimit = Math.Clamp(limit, 1, 50);
        var req = BuildRequest(HttpMethod.Get, $"/connector/products/search?storeId={storeId}&q={q}&limit={safeLimit}");
        return SendAsync(req, ct);
    }

    public Task<object> GetProductStockAsync(long storeId, long productId, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.GetProductStock, nameof(GetProductStockAsync));
        var req = BuildRequest(HttpMethod.Get, $"/connector/products/{productId}/stock?storeId={storeId}");
        return SendAsync(req, ct);
    }

    public Task<object> VerifyCustomerAsync(long storeId, long customerId, string? sessionToken = null, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.VerifyCustomer, nameof(VerifyCustomerAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/customers/verify", new { storeId, customerId, sessionToken }, customerId: customerId, sessionToken: sessionToken);
        return SendAsync(req, ct);
    }

    public Task<object> QuoteOrderAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.QuoteOrder, nameof(QuoteOrderAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/orders/quote", new { storeId, customerId, payload }, customerId: customerId);
        return SendAsync(req, ct);
    }

    public Task<object> CalculateShippingAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.CalculateShipping, nameof(CalculateShippingAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/shipping/calculate", new { storeId, customerId, payload }, customerId: customerId);
        return SendAsync(req, ct);
    }

    public Task<object> CreateOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.CreateOrder, nameof(CreateOrderAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/orders", new { storeId, customerId, payload }, idempotencyKey, customerId);
        return SendAsync(req, ct);
    }

    public Task<object> GetOrdersAsync(long storeId, long customerId, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.GetOrders, nameof(GetOrdersAsync));
        var req = BuildRequest(HttpMethod.Get, $"/connector/orders?storeId={storeId}&customerId={customerId}", customerId: customerId);
        return SendAsync(req, ct);
    }

    public Task<object> GetOrderItemsAsync(long storeId, long customerId, long orderId, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.GetOrderItems, nameof(GetOrderItemsAsync));
        var req = BuildRequest(HttpMethod.Get, $"/connector/orders/{orderId}/items?storeId={storeId}&customerId={customerId}", customerId: customerId);
        return SendAsync(req, ct);
    }

    public Task<object> CancelOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.CancelOrder, nameof(CancelOrderAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/orders/cancel", new { storeId, customerId, payload }, idempotencyKey, customerId);
        return SendAsync(req, ct);
    }

    public Task<object> ChangeAddressAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.ChangeAddress, nameof(ChangeAddressAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/customers/address", new { storeId, customerId, payload }, idempotencyKey, customerId);
        return SendAsync(req, ct);
    }

    public Task<object> CreateReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.CreateReturn, nameof(CreateReturnAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/returns", new { storeId, customerId, payload }, idempotencyKey, customerId);
        return SendAsync(req, ct);
    }

    public Task<object> CancelReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.CancelReturn, nameof(CancelReturnAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/returns/cancel", new { storeId, customerId, payload }, idempotencyKey, customerId);
        return SendAsync(req, ct);
    }

    public Task<object> ProcessRefundAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.ProcessRefund, nameof(ProcessRefundAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/refunds/process", new { storeId, customerId, payload }, idempotencyKey, customerId);
        return SendAsync(req, ct);
    }

    public Task<object> GetEligibleCampaignsAsync(long storeId, long customerId, string context = "general", CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.GetEligibleCampaigns, nameof(GetEligibleCampaignsAsync));
        string ctx = Uri.EscapeDataString((context ?? "general").Trim());
        var req = BuildRequest(HttpMethod.Get, $"/connector/campaigns?storeId={storeId}&customerId={customerId}&context={ctx}", customerId: customerId);
        return SendAsync(req, ct);
    }

    public Task<object> RequestAccountDeletionAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureCapability(StoreConnectorCapability.RequestAccountDeletion, nameof(RequestAccountDeletionAsync));
        var req = BuildRequest(HttpMethod.Post, "/connector/account/delete", new { storeId, customerId, payload }, idempotencyKey, customerId);
        return SendAsync(req, ct);
    }

    // Prompt 10 araçları özel REST sözleşmesinde henüz tanımlı değil.
    public Task<IReadOnlyList<CustomerOrder>> ListCustomerOrdersAsync(long storeId, long customerId, CancellationToken ct = default) =>
        throw new UnsupportedConnectorOperationException(ConnectorType, nameof(ListCustomerOrdersAsync));
    public Task<CustomerOrder> GetOrderStatusAsync(long storeId, long customerId, long orderId, CancellationToken ct = default) =>
        throw new UnsupportedConnectorOperationException(ConnectorType, nameof(GetOrderStatusAsync));
    public Task<ReturnRequestResult> RequestReturnAsync(long storeId, long customerId, long orderId, string reason, string idempotencyKey, CancellationToken ct = default) =>
        throw new UnsupportedConnectorOperationException(ConnectorType, nameof(RequestReturnAsync));
}