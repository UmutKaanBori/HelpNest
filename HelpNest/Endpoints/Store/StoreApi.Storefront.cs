using System.Text.Json;

namespace HelpNestApp;

public static partial class StoreApi
{
    // Mağaza vitrini: ürünler, müşteri kaydı/girişi, hesap, cüzdan, siparişler.
    sealed partial class Routes
    {
        void MapStorefront()
        {
            app.MapGet("/saglik", () => Results.Ok(new
            {
                durum = "hazir",
                backend = ".NET",
                visionReady = File.Exists(Path.Combine(root, "model", "best.onnx"))
            }));

            app.MapGet("/urunler", () =>
            {
                using var db = Open();
                return Results.Ok(db.Rows("SELECT * FROM urunler"));
            });

            app.MapPost("/kayit", (JsonElement b) =>
            {
                string name = CommerceTools.S(b, "ad"), login = CommerceTools.S(b, "username"), password = CommerceTools.S(b, "sifre");
                if (login == "") login = CommerceTools.S(b, "email");
                login = login.ToLowerInvariant();
                if (name.Length < 2 || name.Length > 100 || login.Length < 3 || login.Length > 200 || password.Length < 6 || password.Length > 200)
                    throw new StoreError(400, "Ad, kullanıcı adı ve en az 6 karakterli şifre girin.");

                using var db = Open();
                db.Begin();
                if (db.Number("SELECT count(*) FROM kullanicilar WHERE email=$p0", login) > 0)
                    throw new StoreError(409, "Kullanıcı adı kayıtlı.");
                db.Execute("INSERT INTO kullanicilar(ad,email,sifre) VALUES($p0,$p1,$p2)", name, login, PasswordHasher.Hash(password));
                long uid = db.Number("SELECT last_insert_rowid()");
                // Explicit demo seed; never infer deposits from a balance read.
                db.Execute("INSERT INTO ledger VALUES($p0,'demo',100000)", uid);
                db.Commit();
                return Results.Ok(Session(db, uid));
            });

            app.MapPost("/giris", (JsonElement b) =>
            {
                using var db = Open();
                var rows = db.Rows("SELECT id,sifre FROM kullanicilar WHERE email=$p0", CommerceTools.S(b, "email").ToLowerInvariant());
                if (rows.Count != 1 || !PasswordHasher.Verify(CommerceTools.S(b, "sifre"), (string)rows[0]["sifre"]!))
                    throw new StoreError(401, "Kullanıcı adı veya şifre hatalı.");
                return Results.Ok(Session(db, Convert.ToInt64(rows[0]["id"])));
            });

            app.MapGet("/me", (HttpRequest req) =>
            {
                long uid = User(req);
                using var db = Open();
                return Results.Ok(db.Rows("SELECT id,ad,email,rol,adres FROM kullanicilar WHERE id=$p0", uid).Single());
            });

            // Checkout requires a delivery address, but the storefront previously had no place to enter one
            // (only the chat tool could set it). This reuses the same audited change_address tool.
            app.MapPut("/me/adres", (JsonElement b, HttpRequest req) =>
            {
                long uid = User(req);
                string address = CommerceTools.S(b, "address").Trim();
                var payload = JsonSerializer.SerializeToElement(new { orderId = 0, address });
                using var db = Open();
                return Results.Ok(CommerceTools.Execute(db, uid, "change_address", payload, "adres-" + Guid.NewGuid().ToString("N")));
            });

            app.MapDelete("/me", async (HttpRequest req) =>
            {
                long uid = User(req);
                var body = await JsonSerializer.DeserializeAsync<JsonElement>(req.Body);
                string password = CommerceTools.S(body, "password");
                if (password == "") throw new StoreError(400, "Hesabı silmek için şifrenizi girin.");
                using var db = Open();
                var credential = db.Text("SELECT sifre FROM kullanicilar WHERE id=$p0 AND rol='musteri'", uid);
                if (credential == "" || !PasswordHasher.Verify(password, credential))
                    throw new StoreError(403, "Şifre doğrulanamadı.");
                var photos = db.Rows("SELECT i.foto_yolu, s.store_id FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE s.kullanici_id=$p0", uid)
                    .Select(row => (Name: Convert.ToString(row["foto_yolu"]) ?? "", Store: Convert.ToInt64(row["store_id"]))).ToArray();
                db.Begin();
                // "Verilerimi sil" (Prompt 11): kişisel veriler silinir; sipariş tutarları ve ledger yasal saklama gereği
                // kişiyle bağı koparılarak (anonim) tutulur. Görüşmeler, adresler, serbest metinler ve fotoğraflar silinir.
                db.Execute("DELETE FROM hn.ticket_messages WHERE ticket_id IN (SELECT ticket FROM customer_tickets WHERE uid=$p0)", uid);
                if (db.Number("SELECT count(*) FROM hn.sqlite_master WHERE type='table' AND name='widget_handoff_pending'") > 0)
                    db.Execute("DELETE FROM hn.widget_handoff_pending WHERE ticket_id IN (SELECT ticket FROM customer_tickets WHERE uid=$p0)", uid);
                db.Execute("DELETE FROM hn.tickets WHERE id IN (SELECT ticket FROM customer_tickets WHERE uid=$p0)", uid);
                db.Execute("DELETE FROM agent_conversations WHERE uid=$p0", uid);
                db.Execute("DELETE FROM customer_tickets WHERE uid=$p0", uid);
                db.Execute("UPDATE iadeler SET foto_yolu='', musteri_aciklama='' WHERE kalem_id IN (SELECT k.id FROM siparis_kalemleri k JOIN siparisler s ON s.id=k.siparis_id WHERE s.kullanici_id=$p0)", uid);
                db.Execute("UPDATE siparisler SET adres='' WHERE kullanici_id=$p0", uid);
                db.Execute("DELETE FROM checkout WHERE uid=$p0", uid);
                db.Execute("DELETE FROM tool_requests WHERE uid=$p0", uid);
                db.Execute("UPDATE kullanicilar SET ad='Silinmiş Kullanıcı', email=$p1, adres='', sifre='DELETED', deleted_at=datetime('now') WHERE id=$p0",
                    uid, $"deleted_{uid}_{Guid.NewGuid():N}@deleted.local");
                db.Commit();
                foreach (var photo in photos.Where(p => p.Name != "" && Path.GetFileName(p.Name) == p.Name))
                    try { files.Delete(photo.Store, "iade", photo.Name); File.Delete(Path.Combine(uploads, photo.Name)); } catch (IOException) { /* Veritabanı silme işlemi tamamlandı; hem önekli hem eski düz yerleşim temizlenir. */ }
                using (var sdb = Open()) sdb.Execute("DELETE FROM customer_sessions WHERE uid=$p0", uid);
                return Results.Ok(new
                {
                    ok = true,
                    deletedAt = DateTime.UtcNow.ToString("O"),
                    removed = new[] { "ad, e-posta, adres ve şifre", "görüşmeler ve mesajlar", "iade fotoğrafları ve açıklamaları", "oturumlar" },
                    retained = "Sipariş tutarları ve muhasebe kaydı yasal saklama süresince kişisel bilgilerden arındırılmış olarak tutulur.",
                });
            });

            app.MapPost("/cikis", (HttpRequest req) =>
            {
                using (var sdb = Open()) sdb.Execute("DELETE FROM customer_sessions WHERE token_hash=$p0", Identity.Hash(req.Headers.Authorization.ToString().Replace("Bearer ", "")));
                return Results.Ok(new { ok = true });
            });

            app.MapGet("/cuzdan", (HttpRequest req) =>
            {
                long uid = User(req);
                using var db = Open();
                return Results.Ok(new { kurus = CommerceTools.Balance(db, uid) });
            });

            app.MapGet("/siparisler/{uid:long}", (long uid, HttpRequest req) =>
            {
                if (uid != User(req)) throw new StoreError(403, "Erişim reddedildi.");
                using var db = Open();
                return Results.Ok(CommerceTools.Orders(db, uid));
            });

            app.MapGet("/iadelerim/{uid:long}", (long uid, HttpRequest req) =>
            {
                if (uid != User(req)) throw new StoreError(403, "Erişim reddedildi.");
                using var db = Open();
                return Results.Ok(CommerceTools.Returns(db, uid));
            });

            app.MapPost("/siparis", (JsonElement b, HttpRequest req) =>
            {
                long uid = User(req);
                using var db = Open();
                return Results.Ok(CommerceTools.Execute(db, uid, "create_order", b, req.Headers["Idempotency-Key"].ToString()));
            });
        }
    }
}
