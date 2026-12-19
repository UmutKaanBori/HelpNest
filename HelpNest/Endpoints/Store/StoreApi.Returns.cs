using System.Text.Json;

namespace HelpNestApp;

public static partial class StoreApi
{
    // Fotoğraflı iade: müşteri iade talebi, fotoğraf ön analizi ve yönetici iade incelemesi.
    sealed partial class Routes
    {
        void MapReturns()
        {
            app.MapPost("/iade", async (HttpRequest req) =>
            {
                var uid = User(req);
                var form = await req.ReadFormAsync();
                if (!long.TryParse(form["kalem_id"], out var line)) throw new StoreError(400, "Sipariş kalemi gerekli.");
                string description = form["aciklama"].ToString().Trim(), ticket = form["ticketId"].ToString();
                if (description.Length < 5 || description.Length > 2000)
                    throw new StoreError(400, "İade açıklaması 5–2000 karakter olmalıdır.");
                var photo = form.Files.GetFile("foto") ?? throw new StoreError(400, "Ürün görseli gerekli.");
                if (photo.Length > 8 * 1024 * 1024) throw new StoreError(400, "Görsel en fazla 8 MB olabilir.");

                using var db = Open();
                var store = RequireStore(db);
                var rows = db.Rows(
                    "SELECT k.*,s.tarih,s.durum,u.ad AS urun_ad,u.sinif_anahtari FROM siparis_kalemleri k JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE k.id=$p0 AND s.kullanici_id=$p1 AND s.store_id=$p2",
                    line, uid, store
                );
                if (rows.Count != 1) throw new StoreError(404, "Sipariş kalemi bulunamadı.");

                using var memory = new MemoryStream();
                await photo.CopyToAsync(memory);
                var bytes = memory.ToArray();
                VisionAnalysis? detail = analyzer == null ? vision.Analyze(bytes) : null;
                (string Label, double Confidence) analysis = detail != null
                    ? VisionMlOps.DecisionInput(detail)
                    : analyzer!.Classify(bytes);
                HelpNestMetrics.Vision(detail != null ? "vision-produce" : "test-analyzer", analysis.Confidence);
                // Güvenilir biçimde başka bir ürün tanınırsa yanlış ürün için iade kaydı açılmaz.
                var expectedClass = Convert.ToString(rows[0]["sinif_anahtari"]) ?? "";
                var (detectedClass, rotten) = ProduceNames.Split(analysis.Label);
                if (expectedClass != "" && detectedClass != "" && detectedClass != expectedClass && analysis.Confidence >= 0.8)
                    throw new StoreError(422, $"Beklenen: {Convert.ToString(rows[0]["urun_ad"])}. Algılanan: {(rotten ? "çürük " : "")}{ProduceNames.Turkish(detectedClass).ToLower(TrCulture)}. Lütfen doğru ürünün görselini yükleyin.");
                string filename = Guid.NewGuid().ToString("N") + ".jpg";

                // Görsel yeniden kodlanır; EXIF (konum dahil) ve diğer meta veriler açıkça silinir. Eski kod yalnızca yeniden kodluyordu ve
                // ImageSharp EXIF'i koruyordu (eklenti seti Prompt 03'te testle bulundu).
                await files.SaveAsync(store, "iade", filename, WooReturns.SanitizePhoto(bytes));

                try
                {
                    db.Begin();
                    if (db.Text("SELECT durum FROM siparisler WHERE id=$p0", rows[0]["siparis_id"]) == "IPTAL")
                        throw new StoreError(409, "İptal edilen sipariş için iade açılamaz.");
                    if (db.Number("SELECT count(*) FROM iadeler WHERE kalem_id=$p0 AND karar!='VAZGECILDI'", line) > 0)
                        throw new StoreError(409, "Bu ürün için iade zaten mevcut.");
                    if (db.Number("SELECT count(*) FROM ledger WHERE uid=$p0 AND ref=$p1", uid, "iade:" + line) > 0)
                        throw new StoreError(409, "Bu ürünün tutarı zaten iade edildi.");

                    var policy = CommerceTools.Policy(db, store);
                    bool inWindow = db.Number("SELECT count(*) FROM siparisler WHERE id=$p0 AND julianday('now')-julianday(tarih) BETWEEN 0 AND $p1", rows[0]["siparis_id"], policy.ReturnDays) == 1;
                    bool paid = db.Number("SELECT count(*) FROM ledger WHERE uid=$p0 AND ref=$p1 AND kurus<0", uid, "siparis:" + rows[0]["siparis_id"]) == 1;
                    var expected = Convert.ToString(rows[0]["sinif_anahtari"]);
                    bool approved = policy.ReturnsEnabled && inWindow && paid && !string.IsNullOrEmpty(expected)
                        && analysis.Label == "rotten" + expected && analysis.Confidence >= policy.Threshold;
                    var checks = ReturnExplainer.Explain(expected ?? "", Convert.ToString(rows[0]["urun_ad"]) ?? "Ürün",
                        analysis.Label, analysis.Confidence, policy.Threshold, policy.ReturnsEnabled, inWindow, paid, policy.ReturnDays);

                    if (ticket != "") OwnTicket(db, uid, ticket, store);
                    else ticket = Start(db, uid, store);

                    var decision = approved ? "ONAYLANDI" : "INCELEMEDE";
                    long amount = db.Number("SELECT birim_fiyat_kurus*adet FROM siparis_kalemleri WHERE id=$p0", line);
                    string productName = Convert.ToString(rows[0]["urun_ad"]) ?? "Ürün";
                    string reason = approved
                        ? $"İadeniz onaylandı; {CommerceTools.Tl(amount)} TL bakiyenize aktarıldı."
                        : "Görsel, açıklama ve politika kontrolü temsilci incelemesine aktarıldı.";

                    db.Execute(
                        "INSERT INTO iadeler(kalem_id,foto_yolu,ai_tahmin,guven,karar,aciklama,tarih,musteri_aciklama,ticket_id,policy_snapshot,ml_detail) VALUES($p0,$p1,$p2,$p3,$p4,$p5,datetime('now'),$p6,$p7,$p8,$p9)",
                        line, filename, analysis.Label, analysis.Confidence, decision, reason, description, ticket,
                        JsonSerializer.Serialize(new { policy, inWindow, paid }),
                        ReturnExplainer.Serialize(checks, detail)
                    );
                    VisionMlOps.AfterReturn(db, db.Number("SELECT last_insert_rowid()"), detail, analysis, policy.Threshold);

                    Message(db, ticket, "Müşteri", $"[Görselli İade Talebi - {productName}] {description}");

                    if (approved)
                    {
                        db.Execute("INSERT INTO ledger VALUES($p0,$p1,$p2)", uid, "iade:" + line, amount);
                        Message(db, ticket, "NestAI", $"{reason} Analiz: {analysis.Label}; güven: %{analysis.Confidence * 100:0.0}.");
                    }
                    else
                    {
                        string escalationWhy = ReturnExplainer.EscalationReason(checks);

                        string ctx = BuildCustomerContextSummary(
                            db, uid, store, escalationWhy,
                            $"Sipariş #{rows[0]["siparis_id"]} · {productName} ({CommerceTools.Tl(amount)} TL) · Açıklama: {description}"
                        );
                        db.Execute(
                            "UPDATE hn.tickets SET state='TEMSILCI', escalation_reason=$p0, context_summary=$p1, updated_at=datetime('now') WHERE id=$p2",
                            escalationWhy, ctx, ticket
                        );
                        Message(db, ticket, "NestAI",
                            $"{reason} Analiz: {analysis.Label}; güven: %{analysis.Confidence * 100:0.0} (otomatik onay eşiği: %{policy.Threshold * 100:0}). Konuşmanız ürün görseli ve tüm sipariş bağlamıyla otomatik olarak canlı müşteri temsilcimize aktarıldı."
                            + (detail is { OutOfScope: true } ? " " + VisionMlOps.RetakeHint : ""));
                    }

                    db.Commit();
                    return Results.Ok(new
                    {
                        karar = decision,
                        aciklama = reason,
                        tahmin = analysis.Label,
                        tahminTr = ProduceNames.Describe(analysis.Label),
                        guven = analysis.Confidence,
                        kontroller = checks,
                        analiz = detail,
                        ticketId = ticket,
                        kurus = CommerceTools.Balance(db, uid)
                    });
                }
                catch
                {
                    files.Delete(store, "iade", filename);
                    throw;
                }
            }).DisableAntiforgery();

            app.MapGet("/iade-foto/{filename}", (string filename, HttpRequest req) =>
            {
                var uid = User(req);
                using var db = Open();
                if (Path.GetFileName(filename) != filename || db.Number("SELECT count(*) FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.foto_yolu=$p0 AND s.kullanici_id=$p1", filename, uid) == 0)
                    throw new StoreError(404, "Görsel bulunamadı.");
                return Photo(PhotoStore(db, filename), filename);
            });

            // Customer-side photo check before a return is filed. It deliberately reports only photo quality and
            // which product is visible, never the spoilage score or the approval threshold: exposing those would let
            // a customer retry photos until one passes the automatic refund rule.
            app.MapPost("/iade/on-analiz", async (HttpRequest req) =>
            {
                var uid = User(req);
                var form = await req.ReadFormAsync();
                var bytes = await ReadPhoto(req, "foto");
                string expectedProduct = "", expectedTr = "";
                if (long.TryParse(form["kalem_id"], out var line))
                {
                    using var db = Open();
                    var rows = db.Rows("SELECT u.ad,u.sinif_anahtari FROM siparis_kalemleri k JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE k.id=$p0 AND s.kullanici_id=$p1", line, uid);
                    if (rows.Count == 1) { expectedTr = Convert.ToString(rows[0]["ad"]) ?? ""; expectedProduct = Convert.ToString(rows[0]["sinif_anahtari"]) ?? ""; }
                }
                if (analyzer != null)
                {
                    var (label, _) = analyzer.Classify(bytes);
                    var (p, _) = ProduceNames.Split(label);
                    return Results.Ok(new { modelOk = true, issues = Array.Empty<string>(), visibleProduct = ProduceNames.Turkish(p), expected = expectedTr, match = expectedProduct == "" || p == expectedProduct });
                }
                var a = vision.Analyze(bytes);
                bool match = expectedProduct == "" || (a.ModelOk && a.Product == expectedProduct);
                return Results.Ok(new { modelOk = a.ModelOk, issues = a.Quality.Issues, visibleProduct = a.ProductTr, expected = expectedTr, match });
            }).DisableAntiforgery();

            app.MapGet("/api/commerce/returns", (HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                using var db = Open();
                return Results.Ok(db.Rows("SELECT i.*,u.ad musteri,ur.ad urun_ad,s.id siparis_id,k.birim_fiyat_kurus*k.adet tutar_kurus FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id JOIN kullanicilar u ON u.id=s.kullanici_id JOIN urunler ur ON ur.id=k.urun_id WHERE s.store_id=$p0 ORDER BY i.id DESC", store));
            });

            app.MapGet("/api/commerce/returns/{id:long}/photo", (long id, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                using var db = Open();
                var name = db.Text("SELECT foto_yolu FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.id=$p0 AND s.store_id=$p1", id, store);
                if (name == "" || Path.GetFileName(name) != name) throw new StoreError(404, "Görsel bulunamadı.");
                return Photo(PhotoStore(db, name), name);
            });

            app.MapPost("/api/commerce/returns/{id:long}/review", (long id, JsonElement b, HttpRequest req) =>
            {
                long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
                string decision = CommerceTools.S(b, "decision");
                if (decision is not ("ONAYLANDI" or "REDDEDILDI")) throw new StoreError(400, "Geçersiz karar.");

                using var db = Open();
                db.Begin();
                var rows = db.Rows("SELECT i.*,s.kullanici_id,s.durum,s.id sid,k.birim_fiyat_kurus*k.adet amount FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.id=$p0 AND s.store_id=$p1", id, store);
                if (rows.Count != 1 || !Equals(rows[0]["karar"], "INCELEMEDE") || Equals(rows[0]["durum"], "IPTAL"))
                    throw new StoreError(409, "İade incelemeye uygun değil.");

                var row = rows[0];
                if (decision == "ONAYLANDI")
                {
                    if (db.Number("SELECT count(*) FROM ledger WHERE uid=$p0 AND ref=$p1 AND kurus<0", row["kullanici_id"], "siparis:" + row["sid"]) != 1)
                        throw new StoreError(409, "Ödeme kaydı bulunamadı.");
                    long uidR = Convert.ToInt64(row["kullanici_id"]), sidR = Convert.ToInt64(row["sid"]);
                    long paidR = -db.Number("SELECT kurus FROM ledger WHERE uid=$p0 AND ref=$p1", uidR, "siparis:" + sidR);
                    if (Convert.ToInt64(row["amount"]) > paidR - CommerceTools.Refunded(db, uidR, sidR))
                        throw new StoreError(409, "Bu siparişe daha önce yapılan iadeler nedeniyle kalem tutarı iade edilemez.");
                    db.Execute("INSERT INTO ledger VALUES($p0,$p1,$p2)", row["kullanici_id"], "iade:" + row["kalem_id"], row["amount"]);
                }

                db.Execute("UPDATE iadeler SET karar=$p0,aciklama='Temsilci tarafından incelendi.' WHERE id=$p1", decision, id);
                Message(db, (string)row["ticket_id"]!, "Müşteri Temsilcisi",
                    decision == "ONAYLANDI"
                        ? $"İade onaylandı; {CommerceTools.Tl(Convert.ToInt64(row["amount"]))} TL bakiyenize aktarıldı."
                        : "İade talebi reddedildi.");
                db.Commit();
                return Results.Ok(new { ok = true });
            });
        }
    }
}
