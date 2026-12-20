using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace HelpNestApp;

public static class StoreUrlValidator
{
    public static string ValidateAndNormalizeBaseUrl(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new StoreError(400, "Mağaza API adresi boş olamaz.");

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new StoreError(400, "Mağaza API adresi geçerli bir http veya https URL olmalıdır.");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new StoreError(400, "API adresinde kullanıcı bilgisi (user:pass) bulunamaz.");

        if (!IsAllowedHost(uri.Host))
            throw new StoreError(400, "Güvenlik politikası gereği dahili/yerel ağ adreslerine bağlanılamaz.");

        return uri.ToString().TrimEnd('/');
    }

    static bool IsAllowedHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (IPAddress.TryParse(host, out var ip))
        {
            if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
                return ip.Equals(IPAddress.Loopback) || ip.Equals(IPAddress.IPv6Loopback);
            byte[] bytes = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                if (bytes[0] == 10 || bytes[0] == 127 || bytes[0] == 0) return false;
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
                if (bytes[0] == 192 && bytes[1] == 168) return false;
                if (bytes[0] == 169 && bytes[1] == 254) return false;
            }
            return true;
        }
        return !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);
    }
}

// Bir mağaza bağlayıcısının hangi işlemleri desteklediğini tutan bayraklar.
[Flags]
public enum StoreConnectorCapability
{
    None = 0,
    SearchProducts = 1 << 0,
    GetProductStock = 1 << 1,
    VerifyCustomer = 1 << 2,
    QuoteOrder = 1 << 3,
    CalculateShipping = 1 << 4,
    CreateOrder = 1 << 5,
    GetOrders = 1 << 6,
    GetOrderItems = 1 << 7,
    CancelOrder = 1 << 8,
    ChangeAddress = 1 << 9,
    CreateReturn = 1 << 10,
    CancelReturn = 1 << 11,
    ProcessRefund = 1 << 12,
    GetEligibleCampaigns = 1 << 13,
    RequestAccountDeletion = 1 << 14,
    // Prompt 10: doğrulanmış müşteri araçları (All içinde değildir; bağlayıcı açıkça bildirir).
    ListCustomerOrders = 1 << 15,
    GetOrderStatus = 1 << 16,
    RequestReturn = 1 << 17,
    CustomerOrderTools = ListCustomerOrders | GetOrderStatus | RequestReturn,
    All = SearchProducts | GetProductStock | VerifyCustomer | QuoteOrder |
          CalculateShipping | CreateOrder | GetOrders | GetOrderItems |
          CancelOrder | ChangeAddress | CreateReturn | CancelReturn |
          ProcessRefund | GetEligibleCampaigns | RequestAccountDeletion
}

// Mağaza bazlı bağlantı kaydının temel modeli (gizli anahtar düz metin tutulmaz).
public sealed record StoreConnectionInfo(
    long StoreId,
    string ConnectorType,
    string StoreDomain,
    string ApiBaseUrl,
    string CredentialRef,
    string Status,
    IReadOnlyList<string> AllowedTools,
    DateTimeOffset? LastTestedAt,
    string? LastError
);

// Bağlayıcının desteklemediği bir metot çağrıldığında açık hata fırlatır.
public sealed class UnsupportedConnectorOperationException(string connectorType, string operationName)
    : Exception($"'{connectorType}' bağlayıcısı '{operationName}' işlemini desteklemiyor.")
{
    public int Status { get; } = 501;
    public string ConnectorType { get; } = connectorType;
    public string OperationName { get; } = operationName;
}

// Tüm mağaza bağlayıcılarının uyması gereken ortak sözleşme.
public interface IStoreConnector
{
    string ConnectorType { get; }
    StoreConnectorCapability Capabilities { get; }

    bool Supports(StoreConnectorCapability capability) => (Capabilities & capability) == capability;

    Task<object> SearchProductsAsync(long storeId, string query, int limit = 20, CancellationToken ct = default);
    Task<object> GetProductStockAsync(long storeId, long productId, CancellationToken ct = default);
    Task<object> VerifyCustomerAsync(long storeId, long customerId, string? sessionToken = null, CancellationToken ct = default);
    Task<object> QuoteOrderAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default);
    Task<object> CalculateShippingAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default);
    Task<object> CreateOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default);
    Task<object> GetOrdersAsync(long storeId, long customerId, CancellationToken ct = default);
    Task<object> GetOrderItemsAsync(long storeId, long customerId, long orderId, CancellationToken ct = default);
    Task<object> CancelOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default);
    Task<object> ChangeAddressAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default);
    Task<object> CreateReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default);
    Task<object> CancelReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default);
    Task<object> ProcessRefundAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default);
    Task<object> GetEligibleCampaignsAsync(long storeId, long customerId, string context = "general", CancellationToken ct = default);
    Task<object> RequestAccountDeletionAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default);

    // Prompt 10: salt okunur sipariş araçları ve para hareketi olmayan iade talebi. Sipariş müşteriye ait değilse StoreError(404).
    Task<IReadOnlyList<CustomerOrder>> ListCustomerOrdersAsync(long storeId, long customerId, CancellationToken ct = default);
    Task<CustomerOrder> GetOrderStatusAsync(long storeId, long customerId, long orderId, CancellationToken ct = default);
    Task<ReturnRequestResult> RequestReturnAsync(long storeId, long customerId, long orderId, string reason, string idempotencyKey, CancellationToken ct = default);
}
