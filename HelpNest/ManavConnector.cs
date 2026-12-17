using System.Text.Json;

namespace HelpNestApp;

// Yerel Manavınız veritabanı ve CommerceTools kurallarını IStoreConnector arayüzüne bağlar.
public sealed class ManavConnector(Func<StoreDb> dbFactory) : IStoreConnector
{
    public string ConnectorType => "manav_local";
    public StoreConnectorCapability Capabilities => StoreConnectorCapability.All | StoreConnectorCapability.CustomerOrderTools;

    static void EnsureExtendedSchema(StoreDb db)
    {
        if (!db.Rows("PRAGMA table_info(urunler)").Any(x => Equals(x["name"], "stok")))
            db.Execute("ALTER TABLE urunler ADD COLUMN stok INTEGER NOT NULL DEFAULT 100");

        if (!db.Rows("PRAGMA table_info(kullanicilar)").Any(x => Equals(x["name"], "deleted_at")))
            db.Execute("ALTER TABLE kullanicilar ADD COLUMN deleted_at TEXT NOT NULL DEFAULT ''");

        db.Execute("""
        CREATE TABLE IF NOT EXISTS store_campaigns(
            id INTEGER PRIMARY KEY,
            store_id INTEGER NOT NULL DEFAULT 0,
            code TEXT NOT NULL,
            title TEXT NOT NULL,
            description TEXT NOT NULL,
            discount_kurus INTEGER NOT NULL DEFAULT 0,
            min_cart_kurus INTEGER NOT NULL DEFAULT 0,
            for_retention INTEGER NOT NULL DEFAULT 0,
            active INTEGER NOT NULL DEFAULT 1
        );
        """);

        if (db.Number("SELECT count(*) FROM store_campaigns") == 0)
        {
            db.Execute(
                "INSERT INTO store_campaigns(store_id,code,title,description,discount_kurus,min_cart_kurus,for_retention,active) VALUES(0,$p0,$p1,$p2,$p3,$p4,$p5,1)",
                "HOSGELDIN25", "Sepette 25 TL İndirim", "250 TL ve üzeri alışverişlerde 25 TL indirim.", 2500, 25000, 0);
            db.Execute(
                "INSERT INTO store_campaigns(store_id,code,title,description,discount_kurus,min_cart_kurus,for_retention,active) VALUES(0,$p0,$p1,$p2,$p3,$p4,$p5,1)",
                "KAL30", "Sana Özel 30 TL Sadakat Kuponu", "Bir sonraki siparişinde geçerli 30 TL indirim.", 3000, 15000, 1);
        }
    }

    static string ReadString(JsonElement body, string key) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.String
            ? x.GetString()!.Trim()
            : "";

