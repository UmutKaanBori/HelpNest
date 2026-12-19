using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelpNestApp;

public static partial class StoreApi
{
    // Mağaza yönetimi: siparişler (iptal, adres, iade, teslim) ve ticaret politikası.
    sealed partial class Routes
    {
        void MapMerchant()
        {
            app.MapGet("/api/merchant/orders", (HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                using var db = Open();
                CommerceTools.RefreshOrderStatuses(db);
                // Mağaza filtresi hem siparişte hem kalem sorgusunda korunur.
                var orders = db.Rows("""
                    SELECT s.id, s.kullanici_id, u.ad musteri, u.email, s.tarih, s.durum, s.hazir_tarihi, s.teslim_tarihi,
                           s.adres, s.toplam_kurus, s.kargo_kurus,
                           (SELECT COALESCE(SUM(kurus), 0) FROM ledger WHERE uid=s.kullanici_id AND ref='siparis:' || s.id) odeme_kurus
                    FROM siparisler s JOIN kullanicilar u ON u.id=s.kullanici_id
                    WHERE s.store_id=$p0 ORDER BY s.tarih DESC, s.id DESC LIMIT 100
                    """, store);
                foreach (var order in orders)
                {
                    order["iade_kurus"] = CommerceTools.Refunded(db, Convert.ToInt64(order["kullanici_id"]), Convert.ToInt64(order["id"]));
                    order["kalemler"] = db.Rows("""
                        SELECT k.id, k.urun_id, u.ad urun_ad, k.adet, k.birim_fiyat_kurus,
                               (SELECT karar FROM iadeler WHERE kalem_id=k.id ORDER BY id DESC LIMIT 1) iade_durumu
                        FROM siparis_kalemleri k JOIN urunler u ON u.id=k.urun_id
                        JOIN siparisler s ON s.id=k.siparis_id
                        WHERE s.id=$p0 AND s.store_id=$p1 ORDER BY k.id
                        """, order["id"], store);
                }
                return Results.Ok(orders);
            });

            app.MapPost("/api/merchant/orders/{id:long}/cancel", (long id, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                using var db = Open();
                var rows = db.Rows("SELECT kullanici_id,durum FROM siparisler WHERE id=$p0 AND store_id=$p1", id, store);
                if (rows.Count != 1) throw new StoreError(404, "Sipariş bulunamadı.");
                if (!Equals(rows[0]["durum"], "HAZIRLANIYOR")) throw new StoreError(409, "Yalnızca hazırlanan sipariş iptal edilebilir.");
                long uid = Convert.ToInt64(rows[0]["kullanici_id"]);
                var result = CommerceTools.Execute(db, uid, "cancel_order",
                    JsonSerializer.SerializeToElement(new { orderId = id }), "merchant-cancel-" + id);
                string ticket = db.Text("SELECT ticket FROM customer_tickets WHERE uid=$p0 AND store_id=$p1 ORDER BY rowid DESC LIMIT 1", uid, store);
                if (ticket != "") Message(db, ticket, "Müşteri Temsilcisi", "Mağaza yönetiminden #" + id + " numaralı siparişiniz iptal edildi. Kalan ödeme bakiyenize iade edildi.");
                return Results.Ok(result);
            });

            app.MapPost("/api/merchant/orders/{id:long}/address", (long id, JsonElement b, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                string address = CommerceTools.S(b, "address").Trim();
                if (address.Length < 10 || address.Length > 1000) throw new StoreError(400, "Adres 10–1000 karakter olmalıdır.");
                using var db = Open();
                db.Begin();
                var rows = db.Rows("SELECT kullanici_id FROM siparisler WHERE id=$p0 AND store_id=$p1", id, store);
                if (rows.Count != 1) throw new StoreError(404, "Sipariş bulunamadı.");
                if (db.Execute("UPDATE siparisler SET adres=$p0 WHERE id=$p1 AND store_id=$p2 AND durum='HAZIRLANIYOR'",
                    address, id, store) != 1)
                    throw new StoreError(409, "Adres yalnızca hazırlanan siparişte değiştirilebilir.");
                long uid = Convert.ToInt64(rows[0]["kullanici_id"]);
                string ticket = db.Text("SELECT ticket FROM customer_tickets WHERE uid=$p0 AND store_id=$p1 ORDER BY rowid DESC LIMIT 1", uid, store);
                if (ticket != "") Message(db, ticket, "Müşteri Temsilcisi", "#" + id + " numaralı siparişinizin teslimat adresi mağaza yönetiminden güncellendi.");
                db.Commit();
                return Results.Ok(new { ok = true, orderId = id, address });
            });

            // Mağaza yöneticisi sipariş ödemesinin bir kısmını veya tamamını müşteri bakiyesine iade eder.
            // Toplam iade, ödenen tutarı aşamaz; Idempotency-Key aynı isteğin iki kez işlenmesini engeller.
            app.MapPost("/api/merchant/orders/{id:long}/refund", (long id, JsonElement b, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                long amount = CommerceTools.N(b, "amountKurus");
                string reason = CommerceTools.S(b, "reason");
                if (amount <= 0) throw new StoreError(400, "İade tutarı sıfırdan büyük olmalıdır.");
                if (reason.Length > 300) throw new StoreError(400, "Açıklama en fazla 300 karakter olabilir.");
                string key = req.Headers["Idempotency-Key"].ToString().Trim();
                if (!Regex.IsMatch(key, "^[A-Za-z0-9-]{8,64}$")) key = Guid.NewGuid().ToString("N");

                using var db = Open();
                db.Begin();
                var rows = db.Rows("SELECT kullanici_id FROM siparisler WHERE id=$p0 AND store_id=$p1", id, store);
                if (rows.Count != 1) throw new StoreError(404, "Sipariş bulunamadı.");
                long uid = Convert.ToInt64(rows[0]["kullanici_id"]);
                string reference = $"yonetim-iade:{id}:{key}";
                if (db.Number("SELECT count(*) FROM ledger WHERE uid=$p0 AND ref=$p1", uid, reference) > 0)
                {
                    db.Commit();
                    return Results.Ok(new { ok = true, orderId = id, refundedKurus = CommerceTools.Refunded(db, uid, id), duplicate = true });
                }
                long paid = -db.Number("SELECT coalesce(sum(kurus),0) FROM ledger WHERE uid=$p0 AND ref=$p1", uid, "siparis:" + id);
                if (paid <= 0) throw new StoreError(409, "Bu sipariş için ödeme kaydı bulunamadı.");
                long remaining = paid - CommerceTools.Refunded(db, uid, id);
                if (amount > remaining)
                    throw new StoreError(409, $"İade edilebilecek en fazla tutar {CommerceTools.Tl(Math.Max(0, remaining))} TL.");
                db.Execute("INSERT INTO ledger VALUES($p0,$p1,$p2)", uid, reference, amount);
                string ticket = db.Text("SELECT ticket FROM customer_tickets WHERE uid=$p0 AND store_id=$p1 ORDER BY rowid DESC LIMIT 1", uid, store);
                if (ticket != "")
                    Message(db, ticket, "Müşteri Temsilcisi",
                        $"#{id} numaralı siparişiniz için {CommerceTools.Tl(amount)} TL bakiyenize iade edildi." + (reason != "" ? $" Açıklama: {reason}" : ""));
                db.Commit();
                return Results.Ok(new { ok = true, orderId = id, amountKurus = amount, refundedKurus = paid - remaining + amount });
            });

            app.MapPost("/api/merchant/orders/{id:long}/deliver", (long id, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                using var db = Open();
                db.Begin();
                CommerceTools.RefreshOrderStatuses(db);
                if (db.Execute("UPDATE siparisler SET durum='TESLIM_EDILDI',teslim_tarihi=datetime('now') WHERE id=$p0 AND store_id=$p1 AND durum='HAZIR'", id, store) != 1)
                    throw new StoreError(409, "Yalnızca hazırlanmış sipariş teslim edildi olarak onaylanabilir.");
                db.Commit();
                return Results.Ok(new { ok = true, orderId = id, status = "TESLIM_EDILDI" });
            });

            app.MapGet("/api/commerce/policy", (HttpRequest req) =>
            {
                var store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                using var db = Open();
                return Results.Ok(CommerceTools.Policy(db, store));
            });

            app.MapPut("/api/commerce/policy", (CommercePolicy p, HttpRequest req) =>
            {
                var store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                if (p.ReturnDays < 0 || p.ReturnDays > 365 || !double.IsFinite(p.Threshold) || p.Threshold < 0.5 || p.Threshold > 1 || p.FreeShipping < 0 || p.Shipping < 0 || p.FreeShipping > 100000000 || p.Shipping > 1000000)
                    throw new StoreError(400, "Politika değerleri geçersiz.");
                using var db = Open();
                db.Execute("INSERT INTO commerce_policy VALUES($p0,$p1,$p2,$p3,$p4,$p5) ON CONFLICT(store_id) DO UPDATE SET return_days=excluded.return_days,threshold=excluded.threshold,free_shipping=excluded.free_shipping,shipping=excluded.shipping,returns_enabled=excluded.returns_enabled",
                    store, p.ReturnDays, p.Threshold, p.FreeShipping, p.Shipping, p.ReturnsEnabled ? 1 : 0);
                return Results.Ok(p);
            });
        }
    }
}
