using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HelpNestApp;

// WooCommerce REST API'yi yalnızca sunucu tarafında kullanır; anahtarlar tarayıcıya gönderilmez.
// Dayanıklılık (Prompt 10): deneme başına zaman aşımı, 429/5xx/ağ hatasında üstel beklemeyle yeniden deneme, adres başına devre kesici.
public sealed class WooCommerceConnector : IStoreConnector
{
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly AuthenticationHeaderValue? _authorization;
    private readonly string _consumerKey;
    private readonly string _consumerSecret;

    public static int MaxAttempts { get; set; } = 3;
    public static TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public static TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(250);
    public static int BreakerThreshold { get; set; } = 5;
    public static TimeSpan BreakerOpenFor { get; set; } = TimeSpan.FromSeconds(30);

    sealed class Breaker { public int Failures; public DateTimeOffset OpenUntil; }
    static readonly ConcurrentDictionary<string, Breaker> Breakers = new();
    public static void ResetBreakers() => Breakers.Clear();
    public static bool IsOpen(string baseUrl) =>
        Breakers.TryGetValue(CustomRestConnector.ValidateAndNormalizeBaseUrl(baseUrl), out var b) && b.OpenUntil > DateTimeOffset.UtcNow;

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
    public StoreConnectorCapability Capabilities => StoreConnectorCapability.SearchProducts | StoreConnectorCapability.GetProductStock |
        StoreConnectorCapability.CustomerOrderTools;

    private Task<JsonElement> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var breaker = Breakers.GetOrAdd(_baseUrl, _ => new Breaker());
        if (breaker.OpenUntil > DateTimeOffset.UtcNow)
            throw new StoreError(503, "Mağaza sistemine şu an ulaşılamıyor (devre kesici açık).");
        StoreError? last = null;
        for (int attempt = 0; attempt < Math.Max(1, MaxAttempts); attempt++)
        {
            if (attempt > 0) await Task.Delay(BaseDelay * Math.Pow(2, attempt - 1), ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(AttemptTimeout);
            try
            {
                var (status, raw, retryAfter, _) = await SendOnceAsync(method, path, body, timeout.Token);
                if (status == HttpStatusCode.TooManyRequests || (int)status >= 500)
                {
                    last = new StoreError(503, $"WooCommerce geçici hata: HTTP {(int)status}.");
                    if (retryAfter is { } wait && wait > TimeSpan.Zero && attempt + 1 < MaxAttempts)
                        await Task.Delay(wait < TimeSpan.FromSeconds(2) ? wait : TimeSpan.FromSeconds(2), ct);
                    continue;
                }
                Interlocked.Exchange(ref breaker.Failures, 0);
                if (status == HttpStatusCode.NotFound) throw new StoreError(404, "Kayıt bulunamadı.");
                if ((int)status >= 400) throw new StoreError(502, $"WooCommerce bağlantı hatası: HTTP {(int)status}.");
                try { return JsonSerializer.Deserialize<JsonElement>(raw); }
                catch (JsonException) { throw new StoreError(502, "WooCommerce geçersiz JSON döndürdü."); }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                last = new StoreError(503, "WooCommerce zaman aşımı.");
            }
            catch (HttpRequestException e)
            {
                last = new StoreError(503, "WooCommerce'e bağlanılamadı: " + e.Message);
            }
        }
        if (Interlocked.Increment(ref breaker.Failures) >= BreakerThreshold)
            breaker.OpenUntil = DateTimeOffset.UtcNow + BreakerOpenFor;
        throw last ?? new StoreError(503, "WooCommerce yanıt vermedi.");
    }

