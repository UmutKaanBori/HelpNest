using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>Bağlayıcıdan bağımsız, normalleştirilmiş müşteri siparişi (tutar kuruş).</summary>
public sealed record CustomerOrder(long Id, string Number, string Status, string StatusText, long TotalKurus, string Currency, string CreatedAt);

/// <summary>İade talebi sonucu. Para hareketi yoktur; yalnızca platforma not düşülür ve temsilci onayı beklenir.</summary>
public sealed record ReturnRequestResult(long OrderId, bool PlatformNoted, string Note);

/// <summary>
/// Mağaza bazında işlem seviyesi (Prompt 10). Seviye dışı araç sunucu tarafında reddedilir.
/// catalog_only (pilot varsayılanı) → order_read → return_request.
/// </summary>
public static class ActionLevels
{
    public const string CatalogOnly = "catalog_only", OrderRead = "order_read", ReturnRequest = "return_request";
    public static readonly string[] All = [CatalogOnly, OrderRead, ReturnRequest];
    public static readonly string[] CatalogTools = ["search_products", "get_product_stock"];
    public static readonly string[] OrderTools = ["list_customer_orders", "get_order_status", "list_returns"];
    public static readonly string[] ReturnTools = ["request_return"];

    public static string Normalize(string? level) => All.Contains(level?.Trim().ToLowerInvariant()) ? level!.Trim().ToLowerInvariant() : CatalogOnly;
    public static int Rank(string level) => Math.Max(0, Array.IndexOf(All, Normalize(level)));
    public static string RequiredFor(string tool) => tool switch
    {
        "list_customer_orders" or "get_order_status" or "list_returns" => OrderRead,
        "request_return" => ReturnRequest,
        _ => CatalogOnly,
    };
    public static bool Allows(string level, string tool) => Rank(level) >= Rank(RequiredFor(tool));
    public static string[] ToolsFor(string level) => Rank(level) switch
    {
        0 => CatalogTools,
        1 => [.. CatalogTools, .. OrderTools],
        _ => [.. CatalogTools, .. OrderTools, .. ReturnTools],
    };
}

/// <summary>Denetim kaydı: kim, hangi araç, hangi kaynak, sonuç, zaman. Mesaj metni yazılmaz.</summary>
public static class AuditLog
{
    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "AuditLog", () => db.Execute("""
        CREATE TABLE IF NOT EXISTS hn.audit_log(
            id INTEGER PRIMARY KEY,
            store_id INTEGER NOT NULL,
            actor_type TEXT NOT NULL,
            actor_id TEXT NOT NULL DEFAULT '',
            tool TEXT NOT NULL,
            resource TEXT NOT NULL DEFAULT '',
            result TEXT NOT NULL,
            detail TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')));
        CREATE INDEX IF NOT EXISTS hn.ix_audit_log_store ON audit_log(store_id, id);
        """));

    public static void Write(StoreDb db, long store, string actorType, string actorId, string tool, string resource, string result, string detail = "")
    {
        EnsureSchema(db);
        db.Execute("INSERT INTO hn.audit_log(store_id,actor_type,actor_id,tool,resource,result,detail) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)",
            store, actorType, actorId, tool, resource, result, detail.Length > 300 ? detail[..300] : detail);
    }

    public static List<Dictionary<string, object?>> List(StoreDb db, long store, int limit = 100)
    {
        EnsureSchema(db);
        return db.Rows("SELECT id, actor_type actorType, actor_id actorId, tool, resource, result, detail, created_at createdAt FROM hn.audit_log WHERE store_id=$p0 ORDER BY id DESC LIMIT $p1",
            store, Math.Clamp(limit, 1, 500));
    }
}

public sealed record CustomerTokenCheck(bool Ok, long CustomerId, string EmailHash, string Error);

