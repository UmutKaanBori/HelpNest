using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

public static class StoreApi
{
    private static readonly CultureInfo TrCulture = new("tr-TR");

    private static void EnsureHelpNestSchema(string helpnestDbPath)
    {
        using var hnConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnestDbPath }.ToString());
        hnConn.Open();
        PdfKnowledgeService.EnsureSchema(hnConn);

        bool hasTicketsTable = false;
        using (var chk = hnConn.CreateCommand())
        {
            chk.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tickets'";
            hasTicketsTable = Convert.ToInt32(chk.ExecuteScalar()) > 0;
        }
        if (!hasTicketsTable) return;

        bool hasContextCol = false;
        using (var info = hnConn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(tickets)";
            using var r = info.ExecuteReader();
            while (r.Read())
            {
                if (string.Equals(r.GetString(1), "context_summary", StringComparison.OrdinalIgnoreCase))
                    hasContextCol = true;
            }
        }
        if (!hasContextCol)
        {
            using var alter = hnConn.CreateCommand();
            alter.CommandText = "ALTER TABLE tickets ADD COLUMN context_summary TEXT NOT NULL DEFAULT ''";
            alter.ExecuteNonQuery();
        }
        // Sources and quick replies of an assistant message (JSON), shown under the bubble.
        bool hasMetaCol = false;
        using (var info = hnConn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(ticket_messages)";
            using var reader = info.ExecuteReader();
            while (reader.Read()) if (reader.GetString(1) == "meta") hasMetaCol = true;
        }
        if (!hasMetaCol)
        {
            using var alter = hnConn.CreateCommand();
            alter.CommandText = "ALTER TABLE ticket_messages ADD COLUMN meta TEXT";
            alter.ExecuteNonQuery();
        }
    }

    private static string BuildCustomerContextSummary(StoreDb db, long uid, long store, string reason, string latestDetail)
    {
        var userRows = db.Rows("SELECT ad, email, adres FROM kullanicilar WHERE id=$p0", uid);
        string userInfo = userRows.Count == 1
            ? $"{userRows[0]["ad"]} ({userRows[0]["email"]})"
            : $"Müşteri #{uid}";
        string addressInfo = userRows.Count == 1 && !string.IsNullOrWhiteSpace(Convert.ToString(userRows[0]["adres"]))
            ? Convert.ToString(userRows[0]["adres"])!
            : "Kayıtlı adres yok";
        long balanceKurus = CommerceTools.Balance(db, uid);

        var recentOrders = db.Rows(
            "SELECT id, durum, toplam_kurus, tarih FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 ORDER BY id DESC LIMIT 3",
            uid, store
        );
        string orderSummary = recentOrders.Count > 0
            ? string.Join(", ", recentOrders.Select(o => $"#{o["id"]} ({o["durum"]}, {CommerceTools.Tl(Convert.ToInt64(o["toplam_kurus"]))} TL)"))
            : "Sipariş yok";

        var recentReturns = db.Rows(
            """
            SELECT i.id, u.ad AS urun_ad, i.karar, i.guven
            FROM iadeler i
            JOIN siparis_kalemleri k ON k.id = i.kalem_id
            JOIN siparisler s ON s.id = k.siparis_id
            JOIN urunler u ON u.id = k.urun_id
            WHERE s.kullanici_id=$p0 AND s.store_id=$p1
            ORDER BY i.id DESC LIMIT 3
            """,
            uid, store
        );
        string returnSummary = recentReturns.Count > 0
            ? string.Join(", ", recentReturns.Select(r => $"İade #{r["id"]} ({r["urun_ad"]}, {r["karar"]}, Güven %{Math.Round(Convert.ToDouble(r["guven"]) * 100)})"))
            : "İade talebi yok";

        string cleanDetail = latestDetail.Length > 240 ? latestDetail[..240] + "..." : latestDetail;
        return $"Müşteri: {userInfo} | Bakiye: {CommerceTools.Tl(balanceKurus)} TL | Adres: {addressInfo} | " +
               $"Son Siparişler: {orderSummary} | İadeler: {returnSummary} | " +
               $"Tetikleyen Mesaj/İşlem: \"{cleanDetail}\" | Aktarım Nedeni: {reason}";
    }

    public static void Map(WebApplication app, string root, string helpnest, Func<HttpRequest, long?> ownerStore, IProductAnalyzer? analyzer = null, ILLMProvider? llmProvider = null)
    {
        var file = Environment.GetEnvironmentVariable("MANAV_DB") ?? Path.Combine(root, "manav_v2.db");
        var uploads = Path.Combine(Path.GetDirectoryName(file)!, "uploads");
        Directory.CreateDirectory(uploads);
        // İade fotoğrafları mağaza önekli depoda: uploads/{storeId}/iade/{ad}. Eski düz yerleşimdeki dosyalar okunmaya devam eder.
        IFileStore files = new LocalFileStore(uploads, System.Text.Encoding.UTF8.GetBytes(
            Environment.GetEnvironmentVariable("HELPNEST_FILE_SIGNING_KEY") ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));
        long PhotoStore(StoreDb db, string filename) => db.Number(
            "SELECT s.store_id FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.foto_yolu=$p0", filename);
        IResult Photo(long store, string name)
        {
            var stream = files.Open(store, "iade", name);
            return stream == null ? Results.NotFound(new { detail = "Görsel bulunamadı." }) : Results.Stream(stream, "image/jpeg");
        }
        StoreDb Open() => new(file, helpnest);

        EnsureHelpNestSchema(helpnest);
        // Mağaza şeması/geçişleri yalnızca burada, açılışta bir kez çalışır; istek yolları Initialize çağırmaz.
        using (var db = Open())
        {
            db.Initialize();
            ConversationAgent.EnsureSchema(db);
            VisionMlOps.EnsureSchema(db);
            var legacyStore = CommerceTools.Store(db);
            if (legacyStore > 0)
            {
                db.Execute("UPDATE siparisler SET store_id=$p0 WHERE store_id=0", legacyStore);
                db.Execute("UPDATE hn.stores SET store_name='Manavınız' WHERE id=$p0 AND store_name='Taze Manav'", legacyStore);
            }
        }

        var vision = new VisionService(root);
        var agent = new ConversationAgent(Open, llmProvider ?? new OllamaLlmProvider(), helpnest);
        app.Lifetime.ApplicationStopped.Register(vision.Dispose);
        // Müşteri oturumları kalıcı: customer_sessions tablosu, anahtarın SHA-256 özeti saklanır (Prompt 08).
        using (var sdb = Open()) sdb.Execute("""
            CREATE TABLE IF NOT EXISTS customer_sessions(token_hash TEXT PRIMARY KEY, uid INTEGER NOT NULL, expires_at TEXT NOT NULL, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
            CREATE INDEX IF NOT EXISTS idx_customer_sessions_uid ON customer_sessions(uid);
            """);

        var widgetSigningKey = System.Text.Encoding.UTF8.GetBytes(
            Environment.GetEnvironmentVariable("WIDGET_SESSION_SECRET")
            ?? Environment.GetEnvironmentVariable("HELPNEST_WIDGET_SECRET")
            ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

        static string ToBase64Url(byte[] data) =>
            Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        static byte[] FromBase64Url(string input)
        {
            string s = input.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
            }
            return Convert.FromBase64String(s);
        }

        string IssueWidgetSessionToken(long uid, long storeId, TimeSpan? ttl = null)
        {
            long exp = DateTimeOffset.UtcNow.Add(ttl ?? TimeSpan.FromHours(2)).ToUnixTimeSeconds();
            string payloadJson = $"{{\"uid\":{uid},\"storeId\":{storeId},\"exp\":{exp}}}";
            string payloadB64 = ToBase64Url(System.Text.Encoding.UTF8.GetBytes(payloadJson));
            string signingInput = $"w1.{payloadB64}";
            byte[] sigBytes = HMACSHA256.HashData(widgetSigningKey, System.Text.Encoding.ASCII.GetBytes(signingInput));
            return $"{signingInput}.{ToBase64Url(sigBytes)}";
        }

        bool TryValidateWidgetSessionToken(string rawToken, long? expectedStoreId, out long uid, out long storeId)
        {
            uid = 0;
            storeId = 0;
            if (!rawToken.StartsWith("w1.", StringComparison.Ordinal)) return false;

            string[] parts = rawToken.Split('.');
            if (parts.Length != 3) return false;

            string signingInput = $"{parts[0]}.{parts[1]}";
            byte[] actualSig;
            try { actualSig = FromBase64Url(parts[2]); }
            catch { return false; }

            byte[] expectedSig = HMACSHA256.HashData(widgetSigningKey, System.Text.Encoding.ASCII.GetBytes(signingInput));
            if (!CryptographicOperations.FixedTimeEquals(actualSig, expectedSig)) return false;

            byte[] payloadBytes;
            try { payloadBytes = FromBase64Url(parts[1]); }
            catch { return false; }

            try
            {
                using var doc = JsonDocument.Parse(payloadBytes);
                var rootEl = doc.RootElement;
                if (!rootEl.TryGetProperty("uid", out var uidEl) || !uidEl.TryGetInt64(out uid) || uid <= 0) return false;
                if (!rootEl.TryGetProperty("storeId", out var stEl) || !stEl.TryGetInt64(out storeId) || storeId < 0) return false;
                if (!rootEl.TryGetProperty("exp", out var expEl) || !expEl.TryGetInt64(out long exp)) return false;
                if (exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return false;
                if (expectedStoreId.HasValue && storeId != expectedStoreId.Value) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        long User(HttpRequest req)
        {
            var authHeader = req.Headers.Authorization.ToString();
            string rawToken = "";
            if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                rawToken = authHeader[7..].Trim();
            else if (req.Headers.TryGetValue("X-Widget-Token", out var wHeader))
                rawToken = wHeader.ToString().Trim();

            if (string.IsNullOrEmpty(rawToken))
                throw new StoreError(401, "Oturum açın.");

            long? expectedStoreId = null;
            if (req.Headers.TryGetValue("X-Widget-Store-Id", out var stHeader) && long.TryParse(stHeader.ToString(), out long parsedStore))
                expectedStoreId = parsedStore;

            if (TryValidateWidgetSessionToken(rawToken, expectedStoreId, out long widgetUid, out _))
                return widgetUid;

            using (var sdb = Open())
            {
                long id = sdb.Number("SELECT uid FROM customer_sessions WHERE token_hash=$p0 AND expires_at > datetime('now')", Identity.Hash(rawToken));
                if (id <= 0) throw new StoreError(401, "Oturum açın.");
                return id;
            }
        }
        object Session(StoreDb db, long uid)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            db.Execute("INSERT INTO customer_sessions(token_hash,uid,expires_at) VALUES($p0,$p1,datetime('now','+8 hours'))", Identity.Hash(token), uid);
            var user = db.Rows("SELECT id,ad,email,rol,adres FROM kullanicilar WHERE id=$p0", uid).Single();
            user["token"] = token;
            return user;
        }

        long RequireStore(StoreDb db)
        {
            var id = CommerceTools.Store(db);
            if (id == 0) throw new StoreError(400, "Önce mağaza widget bağlantısını yapılandırın.");
            return id;
        }

        void OwnTicket(StoreDb db, long uid, string ticket, long store)
        {
            if (db.Number("SELECT count(*) FROM customer_tickets WHERE ticket=$p0 AND uid=$p1 AND store_id=$p2", ticket, uid, store) != 1)
                throw new StoreError(404, "Destek oturumu bulunamadı.");
        }

        string Start(StoreDb db, long uid, long store)
        {
            var ticket = Guid.NewGuid().ToString("N");
            db.Execute(
                "INSERT INTO hn.tickets(id,store_id,customer_name,created_at,updated_at) SELECT $p0,$p1,ad,datetime('now'),datetime('now') FROM kullanicilar WHERE id=$p2",
                ticket, store, uid
            );
            db.Execute("INSERT INTO customer_tickets VALUES($p0,$p1,$p2)", ticket, uid, store);
            return ticket;
        }

        void Message(StoreDb db, string ticket, string sender, string message, object? meta = null)
        {
            db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,created_at,meta) VALUES($p0,$p1,$p2,datetime('now'),$p3)",
                ticket, sender, message, meta == null ? null : JsonSerializer.Serialize(meta, JsonSerializerOptions.Web));
            TicketEvents.Publish(db.Number("SELECT store_id FROM hn.tickets WHERE id=$p0", ticket), ticket);
        }

        void EscalateToRepresentative(StoreDb db, long uid, long store, string ticket, string reason, string triggerText, string aiNotice, bool confirmed = false)
        {
            if (confirmed) HelpNestMetrics.Handoff("store_chat");
            // Müşterinin açık onayı gelene kadar görüşme NestAI durumunda kalır.
            if (!confirmed)
            {
                agent.QueueHandoff(db, ticket, uid, store, reason);
                Message(db, ticket, "NestAI", "Bu konuda müşteri temsilcisi yardımcı olabilir. Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır yazabilirsiniz.");
                return;
            }
            // Temsilciye önceki tüm AI sohbeti yerine yalnızca özet hesap bağlamı ve aktarılma sebebi iletilir.
            string ctx = BuildCustomerContextSummary(db, uid, store, reason, triggerText);
            Message(db, ticket, "NestAI", aiNotice);
            db.Execute(
                "INSERT INTO hn.ticket_messages(ticket_id,sender,message,category,created_at) VALUES($p0,'Sistem',$p1,'handoff',datetime('now'))",
                ticket, $"Görüşme müşteri temsilcisine aktarıldı. Aktarılma sebebi: {reason}"
            );
            db.Execute(
                "UPDATE hn.tickets SET state='TEMSILCI', escalation_reason=$p0, context_summary=$p1, updated_at=datetime('now') WHERE id=$p2",
                reason, ctx, ticket
            );
        }

        // Niyet/güven/kaynak bilgisi yalnızca geliştirme ortamında yanıta eklenir (değerlendirme için); üretimde hiç yazılmaz.
        bool debugTrace = app.Environment.IsDevelopment();

        // Niyet motoru: "lr" (varsayılan, eğitilmiş model) veya "rules" (eski anahtar kelime akışı). Model yüklenemezse kurallara düşer.
        string intentEngine = Environment.GetEnvironmentVariable("HELPNEST_INTENT_ENGINE") is { Length: > 0 } e ? e : "lr";
        string intentStatus = "kapalı (rules)";
        IIntentClassifier? intentModel = null;
        if (intentEngine != "rules")
        {
            var lr = IntentModel.TryLoad(root, out intentStatus);
            if (intentEngine is "e5" or "cascade")
            {
                var e5 = E5IntentModel.TryLoad(root, out var e5Status);
                intentStatus += "; e5: " + e5Status;
                intentModel = intentEngine == "e5" ? (IIntentClassifier?)e5 ?? lr : e5 != null && lr != null ? new CascadeIntentClassifier(lr, e5, double.TryParse(Environment.GetEnvironmentVariable("HELPNEST_CASCADE_TAU"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var tau) ? tau : null) : lr;
            }
            else intentModel = lr;
        }
        // Prompt 08: NestLM kademesi. Varsayılan off (hiçbir yolda LLM çağrılmaz). LLM erişilemez ya da geçersiz yanıt verirse lr kararı korunur.
        var llmMode = LlmSettings.FromEnv();
        var llmForTier = llmProvider ?? new OllamaLlmProvider();
        if (intentModel != null && (llmMode.HasFlag(LlmMode.Cascade) || intentEngine is "nestlm" or "lr+nestlm"))
        {
            var nest = new LlmIntentClassifier(llmForTier, IntentModel.TryLoad(root, out _)?.Classes ?? []);
            intentModel = intentEngine == "nestlm" ? nest : new LlmCascadeIntentClassifier(intentModel, nest, LlmSettings.Tau);
            intentStatus += "; nestlm: " + (intentEngine == "nestlm" ? "tek başına" : "kademeli");
        }
        app.Logger.LogInformation("Niyet modeli: {Status}; LLM modu: {Mode}", intentStatus, LlmSettings.Name(llmMode));

        // Bilgi bankası (Prompt 04): hibrit arama + cevaplanabilirlik + sadakat kontrolü.
        var answerability = AnswerabilityModel.TryLoad(root, out var answerabilityStatus);
        var kbMode = KnowledgeService.ModeFromEnv();
        app.Logger.LogInformation("Cevaplanabilirlik modeli: {Status}; embedding: {Emb}", answerabilityStatus,
            EmbeddingModel.TryLoad(root, out var embeddingStatus) != null ? "hazır" : embeddingStatus);

        // Politika sorusu: belgede yoksa null değil, "devret" bayraklı cevap döner; uydurma yok.
        async Task<GroundedReply?> PolicyReplyAsync(StoreDb db, long uid, long store, string message, string hnPath, string rootDir, TurnTrace trace, CancellationToken ct)
        {
            // Prompt 05: ortak cevaplayıcı (PDF + öğrenilen site sayfaları; çelişki ve talimat denetimi).
            using var hnConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = hnPath }.ToString());
            hnConn.Open();
            var res = PolicyAnswerer.Answer(db, hnConn, store, uid, message, rootDir, answerability, kbMode, ComputedFacts(db, uid, store));
            if (res.Kb is { } ka)
                trace.Kb = new { answered = ka.Answered, p = Math.Round(ka.Probability, 3), threshold = ka.Threshold, mode = ka.Mode, reason = ka.Reason,
                    candidates = ka.Candidates.Select(c => new { c.Sentence.Text, bm25 = Math.Round(c.Bm25, 3), cos = Math.Round(c.Cosine, 3), c.Sentence.Url }) };
            // Prompt 08: yalnızca kaynak cümleden oluşan cevap doğallaştırılabilir (mod rephrase iken). Korumalar: Rephraser.Check; reddedilirse özgün cümle.
            var reply0 = res.Reply;
            if (llmMode.HasFlag(LlmMode.Rephrase) && reply0 is { Escalate: false, Kind: "policy_question" } && reply0.Sources.Count > 0 && !reply0.Text.Contains('\n')
                && reply0.Text == string.Join(' ', reply0.Sources.Select(s => s.Quote)))
                return reply0 with { Text = await Rephraser.ApplyAsync(llmForTier, reply0.Text, message, ct) };
            return reply0;
        }

        // Veritabanından hesaplanan, cevapta geçmesine izin verilen değerler (sipariş no, tarih, tutar, mağaza ayarları).
        IEnumerable<string> ComputedFacts(StoreDb db, long uid, long store)
        {
            var policy = CommerceTools.Policy(db, store);
            var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            yield return $"{policy.ReturnDays} {(policy.FreeShipping / 100m).ToString("N2", tr)} {(policy.Shipping / 100m).ToString("N2", tr)} {CommerceTools.Tl(CommerceTools.Balance(db, uid))}";
            foreach (var o in db.Rows("SELECT id, tarih, toplam_kurus FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 ORDER BY id DESC LIMIT 5", uid, store))
            {
                yield return Convert.ToString(o["id"]) + " " + CommerceTools.Tl(Convert.ToInt64(o["toplam_kurus"]));
                if (DateTime.TryParse(Convert.ToString(o["tarih"], System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out var d))
                    for (int add = 0; add <= 60; add++) yield return d.AddDays(add).ToString("d MMMM yyyy", tr);
            }
        }

        void OfferHandoff(StoreDb db, long uid, long store, string ticket, string reason, string text)
        {
            agent.QueueHandoff(db, ticket, uid, store, reason);
            Message(db, ticket, "NestAI", text);
        }

        // Model kararını uygular. null: bu katman üstlenmedi, eski kural zinciri devam eder.
        async Task<string?> RouteByIntentAsync(StoreDb db, long uid, long store, string ticket, string message, RouteDecision d, TurnTrace trace, string hnPath, string rootDir, CancellationToken ct)
        {
            trace.Intent = d.Intent;
            switch (d.Kind)
            {
                case RouteKind.Clarify:
                    trace.Clarify = true;
                    Message(db, ticket, "NestAI", IntentRouter.ClarifyText(d.Options ?? []));
                    return "";
                case RouteKind.Escalate:
                    switch (d.Intent)
                    {
                        case "human_request":
                            OfferHandoff(db, uid, store, ticket, "Müşteri insan desteği istedi", "Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır yazabilirsiniz.");
                            break;
                        case "account_delete":
                            // Prompt 11: silme, şifreyle yeniden doğrulama gerektirdiği için sohbetten değil Hesabım sayfasından yapılır.
                            OfferHandoff(db, uid, store, ticket, "Hesap silme: müşteri yardım istedi", "Hesabınızı ve kişisel verilerinizi kendiniz silebilirsiniz: Hesabım → Hesabı sil bölümünde şifrenizi girin. Görüşmeleriniz, adresiniz ve iade fotoğraflarınız silinir; sipariş tutarları yasal saklama için kişisel bilgilerden arındırılarak tutulur. Yine de müşteri temsilcisine aktarılmak ister misiniz?");
                            break;
                        case "incident":
                            EscalateToRepresentative(db, uid, store, ticket, "Otomatik araçlarla çözülemeyen teslimat/ödeme/operasyon sorunu", message, "");
                            break;
                        default:
                            Message(db, ticket, "NestAI", "Bu konuda bilgim yok. Mağazanın ürünleri, siparişleriniz, kargo, iade ve ödeme kuralları hakkında yardımcı olabilirim.");
                            EscalateToRepresentative(db, uid, store, ticket, d.Reason.Length > 0 ? d.Reason : "Kapsam dışı veya anlaşılamayan mesaj", message, "");
                            break;
                    }
                    return "";
                case RouteKind.Agent:
                    // Ajan işlem niyetini üstlenmediyse aracı doğrudan aç (araçlar yine onay ve sahiplik doğrular).
                    switch (d.Intent)
                    {
                        case "create_return":
                            Message(db, ticket, "NestAI", "Fotoğraflı iade işlemi için aşağıda açılan araçtan sipariş kalemini seçin, açıklamanızı yazın ve ürün görselini yükleyin.");
                            return "create_return";
                        case "cancel_return":
                            Message(db, ticket, "NestAI", "İncelemedeki iade talebinizden vazgeçmek için aşağıda açılan 'İadeden vazgeç' aracından ilgili talebi seçip onaylayabilirsiniz.");
                            return "cancel_return";
                        case "change_address":
                            Message(db, ticket, "NestAI", "Teslimat adresinizi güncellemek için aşağıda açılan adres değişikliği aracını kullanabilirsiniz.");
                            return "change_address";
                        default:
                            return null;
                    }
            }
            // RouteKind.Answer
            GroundedReply? reply = d.Intent switch
            {
                "greeting" => GroundedAnswerer.AnswerGreeting(db, store),
                "thanks" => GroundedAnswerer.AnswerThanks(),
                "product_price" or "product_availability" or "catalog_list" =>
                    GroundedAnswerer.AttributeQuestion(db, message) ?? IntentRouter.CatalogAnswer(db, d.Intent, message),
                "order_status" => GroundedAnswerer.AnswerOrderStatus(db, store, uid, message),
                "policy_question" => await PolicyReplyAsync(db, uid, store, message, hnPath, rootDir, trace, ct),
                _ => null,
            };
            if (d.Intent == "balance")
            {
                string addr = db.Text("SELECT adres FROM kullanicilar WHERE id=$p0", uid);
                Message(db, ticket, "NestAI",
                    $"Güncel cüzdan bakiyeniz: {CommerceTools.Tl(CommerceTools.Balance(db, uid))} TL. Kayıtlı adresiniz: {(string.IsNullOrWhiteSpace(addr) ? "Henüz kayıtlı değil" : addr)}.");
                return "account";
            }
            if (reply == null && d.Intent == "policy_question")
            {
                // Cümle düzeyinde eşleşme yoksa parça düzeyi mağaza bilgisi; o da yoksa uydurmak yerine devret.
                var modelsDir = Environment.GetEnvironmentVariable("HELPNEST_MODELS_DIR") ?? Path.Combine(rootDir, "helpnest_models");
                using var hnConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = hnPath }.ToString());
                hnConn.Open();
                var prediction = PdfKnowledgeService.AnswerFromStoreKnowledge(hnConn, store, db.Text("SELECT store_name FROM hn.stores WHERE id=$p0", store),
                    PolicyMlEngine.Load(store, modelsDir), message);
                if (!prediction.Escalate)
                {
                    Message(db, ticket, "NestAI", prediction.Answer, new { sources = new[] { new AnswerSource(prediction.CategoryTitle, 0, "") }, suggestions = Array.Empty<string>() });
                    return "";
                }
                Message(db, ticket, "NestAI", "Bu sorunun cevabını mağazanın kayıtlarında bulamadım; tahminde bulunmak istemem.");
                EscalateToRepresentative(db, uid, store, ticket, prediction.Reason, message, "");
                return "";
            }
            if (reply == null) return null;
            if (reply.Escalate)
            {
                Message(db, ticket, "NestAI", reply.Text);
                EscalateToRepresentative(db, uid, store, ticket, reply.EscalationReason, message, "");
            }
            else Message(db, ticket, "NestAI", reply.Text, new { sources = reply.Sources, suggestions = reply.Suggestions });
            return d.Intent == "order_status" ? "orders" : "";
        }
        object Chat(StoreDb db, string ticket, string suggestedTool = "", TurnTrace? trace = null)
        {
            var state = db.Text("SELECT state FROM hn.tickets WHERE id=$p0", ticket);
            var conversation = db.Rows("SELECT uid,store_id FROM customer_tickets WHERE ticket=$p0", ticket) is var owners && owners.Count == 1
                ? agent.Load(db, ticket, Convert.ToInt64(owners[0]["uid"]), Convert.ToInt64(owners[0]["store_id"])) : null;
            // Temsilci paneli için: bu turun son asistan mesajına niyet, güven ve kaynak işlenir (müşteriye gösterilmez).
            if (trace != null && trace.Intent.Length > 0)
                db.Execute("""
                    UPDATE hn.ticket_messages SET meta=json_set(CASE WHEN json_valid(meta) THEN meta ELSE '{}' END,'$.intent',$p0,'$.confidence',$p1,'$.engine',$p2)
                    WHERE id=(SELECT max(id) FROM hn.ticket_messages WHERE ticket_id=$p3 AND sender='NestAI')
                    """, trace.Intent, trace.Confidence, trace.Source, ticket);
            var messages = db.Rows("SELECT sender,message,meta FROM hn.ticket_messages WHERE ticket_id=$p0 ORDER BY id", ticket);
            if (debugTrace && trace != null)
                return new { ticketId = ticket, suggestedTool, state, conversation, messages, debug = trace };
            return new { ticketId = ticket, suggestedTool, state, conversation, messages };
        }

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
            db.Execute("INSERT INTO kullanicilar(ad,email,sifre) VALUES($p0,$p1,$p2)", name, login, StoreDb.Hash(password));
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
            if (rows.Count != 1 || !StoreDb.Verify(CommerceTools.S(b, "sifre"), (string)rows[0]["sifre"]!))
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
            if (credential == "" || !StoreDb.Verify(password, credential))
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

        app.MapGet("/magaza/widget-durum", () =>
        {
            using var db = Open();
            if (db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_enabled'") == "0" ||
                db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='helpnest_url'") == "")
                return Results.Ok(new { connected = false });
            long store = CommerceTools.Store(db);
            if (store == 0) return Results.Ok(new { connected = false });
            var row = db.Rows("SELECT store_name,widget_key FROM hn.stores WHERE id=$p0", store).Single();
            using var hnConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnest }.ToString());
            hnConn.Open();
            int chunkCount = PdfKnowledgeService.CountStoreChunks(hnConn, store);
            return Results.Ok(new
            {
                connected = true,
                config = new
                {
                    storeId = store,
                    storeName = row["store_name"],
                    widgetKey = row["widget_key"],
                    pdfChunkCount = chunkCount,
                    faqs = db.Rows("SELECT id,question,answer FROM hn.store_faqs WHERE store_id=$p0", store)
                }
            });
        });

        app.MapGet("/api/merchant/widget-connection", (HttpRequest req) =>
        {
            _ = ownerStore(req) ?? throw new StoreError(401, "Mağaza yönetimi oturumu gerekli.");
            using var db = Open();
            string url = db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='helpnest_url'");
            string key = db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_api_key'");
            bool enabled = db.Text("SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_enabled'") != "0" && key != "" && url != "";
            return Results.Ok(new { baseUrl = url, widgetKey = key, enabled, connected = enabled && CommerceTools.Store(db) > 0 });
        });

        app.MapPost("/api/merchant/widget-connection", async (JsonElement body, HttpRequest req, CancellationToken ct) =>
        {
            long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza yönetimi oturumu gerekli.");
            string url = CommerceTools.S(body, "baseUrl").TrimEnd('/');
            string key = CommerceTools.S(body, "widgetKey").ToUpperInvariant();
            bool enabled = body.TryGetProperty("enabled", out var enabledElement) && enabledElement.ValueKind == JsonValueKind.True;
            if (enabled && (url == "" || key == "")) throw new StoreError(400, "Widget için HelpNest adresi ve anahtar gerekli.");
            if (key != "" && !Regex.IsMatch(key, "^HN-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}$"))
                throw new StoreError(400, "Geçerli bir widget anahtarı girin.");
            if (key != "")
            {
                using var checkDb = Open();
                if (checkDb.Text("SELECT widget_key FROM hn.stores WHERE id=$p0", owner) != key)
                    throw new StoreError(403, "Widget anahtarı bu mağazaya ait değil.");
            }
            if (url != "")
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || uri.AbsolutePath != "/" ||
                    (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
                    throw new StoreError(400, "HelpNest adresi HTTPS olmalı; HTTP yalnızca yerel sunucuda kullanılabilir.");
            }
            string storeName = "";
            if (enabled)
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
                try
                {
                    using var response = await client.GetAsync(url + "/api/widget/config?key=" + Uri.EscapeDataString(key), ct);
                    if (!response.IsSuccessStatusCode) throw new StoreError(400, "HelpNest bağlantısı doğrulanamadı.");
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    var config = document.RootElement;
                    if (CommerceTools.S(config, "widgetKey") != key || CommerceTools.N(config, "storeId") != owner)
                        throw new StoreError(403, "Widget anahtarı bu mağazaya ait değil.");
                    storeName = CommerceTools.S(config, "storeName");
                }
                catch (StoreError) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                { throw new StoreError(400, "HelpNest bağlantısı doğrulanamadı. Adresi ve sunucunun çalıştığını kontrol edin."); }
            }
            using var db = Open();
            db.Begin();
            db.Execute("INSERT INTO magaza_ayarlari VALUES('helpnest_url',$p0) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", url);
            db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_api_key',$p0) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", key);
            db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_enabled',$p0) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", enabled ? "1" : "0");
            db.Commit();
            return Results.Ok(new { connected = enabled, enabled, storeName });
        });

                // Binding is owner-authenticated, not writable by arbitrary customers with a public key.
        app.MapPost("/api/store/bind-commerce", (HttpRequest req) =>
        {
            var store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            using var db = Open();
            db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_api_key',(SELECT widget_key FROM hn.stores WHERE id=$p0)) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger", store);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/store/connection", (long? storeId, HttpRequest req) =>
        {
            var resolver = new StoreConnectorResolver(Open, helpnest);
            long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            long resolvedStore = storeId ?? owner;
            if (resolvedStore != owner)
                throw new StoreError(403, "Başka bir mağazanın bağlantı bilgisine erişilemez.");
            var info = resolver.GetConnectionInfo(resolvedStore);
            return Results.Ok(new
            {
                info.StoreId,
                info.ConnectorType,
                info.ApiBaseUrl,
                info.CredentialRef,
                info.Status,
                info.AllowedTools,
                info.LastTestedAt,
                info.LastError
            });
        });

        app.MapPost("/api/store/connection", (JsonElement body, HttpRequest req) =>
        {
            var resolver = new StoreConnectorResolver(Open, helpnest);
            long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            long targetStore = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("storeId", out var sEl) && sEl.TryGetInt64(out var sVal) && sVal > 0
                ? sVal
                : owner;
            if (targetStore != owner)
                throw new StoreError(403, "Başka bir mağazanın bağlantı ayarları değiştirilemez.");

            string connectorType = CommerceTools.S(body, "connectorType");
            string apiBaseUrl = CommerceTools.S(body, "apiBaseUrl");
            string credentialRef = CommerceTools.S(body, "credentialRef");
            string[]? allowedTools = null;
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("allowedTools", out var tEl) && tEl.ValueKind == JsonValueKind.Array)
                allowedTools = tEl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();

            var updated = resolver.UpsertConnection(targetStore, connectorType, apiBaseUrl, credentialRef, allowedTools);
            return Results.Ok(new
            {
                updated.StoreId,
                updated.ConnectorType,
                updated.ApiBaseUrl,
                updated.CredentialRef,
                updated.Status,
                updated.AllowedTools,
                updated.LastTestedAt,
                updated.LastError
            });
        });

        app.MapPost("/api/store/connection/test", async (long? storeId, HttpRequest req, CancellationToken ct) =>
        {
            var resolver = new StoreConnectorResolver(Open, helpnest);
            long owner = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            long targetStore = storeId ?? owner;
            if (targetStore != owner)
                throw new StoreError(403, "Başka bir mağazanın bağlantısı test edilemez.");
            var res = await resolver.TestConnectionAsync(targetStore, ct);
            return Results.Ok(res);
        });

        app.MapPost("/magaza/widget-bagla", () => Results.Json(new { detail = "Mağaza bağlantısını HelpNest yönetim panelinden yapın." }, statusCode: 403));
        app.MapDelete("/magaza/widget-bagla", () => Results.StatusCode(403));

        app.MapPost("/magaza/widget/start", (HttpRequest req) =>
        {
            var uid = User(req);
            using var db = Open();
            db.Begin();
            long store = RequireStore(db);
            var ticket = Start(db, uid, store);
            string storeName = db.Text("SELECT store_name FROM hn.stores WHERE id=$p0", store);
            var hello = GroundedAnswerer.TryAnswer(db, store, uid, "merhaba");
            Message(db, ticket, "NestAI", hello?.Text ?? $"Merhaba, {storeName} destek asistanıyım.",
                hello == null ? null : new { sources = hello.Sources, suggestions = hello.Suggestions });
            db.Commit();
            string widgetToken = IssueWidgetSessionToken(uid, store);
            return Results.Ok(new { ticketId = ticket, state = "AI", widgetToken });
        });

        app.MapPost("/magaza/widget/chat", async (JsonElement b, HttpRequest req) =>
        {
            var uid = User(req);
            using var db = Open();
            CommerceTools.RefreshOrderStatuses(db);
            long store = RequireStore(db);
            string ticket = CommerceTools.S(b, "ticketId");
            OwnTicket(db, uid, ticket, store);
            string message = CommerceTools.S(b, "message");
            string suggestedTool = "";
            var trace = new TurnTrace();

            if (message.Length > 4000) throw new StoreError(400, "Mesaj çok uzun.");
            if (message != "" && db.Text("SELECT state FROM hn.tickets WHERE id=$p0", ticket) is "COZULDU" or "KAPATILDI")
                throw new StoreError(409, "Görüşme kapalı. Yeni görüşme başlatın.");

            if (message != "")
            {
                Message(db, ticket, "Müşteri", message);
                if (db.Text("SELECT state FROM hn.tickets WHERE id=$p0", ticket) == "TEMSILCI")
                {
                    db.Execute("UPDATE hn.tickets SET updated_at=datetime('now') WHERE id=$p0", ticket);
                    return Results.Ok(Chat(db, ticket, suggestedTool));
                }

                // Niyet modeli (Prompt 03): öneri yapar; işlem kararları ajan ve C# araçlarındadır.
                var conv = agent.Load(db, ticket, uid, store);
                bool activeFlow = conv.Status == "AWAITING_CONFIRMATION" || conv.Status == "DRAFT" && conv.Intent != "" && conv.Missing != "";
                RouteDecision? decision = null;
                if (intentModel != null)
                {
                    var pred = await intentModel.PredictAsync(message, req.HttpContext.RequestAborted);
                    trace.Source = pred.Stage.Length > 0 ? pred.Stage : intentModel.Name; trace.Intent = pred.Intent; trace.Confidence = Math.Round(pred.Confidence, 4);
                HelpNestMetrics.Intent(trace.Source, pred.Intent, pred.Confidence, pred.LatencyMs);
                    trace.Candidates = pred.Top.Select(c => new { intent = c.Intent, p = Math.Round(c.Probability, 4) }).ToArray();
                    decision = IntentRouter.Decide(intentModel, pred, message);
                    if (decision.Kind == RouteKind.Refuse)
                    {
                        // Injection: hiçbir araç çağrılmaz; açık bir taslak varsa da onaylanmaz, olduğu gibi kalır.
                        trace.Intent = "injection";
                        Message(db, ticket, "NestAI", IntentRouter.RefusalText);
                        return Results.Ok(Chat(db, ticket, "", trace));
                    }
                }
                AgentTurn? turn = null;
                if (decision == null || activeFlow || decision.Kind == RouteKind.Agent)
                {
                    RouteHint? hint = null;
                    if (decision is { Kind: RouteKind.Agent } && IntentModel.ActionIntents.Contains(decision.Intent))
                        hint = IntentRouter.HintFor(decision.Intent, message,
                            db.Rows("SELECT id,ad FROM urunler WHERE fiyat_kurus>0 ORDER BY id").Select(r => (Convert.ToInt64(r["id"]), Convert.ToString(r["ad"]) ?? "")));
                    turn = await agent.HandleAsync(db, ticket, uid, store, message, req.HttpContext.RequestAborted, hint);
                }
                if (turn is { Handled: true })
                {
                    suggestedTool = turn.SuggestedTool;
                    // Açık akışta (onay, miktar, adres) niyeti ajanın durum makinesi belirler.
                    if (decision == null || activeFlow) { trace.Intent = turn.Intent; trace.Source = decision == null ? "agent" : "model+agent"; }
                    else trace.Intent = decision.Intent;
                    trace.Clarify = turn.Clarify;
                    if (turn.EscalationReason is { } reason)
                        EscalateToRepresentative(db, uid, store, ticket, reason, message, turn.Answer, confirmed: true);
                    else
                        Message(db, ticket, "NestAI", turn.Answer);
                    return Results.Ok(Chat(db, ticket, suggestedTool, trace));
                }
                if (decision != null && await RouteByIntentAsync(db, uid, store, ticket, message, decision, trace, helpnest, root, req.HttpContext.RequestAborted) is { } routedTool)
                    return Results.Ok(Chat(db, ticket, routedTool, trace));

                string lower = message.ToLower(TrCulture);
                string ascii = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(message));

                bool looksLikePolicyQuestion = message.Contains('?') || Regex.IsMatch(
                    ascii,
                    @"\b(kac|nedir|nasil|ne kadar|ne zaman|sart|kosul|kosullari|sartlari|politika|politikasi|kural|kurallari|muafiyet|muafiyeti|ucretsiz|bedava|ucreti|limiti|suresi|fatura|gerekli|var mi|olur mu|gecerli mi|kampanya|indirim|kupon)\b"
                );

                bool mentionsShippedState = ascii.Contains("kargoda") || ascii.Contains("kargoya cik") || ascii.Contains("kuryede") || ascii.Contains("sevk edil");

                // 1. Stuck order process: customer asks to cancel or change address of an already shipped order
                if (!looksLikePolicyQuestion && mentionsShippedState && (ascii.Contains("iptal") || ascii.Contains("adres")))
                {
                    trace.Intent = "incident";
                    EscalateToRepresentative(
                        db, uid, store, ticket,
                        "Kargoya çıkmış sipariş için iptal/adres değişikliği talebi (otomatik araç sınırı)",
                        message,
                        "Kargoya teslim edilmiş siparişlerde otomatik iptal veya adres değişikliği yapılamamaktadır. Süreç tıkandığı için konuşmanız sipariş bilgileriniz ve tüm bağlamıyla otomatik olarak canlı müşteri temsilcimize aktarıldı."
                    );
                }
                // 2. Incident/dispute cues that tools & static policies cannot solve
                else if (PdfKnowledgeService.ContainsIncidentEscalationCue(message))
                {
                    trace.Intent = "incident";
                    EscalateToRepresentative(
                        db, uid, store, ticket,
                        "Otomatik araçlarla çözülemeyen teslimat/ödeme/operasyon sorunu",
                        message,
                        "Bildirdiğiniz sorun standart politika ve otomatik işlem araçlarımızla çözülememektedir. Konuşmanız hesap ve sipariş bağlamınızla birlikte otomatik olarak canlı müşteri temsilcimize aktarıldı."
                    );
                }
                // 3. Explicit C# tool actions (when not asking a general policy question)
                else if (!looksLikePolicyQuestion && ascii.Contains("iade") && (ascii.Contains("vazgec") || ascii.Contains("geri cek") || ascii.Contains("talebimi iptal")))
                {
                    suggestedTool = "cancel_return"; trace.Intent = "cancel_return";
                    Message(db, ticket, "NestAI", "İncelemedeki iade talebinizden vazgeçmek için aşağıda açılan 'İadeden vazgeç' aracından ilgili talebi seçip onaylayabilirsiniz.");
                }
                else if (!looksLikePolicyQuestion && ascii.Contains("iade") && (ascii.Contains("yapmak") || ascii.Contains("etmek") || ascii.Contains("olustur") || ascii.Contains("baslat") || ascii.Contains("istiyorum") || ascii.Contains("talebi") || ascii == "iade"))
                {
                    suggestedTool = "create_return"; trace.Intent = "create_return";
                    Message(db, ticket, "NestAI", "Fotoğraflı iade işlemi için aşağıda açılan araçtan sipariş kalemini seçin, açıklamanızı yazın ve ürün görselini yükleyin.");
                }
                else if (!looksLikePolicyQuestion && ascii.Contains("siparis") && ascii.Contains("iptal"))
                {
                    trace.Intent = "cancel_order";
                    long prepCount = db.Number("SELECT count(*) FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 AND durum='HAZIRLANIYOR'", uid, store);
                    long shippedCount = db.Number("SELECT count(*) FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 AND durum='KARGODA'", uid, store);
                    if (prepCount == 0 && shippedCount > 0)
                    {
                        EscalateToRepresentative(
                            db, uid, store, ticket,
                            "Müşterinin aktif siparişi KARGODA olduğu için otomatik iptal aracı uygulanamadı",
                            message,
                            "Aktif siparişiniz kargoda olduğu için otomatik iptal aracıyla işlem yapılamamaktadır. Konuşmanız tüm sipariş bağlamınızla otomatik olarak canlı müşteri temsilcimize aktarıldı."
                        );
                    }
                    else
                    {
                        suggestedTool = "cancel_order";
                        Message(db, ticket, "NestAI", "Hazırlanan siparişinizi iptal etmek için aşağıda açılan 'Sipariş iptal et' aracından siparişinizi seçip onaylayabilirsiniz.");
                    }
                }
                else if (!looksLikePolicyQuestion && (ascii.Contains("siparis") || ascii.Contains("sepet")) && (ascii.Contains("ver") || ascii.Contains("olustur") || ascii.Contains("tamamla") || ascii.Contains("satin al")))
                {
                    suggestedTool = "create_order"; trace.Intent = "create_order";
                    Message(db, ticket, "NestAI", "Sepetinizdeki ürünlerle sipariş oluşturmak ve kargo tamamlama önerilerini görmek için aşağıda açılan sipariş aracını onaylayın.");
                }
                else if (!looksLikePolicyQuestion && ascii.Contains("adres") && (ascii.Contains("degistir") || ascii.Contains("guncelle") || ascii.Contains("kaydet") || ascii.Split(' ').Length <= 3))
                {
                    suggestedTool = "change_address"; trace.Intent = "change_address";
                    Message(db, ticket, "NestAI", "Teslimat adresinizi güncellemek için aşağıda açılan adres değişikliği aracını kullanabilirsiniz.");
                }
                else if (ascii.Contains("bakiye") || ascii.Contains("cuzdan") || (!looksLikePolicyQuestion && ascii.Contains("hesap")))
                {
                    suggestedTool = "account"; trace.Intent = "balance";
                    string addr = db.Text("SELECT adres FROM kullanicilar WHERE id=$p0", uid);
                    Message(db, ticket, "NestAI",
                        $"Güncel cüzdan bakiyeniz: {CommerceTools.Tl(CommerceTools.Balance(db, uid))} TL. Kayıtlı adresiniz: {(string.IsNullOrWhiteSpace(addr) ? "Henüz kayıtlı değil" : addr)}.");
                }
                else if (!looksLikePolicyQuestion && ascii.Contains("iadelerim"))
                {
                    suggestedTool = "returns"; trace.Intent = "order_status";
                    var rets = db.Rows(
                        "SELECT i.id, u.ad, i.karar FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.kullanici_id=$p0 AND s.store_id=$p1 ORDER BY i.id DESC LIMIT 5",
                        uid, store
                    );
                    string text = rets.Count > 0
                        ? "Son iade talepleriniz:\n" + string.Join("\n", rets.Select(r => $"#{r["id"]} {r["ad"]}: {GroundedAnswerer.StatusTr(Convert.ToString(r["karar"]) ?? "")}"))
                        : "Henüz kayıtlı bir iade talebiniz bulunmuyor.";
                    Message(db, ticket, "NestAI", text);
                }
                // 4. Grounded answers: policy sentences, catalog and account facts only — never free text.
                else if (GroundedAnswerer.TryAnswer(db, store, uid, message) is { } grounded)
                {
                    var meta = new { sources = grounded.Sources, suggestions = grounded.Suggestions };
                    trace.Intent = grounded.Kind;
                    if (grounded.Escalate)
                        EscalateToRepresentative(db, uid, store, ticket, grounded.EscalationReason, message, grounded.Text);
                    else
                        Message(db, ticket, "NestAI", grounded.Text, meta);
                }
                else if (!looksLikePolicyQuestion && ascii.Contains("siparis"))
                {
                    suggestedTool = "orders"; trace.Intent = "order_status";
                    var ords = db.Rows("SELECT id, durum, toplam_kurus FROM siparisler WHERE kullanici_id=$p0 AND store_id=$p1 ORDER BY id DESC LIMIT 5", uid, store);
                    string text = ords.Count > 0
                        ? "Siparişleriniz:\n" + string.Join("\n", ords.Select(o => $"#{o["id"]} — {CommerceTools.Tl(Convert.ToInt64(o["toplam_kurus"]))} TL, {GroundedAnswerer.StatusTr(Convert.ToString(o["durum"]) ?? "")}"))
                        : "Henüz siparişiniz bulunmuyor.";
                    Message(db, ticket, "NestAI", text);
                }
                // 4. Grounded Store Product Catalog inquiry ("mağaza verileri")
                else if (TryAnswerStoreCatalogQuery(db, ascii, out string catalogAnswer))
                {
                    trace.Intent = "product_price";
                    Message(db, ticket, "NestAI", catalogAnswer);
                }
                // 5. Store PDF Policy Knowledge Base & Vector Store retrieval (strictly grounded in store's PDF & FAQs!)
                else
                {
                    string storeName = db.Text("SELECT store_name FROM hn.stores WHERE id=$p0", store);
                    var modelsDir = Environment.GetEnvironmentVariable("HELPNEST_MODELS_DIR") ?? Path.Combine(root, "helpnest_models");
                    var model = PolicyMlEngine.Load(store, modelsDir);
                    using var hnConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = helpnest }.ToString());
                    hnConn.Open();
                    var prediction = PdfKnowledgeService.AnswerFromStoreKnowledge(hnConn, store, storeName, model, message);
                    trace.Intent = prediction.Escalate ? "out_of_scope" : "policy_question";
                    trace.Source = "policy_model";

                    if (!prediction.Escalate)
                    {
                        Message(db, ticket, "NestAI", prediction.Answer,
                            new { sources = new[] { new AnswerSource(prediction.CategoryTitle, 0, "") }, suggestions = Array.Empty<string>() });
                    }
                    else
                    {
                        EscalateToRepresentative(
                            db, uid, store, ticket,
                            prediction.Reason,
                            message,
                            "Bu sorunun cevabını mağazanın kayıtlarında bulamadım. Tahminde bulunmak yerine konuşmanızı bir müşteri temsilcisine aktardım; mesajlarınızı ve sipariş bilgilerinizi görerek buradan yanıt verecek."
                        );
                    }
                }
            }

            long faq = CommerceTools.N(b, "faqId");
            if (faq > 0 && db.Text("SELECT state FROM hn.tickets WHERE id=$p0", ticket) != "COZULDU")
            {
                var faqRows = db.Rows("SELECT question, answer FROM hn.store_faqs WHERE id=$p0 AND store_id=$p1", faq, store);
                if (faqRows.Count == 1)
                {
                    Message(db, ticket, "Müşteri", Convert.ToString(faqRows[0]["question"])!);
                    Message(db, ticket, "NestAI", Convert.ToString(faqRows[0]["answer"])!);
                }
            }

            // NOTE: Manual `requestAgent` escalation is intentionally disabled per requirement 2 (automatic handoff only).

            if (b.TryGetProperty("resolved", out var solved) && solved.ValueKind == JsonValueKind.True)
                db.Execute("UPDATE hn.tickets SET state='COZULDU',updated_at=datetime('now') WHERE id=$p0", ticket);

            var rating = CommerceTools.N(b, "rating");
            if (rating >= 1 && rating <= 5)
                db.Execute("UPDATE hn.tickets SET rating=$p0 WHERE id=$p1", rating, ticket);

            return Results.Ok(Chat(db, ticket, suggestedTool, message == "" ? null : trace));
        });

        app.MapGet("/magaza/widget/tools", (HttpRequest req) =>
        {
            User(req);
            return Results.Ok(ToolCatalog.Definitions());
        });

        app.MapPost("/magaza/widget/tools/{name}", async (string name, JsonElement b, HttpRequest req) =>
        {
            var uid = User(req);
            using var db = Open();
            long store = CommerceTools.Store(db);
            string ticket = CommerceTools.S(b, "ticketId");
            if (ticket != "") OwnTicket(db, uid, ticket, RequireStore(db));

            try
            {
                var resolver = new StoreConnectorResolver(Open, helpnest); var result = await ExecuteConnectorToolAsync(resolver, db, store, uid, name, b, req.Headers["Idempotency-Key"].ToString(), req.HttpContext.RequestAborted);
                if (ticket != "" && name is not ("account" or "orders" or "returns" or "quote_order"))
                {
                    var resultJson = JsonSerializer.SerializeToElement(result);
                    Message(db, ticket, "NestAI", CommerceTools.S(resultJson, "message"));
                }
                return Results.Ok(result);
            }
            catch (StoreError err)
            {
                // If an active widget conversation hits a hard process deadlock (shipped order block or missing ledger payment), auto-escalate with context
                bool isProcessStuck = ticket != "" && store > 0 && err.Status == 409 && (
                    (name is "cancel_order" or "change_address" && (err.Message.Contains("hazırlanan") || err.Message.Contains("hazırlık"))) ||
                    err.Message.Contains("temsilciyle görüşün")
                );
                if (isProcessStuck)
                {
                    using var escDb = Open();
                    if (escDb.Text("SELECT state FROM hn.tickets WHERE id=$p0", ticket) == "AI")
                    {
                        Message(escDb, ticket, "Müşteri", $"[İşlem Aracı Denemesi: {name}]");
                        EscalateToRepresentative(
                            escDb, uid, store, ticket,
                            $"C# işlem aracı süreç engeline takıldı ({name}): {err.Message}",
                            $"{name} -> {b.GetRawText()}",
                            $"İşlem aracında süreç engeli oluştu ({err.Message}). Konuşmanız tüm sipariş ve hesap bağlamınızla otomatik olarak canlı müşteri temsilcimize aktarıldı."
                        );
                    }
                }
                throw;
            }
        });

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

        async Task<byte[]> ReadPhoto(HttpRequest req, string field)
        {
            var form = await req.ReadFormAsync();
            var photo = form.Files.GetFile(field) ?? throw new StoreError(400, "Görsel gerekli.");
            if (photo.Length > 8 * 1024 * 1024) throw new StoreError(400, "Görsel en fazla 8 MB olabilir.");
            using var memory = new MemoryStream();
            await photo.CopyToAsync(memory);
            return memory.ToArray();
        }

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

        // Owner-only model playground: the full softmax, product folding, spoilage probability and photo quality.
        app.MapPost("/api/ml/vision/analyze", async (HttpRequest req) =>
        {
            if (ownerStore(req) == null) throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            var bytes = await ReadPhoto(req, "foto");
            return Results.Ok(vision.Analyze(bytes));
        }).DisableAntiforgery();

        // Temsilci kararlarından mağaza eşiği önerisi. Otomatik uygulanmaz; sahip PUT /api/commerce/policy ile onaylar.
        app.MapGet("/api/ml/vision/threshold-suggestion", (double? costRatio, HttpRequest req) =>
        {
            long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            double ratio = Math.Clamp(costRatio ?? 5, 0.1, 100);
            using var db = Open();
            var decisions = db.Rows("""
                SELECT i.guven, i.karar FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id
                WHERE s.store_id=$p0 AND i.aciklama='Temsilci tarafından incelendi.' AND i.karar IN ('ONAYLANDI','REDDEDILDI')
                """, store).Select(r => (Convert.ToDouble(r["guven"]), Equals(r["karar"], "ONAYLANDI"))).ToList();
            return Results.Ok(VisionMlOps.Suggest(decisions, ratio, CommerceTools.Policy(db, store).Threshold));
        });

        // Gölge model karşılaştırması: aynı iadelerde etkin ve aday modelin uyumu, temsilci kararına göre doğrulukları.
        app.MapGet("/api/ml/vision/shadow", (HttpRequest req) =>
        {
            long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            using var db = Open();
            var rows = db.Rows("""
                SELECT p.active_label, p.active_confidence, p.shadow_version, p.shadow_label, p.shadow_confidence, i.karar,
                       i.aciklama='Temsilci tarafından incelendi.' reviewed, u.sinif_anahtari expected
                FROM vision_shadow_predictions p JOIN iadeler i ON i.id=p.iade_id JOIN siparis_kalemleri k ON k.id=i.kalem_id
                JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.store_id=$p0
                """, store);
            bool RottenExpected(object? label, object? expected) => Equals(label, "rotten" + expected);
            var reviewed = rows.Where(r => Convert.ToInt64(r["reviewed"]) == 1).ToList();
            double Acc(string col) => reviewed.Count == 0 ? double.NaN
                : reviewed.Count(r => RottenExpected(r[col], r["expected"]) == Equals(r["karar"], "ONAYLANDI")) / (double)reviewed.Count;
            var shadow = ModelRegistry.Load(root).Shadow("vision-produce");
            return Results.Ok(new
            {
                shadowModel = shadow == null ? null : new { shadow.Version, shadow.File },
                predictions = rows.Count,
                agreement = rows.Count == 0 ? (double?)null : rows.Count(r => Equals(r["active_label"], r["shadow_label"])) / (double)rows.Count,
                reviewed = reviewed.Count,
                activeAccuracyVsAgent = reviewed.Count == 0 ? (double?)null : Acc("active_label"),
                shadowAccuracyVsAgent = reviewed.Count == 0 ? (double?)null : Acc("shadow_label"),
            });
        });

        // Aday modeli etkinleştir: yalnızca mağaza sahibi (Prompt 08'de platform yöneticisine daraltılacak). Özet doğrulanmadan değişmez.
        app.MapPost("/api/ml/vision/promote", (HttpRequest req) =>
        {
            if (ownerStore(req) == null) throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            var promoted = ModelRegistry.Promote(root, "vision-produce");
            return Results.Ok(new { active = promoted.Version, file = promoted.File });
        });

        // Aktif öğrenme kuyruğu: eşiğe yakın veya kapsam dışı fotoğraflar; temsilci gerçek sınıfı etiketler.
        app.MapGet("/api/ml/vision/label-queue", (HttpRequest req) =>
        {
            long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            using var db = Open();
            return Results.Ok(db.Rows("""
                SELECT q.id, q.iade_id, q.reason, q.model_label, q.model_confidence, q.label, q.labeled_at, u.ad urun_ad
                FROM vision_label_queue q JOIN iadeler i ON i.id=q.iade_id JOIN siparis_kalemleri k ON k.id=i.kalem_id
                JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.store_id=$p0 ORDER BY q.label IS NOT NULL, q.id DESC LIMIT 200
                """, store));
        });
        app.MapPost("/api/ml/vision/label-queue/{id:long}", (long id, JsonElement b, HttpRequest req) =>
        {
            long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            string label = CommerceTools.S(b, "label");
            var classes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, "model", "best_classes.json")))!.Values;
            if (!classes.Contains(label) && label != "out_of_scope") throw new StoreError(400, "Geçersiz sınıf etiketi.");
            using var db = Open();
            long n = db.Number("""
                SELECT count(*) FROM vision_label_queue q JOIN iadeler i ON i.id=q.iade_id JOIN siparis_kalemleri k ON k.id=i.kalem_id
                JOIN siparisler s ON s.id=k.siparis_id WHERE q.id=$p0 AND s.store_id=$p1
                """, id, store);
            if (n != 1) throw new StoreError(404, "Kuyruk kaydı bulunamadı.");
            db.Execute("UPDATE vision_label_queue SET label=$p0, labeled_at=datetime('now') WHERE id=$p1", label, id);
            return Results.Ok(new { ok = true });
        });

        // Data for the threshold calibration lab: every return with the model's confidence and, where an agent
        // reviewed it, the human decision that serves as ground truth.
        app.MapGet("/api/ml/overview", (HttpRequest req) =>
        {
            long store = ownerStore(req) ?? throw new StoreError(401, "Mağaza sahibi oturumu gerekli.");
            using var db = Open();
            var policy = CommerceTools.Policy(db, store);
            var returns = db.Rows(
                "SELECT i.id,i.ai_tahmin,i.guven,i.karar,i.tarih,i.aciklama='Temsilci tarafından incelendi.' insan_inceledi,u.ad urun_ad,u.sinif_anahtari beklenen FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.store_id=$p0 ORDER BY i.id",
                store);
            var modelDir = Path.Combine(root, "model");
            object ModelFile(string path, string name, string title, string task, string input, string runtime) {
                var f = new FileInfo(path);
                return new { name, title, task, input, runtime, present = f.Exists, sizeMb = f.Exists ? Math.Round(f.Length / 1048576.0, 1) : 0 };
            }
            string[] llmCandidates = [
                Path.Combine(root, "nestlm-base-Q4_K_M.gguf"),
                Path.Combine(modelDir, "nestlm-base-Q4_K_M.gguf"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NestLM", "nestlm-base-Q4_K_M.gguf")
            ];
            string llmPath = llmCandidates.FirstOrDefault(File.Exists) ?? llmCandidates[0];
            return Results.Ok(new
            {
                threshold = policy.Threshold,
                returnsEnabled = policy.ReturnsEnabled,
                returns,
                models = new[]
                {
                    ModelFile(Path.Combine(modelDir, "best.onnx"), "best.onnx", "Ürün tazelik sınıflandırıcısı", "12 ürün × sağlam/bozulmuş = 24 sınıf", "224×224 RGB", "ONNX Runtime · CPU"),
                    ModelFile(llmPath, "nestlm-base-Q4_K_M.gguf", "NestLM Yerel Dil Modeli (LLM)", "Türkçe niyet yönlendirme & PDF kural önerisi (Qwen3-4B + LoRA)", "JSON araç şeması · ctx 2048", "llama.cpp · Yerel Sunucu (8080)"),
                }
            });
        });

        app.MapGet("/api/commerce/returns", (HttpRequest req) =>
        {
            long store = ownerStore(req) ?? throw new StoreError(401, "Yetkili oturumu gerekli.");
            using var db = Open();
            return Results.Ok(db.Rows("SELECT i.*,u.ad musteri,ur.ad urun_ad,s.id siparis_id,k.birim_fiyat_kurus*k.adet tutar_kurus FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id JOIN kullanicilar u ON u.id=s.kullanici_id JOIN urunler ur ON ur.id=k.urun_id WHERE s.store_id=$p0 ORDER BY i.id DESC", store));
        });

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

    private static async Task<object> ExecuteConnectorToolAsync(
        StoreConnectorResolver resolver,
        StoreDb db,
        long storeId,
        long customerId,
        string toolName,
        JsonElement body,
        string idempotencyKey,
        CancellationToken ct)
    {
        var connInfo = resolver.GetConnectionInfo(storeId);
        if (!connInfo.AllowedTools.Contains(toolName, StringComparer.OrdinalIgnoreCase))
            throw new StoreError(403, $"'{toolName}' aracı bu mağaza bağlantısı için etkin değil.");

        var connector = resolver.Resolve(storeId);
        string idem = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey.Trim();

        long ReadLong(string key) =>
            body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n) ? n : 0;
        int ReadInt(string key, int defVal) =>
            body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : defVal;

        return toolName switch
        {
            "account" => await connector.VerifyCustomerAsync(storeId, customerId, null, ct),
            "orders" => await connector.GetOrdersAsync(storeId, customerId, ct),
            "get_order_items" => await connector.GetOrderItemsAsync(storeId, customerId, ReadLong("orderId"), ct),
            "returns" => CommerceTools.Execute(db, customerId, "returns", body, idem),
            "search_products" => await connector.SearchProductsAsync(storeId, CommerceTools.S(body, "query"), ReadInt("limit", 20), ct),
            "get_product_stock" => await connector.GetProductStockAsync(storeId, ReadLong("productId"), ct),
            "get_eligible_campaigns" => await connector.GetEligibleCampaignsAsync(storeId, customerId, string.IsNullOrWhiteSpace(CommerceTools.S(body, "context")) ? "general" : CommerceTools.S(body, "context"), ct),
            "quote_order" => await connector.QuoteOrderAsync(storeId, customerId, body, ct),
            "create_order" => await connector.CreateOrderAsync(storeId, customerId, body, idem, ct),
            "cancel_order" => await connector.CancelOrderAsync(storeId, customerId, body, idem, ct),
            "change_address" => await connector.ChangeAddressAsync(storeId, customerId, body, idem, ct),
            "create_return" => await connector.CreateReturnAsync(storeId, customerId, body, idem, ct),
            "cancel_return" => await connector.CancelReturnAsync(storeId, customerId, body, idem, ct),
            "request_account_deletion" => await connector.RequestAccountDeletionAsync(storeId, customerId, body, idem, ct),
            _ => throw new StoreError(404, $"Bilinmeyen araç: {toolName}")
        };
    }

    /// <summary>Bir sohbet turunda sistemin hangi niyete göre davrandığı. Yalnızca geliştirme ortamında yanıta eklenir.</summary>
    public sealed class TurnTrace
    {
        public string Intent { get; set; } = "";
        public string Source { get; set; } = "rule";
        public double? Confidence { get; set; }
        public bool Clarify { get; set; }
        public object? Candidates { get; set; }
        public object? Kb { get; set; }
    }

    private static bool TryAnswerStoreCatalogQuery(StoreDb db, string asciiQuery, out string answer)
    {
        answer = "";
        var products = db.Rows("SELECT ad, fiyat_kurus FROM urunler ORDER BY id");
        if (products.Count == 0) return false;

        var matchedProducts = products
            .Where(p =>
            {
                string pAscii = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(Convert.ToString(p["ad"]) ?? ""));
                return pAscii.Length >= 3 && asciiQuery.Contains(pAscii);
            })
            .ToList();

        bool asksPriceOrAvailability = Regex.IsMatch(asciiQuery, @"\b(fiyat|fiyati|kac tl|kac lira|ne kadar|urunler|urunleriniz|katalog|stokta|satiliyor mu|neler var)\b");
        if (matchedProducts.Count > 0 && asksPriceOrAvailability)
        {
            answer = "Mağaza ürün bilgisi: " + string.Join(", ", matchedProducts.Select(p => $"{p["ad"]}: {CommerceTools.Tl(Convert.ToInt64(p["fiyat_kurus"]))} TL")) + ".";
            return true;
        }

        if (Regex.IsMatch(asciiQuery, @"\b(hangi urunler|urunleriniz neler|urun listesi|urun fiyatlari|neler satiyorsunuz)\b"))
        {
            answer = "Mağazamızdaki güncel ürünler: " + string.Join(", ", products.Select(p => $"{p["ad"]} ({CommerceTools.Tl(Convert.ToInt64(p["fiyat_kurus"]))} TL)")) + ".";
            return true;
        }

        return false;
    }
}