    private async Task<(HttpStatusCode Status, string Raw, TimeSpan? RetryAfter, long? Total)> SendOnceAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var url = new Uri(_baseUrl + "/wp-json/wc/v3/" + path);
        var target = _authorization is null ? SignLocal(method, url) : url;
        using var request = new HttpRequestMessage(method, Transport(target));
        if (_authorization is not null) request.Headers.Authorization = _authorization;
        if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.Content.Headers.ContentLength > 2_000_000)
            throw new StoreError(502, "WooCommerce yanıtı boyut sınırını aştı.");
        var raw = await response.Content.ReadAsStringAsync(ct);
        if (raw.Length > 2_000_000)
            throw new StoreError(502, "WooCommerce yanıtı boyut sınırını aştı.");
        long? total = response.Headers.TryGetValues("X-WP-Total", out var tv) && long.TryParse(tv.FirstOrDefault(), out var tn) ? tn : null;
        return (response.StatusCode, raw, response.Headers.RetryAfter?.Delta, total);
    }

    /// <summary>
    /// Yalnızca geliştirme: HELPNEST_WOO_TRANSPORT="http://127.0.0.1:8090=http://127.0.0.1:8092" ile istek ikinci bir PHP sunucusuna
    /// gönderilir. Windows'taki tek iş parçacıklı PHP sunucusu, kendisinden gelen isteğin HelpNest'ten geri çağrısını bekleyip kilitlenmesin diye.
    /// İmza genel adres üzerinden hesaplanır (WooCommerce imzayı kendi home_url'üne göre doğrular). Yalnızca yerel adresler eşlenir.
    /// </summary>
    private static Uri Transport(Uri signed)
    {
        string? map = Environment.GetEnvironmentVariable("HELPNEST_WOO_TRANSPORT");
        if (string.IsNullOrWhiteSpace(map)) return signed;
        foreach (var pair in map.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2 || !Uri.TryCreate(parts[0], UriKind.Absolute, out var from) || !Uri.TryCreate(parts[1], UriKind.Absolute, out var to)
                || !from.IsLoopback || !to.IsLoopback) continue;
            if (signed.GetLeftPart(UriPartial.Authority).Equals(from.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                return new Uri(to.GetLeftPart(UriPartial.Authority) + signed.PathAndQuery);
        }
        return signed;
    }

    private Uri SignLocal(HttpMethod method, Uri url)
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
        parameters["oauth_timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        var encodedPairs = parameters.Select(pair =>
            Uri.EscapeDataString(Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        string stringToSign = method.Method + "&" + Uri.EscapeDataString(url.GetLeftPart(UriPartial.Path)) +
            "&" + string.Join("%26", encodedPairs);
        var signature = Convert.ToBase64String(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(_consumerSecret + "&"), Encoding.UTF8.GetBytes(stringToSign)));
        string query = string.Join("&", parameters.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        return new Uri(url.GetLeftPart(UriPartial.Path) + "?" + query +
            "&oauth_signature=" + Uri.EscapeDataString(signature));
    }

    static long? Kurus(string text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? checked((long)decimal.Round(parsed * 100, 0, MidpointRounding.AwayFromZero)) : null;

    private static object Product(JsonElement p)
    {
        long id = p.GetProperty("id").GetInt64();
        string name = p.GetProperty("name").GetString() ?? "";
        string priceText = p.TryGetProperty("price", out var price) && price.ValueKind == JsonValueKind.String
            ? price.GetString() ?? "" : "";
        long? priceKurus = Kurus(priceText);
        string stockStatus = p.TryGetProperty("stock_status", out var status) ? status.GetString() ?? "" : "";
        long? stock = p.TryGetProperty("stock_quantity", out var quantity) && quantity.ValueKind == JsonValueKind.Number
            ? quantity.GetInt64() : null;
        return new { id, ad = name, fiyat_kurus = priceKurus, stok = stock,
            inStock = stockStatus == "instock", stockStatus };
    }

    static string StripHtml(string s) => System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", " ")).Trim();

    /// <summary>Prompt 06: arama dizini için yayımlanmış ürünler (ad, açıklama, kategori, etiket). Fiyat ve stok dizine girmez.</summary>
    public async Task<List<CatalogProduct>> ListCatalogAsync(int maxPages = 10, CancellationToken ct = default)
    {
        var list = new List<CatalogProduct>();
        for (int page = 1; page <= maxPages; page++)
        {
            var arr = await GetAsync($"products?status=publish&per_page=100&page={page}", ct);
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0) break;
            foreach (var p in arr.EnumerateArray())
            {
                string Str(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                List<string> Names(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Select(x => x.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "").Where(x => x != "").ToList() : [];
                var cats = Names("categories");
                list.Add(new CatalogProduct(p.GetProperty("id").GetInt64(), Str("sku"), StripHtml(Str("name")), cats.FirstOrDefault() ?? "", Names("tags"),
                    (StripHtml(Str("short_description")) + ". " + StripHtml(Str("description"))).Trim(' ', '.')));
            }
            if (arr.GetArrayLength() < 100) break;
        }
        return list;
    }

    /// <summary>Prompt 06: canlı fiyat ve stok (her öneri ve arama sonucunda; metinden ya da tarayıcıdan hiç alınmaz).</summary>
    public async Task<Dictionary<long, LiveProduct>> LiveProductsAsync(IEnumerable<long> ids, CancellationToken ct = default)
    {
        var idList = ids.Distinct().Take(100).ToList();
        var res = new Dictionary<long, LiveProduct>();
        if (idList.Count == 0) return res;
        var arr = await GetAsync($"products?include={string.Join(",", idList)}&per_page={idList.Count}", ct);
        if (arr.ValueKind != JsonValueKind.Array) throw new StoreError(502, "WooCommerce ürün listesi geçersiz.");
        foreach (var p in arr.EnumerateArray())
        {
            long id = p.GetProperty("id").GetInt64();
            long? price = p.TryGetProperty("price", out var pr) && pr.ValueKind == JsonValueKind.String ? Kurus(pr.GetString() ?? "") : null;
            if (price == null) continue;
            int? stock = p.TryGetProperty("stock_quantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetInt32() : null;
            bool inStock = p.TryGetProperty("stock_status", out var s) && s.GetString() == "instock";
            res[id] = new LiveProduct(id, StripHtml(p.GetProperty("name").GetString() ?? ""), price.Value, inStock, stock);
        }
        return res;
    }

    /// <summary>Prompt 06 yeniden eğitim: son N ayın siparişlerinden yalnızca tarih ve ürün kimlikleri (müşteri adı, adresi, e-postası alınmaz).</summary>
    public async Task<List<(long OrderId, DateTime CreatedUtc, List<long> Products)>> ListOrderBasketsAsync(DateTime afterUtc, int maxPages = 50, CancellationToken ct = default)
    {
        var res = new List<(long, DateTime, List<long>)>();
        string after = Uri.EscapeDataString(afterUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
        for (int page = 1; page <= maxPages; page++)
        {
            var arr = await GetAsync($"orders?after={after}&per_page=100&page={page}&status=completed,processing&_fields=id,date_created_gmt,line_items", ct);
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0) break;
            foreach (var o in arr.EnumerateArray())
            {
                var ids = o.TryGetProperty("line_items", out var li) && li.ValueKind == JsonValueKind.Array
                    ? li.EnumerateArray().Select(x => x.TryGetProperty("product_id", out var p) && p.TryGetInt64(out var v) ? v : 0).Where(v => v > 0).Distinct().ToList() : [];
                DateTime.TryParse(o.TryGetProperty("date_created_gmt", out var d) ? d.GetString() : "", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created);
                if (ids.Count > 0) res.Add((o.GetProperty("id").GetInt64(), created, ids));
            }
            if (arr.GetArrayLength() < 100) break;
        }
        return res;
    }

    /// <summary>Genel bakış satış özeti: tarih aralığındaki siparişler (kimlik, numara, durum, toplam, müşteri kimliği, kalemler, meta). Ad, adres, e-posta alınmaz.</summary>
    public async Task<List<JsonElement>> ListOrdersForSalesAsync(DateTime afterUtc, DateTime beforeUtc, int maxPages = 20, CancellationToken ct = default)
    {
        var list = new List<JsonElement>();
        string after = Uri.EscapeDataString(afterUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
        string before = Uri.EscapeDataString(beforeUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
        for (int page = 1; page <= maxPages; page++)
        {
            var arr = await GetAsync($"orders?after={after}&before={before}&dates_are_gmt=true&per_page=100&page={page}&status=any&_fields=id,number,status,total,currency,customer_id,date_created_gmt,line_items,meta_data,refunds", ct);
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0) break;
            foreach (var o in arr.EnumerateArray()) list.Add(o.Clone());
            if (arr.GetArrayLength() < 100) break;
        }
        return list;
    }

    /// <summary>Prompt 07: ürün yorumları (yorum metni, puan, tarih, ürün). Yorumcu adı ve e-postası istenmez; metin maskelenerek işlenir.</summary>
    public async Task<List<ReviewIn>> ListReviewsAsync(DateTime afterUtc, int maxPages = 20, CancellationToken ct = default)
    {
        var list = new List<ReviewIn>();
        string after = Uri.EscapeDataString(afterUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
        for (int page = 1; page <= maxPages; page++)
        {
            var arr = await GetAsync($"products/reviews?after={after}&per_page=100&page={page}&status=approved&_fields=id,product_id,product_name,review,rating,date_created_gmt", ct);
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0) break;
            foreach (var r in arr.EnumerateArray())
            {
                string text = StripHtml(r.TryGetProperty("review", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString()! : "");
                if (text.Length < 5 || !r.TryGetProperty("product_id", out var pid) || !pid.TryGetInt64(out var pidv)) continue;
                DateTime.TryParse(r.TryGetProperty("date_created_gmt", out var d) ? d.GetString() : "", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at);
                list.Add(new ReviewIn(pidv, StripHtml(r.TryGetProperty("product_name", out var pn) && pn.ValueKind == JsonValueKind.String ? pn.GetString()! : "Ürün " + pidv), text, at, r.TryGetProperty("rating", out var rt) && rt.TryGetInt32(out var rti) ? rti : 0));
            }
            if (arr.GetArrayLength() < 100) break;
        }
        return list;
    }

    /// <summary>Prompt 07: son N günün ürün başına günlük satış miktarı. Yalnızca tarih, ürün kimliği, SKU ve adet alınır; müşteri bilgisi alınmaz. Synthetic: siparişlerde _helpnest_synthetic meta etiketi var.</summary>
    public async Task<(Dictionary<long, (string Sku, string Name, Dictionary<DateOnly, double> Daily)> Sales, bool Synthetic)> ListDailySalesAsync(DateTime afterUtc, int maxPages = 60, CancellationToken ct = default)
    {
        var res = new Dictionary<long, (string, string, Dictionary<DateOnly, double>)>(); bool synthetic = false;
        string after = Uri.EscapeDataString(afterUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
        for (int page = 1; page <= maxPages; page++)
        {
            var arr = await GetAsync($"orders?after={after}&per_page=100&page={page}&status=completed,processing&_fields=id,date_created_gmt,line_items,meta_data", ct);
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0) break;
            foreach (var o in arr.EnumerateArray())
            {
                if (!DateTime.TryParse(o.TryGetProperty("date_created_gmt", out var d) ? d.GetString() : "", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) continue;
                if (o.TryGetProperty("meta_data", out var md) && md.ValueKind == JsonValueKind.Array && md.EnumerateArray().Any(m => m.TryGetProperty("key", out var k) && k.GetString() == "_helpnest_synthetic")) synthetic = true;
                if (!o.TryGetProperty("line_items", out var li) || li.ValueKind != JsonValueKind.Array) continue;
                foreach (var l in li.EnumerateArray())
                {
                    if (!l.TryGetProperty("product_id", out var p) || !p.TryGetInt64(out var pid) || pid <= 0) continue;
                    double qty = l.TryGetProperty("quantity", out var q) && q.TryGetDouble(out var qv) ? qv : 1;
                    string sku = l.TryGetProperty("sku", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "";
                    string name = l.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "Ürün " + pid;
                    if (!res.TryGetValue(pid, out var e)) res[pid] = e = (sku, name, []);
                    var day = DateOnly.FromDateTime(at);
                    e.Item3[day] = e.Item3.GetValueOrDefault(day) + qty;
                }
            }
            if (arr.GetArrayLength() < 100) break;
        }
        return (res, synthetic);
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

    static long OrderCustomer(JsonElement o) => o.TryGetProperty("customer_id", out var c) && c.TryGetInt64(out var v) ? v : 0;

    static CustomerOrder Order(JsonElement o)
    {
        long id = o.GetProperty("id").GetInt64();
        string status = o.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
        string number = o.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : id.ToString(CultureInfo.InvariantCulture);
        string total = o.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
        string currency = o.TryGetProperty("currency", out var cur) && cur.ValueKind == JsonValueKind.String ? cur.GetString()! : "TRY";
        string created = o.TryGetProperty("date_created_gmt", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! + "Z"
            : o.TryGetProperty("date_created", out var d2) && d2.ValueKind == JsonValueKind.String ? d2.GetString()! : "";
        return new CustomerOrder(id, number, status, WooCustomerAuth.WooStatusText(status), Kurus(total) ?? 0, currency, created);
    }

    public async Task<IReadOnlyList<CustomerOrder>> ListCustomerOrdersAsync(long storeId, long customerId, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        var orders = await GetAsync($"orders?customer={customerId}&per_page=10&orderby=date&order=desc", ct);
        if (orders.ValueKind != JsonValueKind.Array) throw new StoreError(502, "WooCommerce sipariş listesi geçersiz.");
        // API filtresine ek olarak sahiplik burada da denetlenir.
        return orders.EnumerateArray().Where(o => OrderCustomer(o) == customerId).Select(Order).ToList();
    }

    public async Task<CustomerOrder> GetOrderStatusAsync(long storeId, long customerId, long orderId, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        if (orderId <= 0) throw new StoreError(404, "Sipariş bulunamadı.");
        JsonElement order;
        try { order = await GetAsync($"orders/{orderId}", ct); }
        catch (StoreError e) when (e.Status == 404) { throw new StoreError(404, "Sipariş bulunamadı."); }
        if (order.ValueKind != JsonValueKind.Object) throw new StoreError(502, "WooCommerce sipariş yanıtı geçersiz.");
        // Başka müşterinin siparişi var olsa bile "bulunamadı" denir (varlık bilgisi sızdırılmaz).
        if (OrderCustomer(order) != customerId) throw new StoreError(404, "Sipariş bulunamadı.");
        return Order(order);
    }

    public async Task<ReturnRequestResult> RequestReturnAsync(long storeId, long customerId, long orderId, string reason, string idempotencyKey, CancellationToken ct = default)
    {
        await GetOrderStatusAsync(storeId, customerId, orderId, ct);
        // Yalnızca mağaza içi sipariş notu; para iadesi (refunds uç noktası) hiçbir yolda çağrılmaz.
        const string note = "HelpNest: Müşteri sohbet üzerinden iade talebi açtı. Talep temsilci onayı bekliyor. Para iadesi yapılmadı.";
        await SendAsync(HttpMethod.Post, $"orders/{orderId}/notes", new { note, customer_note = false }, ct);
        return new ReturnRequestResult(orderId, true, note);
    }

    // Eklenti seti Prompt 03: fotoğraflı iade için sipariş ayrıntısı (kalemler, tamamlanma tarihi) ve sipariş notu.
    public async Task<WooOrderDetail> GetOrderDetailAsync(long customerId, long orderId, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        JsonElement o;
        try { o = await GetAsync($"orders/{orderId}", ct); }
        catch (StoreError e) when (e.Status == 404) { throw new StoreError(404, "Sipariş bulunamadı."); }
        if (o.ValueKind != JsonValueKind.Object || OrderCustomer(o) != customerId) throw new StoreError(404, "Sipariş bulunamadı.");
        var lines = new List<WooOrderLine>();
        if (o.TryGetProperty("line_items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var li in items.EnumerateArray())
                lines.Add(new WooOrderLine(li.GetProperty("id").GetInt64(), li.TryGetProperty("product_id", out var pid) && pid.TryGetInt64(out var pv) ? pv : 0,
                    li.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "", li.TryGetProperty("quantity", out var q) && q.TryGetInt32(out var qv) ? qv : 0,
                    Kurus(li.TryGetProperty("total", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString()! : "") ?? 0));
        string completed = o.TryGetProperty("date_completed_gmt", out var dc) && dc.ValueKind == JsonValueKind.String ? dc.GetString()! + "Z" : "";
        var head = Order(o);
        return new WooOrderDetail(head.Id, head.Number, customerId, head.Status, completed, lines);
    }

    /// <summary>Prompt 04: müşterinin ve mağazanın toplam sipariş sayısı (X-WP-Total başlığı). İade oranı sinyali için.</summary>
    public async Task<(int Customer, int Store)> CountOrdersAsync(long customerId, CancellationToken ct = default)
    {
        async Task<int> Total(string path)
        {
            var (status, _, _, total) = await SendOnceAsync(HttpMethod.Get, path, null, ct);
            if ((int)status >= 400 || total == null) throw new StoreError(502, "Sipariş sayısı alınamadı.");
            return (int)Math.Min(int.MaxValue, total.Value);
        }
        return (await Total($"orders?customer={customerId}&per_page=1"), await Total("orders?per_page=1"));
    }

    /// <summary>Siparişe not. customerNote=true ise WooCommerce müşteriye not e-postası gönderir. Para hareketi yoktur.</summary>
    public async Task AddOrderNoteAsync(long orderId, string note, bool customerNote, CancellationToken ct = default) =>
        await SendAsync(HttpMethod.Post, $"orders/{orderId}/notes", new { note, customer_note = customerNote }, ct);

    /// <summary>Otomatik onaylanan iadeyi siparişe meta veri olarak yazar; refunds uç noktası çağrılmaz. Mağaza (demo bakiye eklentisi) buna göre iade eder.</summary>
    public async Task MarkAutoApprovedAsync(long orderId, long returnId, long lineId, int quantity, CancellationToken ct = default) =>
        await SendAsync(HttpMethod.Put, $"orders/{orderId}", new { meta_data = new[] { new { key = "_helpnest_auto_return", value = $"{returnId}:{lineId}:{quantity}" } } }, ct);

    static readonly Dictionary<string, string> TrProvinces = new()
    {
        ["TR01"] = "Adana", ["TR06"] = "Ankara", ["TR07"] = "Antalya", ["TR16"] = "Bursa", ["TR21"] = "Diyarbakır", ["TR26"] = "Eskişehir",
        ["TR27"] = "Gaziantep", ["TR34"] = "İstanbul", ["TR35"] = "İzmir", ["TR38"] = "Kayseri", ["TR41"] = "Kocaeli", ["TR42"] = "Konya",
        ["TR55"] = "Samsun", ["TR61"] = "Trabzon",
    };

    /// <summary>Sohbetten sipariş: müşterinin kayıtlı teslimat adresi (yoksa fatura adresi). Boşsa "" döner.</summary>
    public async Task<(string Address, JsonElement Shipping, JsonElement Billing)> GetCustomerAddressAsync(long customerId, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        var c = await GetAsync($"customers/{customerId}", ct);
        if (c.ValueKind != JsonValueKind.Object) throw new StoreError(502, "WooCommerce müşteri yanıtı geçersiz.");
        static string Line(JsonElement a)
        {
            if (a.ValueKind != JsonValueKind.Object) return "";
            string F(string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            // WooCommerce il kodunu ("TR34") saklar; adres okunur olsun diye il adına çevrilir, bilinmeyen kod gösterilmez.
            string st = F("state");
            st = TrProvinces.TryGetValue(st, out var il) ? il : System.Text.RegularExpressions.Regex.IsMatch(st, @"^[A-Z]{2}\d{2}$") ? "" : st;
            return string.Join(", ", new[] { F("address_1"), F("address_2"), F("postcode"), F("city"), st }.Where(x => x != ""));
        }
        var ship = c.TryGetProperty("shipping", out var sh) ? sh : default;
        var bill = c.TryGetProperty("billing", out var bi) ? bi : default;
        string addr = Line(ship);
        if (addr == "") addr = Line(bill);
        // Hiç alışveriş etmemiş müşteride fatura e-postası boştur; sipariş e-postaları hesabın adresine gitsin.
        string? email = c.TryGetProperty("email", out var em) && em.ValueKind == JsonValueKind.String ? em.GetString() : null;
        return (addr, Filled(ship), Filled(bill, email));
    }

    /// <summary>Adresin yalnızca dolu alanları: WooCommerce boş e-postayı "geçersiz" sayıp siparişi reddeder (HTTP 400).</summary>
    static JsonElement Filled(JsonElement address, string? email = null)
    {
        var d = new Dictionary<string, string>();
        if (address.ValueKind == JsonValueKind.Object)
            foreach (var p in address.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString())) d[p.Name] = p.Value.GetString()!;
        if (!string.IsNullOrWhiteSpace(email)) d.TryAdd("email", email);
        return JsonSerializer.SerializeToElement(d);
    }

    /// <summary>Ürünün mağazadaki ilk görseli (yoksa null). Yalnızca mağazanın kendi adresinden, en çok 8 MB okunur.</summary>
    public async Task<byte[]?> ProductImageAsync(long productId, CancellationToken ct = default)
    {
        var p = await GetAsync($"products/{productId}", ct);
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("images", out var imgs) || imgs.ValueKind != JsonValueKind.Array || imgs.GetArrayLength() == 0
            || !imgs[0].TryGetProperty("src", out var src) || !Uri.TryCreate(src.GetString(), UriKind.Absolute, out var url)
            || url.GetLeftPart(UriPartial.Authority) != new Uri(_baseUrl).GetLeftPart(UriPartial.Authority)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AttemptTimeout);
        try
        {
            using var res = await _http.GetAsync(Transport(url), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!res.IsSuccessStatusCode) throw new StoreError(502, $"Ürün görseli okunamadı: HTTP {(int)res.StatusCode}.");
            using var body = await res.Content.ReadAsStreamAsync(timeout.Token);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = await body.ReadAsync(buffer, timeout.Token)) > 0;)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > 8 * 1024 * 1024) throw new StoreError(502, "Ürün görseli çok büyük.");
            }
            return ms.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new StoreError(503, "Ürün görseli zaman aşımı."); }
    }

    /// <summary>
    /// Sohbetten sipariş: müşterinin onayından sonra "beklemede" bir sipariş açılır ve "_helpnest_sohbet_siparisi" meta verisiyle işaretlenir.
    /// Ödeme HelpNest'te yapılmaz: demo mağazada bakiye eklentisi bu işareti görüp tutarı bakiyeden düşer ve siparişi "hazırlanıyor" yapar
    /// (bakiye yetmezse "başarısız"). Fiyatı WooCommerce ürün fiyatından kendisi hesaplar; HelpNest yalnızca ürün, miktar ve kargo ücretini yollar.
    /// </summary>
    public async Task<CustomerOrder> CreateChatOrderAsync(long customerId, IReadOnlyList<(long ProductId, int Quantity)> items, long shippingKurus,
        string address, string idempotencyKey, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        if (items.Count == 0 || items.Any(i => i.Quantity <= 0 || i.Quantity > 100)) throw new StoreError(400, "Sepet geçersiz.");
        var (saved, ship, bill) = await GetCustomerAddressAsync(customerId, ct);
        // Boş alanlar yollanmaz: yeni kayıt olan müşterinin fatura e-postası "" gelir, WooCommerce bunu "E-posta adresi geçersiz" diye reddeder (HTTP 400).
        object Addr(JsonElement a) => a.ValueKind == JsonValueKind.Object
            ? a.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Trim() != "").ToDictionary(p => p.Name, p => p.Value.GetString()!)
            : new { };
        var body = new Dictionary<string, object?>
        {
            ["customer_id"] = customerId,
            ["status"] = "pending",
            ["payment_method"] = "helpnest_bakiye",
            ["payment_method_title"] = "Demo bakiye",
            ["set_paid"] = false,
            ["billing"] = Addr(bill),
            ["shipping"] = address != "" && address != saved ? new { address_1 = address } : Addr(ship.TryGetProperty("address_1", out _) ? ship : bill),
            ["line_items"] = items.Select(i => new { product_id = i.ProductId, quantity = i.Quantity }).ToArray(),
            ["shipping_lines"] = shippingKurus > 0
                ? new[] { new { method_id = "flat_rate", method_title = "Kargo", total = (shippingKurus / 100m).ToString("0.00", CultureInfo.InvariantCulture) } }
                : Array.Empty<object>(),
            ["meta_data"] = new[] { new { key = "_helpnest_sohbet_siparisi", value = idempotencyKey } },
        };
        var created = await SendAsync(HttpMethod.Post, "orders", body, ct);
        if (created.ValueKind != JsonValueKind.Object || !created.TryGetProperty("id", out _)) throw new StoreError(502, "Sipariş oluşturulamadı.");
        // Bakiye eklentisi durumu kayıttan hemen sonra günceller; güncel durum yeniden okunur.
        long id = created.GetProperty("id").GetInt64();
        var fresh = await GetAsync($"orders/{id}", ct);
        return Order(fresh.ValueKind == JsonValueKind.Object ? fresh : created);
    }

    public async Task<IReadOnlyList<(long Id, string Name)>> ListProductsAsync(CancellationToken ct = default)
    {
        var products = await GetAsync("products?status=publish&per_page=100", ct);
        if (products.ValueKind != JsonValueKind.Array) throw new StoreError(502, "WooCommerce ürün listesi geçersiz.");
        return products.EnumerateArray().Select(p => (p.GetProperty("id").GetInt64(), p.GetProperty("name").GetString() ?? "")).ToList();
    }

    private Task<object> Unsupported(string operation) =>
        throw new UnsupportedConnectorOperationException(ConnectorType, operation);

    public Task<object> VerifyCustomerAsync(long storeId, long customerId, string? sessionToken = null, CancellationToken ct = default) => Unsupported(nameof(VerifyCustomerAsync));
    public Task<object> QuoteOrderAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default) => Unsupported(nameof(QuoteOrderAsync));
    public Task<object> CalculateShippingAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default) => Unsupported(nameof(CalculateShippingAsync));
    public Task<object> CreateOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(CreateOrderAsync));
    public Task<object> GetOrdersAsync(long storeId, long customerId, CancellationToken ct = default) => Unsupported(nameof(GetOrdersAsync));
    public Task<object> GetOrderItemsAsync(long storeId, long customerId, long orderId, CancellationToken ct = default) => Unsupported(nameof(GetOrderItemsAsync));
    public async Task<object> CancelOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        long orderId = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("orderId", out var oEl) && oEl.TryGetInt64(out var oid) ? oid : 0;
        var order = await GetOrderStatusAsync(storeId, customerId, orderId, ct);
        if (order.Status is not ("processing" or "on-hold" or "pending"))
            throw new StoreError(409, $"#{order.Number} numaralı sipariş '{order.StatusText}' durumunda olduğu için iptal edilemez.");
        await SendAsync(HttpMethod.Put, $"orders/{orderId}", new { status = "cancelled" }, ct);
        await SendAsync(HttpMethod.Post, $"orders/{orderId}/notes", new { note = "HelpNest: Müşteri sohbet onayıyla siparişi iptal etti.", customer_note = true }, ct);
        return new { orderId, message = $"#{order.Number} numaralı siparişiniz iptal edildi." };
    }

    public async Task<object> ChangeAddressAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        string address = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("address", out var aEl) && aEl.ValueKind == JsonValueKind.String ? aEl.GetString()!.Trim() : "";
        if (address.Length < 10 || address.Length > 1000) throw new StoreError(400, "Teslimat adresi 10–1000 karakter olmalıdır.");
        long orderId = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("orderId", out var oEl) && oEl.TryGetInt64(out var oid) ? oid : 0;
        if (orderId > 0)
        {
            var order = await GetOrderStatusAsync(storeId, customerId, orderId, ct);
            if (order.Status is not ("processing" or "on-hold" or "pending"))
                throw new StoreError(409, $"#{order.Number} numaralı sipariş '{order.StatusText}' durumunda olduğu için adresi değiştirilemez.");
            await SendAsync(HttpMethod.Put, $"orders/{orderId}", new { shipping = new { address_1 = address } }, ct);
        }
        await SendAsync(HttpMethod.Put, $"customers/{customerId}", new { shipping = new { address_1 = address }, billing = new { address_1 = address } }, ct);
        return new { orderId, address, message = orderId > 0 ? $"Teslimat adresiniz #{orderId} numaralı sipariş için de güncellendi." : "Hesap teslimat adresiniz güncellendi." };
    }
    public Task<object> CreateReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(CreateReturnAsync));
    public Task<object> CancelReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(CancelReturnAsync));
    public Task<object> ProcessRefundAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(ProcessRefundAsync));
    public Task<object> GetEligibleCampaignsAsync(long storeId, long customerId, string context = "general", CancellationToken ct = default) => Unsupported(nameof(GetEligibleCampaignsAsync));
    public Task<object> RequestAccountDeletionAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default) => Unsupported(nameof(RequestAccountDeletionAsync));
}