/// <summary>
/// WordPress eklentisinin ürettiği kısa ömürlü, imzalı müşteri anahtarı (Prompt 10).
/// Biçim: <c>v1.{base64url(json)}.{hex(HMAC-SHA256(gizli, "v1." + base64url(json)))}</c>.
/// JSON: k (widget anahtarı), c (WooCommerce müşteri kimliği), e (küçük harfli e-postanın SHA-256 özeti), x (son kullanma, unix sn), n (tek kullanımlık nonce).
/// Gizli anahtar mağazaya özeldir, WordPress seçeneklerinde durur ve tarayıcıya gitmez.
/// </summary>
public static class WooCustomerAuth
{
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(10);
    static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan BindingLifetime = TimeSpan.FromHours(2);

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "WooCustomerAuth", () => db.Execute("""
        CREATE TABLE IF NOT EXISTS hn.woo_link_secrets(
            store_id INTEGER PRIMARY KEY,
            link_secret TEXT NOT NULL,
            webhook_secret TEXT NOT NULL,
            created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE IF NOT EXISTS hn.woo_link_nonces(
            nonce TEXT PRIMARY KEY,
            store_id INTEGER NOT NULL,
            expires_at INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS hn.widget_customer_bindings(
            ticket_id TEXT PRIMARY KEY,
            store_id INTEGER NOT NULL,
            customer_id INTEGER NOT NULL,
            email_hash TEXT NOT NULL,
            bound_at TEXT NOT NULL DEFAULT (datetime('now')),
            expires_at INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS hn.woo_webhook_deliveries(
            store_id INTEGER NOT NULL,
            delivery_id TEXT NOT NULL,
            received_at TEXT NOT NULL DEFAULT (datetime('now')),
            PRIMARY KEY(store_id, delivery_id));
        CREATE TABLE IF NOT EXISTS hn.woo_order_events(
            id INTEGER PRIMARY KEY,
            store_id INTEGER NOT NULL,
            order_id INTEGER NOT NULL,
            customer_id INTEGER NOT NULL,
            status TEXT NOT NULL,
            received_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE IF NOT EXISTS hn.return_requests(
            id INTEGER PRIMARY KEY,
            store_id INTEGER NOT NULL,
            customer_ref TEXT NOT NULL,
            order_id INTEGER NOT NULL,
            reason TEXT NOT NULL DEFAULT '',
            status TEXT NOT NULL DEFAULT 'temsilci_onayi_bekliyor',
            platform_noted INTEGER NOT NULL DEFAULT 0,
            ticket_id TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE UNIQUE INDEX IF NOT EXISTS hn.ux_return_requests_pending ON return_requests(store_id, customer_ref, order_id, status);
        """));

    public static (string LinkSecret, string WebhookSecret) RotateSecrets(StoreDb db, long store)
    {
        EnsureSchema(db);
        string link = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        string hook = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        db.Execute("""
            INSERT INTO hn.woo_link_secrets(store_id,link_secret,webhook_secret,created_at) VALUES($p0,$p1,$p2,datetime('now'))
            ON CONFLICT(store_id) DO UPDATE SET link_secret=excluded.link_secret, webhook_secret=excluded.webhook_secret, created_at=excluded.created_at
            """, store, link, hook);
        return (link, hook);
    }

    public static string? Secret(StoreDb db, long store, string column)
    {
        EnsureSchema(db);
        if (column is not ("link_secret" or "webhook_secret")) throw new ArgumentException(column);
        string value = db.Text($"SELECT {column} FROM hn.woo_link_secrets WHERE store_id=$p0", store);
        return value == "" ? null : value;
    }

    public static string SecretsCreatedAt(StoreDb db, long store)
    {
        EnsureSchema(db);
        return db.Text("SELECT created_at FROM hn.woo_link_secrets WHERE store_id=$p0", store);
    }

    public static string EmailHash(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant()))).ToLowerInvariant();

    static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static byte[]? FromB64Url(string text)
    {
        string s = text.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        try { return Convert.FromBase64String(s); } catch (FormatException) { return null; }
    }
    static string Mac(string secret, string signed) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();

    /// <summary>Başvuru uygulaması: PHP eklentisi aynı dizgeyi üretir (testlerde iki taraf karşılaştırılır).</summary>
    public static string Create(string secret, string widgetKey, long customerId, string email, long expUnix, string nonce)
    {
        string json = JsonSerializer.Serialize(new { k = widgetKey, c = customerId, e = EmailHash(email), x = expUnix, n = nonce });
        string body = "v1." + B64Url(Encoding.UTF8.GetBytes(json));
        return body + "." + Mac(secret, body);
    }

    /// <summary>İmza, süre (≤ 10 dk), mağaza eşleşmesi ve nonce tekrarını denetler; başarılıysa nonce harcanır.</summary>
    public static CustomerTokenCheck Verify(StoreDb db, long store, string widgetKey, string token, DateTimeOffset now)
    {
        EnsureSchema(db);
        static CustomerTokenCheck Fail(string why) => new(false, 0, "", why);
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return Fail("anahtar yok");
        var parts = token.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != "v1") return Fail("biçim");
        string? secret = Secret(db, store, "link_secret");
        if (secret == null) return Fail("mağaza müşteri bağlantısı yapılandırılmamış");
        string expected = Mac(secret, parts[0] + "." + parts[1]);
        if (parts[2].Length != expected.Length ||
            !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[2].ToLowerInvariant()), Encoding.ASCII.GetBytes(expected)))
            return Fail("imza");
        var raw = FromB64Url(parts[1]);
        if (raw == null) return Fail("biçim");
        JsonElement p;
        try { p = JsonSerializer.Deserialize<JsonElement>(raw); } catch (JsonException) { return Fail("biçim"); }
        if (p.ValueKind != JsonValueKind.Object) return Fail("biçim");
        string k = p.TryGetProperty("k", out var kEl) && kEl.ValueKind == JsonValueKind.String ? kEl.GetString()! : "";
        long c = p.TryGetProperty("c", out var cEl) && cEl.TryGetInt64(out var cv) ? cv : 0;
        string e = p.TryGetProperty("e", out var eEl) && eEl.ValueKind == JsonValueKind.String ? eEl.GetString()! : "";
        long x = p.TryGetProperty("x", out var xEl) && xEl.TryGetInt64(out var xv) ? xv : 0;
        string n = p.TryGetProperty("n", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString()! : "";
        if (!string.Equals(k, widgetKey, StringComparison.Ordinal)) return Fail("başka mağazanın anahtarı");
        if (c <= 0) return Fail("müşteri kimliği");
        if (!Regex.IsMatch(e, "^[0-9a-f]{64}$")) return Fail("e-posta özeti");
        if (!Regex.IsMatch(n, "^[0-9a-f]{16,64}$")) return Fail("nonce");
        long nowUnix = now.ToUnixTimeSeconds();
        if (x < nowUnix) return Fail("süresi dolmuş");
        if (x - nowUnix > (long)(MaxLifetime + ClockSkew).TotalSeconds) return Fail("ömrü 10 dakikadan uzun");
        db.Execute("DELETE FROM hn.woo_link_nonces WHERE expires_at < $p0", nowUnix - 60);
        if (db.Execute("INSERT OR IGNORE INTO hn.woo_link_nonces(nonce,store_id,expires_at) VALUES($p0,$p1,$p2)", n, store, x) == 0)
            return Fail("nonce tekrar kullanıldı");
        return new(true, c, e, "");
    }

    public static void Bind(StoreDb db, long store, string ticketId, long customerId, string emailHash, DateTimeOffset now)
    {
        EnsureSchema(db);
        db.Execute("""
            INSERT INTO hn.widget_customer_bindings(ticket_id,store_id,customer_id,email_hash,expires_at) VALUES($p0,$p1,$p2,$p3,$p4)
            ON CONFLICT(ticket_id) DO UPDATE SET customer_id=excluded.customer_id, email_hash=excluded.email_hash, bound_at=datetime('now'), expires_at=excluded.expires_at
            WHERE widget_customer_bindings.store_id=excluded.store_id
            """, ticketId, store, customerId, emailHash, now.Add(BindingLifetime).ToUnixTimeSeconds());
    }

    /// <summary>
    /// Süren görüşmeyi taze imzalı anahtarla yeniden bağlar (sayfa yenilendi, 2 saatlik bağ doldu). Görüşme hiç bağlanmamışsa ya da aynı müşteriye
    /// bağlıysa bağ yenilenir; başka bir müşteriye bağlı görüşme devralınamaz.
    /// </summary>
    public static bool Rebind(StoreDb db, long store, string ticketId, long customerId, string emailHash, DateTimeOffset now)
    {
        EnsureSchema(db);
        long existing = db.Number("SELECT coalesce((SELECT customer_id FROM hn.widget_customer_bindings WHERE ticket_id=$p0),0)", ticketId);
        if (existing != 0 && existing != customerId) return false;
        Bind(db, store, ticketId, customerId, emailHash, now);
        return true;
    }

    /// <summary>
    /// "Yeni" görüşme: imzalı müşteri anahtarı tek kullanımlık olduğu için yeni görüşme önceki görüşmenin bağını devralır. Yalnızca aynı mağazada,
    /// bağ süresi dolmamışsa ve aynı bitiş zamanıyla (süre uzatılmaz). Önceki görüşme kimliği (24 baytlık rastgele değer) bilinmeden devralınamaz.
    /// </summary>
    public static long? CarryOver(StoreDb db, long store, string fromTicket, string toTicket, DateTimeOffset now)
    {
        EnsureSchema(db);
        if (fromTicket == toTicket) return null;
        var r = db.Rows("SELECT customer_id, email_hash, expires_at FROM hn.widget_customer_bindings WHERE ticket_id=$p0 AND store_id=$p1 AND expires_at >= $p2",
            fromTicket, store, now.ToUnixTimeSeconds()).FirstOrDefault();
        if (r == null) return null;
        long customer = Convert.ToInt64(r["customer_id"]);
        db.Execute("INSERT INTO hn.widget_customer_bindings(ticket_id,store_id,customer_id,email_hash,expires_at) VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(ticket_id) DO NOTHING",
            toTicket, store, customer, Convert.ToString(r["email_hash"]) ?? "", Convert.ToInt64(r["expires_at"]));
        return customer;
    }

    /// <summary>Görüşmenin bağlı olduğu doğrulanmış müşteri; yoksa veya süresi geçtiyse null (misafir).</summary>
    public static long? BoundCustomer(StoreDb db, long store, string ticketId, DateTimeOffset now)
    {
        EnsureSchema(db);
        long id = db.Number("SELECT coalesce((SELECT customer_id FROM hn.widget_customer_bindings WHERE ticket_id=$p0 AND store_id=$p1 AND expires_at >= $p2),0)",
            ticketId, store, now.ToUnixTimeSeconds());
        return id > 0 ? id : null;
    }

    /// <summary>WooCommerce webhook imzası: base64(HMAC-SHA256(webhook gizli anahtarı, ham gövde)).</summary>
    public static bool VerifyWebhook(string secret, byte[] body, string signature)
    {
        if (string.IsNullOrWhiteSpace(signature)) return false;
        byte[] expected = Encoding.ASCII.GetBytes(Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)));
        byte[] given = Encoding.ASCII.GetBytes(signature.Trim());
        return given.Length == expected.Length && CryptographicOperations.FixedTimeEquals(given, expected);
    }

    /// <summary>
    /// Sipariş durumu webhook'u: olay kaydedilir, aynı teslimat bir kez işlenir ve o müşteriye bağlı açık görüşmelere bilgi mesajı eklenir.
    /// Dönen değer: eklenen bilgi mesajı sayısı (yinelenen teslimatta -1).
    /// </summary>
    public static int HandleOrderWebhook(StoreDb db, long store, string deliveryId, JsonElement order, DateTimeOffset now)
    {
        EnsureSchema(db);
        if (deliveryId != "" && db.Execute("INSERT OR IGNORE INTO hn.woo_webhook_deliveries(store_id,delivery_id) VALUES($p0,$p1)", store, deliveryId) == 0)
            return -1;
        long orderId = order.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out var oid) ? oid : 0;
        long customerId = order.TryGetProperty("customer_id", out var cEl) && cEl.TryGetInt64(out var cid) ? cid : 0;
        string status = order.TryGetProperty("status", out var sEl) && sEl.ValueKind == JsonValueKind.String ? sEl.GetString()! : "";
        string number = order.TryGetProperty("number", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString()! : orderId.ToString(CultureInfo.InvariantCulture);
        if (orderId <= 0 || status == "") return 0;
        db.Execute("INSERT INTO hn.woo_order_events(store_id,order_id,customer_id,status) VALUES($p0,$p1,$p2,$p3)", store, orderId, customerId, status);
        // Prompt 03: WooCommerce'te iade kaydı varsa onaylı iade talepleri "iade edildi" olur.
        if (status == "refunded" || order.TryGetProperty("refunds", out var refunds) && refunds.ValueKind == JsonValueKind.Array && refunds.GetArrayLength() > 0)
            WooReturns.MarkRefunded(db, store, orderId);
        // Prompt 06: öneriden/sohbetten sonra alınan ürünler (son 7 gün, aynı müşteri özeti). Neden-sonuç değil, eşleştirme.
        Recommend.Attribute(db, store, order, now);
        if (customerId <= 0) return 0;
        var tickets = db.Rows("""
            SELECT b.ticket_id FROM hn.widget_customer_bindings b JOIN hn.tickets t ON t.id=b.ticket_id
            WHERE b.store_id=$p0 AND b.customer_id=$p1 AND b.expires_at >= $p2 AND t.state IN ('AI','TEMSILCI')
            """, store, customerId, now.ToUnixTimeSeconds());
        string text = $"Bilgi: #{number} numaralı siparişinizin durumu güncellendi: {WooStatusText(status)}.";
        foreach (var t in tickets)
            db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,category,confidence,created_at) VALUES($p0,'NestAI',$p1,'Sipariş Durumu',1.0,$p2)",
                t["ticket_id"], text, now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        return tickets.Count;
    }

    public static string WooStatusText(string status) => status switch
    {
        "pending" => "Ödeme bekleniyor",
        "processing" => "Hazırlanıyor",
        "on-hold" => "Beklemede",
        "completed" => "Tamamlandı",
        "cancelled" => "İptal edildi",
        "refunded" => "İade edildi",
        "failed" => "Ödeme başarısız",
        "checkout-draft" => "Taslak",
        _ => status,
    };
}