    static long ReadLong(JsonElement body, string key) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out var n)
            ? n
            : 0;

    static bool ReadBool(JsonElement body, string key) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.True;

    public Task<object> SearchProductsAsync(long storeId, string query, int limit = 20, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        int safeLimit = Math.Clamp(limit, 1, 50);
        string term = (query ?? "").Trim();
        var rows = string.IsNullOrEmpty(term)
            ? db.Rows("SELECT id,ad,emoji,kategori,fiyat_kurus,stok FROM urunler ORDER BY id LIMIT $p0", safeLimit)
            : db.Rows("SELECT id,ad,emoji,kategori,fiyat_kurus,stok FROM urunler WHERE ad LIKE $p0 OR kategori LIKE $p0 ORDER BY id LIMIT $p1", $"%{term}%", safeLimit);
        return Task.FromResult<object>(new { storeId, query = term, count = rows.Count, products = rows });
    }

    public Task<object> GetProductStockAsync(long storeId, long productId, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        var rows = db.Rows("SELECT id,ad,kategori,fiyat_kurus,stok FROM urunler WHERE id=$p0", productId);
        if (rows.Count == 0) throw new StoreError(404, "Ürün bulunamadı.");
        var p = rows[0];
        long stok = Convert.ToInt64(p["stok"]);
        return Task.FromResult<object>(new
        {
            storeId,
            productId,
            ad = p["ad"],
            kategori = p["kategori"],
            fiyat_kurus = Convert.ToInt64(p["fiyat_kurus"]),
            stok,
            inStock = stok > 0
        });
    }

    public Task<object> VerifyCustomerAsync(long storeId, long customerId, string? sessionToken = null, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        var rows = db.Rows("SELECT id,ad,email,adres,deleted_at FROM kullanicilar WHERE id=$p0", customerId);
        if (rows.Count == 0 || !string.IsNullOrEmpty(Convert.ToString(rows[0]["deleted_at"])))
            throw new StoreError(404, "Aktif müşteri hesabı bulunamadı.");
        return Task.FromResult<object>(new
        {
            verified = true,
            storeId,
            account = rows[0],
            kurus = CommerceTools.Balance(db, customerId)
        });
    }

    public Task<object> QuoteOrderAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        var effectiveStore = storeId > 0 ? storeId : CommerceTools.Store(db);
        var policy = CommerceTools.Policy(db, effectiveStore);
        var q = CommerceTools.Quote(db, payload, policy);
        long total = q.Subtotal + q.Shipping;
        return Task.FromResult<object>(new
        {
            subtotal = q.Subtotal,
            shipping = q.Shipping,
            total,
            remaining = Math.Max(0, policy.FreeShipping - q.Subtotal),
            suggestions = q.Suggestions
        });
    }

    public Task<object> CalculateShippingAsync(long storeId, long customerId, JsonElement payload, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        var effectiveStore = storeId > 0 ? storeId : CommerceTools.Store(db);
        var policy = CommerceTools.Policy(db, effectiveStore);
        long subtotal = ReadLong(payload, "subtotalKurus");
        if (subtotal <= 0 && payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("kalemler", out _))
        {
            subtotal = CommerceTools.Quote(db, payload, policy).Subtotal;
        }
        long remaining = Math.Max(0, policy.FreeShipping - subtotal);
        long shipping = remaining > 0 ? policy.Shipping : 0;
        return Task.FromResult<object>(new
        {
            subtotalKurus = subtotal,
            shippingKurus = shipping,
            freeShippingThresholdKurus = policy.FreeShipping,
            remainingForFreeShippingKurus = remaining
        });
    }

    public Task<object> CreateOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        return Task.FromResult(CommerceTools.Execute(db, customerId, "create_order", payload, idempotencyKey));
    }

    public Task<object> GetOrdersAsync(long storeId, long customerId, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        return Task.FromResult(CommerceTools.Orders(db, customerId));
    }

    public Task<object> GetOrderItemsAsync(long storeId, long customerId, long orderId, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        CommerceTools.RefreshOrderStatuses(db);
        var orders = db.Rows("SELECT id,durum,toplam_kurus,tarih FROM siparisler WHERE id=$p0 AND kullanici_id=$p1", orderId, customerId);
        if (orders.Count == 0) throw new StoreError(404, "Sipariş bulunamadı.");
        var items = db.Rows(
            "SELECT k.*,u.ad urun_ad,u.emoji,(SELECT karar FROM iadeler WHERE kalem_id=k.id ORDER BY id DESC LIMIT 1) iade_durumu FROM siparis_kalemleri k JOIN urunler u ON u.id=k.urun_id WHERE k.siparis_id=$p0",
            orderId);
        return Task.FromResult<object>(new { order = orders[0], items });
    }

    public Task<object> CancelOrderAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        return Task.FromResult(CommerceTools.Execute(db, customerId, "cancel_order", payload, idempotencyKey));
    }

    public Task<object> ChangeAddressAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        return Task.FromResult(CommerceTools.Execute(db, customerId, "change_address", payload, idempotencyKey));
    }

    public Task<object> CreateReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        throw new StoreError(400, "İade için görsel yükleme uç noktasını (/iade) kullanın.");
    }

    public Task<object> CancelReturnAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        return Task.FromResult(CommerceTools.Execute(db, customerId, "cancel_return", payload, idempotencyKey));
    }

    public Task<object> ProcessRefundAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length < 8)
            throw new StoreError(400, "Geçerli Idempotency-Key gerekli.");
        long returnId = ReadLong(payload, "returnId");
        long amountKurus = ReadLong(payload, "amountKurus");
        if (returnId <= 0 || amountKurus <= 0)
            throw new StoreError(400, "Geçerli iade kimliği ve kuruş tutarı gereklidir.");

        using var db = dbFactory();
        EnsureExtendedSchema(db);
        db.Begin();
        var rows = db.Rows(
            "SELECT i.id,i.kalem_id,i.karar,s.kullanici_id FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.id=$p0 AND s.kullanici_id=$p1",
            returnId, customerId);
        if (rows.Count == 0) throw new StoreError(404, "İade kaydı bulunamadı.");
        long kalemId = Convert.ToInt64(rows[0]["kalem_id"]);
        db.Execute("UPDATE iadeler SET karar='ONAYLANDI' WHERE id=$p0", returnId);
        db.Execute("INSERT OR IGNORE INTO ledger(uid,ref,kurus) VALUES($p0,$p1,$p2)", customerId, "iade:" + kalemId, amountKurus);
        db.Commit();
        return Task.FromResult<object>(new { returnId, kalemId, refundedKurus = amountKurus, kurus = CommerceTools.Balance(db, customerId) });
    }

    public Task<object> GetEligibleCampaignsAsync(long storeId, long customerId, string context = "general", CancellationToken ct = default)
    {
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        var effectiveStore = storeId > 0 ? storeId : CommerceTools.Store(db);
        var policy = CommerceTools.Policy(db, effectiveStore);
        var campaigns = db.Rows(
            "SELECT id,code,title,description,discount_kurus,min_cart_kurus,for_retention FROM store_campaigns WHERE active=1 AND (store_id=0 OR store_id=$p0) ORDER BY for_retention DESC, discount_kurus DESC",
            effectiveStore);
        return Task.FromResult<object>(new
        {
            storeId = effectiveStore,
            context,
            freeShippingThresholdKurus = policy.FreeShipping,
            campaigns
        });
    }

    public Task<object> RequestAccountDeletionAsync(long storeId, long customerId, JsonElement payload, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length < 8)
            throw new StoreError(400, "Geçerli Idempotency-Key gerekli.");

        using var db = dbFactory();
        EnsureExtendedSchema(db);
        db.Begin();

        var existingReq = db.Rows("SELECT payload,result FROM tool_requests WHERE uid=$p0 AND key=$p1", customerId, idempotencyKey);
        string rawPayload = "request_account_deletion:" + (payload.ValueKind == JsonValueKind.Undefined ? "{}" : payload.GetRawText());
        if (existingReq.Count > 0)
        {
            if ((string)existingReq[0]["payload"]! != rawPayload)
                throw new StoreError(409, "İşlem anahtarı başka bir istekte kullanılmış.");
            db.Commit();
            return Task.FromResult<object>(JsonSerializer.Deserialize<JsonElement>((string)existingReq[0]["result"]!));
        }

        var users = db.Rows("SELECT id,ad,email,deleted_at FROM kullanicilar WHERE id=$p0", customerId);
        if (users.Count == 0 || !string.IsNullOrEmpty(Convert.ToString(users[0]["deleted_at"])))
            throw new StoreError(404, "Aktif müşteri hesabı bulunamadı.");

        // Hesap silme öncesinde müşteriye en fazla 1 uygun kampanya önerilir; kabul edilmezse silmeyi engellemez.
        var retentionRows = db.Rows(
            "SELECT code,title,description,discount_kurus,min_cart_kurus FROM store_campaigns WHERE active=1 AND (store_id=0 OR store_id=$p0) ORDER BY for_retention DESC, discount_kurus DESC LIMIT 1",
            storeId);
        object? singleCampaign = retentionRows.Count > 0 ? retentionRows[0] : null;

        bool confirmed = ReadBool(payload, "confirmed");
        if (!confirmed)
        {
            var preview = new
            {
                status = "CONFIRMATION_REQUIRED",
                message = "Hesabınızı silmeden önce size özel 1 kampanya fırsatını değerlendirebilirsiniz; istemezseniz confirmed=true ile silme işlemini tamamlayabilirsiniz.",
                campaignOffer = singleCampaign,
                requiresConfirmation = true
            };
            db.Commit();
            return Task.FromResult<object>(preview);
        }

        long activeOrders = db.Number(
            "SELECT count(*) FROM siparisler WHERE kullanici_id=$p0 AND durum IN ('HAZIRLANIYOR','KARGODA')",
            customerId);
        if (activeOrders > 0)
            throw new StoreError(409, "Hazırlanan veya kargodaki aktif siparişiniz varken hesap silinemez.");

        long pendingReturns = db.Number(
            "SELECT count(*) FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE s.kullanici_id=$p0 AND i.karar='INCELEMEDE'",
            customerId);
        if (pendingReturns > 0)
            throw new StoreError(409, "İncelemedeki iade talebiniz sonuçlanmadan hesap silinemez.");

        long balanceKurus = CommerceTools.Balance(db, customerId);
        if (balanceKurus > 0)
            throw new StoreError(409, $"Hesabınızda {CommerceTools.Tl(balanceKurus)} TL bakiye bulunmaktadır; bakiye sıfırlanmadan hesap silinemez.");

        string anonymizedEmail = $"deleted_{customerId}_{Guid.NewGuid():N}@deleted.local";
        db.Execute(
            "UPDATE kullanicilar SET ad='Silinmiş Kullanıcı', email=$p0, adres='', sifre='DELETED', deleted_at=datetime('now') WHERE id=$p1",
            anonymizedEmail, customerId);

        var result = new
        {
            status = "DELETED",
            customerId,
            ledgerPreserved = true,
            offeredCampaignIgnored = singleCampaign != null,
            message = "Hesabınız silindi; muhasebe kayıtları anonimleştirilerek korundu."
        };
        db.Execute("INSERT INTO tool_requests VALUES($p0,$p1,$p2,$p3)", customerId, idempotencyKey, rawPayload, JsonSerializer.Serialize(result));
        db.Commit();
        return Task.FromResult<object>(result);
    }

    // Prompt 10: doğrulanmış müşteri araçları. Demo mağazada müşteri kimliği yerel kullanıcı kimliğidir.
    static string StatusText(string durum) => durum switch
    {
        "HAZIRLANIYOR" => "Hazırlanıyor",
        "HAZIR" => "Hazır / kargoya verildi",
        "TESLIM" or "TESLIM_EDILDI" => "Teslim edildi",
        "IPTAL" => "İptal edildi",
        _ => durum,
    };
    static CustomerOrder ToOrder(Dictionary<string, object?> r)
    {
        long id = Convert.ToInt64(r["id"]);
        string durum = Convert.ToString(r["durum"]) ?? "";
        return new CustomerOrder(id, id.ToString(System.Globalization.CultureInfo.InvariantCulture), durum, StatusText(durum),
            Convert.ToInt64(r["toplam_kurus"]), "TRY", Convert.ToString(r["tarih"]) ?? "");
    }
    public Task<IReadOnlyList<CustomerOrder>> ListCustomerOrdersAsync(long storeId, long customerId, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        CommerceTools.RefreshOrderStatuses(db);
        IReadOnlyList<CustomerOrder> list = db.Rows("SELECT id,durum,toplam_kurus,tarih FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 ORDER BY id DESC LIMIT 10", customerId, storeId)
            .Select(ToOrder).ToList();
        return Task.FromResult(list);
    }
    public Task<CustomerOrder> GetOrderStatusAsync(long storeId, long customerId, long orderId, CancellationToken ct = default)
    {
        if (customerId <= 0) throw new StoreError(400, "Doğrulanmış müşteri gerekli.");
        using var db = dbFactory();
        EnsureExtendedSchema(db);
        CommerceTools.RefreshOrderStatuses(db);
        var rows = db.Rows("SELECT id,durum,toplam_kurus,tarih FROM siparisler WHERE id=$p0 AND kullanici_id=$p1 AND store_id=$p2", orderId, customerId, storeId);
        if (rows.Count == 0) throw new StoreError(404, "Sipariş bulunamadı.");
        return Task.FromResult(ToOrder(rows[0]));
    }
    public async Task<ReturnRequestResult> RequestReturnAsync(long storeId, long customerId, long orderId, string reason, string idempotencyKey, CancellationToken ct = default)
    {
        // Sahiplik denetimi; demo mağazada iade fotoğraflı iade akışıyla sonuçlanır, burada para veya stok değişmez.
        await GetOrderStatusAsync(storeId, customerId, orderId, ct);
        return new ReturnRequestResult(orderId, false, "Demo mağazada iade, fotoğraflı iade akışıyla tamamlanır; talep temsilci onayına alındı.");
    }
}
