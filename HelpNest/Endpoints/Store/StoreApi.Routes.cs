using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

public static partial class StoreApi
{
    /// <summary>
    /// Mağaza vitrini, mağaza içi sohbet widget'ı, iade ve mağaza yönetimi uç noktaları. Eskiden tek bir
    /// <see cref="Map"/> metodunun yerel fonksiyonlarıydı; artık alanlarına göre StoreApi.*.cs dosyalarına bölündü ve
    /// ortak durum (veritabanı, görüntü modeli, sohbet ajanı, niyet modeli) bu sınıfın alanlarında tutulur.
    /// </summary>
    sealed partial class Routes
    {
        readonly WebApplication app;
        readonly string root;
        readonly string helpnest;
        readonly Func<HttpRequest, long?> ownerStore;
        readonly IProductAnalyzer? analyzer;
        readonly IHttpClientFactory httpClients;
        readonly string file;
        readonly string uploads;
        readonly IFileStore files;
        readonly VisionService vision;
        readonly ConversationAgent agent;
        readonly byte[] widgetSigningKey;
        readonly bool debugTrace;
        readonly IIntentClassifier? intentModel;
        readonly LlmMode llmMode;
        readonly ILLMProvider llmForTier;
        readonly AnswerabilityModel? answerability;
        readonly KnowledgeService.Mode kbMode;

        public Routes(WebApplication app, string root, string helpnest, Func<HttpRequest, long?> ownerStore, IProductAnalyzer? analyzer, ILLMProvider? llmProvider)
        {
            this.app = app;
            this.root = root;
            this.helpnest = helpnest;
            this.ownerStore = ownerStore;
            this.analyzer = analyzer;
            httpClients = app.Services.GetRequiredService<IHttpClientFactory>();
            file = Environment.GetEnvironmentVariable("MANAV_DB") ?? Path.Combine(root, "manav_v2.db");
            uploads = Path.Combine(Path.GetDirectoryName(file)!, "uploads");
            Directory.CreateDirectory(uploads);
            // İade fotoğrafları mağaza önekli depoda: uploads/{storeId}/iade/{ad}. Eski düz yerleşimdeki dosyalar okunmaya devam eder.
            files = new LocalFileStore(uploads, System.Text.Encoding.UTF8.GetBytes(
                Environment.GetEnvironmentVariable("HELPNEST_FILE_SIGNING_KEY") ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));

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

            vision = new VisionService(root);
            agent = new ConversationAgent(Open, llmProvider ?? new OllamaLlmProvider(), helpnest);
            app.Lifetime.ApplicationStopped.Register(vision.Dispose);
            // Müşteri oturumları kalıcı: customer_sessions tablosu, anahtarın SHA-256 özeti saklanır (Prompt 08).
            using (var sdb = Open()) sdb.Execute("""
                CREATE TABLE IF NOT EXISTS customer_sessions(token_hash TEXT PRIMARY KEY, uid INTEGER NOT NULL, expires_at TEXT NOT NULL, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
                CREATE INDEX IF NOT EXISTS idx_customer_sessions_uid ON customer_sessions(uid);
                """);

            widgetSigningKey = System.Text.Encoding.UTF8.GetBytes(
                Environment.GetEnvironmentVariable("WIDGET_SESSION_SECRET")
                ?? Environment.GetEnvironmentVariable("HELPNEST_WIDGET_SECRET")
                ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

            // Niyet/güven/kaynak bilgisi yalnızca geliştirme ortamında yanıta eklenir (değerlendirme için); üretimde hiç yazılmaz.
            debugTrace = app.Environment.IsDevelopment();

            // Niyet motoru: "lr" (varsayılan, eğitilmiş model) veya "rules" (eski anahtar kelime akışı). Model yüklenemezse kurallara düşer.
            string intentEngine = Environment.GetEnvironmentVariable("HELPNEST_INTENT_ENGINE") is { Length: > 0 } e ? e : "lr";
            string intentStatus = "kapalı (rules)";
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
            llmMode = LlmSettings.FromEnv();
            llmForTier = llmProvider ?? new OllamaLlmProvider();
            if (intentModel != null && (llmMode.HasFlag(LlmMode.Cascade) || intentEngine is "nestlm" or "lr+nestlm"))
            {
                var nest = new LlmIntentClassifier(llmForTier, IntentModel.TryLoad(root, out _)?.Classes ?? []);
                intentModel = intentEngine == "nestlm" ? nest : new LlmCascadeIntentClassifier(intentModel, nest, LlmSettings.Tau);
                intentStatus += "; nestlm: " + (intentEngine == "nestlm" ? "tek başına" : "kademeli");
            }
            app.Logger.LogInformation("Niyet modeli: {Status}; LLM modu: {Mode}", intentStatus, LlmSettings.Name(llmMode));

            // Bilgi bankası (Prompt 04): hibrit arama + cevaplanabilirlik + sadakat kontrolü.
            answerability = AnswerabilityModel.TryLoad(root, out var answerabilityStatus);
            kbMode = KnowledgeService.ModeFromEnv();
            app.Logger.LogInformation("Cevaplanabilirlik modeli: {Status}; embedding: {Emb}", answerabilityStatus,
                EmbeddingModel.TryLoad(root, out var embeddingStatus) != null ? "hazır" : embeddingStatus);
        }

        public void MapAll()
        {
            MapStorefront();
            MapConnections();
            MapWidgetChat();
            MapReturns();
            MapVisionMl();
            MapMerchant();
        }

        long PhotoStore(StoreDb db, string filename) => db.Number(
            "SELECT s.store_id FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.foto_yolu=$p0", filename);

        IResult Photo(long store, string name)
        {
            var stream = files.Open(store, "iade", name);
            return stream == null ? Results.NotFound(new { detail = "Görsel bulunamadı." }) : Results.Stream(stream, "image/jpeg");
        }

        StoreDb Open() => new(file, helpnest);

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

        static async Task<byte[]> ReadPhoto(HttpRequest req, string field)
        {
            var form = await req.ReadFormAsync();
            var photo = form.Files.GetFile(field) ?? throw new StoreError(400, "Görsel gerekli.");
            if (photo.Length > 8 * 1024 * 1024) throw new StoreError(400, "Görsel en fazla 8 MB olabilir.");
            using var memory = new MemoryStream();
            await photo.CopyToAsync(memory);
            return memory.ToArray();
        }
    }
}