public sealed record AssistantReply(string Answer, bool Escalate, string Reason, string Category, string? Tool);

/// <summary>
/// Kimliği doğrulanmış müşterinin sipariş soruları (Prompt 10). Araç seçimi C#'ta yapılır: niyet modeli yalnızca "sipariş durumu" veya
/// "iade talebi" olduğunu söyler; müşteri kimliği her zaman bağlı anahtardan gelir, mesajdan asla okunmaz.
/// Sipariş başka müşteriye aitse "bulunamadı" denir. Bağlayıcı yanıt vermezse uydurmadan aktarım önerilir.
/// </summary>
public static class CustomerOrderAssistant
{
    static readonly Regex OrderNumber = new(@"(?:#\s*|sipari[sş]\w*\s*(?:no|numaras[ıi]|numara)?\s*[:.]?\s*)(\d{1,10})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex NumberedOrder = new(@"\b(\d{1,10})\s*(?:numaral[ıi]|nolu|no'?lu|no\.?\s|numaral[ıi]\s+sipari[sş])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex BareNumber = new(@"^\s*#?\s*(\d{1,10})\s*$");
    static readonly Regex ReturnWord = new(@"\b(iade\w*|geri\s+\w+|degisim\w*|degistir\w*|para\w*|yanlis\w*|eksik\w*)\b", RegexOptions.Compiled);
    static readonly Regex ArrivalCue = new(@"\b(gel\w*|ulas\w*|yolda|cikti\w*|durum\w*)\b", RegexOptions.Compiled);
    static readonly Regex CancelWord = new(@"\b(iptal\w*|vazgec\w*|istemiyorum)\b", RegexOptions.Compiled);
    static readonly Regex OrderCue = new(@"\b(siparis\w*|kargo\w*|paket\w*|teslim\w*|kurye\w*|gonderi\w*|takip\w*|nerede|verdigim|aldigim)\b", RegexOptions.Compiled);

    /// <summary>" Giriş: https://mağaza/my-account/" (mağazanın bağlı adresi yoksa boş).</summary>
    static string LoginLink(StoreDb db, long store)
    {
        string login = db.Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='store_connections'") == 0 ? ""
            : db.Text("SELECT coalesce((SELECT api_base_url FROM store_connections WHERE store_id=$p0),'')", store);
        return login != "" ? $" Giriş: {login.TrimEnd('/')}/my-account/" : "";
    }

    /// <summary>
    /// "Ürün ezik gelirse ne yapmalıyım" gibi şikâyet sorusu kural cevabını aldıktan sonra eklenen yönlendirme: misafire fotoğraflı iade için giriş bağlantısı,
    /// giriş yapmış müşteriye iade akışını başlatma yolu. Şikâyet sözcüğü yoksa null. İşlem yapmaz; yalnızca metin.
    /// </summary>
    public static string? ReturnHint(StoreDb db, long store, string ticketId, string message, DateTimeOffset now)
    {
        if (!ShopAssistant.HasComplaint(message)) return null;
        if (WooCustomerAuth.BoundCustomer(db, store, ticketId, now) != null)
            return "Fotoğraflı iade talebini şimdi başlatmak için \"iade talebim var\" yazabilirsiniz.";
        return "Fotoğraflı iade talebi için önce mağazada hesabınıza giriş yapın." + LoginLink(db, store);
    }

    // "iade talebim var", "iade etmek istiyorum": müşteri kendi iadesini başlatıyor. Soru kipi ("nasıl açılır", "kaç gün", "koşulları") kural sorusudur.
    static readonly Regex ReturnStatement = new(@"\biade\s+(talebim|talebimi|istegim)\s*(var|acmak|olusturmak|yapmak)?\b|\biade\s+(etmek|yapmak|edecegim|edicem|etcem)\b|\biade\s+istiyorum\b|\biade\s+talep\s+etmek\b|\biade\s+talebi\s+(acmak|olusturmak|vermek|yapmak)\s+istiyorum\b", RegexOptions.Compiled);
    static readonly Regex Interrogative = new(@"\b(nasil|nedir|neden|kac|hangi|ne\s+kadar|ne\s+zaman|kosul\w*|kural\w*|sure\w*|mi|mu|durum\w*|ne\s+oldu|nerede|sonuc\w*)\b|\?", RegexOptions.Compiled);
    // "iade talebim ne durumda", "iadem ne oldu": müşterinin kendi iade taleplerinin durumu (salt okuma).
    static readonly Regex ReturnStatusQ = new(@"\biade\w*\b.*\b(durum\w*|ne\s+oldu|nerede|sonuc\w*|ne\s+asama\w*|onaylandi\s+mi|bakildi\s+mi)\b", RegexOptions.Compiled);
    static readonly Regex OwnReturn = new(@"\b(iadem\w*|talebim\w*|taleplerim\w*|istegim\w*|iade\s+durumum)\b", RegexOptions.Compiled);
    public static string? PersonalIntent(string message, IntentModel? model)
    {
        string fm = IntentRouter.Fold(message);
        bool question = Interrogative.IsMatch(fm);
        if (ReturnStatusQ.IsMatch(fm) && OwnReturn.IsMatch(fm)) return "return_status";
        if (!question && ReturnStatement.IsMatch(fm)) return "create_return";
        // "yeni sipariş", "sipariş oluşturmak istiyorum" -> yeni alışveriş / ürün seçimi (order_status değil).
        if (ConversationAgent.HasWord(fm, "siparis")
            && ConversationAgent.HasWord(fm, "yeni", "olustur", "vermek", "baslat")
            && !ConversationAgent.HasWord(fm, "iptal", "durum", "nerede"))
            return "create_order";
        // "adresim", "kayıtlı adres var mı", "adresimi değiştir" -> hesap adresi bilgisi.
        if (ConversationAgent.HasWord(fm, "adres") && !ConversationAgent.HasWord(fm, "kargo", "politika", "kural", "nasil")
            && (ConversationAgent.HasWord(fm, "adresim", "kayitli", "degistir", "guncelle", "ekle", "baska", "farkli") || fm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 3))
            return "address_info";
        if (model != null)
        {
            var p = model.Predict(message);
            // "Akşam misafir gelecek, salata için ne önerirsin?" gibi alışveriş soruları "gelecek" yüzünden sipariş durumu sanılabiliyor:
            // mesajda sipariş numarası ya da sipariş/kargo sözcüğü yoksa ve ürün sorusuna benziyorsa kişisel araç çalışmaz, ürün araması cevaplar.
            if (p.Intent == "order_status" && ExtractOrderId(message) == null && !OrderCue.IsMatch(IntentRouter.Fold(message))
                && ShopAssistant.LooksLikeProductQuestion(message))
                return null;
            if (p.Intent == "create_return" && question && ExtractOrderId(message) == null) return null;
            // "68 numaralı siparişi göster": iptal sözcüğü yoksa numaralı sipariş sorusu durum sorusudur.
            if (p.Intent == "cancel_order" && !CancelWord.IsMatch(fm) && ExtractOrderId(message) != null) return "order_status";
            // Niyet modeli alan dışı cümlede de bir niyet seçer ("iş başvurusu yapmak istiyorum" → iade). Mesajda konunun kendi sözcüğü yoksa kişisel araç çalışmaz.
            if (ExtractOrderId(message) == null && (p.Intent == "create_return" && !ReturnWord.IsMatch(fm) && !ShopAssistant.HasComplaint(message)
                || p.Intent == "order_status" && !OrderCue.IsMatch(fm) && !ArrivalCue.IsMatch(fm)
                || p.Intent == "cancel_order" && !CancelWord.IsMatch(fm))) return null;
            return p.Intent is "order_status" or "create_return" or "cancel_order" or "create_order" ? p.Intent : null;
        }
        string f = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(message));
        if (f.Contains("iade") && (f.Contains("istiyorum") || f.Contains("talep") || f.Contains("etmek"))) return "create_return";
        if (f.Contains("siparisim") || f.Contains("kargom") || f.Contains("siparis durumu")) return "order_status";
        return null;
    }

    public static long? ExtractOrderId(string message)
    {
        var m = OrderNumber.Match(message);
        if (!m.Success) m = NumberedOrder.Match(message);
        if (!m.Success) m = BareNumber.Match(message);
        return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    static string Date(string iso) => DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
        ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : iso;

    static string Describe(CustomerOrder o) => $"#{o.Number}: {o.StatusText} ({Date(o.CreatedAt)}, {CommerceTools.Tl(o.TotalKurus)} TL)";

    public static async Task<AssistantReply?> TryHandleAsync(StoreDb db, long store, string ticketId, string message, IntentModel? model,
        IStoreConnector connector, string level, DateTimeOffset now, CancellationToken ct, string? fallbackIntent = null)
    {
        // fallbackIntent: kurallar ve lr niyet bulamadığında NestLM'in dolaylı mesajdan çıkardığı niyet (yalnızca create_return / order_status).
        // İade niyeti (kural ya da NestLM) adres sözcüğünden ("adresime yanlış ürün geldi") önce gelir.
        string? intent = fallbackIntent == "create_return" ? "create_return"
            : PersonalIntent(message, model) ?? (fallbackIntent is "order_status" or "address_info" ? fallbackIntent : null);
        long? orderId = ExtractOrderId(message);
        // Asistan sipariş numarası sorduysa ve müşteri yalnızca numara yazdıysa iade akışı sürer (niyet modeli tek başına numarayı yorumlayamaz).
        AuditLog.EnsureSchema(db);
        if (orderId != null && BareNumber.IsMatch(message) && db.Number("SELECT count(*) FROM hn.audit_log WHERE store_id=$p0 AND resource=$p1 AND tool='request_return' AND result='need_order' AND id=(SELECT max(id) FROM hn.audit_log WHERE store_id=$p0 AND resource=$p1)", store, "ticket:" + ticketId) > 0)
            intent = "create_return";
        if (intent == null) return null;
        if (intent == "create_order") return null; // ShopAssistant ürün arama ve sepete ekleme kartlarını gösterir.
        if (intent == "address_info")
        {
            string baseUrl = db.Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='store_connections'") == 0 ? ""
                : db.Text("SELECT coalesce((SELECT api_base_url FROM store_connections WHERE store_id=$p0),'')", store).TrimEnd('/');
            long? cid = WooCustomerAuth.BoundCustomer(db, store, ticketId, now);
            string addrUrl = baseUrl != "" ? $" {baseUrl}/my-account/edit-address/" : "";
            return cid != null
                ? new($"Kayıtlı teslimat adresinizi mağazadaki Hesabım → Adresler bölümünden görüntüleyip güncelleyebilirsiniz.{addrUrl}", false, "", "Adres Bilgisi", null)
                : new($"Kayıtlı adresinizi görmek veya değiştirmek için mağazada hesabınıza giriş yapın.{LoginLink(db, store)}", false, "", "Adres Bilgisi", null);
        }
        if (intent == "cancel_order")
        {
            // WooCommerce bağlantısında sipariş iptali hiçbir seviyede açık değil (para hareketi doğurabilir): temsilciye aktarım önerilir.
            AuditLog.Write(db, store, "customer", WooCustomerAuth.BoundCustomer(db, store, ticketId, now) is { } cc ? "woo:" + cc : "misafir",
                "cancel_order", "ticket:" + ticketId, "denied", "WooCommerce bağlantısında kapalı");
            return new("Sipariş iptalini bu sohbetten yapamıyorum.", true, "Müşteri sipariş iptali istedi", "Temsilci", null);
        }
        string tool = intent == "create_return" ? "request_return" : intent == "return_status" ? "list_returns" : orderId != null ? "get_order_status" : "list_customer_orders";
        long? customer = WooCustomerAuth.BoundCustomer(db, store, ticketId, now);
        string actor = customer is { } c0 ? "woo:" + c0 : "misafir";

        if (customer == null)
        {
            AuditLog.Write(db, store, "customer", actor, tool, "ticket:" + ticketId, "denied", "misafir");
            string link = LoginLink(db, store);
            return new((tool == "request_return" ? "İade için önce mağazada hesabınıza giriş yapın." : tool == "list_returns" ? "İade taleplerinizi görmek için önce mağazada hesabınıza giriş yapın." : "Sipariş bilgileriniz için önce mağazada hesabınıza giriş yapın.")
                + " Giriş yaptıktan sonra bu pencereden tekrar yazabilirsiniz." + link, false, "", "Müşteri Doğrulaması", null);
        }
        if (!ActionLevels.Allows(level, tool))
        {
            AuditLog.Write(db, store, "customer", actor, tool, "ticket:" + ticketId, "denied", "işlem seviyesi " + level);
            string what = tool == "request_return" ? "iade talebi açamıyorum" : tool == "list_returns" ? "iade taleplerinize erişemiyorum" : "sipariş bilgilerinize erişemiyorum";
            return new($"Bu mağazada asistan şu an {what}.", true, $"Müşteri {(tool == "request_return" ? "iade talebi" : "sipariş durumu")} istedi (işlem seviyesi: {level})", "Temsilci", null);
        }

        try
        {
            if (tool == "list_returns")
            {
                // Salt okuma: HelpNest'te kayıtlı iade talepleri (Hesabım → İade taleplerim ile aynı kaynak). Yalnızca bağlı müşterinin kendi talepleri.
                WooReturns.EnsureSchema(db);
                var rows = db.Rows("SELECT order_number, product_name, status, created_at FROM hn.woo_returns WHERE store_id=$p0 AND customer_id=$p1 ORDER BY id DESC LIMIT 3", store, customer.Value);
                AuditLog.Write(db, store, "customer", actor, tool, "returns", "ok", $"{rows.Count} talep");
                if (rows.Count == 0) return new("Kayıtlı bir iade talebiniz yok. Yeni talep için \"iade talebim var\" yazabilirsiniz.", false, "", "İade Taleplerim", tool);
                var lines = rows.Select(r => $"#{r["order_number"]} · {r["product_name"]}: {WooReturns.StatusTr.GetValueOrDefault(Convert.ToString(r["status"]) ?? "", Convert.ToString(r["status"]) ?? "")} ({Date(Convert.ToString(r["created_at"]) ?? "")})");
                return new("İade talepleriniz:\n" + string.Join("\n", lines) + "\nAyrıntı Hesabım → İade taleplerim sayfasında.", false, "", "İade Taleplerim", tool);
            }
            if (tool == "list_customer_orders")
            {
                var orders = await connector.ListCustomerOrdersAsync(store, customer.Value, ct);
                AuditLog.Write(db, store, "customer", actor, tool, "orders", "ok", $"{orders.Count} sipariş");
                if (orders.Count == 0) return new("Hesabınızda kayıtlı sipariş bulamadım.", false, "", "Siparişlerim", tool);
                var latest = orders[0];
                string more = orders.Count > 1 ? " Diğer siparişleriniz: " + string.Join(", ", orders.Skip(1).Take(2).Select(Describe)) + "." : "";
                return new($"Son siparişiniz {Describe(latest)}.{more}", false, "", "Siparişlerim", tool);
            }
            if (tool == "get_order_status")
            {
                var o = await connector.GetOrderStatusAsync(store, customer.Value, orderId!.Value, ct);
                AuditLog.Write(db, store, "customer", actor, tool, "order:" + orderId, "ok", o.Status);
                return new($"Siparişiniz {Describe(o)}.", false, "", "Sipariş Durumu", tool);
            }
            // request_return (Prompt 03): fotoğraflı iade formu widget içinde açılır. Sipariş numarası verildiyse önce sahiplik
            // doğrulanır (başkasının siparişi "bulunamadı"); talep form gönderilince sunucuda yeniden doğrulanır.
            if (orderId != null) await connector.GetOrderStatusAsync(store, customer.Value, orderId.Value, ct);
            AuditLog.Write(db, store, "customer", actor, tool, orderId != null ? "order:" + orderId : "ticket:" + ticketId, "form");
            return new((orderId != null ? $"#{orderId} numaralı sipariş için fotoğraflı" : "Fotoğraflı") +
                " iade formunu açtım: siparişi ve ürünü seçip 1–3 fotoğraf yükleyin. Yapay zekâ fotoğrafta bozulmayı görürse tutar bakiyenize hemen geri yüklenir; görmezse mağaza talebi inceleyip size döner.",
                false, "", "İade Talebi", "return_form");
        }
        catch (StoreError e) when (e.Status == 404)
        {
            AuditLog.Write(db, store, "customer", actor, tool, "order:" + orderId, "not_found");
            return new("Bu numarayla hesabınıza ait bir sipariş bulamadım. Numarayı kontrol edip tekrar yazabilirsiniz.", false, "", "Sipariş Durumu", tool);
        }
        catch (Exception e) when (e is StoreError or UnsupportedConnectorOperationException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            AuditLog.Write(db, store, "customer", actor, tool, orderId != null ? "order:" + orderId : "orders", "error", e.Message);
            return new("Şu an sipariş bilgisine ulaşılamıyor.", true, "Mağaza sistemine ulaşılamadı (sipariş aracı)", "Temsilci", tool);
        }
    }
}
