using System.Security.Cryptography;
using System.Text.Json;

namespace HelpNestApp;

// Herkese açık mağaza widget API'si (mağaza anahtarıyla doğrulanır) ve gömülebilir widget.js.
sealed partial class HelpNestEndpoints
{
    void MapWidget()
    {
        // Prompt 10: WooCommerce mağazalarında doğrulanmış müşterinin sipariş soruları için niyet modeli (yalnızca araç seçimi; cevap bağlayıcı verisinden).
        // İşlem aracı (sipariş/iade/iptal) seçimi yalnızca yerel lr modeliyle yapılır; NestLM bu yolda kullanılmaz (hızlı, deterministik, testli).
        IntentModel? widgetIntentModel = IntentModel.TryLoad(projectRoot, out _);
        app.MapGet("/api/widget/config", (HttpRequest req) =>
        {
            string key = req.Query["key"].ToString().Trim();
            using var db = OpenDb();
            var st = GetStoreByKey(db, key);
            if (st == null)
            {
                return Results.NotFound(new
                {
                    detail = "Geçersiz Widget API Anahtarı. Önce HelpNest platformuna kayıt olup mağazanıza özel üretilen anahtarı girin."
                });
            }

            if (PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId) == 0)
                return Results.Conflict(new { detail = "Mağaza politikası PDF'i yüklenmeden widget bağlantısı açılamaz." });

            var faqs = LoadStoreFaqs(db, st.Value.StoreId)
                .Select(f => new { id = f.Id, question = f.Question, answer = f.Answer })
                .ToList();

            var policies = LoadStorePolicies(db, st.Value.StoreId)
                .Select(p => p.Title)
                .ToList();

            int pdfChunkCount = PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId);
            using var themeDb = new StoreDb(ManavDbPath(), dbPath);
            var appearance = SiteConnectApi.WidgetSettings(themeDb, st.Value.StoreId);

            return Results.Ok(new
            {
                storeId = st.Value.StoreId,
                storeName = st.Value.StoreName,
                widgetKey = key,
                modelTrainedAt = st.Value.ModelTrainedAt,
                modelAccuracy = st.Value.ModelAccuracy,
                pdfChunkCount,
                policyTopics = policies,
                faqs,
                appearance = new { appearance.Theme, appearance.ChatHeaderColor, appearance.ChatAccentColor }
            });
        });

        app.MapPost("/api/widget/start", (JsonElement body) =>
        {
            string key = StrProp(body, "key").Trim();
            if (string.IsNullOrEmpty(key)) key = StrProp(body, "widgetKey").Trim();
            string customerName = StrProp(body, "customerName").Trim();
            if (string.IsNullOrEmpty(customerName)) customerName = "Mağaza Müşterisi";

            using var db = OpenDb();
            var st = GetStoreByKey(db, key);
            if (st == null)
                return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });

            // Prompt 10: WordPress eklentisinin ürettiği imzalı müşteri anahtarı (≤ 10 dk, tek kullanımlık). Geçersizse görüşme misafir kalır.
            string customerToken = StrProp(body, "customerToken").Trim();
            CustomerTokenCheck? customerCheck = null;
            if (customerToken != "")
            {
                using var linkDb = new StoreDb(ManavDbPath(), dbPath);
                var connectorType = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath).GetConnectionInfo(st.Value.StoreId).ConnectorType;
                customerCheck = connectorType == "woocommerce"
                    ? WooCustomerAuth.Verify(linkDb, st.Value.StoreId, key, customerToken, DateTimeOffset.UtcNow)
                    : new CustomerTokenCheck(false, 0, "", "mağaza WooCommerce bağlantısı kullanmıyor");
                if (!customerCheck.Ok)
                    AuditLog.Write(linkDb, st.Value.StoreId, "customer", "misafir", "bind_customer", "", "denied", customerCheck.Error);
            }

            var topics = LoadStorePolicies(db, st.Value.StoreId).Select(p => p.Title).Distinct().Take(5).ToList();
            string topicLine = topics.Count > 0
                ? $"Mağazamızın yüklenen politika bilgi tabanına ({string.Join(", ", topics)}) göre sorularınızı yanıtlayabilirim."
                : "Mağaza politikaları ve işleyiş kuralları hakkında sorunuzu yazabilirsiniz.";
            // WooCommerce mağazasında karşılama yetenekleri sayar (ürün, kargo, iade, sipariş); PDF bölüm adları müşteriye gösterilmez.
            if (new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath).GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
                topicLine = WidgetSmallTalk.Capabilities;

            string ticketId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
                .Replace("+", "-").Replace("/", "_").TrimEnd('=');
            string now = NowStr();

            using (var ins = db.CreateCommand())
            {
                ins.CommandText = """
                    INSERT INTO tickets (id, store_id, customer_name, state, created_at, updated_at)
                    VALUES ($id, $s, $c, 'AI', $now, $now)
                    """;
                ins.Parameters.AddWithValue("$id", ticketId);
                ins.Parameters.AddWithValue("$s", st.Value.StoreId);
                ins.Parameters.AddWithValue("$c", customerName);
                ins.Parameters.AddWithValue("$now", now);
                ins.ExecuteNonQuery();
            }

            using (var welcome = db.CreateCommand())
            {
                welcome.CommandText = """
                    INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
                    VALUES ($tid, 'NestAI', $msg, 'Karşılama', 1.0, $now)
                    """;
                welcome.Parameters.AddWithValue("$tid", ticketId);
                string greeting;
                using (var gdb = new StoreDb(ManavDbPath(), dbPath))
                    greeting = SiteConnectApi.WidgetSettings(gdb, st.Value.StoreId).Greeting;
                welcome.Parameters.AddWithValue("$msg", greeting != "" ? greeting : $"Merhaba! {st.Value.StoreName} destek asistanıyım. {topicLine}");
                welcome.Parameters.AddWithValue("$now", now);
                welcome.ExecuteNonQuery();
            }

            bool carried = false;
            if (customerCheck is { Ok: true })
            {
                using var linkDb = new StoreDb(ManavDbPath(), dbPath);
                WooCustomerAuth.Bind(linkDb, st.Value.StoreId, ticketId, customerCheck.CustomerId, customerCheck.EmailHash, DateTimeOffset.UtcNow);
                AuditLog.Write(linkDb, st.Value.StoreId, "customer", "woo:" + customerCheck.CustomerId, "bind_customer", "ticket:" + ticketId, "ok");
            }
            else if (customerCheck == null && StrProp(body, "continueFrom").Trim() is { Length: >= 16 } previous)
            {
                // "Yeni" düğmesi: imzalı anahtar tek kullanımlık; giriş yapmış müşterinin yeni görüşmesi önceki görüşmenin bağını (süresi uzamadan) devralır.
                using var linkDb = new StoreDb(ManavDbPath(), dbPath);
                if (WooCustomerAuth.CarryOver(linkDb, st.Value.StoreId, previous, ticketId, DateTimeOffset.UtcNow) is { } carriedId)
                {
                    carried = true;
                    AuditLog.Write(linkDb, st.Value.StoreId, "customer", "woo:" + carriedId, "bind_customer", "ticket:" + ticketId, "ok", "yeni görüşme, önceki bağ devralındı");
                }
            }
            return Results.Ok(new { ticketId, state = "AI", customer = customerCheck is { Ok: true } || carried,
                customerError = customerCheck is { Ok: false } ? "Müşteri doğrulaması geçersiz veya süresi dolmuş; görüşme misafir olarak başladı." : null });
        });

        var WidgetAnswerability = new Lazy<AnswerabilityModel?>(() => AnswerabilityModel.TryLoad(projectRoot, out _));
        // Canlı görüşme (SSE): görüşme değişince widget'a "changed" olayı gider, widget sohbeti /api/widget/chat ile yeniden çeker.
        // Olay mesaj içeriği taşımaz; erişim kuralları /api/widget/chat ile aynıdır (geçerli anahtar + bu mağazanın görüşmesi).
        app.MapGet("/api/widget/events", (string? key, string? ticketId, CancellationToken ct) =>
        {
            key = (key ?? "").Trim(); ticketId = (ticketId ?? "").Trim();
            if (key == "" || ticketId == "") return Results.BadRequest(new { detail = "Anahtar ve görüşme gerekli." });
            using (var commerceDb = new StoreDb(ManavDbPath(), dbPath))
            {
                if (commerceDb.Number("SELECT count(*) FROM customer_tickets WHERE ticket=$p0", ticketId) > 0)
                    return Results.Json(new { detail = "Bu görüşme için müşteri oturumu gereklidir." }, statusCode: 403);
            }
            using var db = OpenDb();
            var st = GetStoreByKey(db, key);
            if (st == null) return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });
            using (var chk = db.CreateCommand())
            {
                chk.CommandText = "SELECT count(*) FROM tickets WHERE id=$id AND store_id=$s";
                chk.Parameters.AddWithValue("$id", ticketId);
                chk.Parameters.AddWithValue("$s", st.Value.StoreId);
                if (Convert.ToInt64(chk.ExecuteScalar()) == 0) return Results.NotFound(new { detail = "Destek oturumu bulunamadı." });
            }
            return TypedResults.ServerSentEvents(TicketEvents.Stream(st.Value.StoreId, ticketId, ct));
        });

        app.MapPost("/api/widget/chat", (JsonElement body, CancellationToken ct) => ChatAsync(body, false, ct));
        // "Asistanı sına": müşterinin kullandığı sohbetin kendisi çalışır; ayrı bir cevap yolu yoktur. Deneme görüşmesi misafirdir ve cevap alınınca
        // bütün kayıtlarıyla silinir (soru kayıtlarına, İçgörüler'e ve bekleyen görüşmelere karışmaz).
        SiteKnowledgeApi.Rehearse = async (store, question, ct) =>
        {
            string key;
            string ticketId = "sinama-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            using (var db = OpenDb())
            {
                using var k = db.CreateCommand();
                k.CommandText = "SELECT widget_key FROM stores WHERE id=$s";
                k.Parameters.AddWithValue("$s", store);
                key = Convert.ToString(k.ExecuteScalar()) ?? "";
                using var ins = db.CreateCommand();
                ins.CommandText = "INSERT INTO tickets (id, store_id, customer_name, state, created_at, updated_at) VALUES ($id, $s, 'Asistanı sına', 'AI', $now, $now)";
                ins.Parameters.AddWithValue("$id", ticketId); ins.Parameters.AddWithValue("$s", store); ins.Parameters.AddWithValue("$now", NowStr());
                ins.ExecuteNonQuery();
            }
            try
            {
                await ChatAsync(JsonSerializer.SerializeToElement(new { key, ticketId, message = question }), true, ct);
                using var db = OpenDb();
                string text = "", category = "", reason = "";
                using (var last = db.CreateCommand())
                {
                    last.CommandText = "SELECT message, category FROM ticket_messages WHERE ticket_id=$id AND sender<>'Müşteri' ORDER BY id DESC LIMIT 1";
                    last.Parameters.AddWithValue("$id", ticketId);
                    using var r = last.ExecuteReader();
                    if (r.Read()) { text = r.GetString(0); category = r.GetString(1); }
                }
                using (var pending = db.CreateCommand())
                {
                    pending.CommandText = "SELECT reason FROM widget_handoff_pending WHERE ticket_id=$id";
                    pending.Parameters.AddWithValue("$id", ticketId);
                    reason = Convert.ToString(pending.ExecuteScalar()) ?? "";
                }
                return new SiteKnowledgeApi.Rehearsal(System.Text.RegularExpressions.Regex.Replace(text, @"\n\(Kaynak: [^\n]*\)\s*$", ""), category, reason);
            }
            finally
            {
                using var clean = new StoreDb(ManavDbPath(), dbPath);
                foreach (var (table, column) in new[] { ("ticket_messages", "ticket_id"), ("widget_handoff_pending", "ticket_id"), ("rec_events", "ticket_id"), ("intent_feedback", "ticket_id"), ("tickets", "id") })
                    if (clean.Number("SELECT count(*) FROM hn.sqlite_master WHERE type='table' AND name=$p0", table) > 0)
                        clean.Execute($"DELETE FROM hn.{table} WHERE {column}=$p0", ticketId);
                ConversationAgent.Forget(clean, ticketId);
            }
        };
        async Task<IResult> ChatAsync(JsonElement body, bool rehearsal, CancellationToken ct)
        {
            string key = StrProp(body, "key").Trim();
            if (string.IsNullOrEmpty(key)) key = StrProp(body, "widgetKey").Trim();
            string ticketId = StrProp(body, "ticketId").Trim();

            if (!string.IsNullOrEmpty(ticketId))
            {
                using var commerceDb = new StoreDb(ManavDbPath(), dbPath);
                if (commerceDb.Number("SELECT count(*) FROM customer_tickets WHERE ticket=$p0", ticketId) > 0)
                    return Results.Json(new { detail = "Bu görüşme için müşteri oturumu gereklidir." }, statusCode: 403);
            }

            string message = StrProp(body, "message").Trim();
            string customerName = StrProp(body, "customerName").Trim();

            using var db = OpenDb();
            var st = GetStoreByKey(db, key);
            if (st == null)
                return Results.NotFound(new { detail = "Geçersiz Widget API Anahtarı." });

            if (string.IsNullOrEmpty(ticketId))
                return Results.BadRequest(new { detail = "Geçerli bir destek oturumu (ticketId) gerekli." });

            // Sayfa yenilenince eklenti yeni bir imzalı müşteri anahtarı verir; süren görüşme bu anahtarla yeniden bağlanır (bağ 2 saatte dolar,
            // aksi hâlde giriş yapmış müşteriye "giriş yapın" denirdi). Yalnızca bağı olmayan ya da aynı müşteriye bağlı görüşme yenilenir.
            if (!rehearsal && StrProp(body, "customerToken").Trim() is { Length: > 0 } freshToken)
            {
                using var linkDb = new StoreDb(ManavDbPath(), dbPath);
                bool ownTicket = linkDb.Number("SELECT count(*) FROM hn.tickets WHERE id=$p0 AND store_id=$p1", ticketId, st.Value.StoreId) > 0;
                if (ownTicket && new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath).GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
                {
                    var check = WooCustomerAuth.Verify(linkDb, st.Value.StoreId, key, freshToken, DateTimeOffset.UtcNow);
                    if (check.Ok && WooCustomerAuth.Rebind(linkDb, st.Value.StoreId, ticketId, check.CustomerId, check.EmailHash, DateTimeOffset.UtcNow))
                        AuditLog.Write(linkDb, st.Value.StoreId, "customer", "woo:" + check.CustomerId, "rebind_customer", "ticket:" + ticketId, "ok");
                    else
                        AuditLog.Write(linkDb, st.Value.StoreId, "customer", "misafir", "rebind_customer", "", "denied", check.Ok ? "başka müşteriye bağlı görüşme" : check.Error);
                }
            }

            string state = "";
            string escalationReason = "";
            int? rating = null;
            string? widgetAction = null;
            string? smartAnswer = null;
            List<ShopAssistant.ProductCard>? widgetProducts = null;
            List<string>? widgetCartSync = null;
            bool widgetRefreshBalance = false;

            using (var tcmd = db.CreateCommand())
            {
                tcmd.CommandText = "SELECT state, escalation_reason, rating FROM tickets WHERE id=$id AND store_id=$s";
                tcmd.Parameters.AddWithValue("$id", ticketId);
                tcmd.Parameters.AddWithValue("$s", st.Value.StoreId);
                using var r = tcmd.ExecuteReader();
                if (!r.Read())
                    return Results.NotFound(new { detail = "Destek oturumu bulunamadı." });
                state = r.GetString(0);
                escalationReason = r.GetString(1);
                rating = r.IsDBNull(2) ? null : r.GetInt32(2);
            }

            string now = NowStr();
            if (!string.IsNullOrEmpty(customerName))
            {
                using var upName = db.CreateCommand();
                upName.CommandText = "UPDATE tickets SET customer_name=$c WHERE id=$id AND store_id=$s";
                upName.Parameters.AddWithValue("$c", customerName);
                upName.Parameters.AddWithValue("$id", ticketId);
                upName.Parameters.AddWithValue("$s", st.Value.StoreId);
                upName.ExecuteNonQuery();
            }

            void AddMsg(string sender, string text, string category = "", double? conf = null)
            {
                using var m = db.CreateCommand();
                m.CommandText = """
                    INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
                    VALUES ($tid, $sender, $msg, $cat, $conf, $now)
                    """;
                m.Parameters.AddWithValue("$tid", ticketId);
                m.Parameters.AddWithValue("$sender", sender);
                m.Parameters.AddWithValue("$msg", text);
                m.Parameters.AddWithValue("$cat", category);
                m.Parameters.AddWithValue("$conf", (object?)conf ?? DBNull.Value);
                m.Parameters.AddWithValue("$now", now);
                m.ExecuteNonQuery();
            }

            // 1. Clicked a store FAQ chip directly
            if (body.TryGetProperty("faqId", out var faqEl) && faqEl.ValueKind == JsonValueKind.Number)
            {
                if (state is "COZULDU" or "KAPATILDI")
                    return Results.Conflict(new { detail = "Bu görüşme kapatılmıştır. Yeni görüşme başlatabilirsiniz." });

                long faqId = faqEl.GetInt64();
                var faq = LoadStoreFaqs(db, st.Value.StoreId).FirstOrDefault(f => f.Id == faqId);
                if (faq != null)
                {
                    AddMsg("Müşteri", faq.Question, "Sık Sorulan Soru");
                    AddMsg("NestAI", faq.Answer, "En Çok Sorulan Sorular", 1.0);
                    using var up = db.CreateCommand();
                    up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
                    up.Parameters.AddWithValue("$u", now);
                    up.Parameters.AddWithValue("$id", ticketId);
                    up.ExecuteNonQuery();
                }
            }
            // 2. Serbest metin: temsilci aktarımı için müşterinin açık onayı gerekir.
            else if (!string.IsNullOrEmpty(message))
            {
                if (state is "COZULDU" or "KAPATILDI")
                    return Results.Conflict(new { detail = "Bu görüşme sonlandırıldı. Yeni görüşme başlatın." });

                string cleanMsg = message[..Math.Min(message.Length, 2000)];
                AddMsg("Müşteri", cleanMsg);
                cleanMsg = KnowledgeRouting.Tidy(cleanMsg);

                if (state == "AI")
                {
                    string folded = PolicyMlEngine.FoldTurkishAscii(PolicyMlEngine.NormalizeTurkish(cleanMsg));
                    string pendingReason = "";
                    double pendingConfidence = 0;
                    using (var pending = db.CreateCommand())
                    {
                        pending.CommandText = "SELECT reason,confidence FROM widget_handoff_pending WHERE ticket_id=$id AND store_id=$s";
                        pending.Parameters.AddWithValue("$id", ticketId);
                        pending.Parameters.AddWithValue("$s", st.Value.StoreId);
                        using var pendingRow = pending.ExecuteReader();
                        if (pendingRow.Read()) { pendingReason = pendingRow.GetString(0); pendingConfidence = pendingRow.GetDouble(1); }
                    }
                    bool acceptedHandoff = pendingReason != "" && folded is ("evet" or "onayliyorum" or "onayla" or "tamam");
                    bool declinedHandoff = pendingReason != "" && folded is ("hayir" or "istemiyorum" or "vazgectim" or "gerek yok");
                    if (pendingReason != "")
                    {
                        // Evet/hayır dışında yeni bir soru gelirse teklif düşer ve soru normal akışta cevaplanır;
                        // aynı teklifi tekrarlamak müşteriyi kilitliyordu.
                        if (!acceptedHandoff && !declinedHandoff) pendingReason = "";
                        using var clearPending = db.CreateCommand();
                        clearPending.CommandText = "DELETE FROM widget_handoff_pending WHERE ticket_id=$id AND store_id=$s";
                        clearPending.Parameters.AddWithValue("$id", ticketId);
                        clearPending.Parameters.AddWithValue("$s", st.Value.StoreId);
                        clearPending.ExecuteNonQuery();
                    }
                    bool humanRequested = ConversationAgent.WantsHuman(folded);
                    // Dil modeli (NestLM) ayarı mağaza başına: WordPress → HelpNest → Modeller ekranındaki anahtar; ayar yoksa HELPNEST_LLM_MODE (sunucuda off ise kapalı).
                    LlmMode storeLlm;
                    using (var llmDb = new StoreDb(ManavDbPath(), dbPath)) storeLlm = LlmSettings.ForStore(llmDb, st.Value.StoreId);
                    // Selamlama, "neler yapabilirsin", teşekkür, sepet içeriği ve para/injection talepleri: sabit, kaynaksız cevap (hiçbir araç çalışmaz).
                    // Sohbetten sipariş sürerken ("yok", "evet", adres) kısa cevaplar sabit cevaba ve bilgi tabanına gitmez; doğrudan sipariş akışına gider.
                    bool chatOrder;
                    using (var coDb = new StoreDb(ManavDbPath(), dbPath)) chatOrder = ConversationAgent.ActiveChatOrder(coDb, ticketId, st.Value.StoreId);
                    // Mağazanın gerçek sepeti (eklentinin vitrin betiği okur): yalnızca ürün kimliği ve miktar. Sepet soruları site yazılarına gitmez.
                    Dictionary<long, int>? storeCart = null;
                    if (body.TryGetProperty("storeCart", out var sc) && sc.ValueKind == JsonValueKind.Array && sc.GetArrayLength() <= 100)
                    {
                        storeCart = [];
                        foreach (var x in sc.EnumerateArray())
                            if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("id", out var xi) && xi.ValueKind == JsonValueKind.Number && xi.TryGetInt32(out int pid) && pid > 0
                                && x.TryGetProperty("quantity", out var xq) && xq.ValueKind == JsonValueKind.Number && xq.TryGetInt32(out int pq) && pq > 0)
                                storeCart[pid] = (int)Math.Min(1000L, (long)storeCart.GetValueOrDefault(pid) + pq);
                        chatOrder = chatOrder || WooChatCart.ShowCartAsk(folded) || storeCart.Count > 0 && WooChatCart.UsesStoreCart(folded);
                    }
                    string? quick = humanRequested || pendingReason != "" || chatOrder ? null : WidgetSmallTalk.Reply(cleanMsg);
                    string? productMiss = null;
                    // Prompt 10: WooCommerce mağazasında sipariş/iade sorusu. Müşteri kimliği yalnızca bağlı imzalı anahtardan gelir;
                    // misafir ve catalog_only mağazada kişisel araç çalışmaz. Bağlayıcı yanıt vermezse uydurulmaz, aktarım önerilir.
                    // Selamlama ve teşekkür mesajlarına doğrudan yanıt ver; bilgi tabanına/temsilciye düşürme.
                    var msgWords = folded.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    bool isGreeting = msgWords.Length <= 4 && System.Text.RegularExpressions.Regex.IsMatch(folded, @"^(merhaba|selam\w*|iyi gunler|gunaydin|iyi aksamlar|hey|slm)\b");
                    bool isThanks = msgWords.Length <= 5 && System.Text.RegularExpressions.Regex.IsMatch(folded, @"\b(tesekkur\w*|sagol\w*|eyvallah)\b");
                    // Sipariş oluşturma ("yeni sipariş", "2 kilo elma"): ürün arama/sepet kartına yönlendir.
                    bool wantsNewOrder = !humanRequested && pendingReason == ""
                        && (ShopAssistant.LooksLikeProductQuestion(cleanMsg)
                            || ConversationAgent.HasWord(folded, "siparis") && ConversationAgent.HasWord(folded, "yeni", "olustur", "vermek", "baslat"));

                    var widgetResolver = new StoreConnectorResolver(() => new StoreDb(ManavDbPath(), dbPath), dbPath);
                    // Öğrenilen sayfa ya da sahibin eklediği soru müşterinin sorusunu açıkça cevaplıyorsa o cevap sipariş aracından ve ürün aramasından önce gelir
                    // ("Ürünleri nasıl paketliyorsunuz?" ürün araması, "adresimi sonradan değiştirebilir miyim" hesap girişi değildir).
                    PolicyPrediction? sitePred = null;
                    PolicyAnswerer.Result? siteResult = null;
                    bool hasSite = false;
                    List<string>? names = null;   // katalogdaki ürün adları (öğrenmiş mağazada ürün listesinin gösterilip gösterilmeyeceği buna bakar)
                    bool recipe = System.Text.RegularExpressions.Regex.IsMatch(folded, @"\btarif\w*");
                    bool care = recipe || KnowledgeRouting.IsCare(cleanMsg);
                    bool listProducts() => !care && (!hasSite || names is not { Count: > 0 } || KnowledgeRouting.WantsProducts(cleanMsg, names));
                    if (!humanRequested && !isGreeting && !isThanks && pendingReason == "" && quick == null && !chatOrder)
                    {
                        using var kbDb = new StoreDb(ManavDbPath(), dbPath);
                        hasSite = SiteKnowledge.HasContent(kbDb, st.Value.StoreId);
                        bool openFlow = ConversationAgent.HasOpenFlow(kbDb, ticketId);
                        if (!KnowledgeRouting.IsPersonal(cleanMsg) && (!openFlow || KnowledgeRouting.IsQuestion(cleanMsg)))
                        {
                            names = [];
                            try { if (widgetResolver.Resolve(st.Value.StoreId) is WooCommerceConnector nameWoo) names = (await ShopAssistant.CatalogAsync(kbDb, st.Value.StoreId, nameWoo, ct)).Select(p => p.Name).ToList(); }
                            catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
                            // "Soğan var mı": katalogda olmayan ürün için site yazısındaki (tarif vb.) geçişe bakılıp "var" denmez.
                            if (recipe)
                            {
                                // Tarif varsa yalnızca öğrenilen yazıdan cevapla. Yoksa kataloğa ya da işlem akışına düşme.
                                if (hasSite)
                                    sitePred = await SitePrediction(kbDb, PolicyAnswerer.Answer(kbDb, db, st.Value.StoreId, 0, cleanMsg, projectRoot, WidgetAnswerability.Value, KnowledgeService.ModeFromEnv(), []));
                                if (sitePred == null) quick = KnowledgeRouting.CareReply;
                            }
                            else if (KnowledgeRouting.NotSold(cleanMsg, names) is { } notSold) quick = KnowledgeRouting.NotSoldReply(notSold, names);
                            else if (names.Count > 0 && KnowledgeRouting.WantsCatalog(cleanMsg)) quick = KnowledgeRouting.CatalogReply(names);
                            else if (!KnowledgeRouting.IsShopping(cleanMsg, names))
                            {
                                siteResult = PolicyAnswerer.Answer(kbDb, db, st.Value.StoreId, 0, cleanMsg, projectRoot, WidgetAnswerability.Value, KnowledgeService.ModeFromEnv(), []);
                                sitePred = await SitePrediction(kbDb, siteResult);
                            }
                        }
                    }
                    async Task<PolicyPrediction?> SitePrediction(StoreDb kbDb, PolicyAnswerer.Result res)
                    {
                        if (res.Reply is { Escalate: true } esc)
                            return esc.EscalationReason.StartsWith("Çelişki", StringComparison.Ordinal) || esc.EscalationReason.StartsWith("Güvenlik", StringComparison.Ordinal)
                                ? new PolicyPrediction(true, esc.EscalationReason, "Temsilci", esc.Text, 1.0) : null;
                        if (res.Reply is not { } ok) return null;
                        // NestLM (HELPNEST_LLM_MODE içinde rephrase): yalnızca kaynak cümleden oluşan cevap doğallaştırılır; Rephraser.Check
                        // yeni sayı/olgu ya da ters anlam bulursa özgün cümle kalır. Bu yolda NestLM işlem aracı (sipariş/iade/iptal) seçmez.
                        string okText = ok.Text;
                        // Hazır (kaynaklı) cevaplar beklemeden gider: NestLM bu bilgisayarda işlemcide 1,5-4 sn sürüyordu (kullanıcı kararı, 20 Aralık).
                        // Doğallaştırma ve giriş cümlesi yalnızca HELPNEST_POLICY_REPHRASE=1 ile açılır; NestLM dolaylı mesajlarda kullanılmaya devam eder.
                        bool policyRephrase = Environment.GetEnvironmentVariable("HELPNEST_POLICY_REPHRASE") == "1" && storeLlm.HasFlag(LlmMode.Rephrase);
                        if (policyRephrase && ok.Kind == "policy_question" && ok.Sources.Count > 0 && !okText.Contains('\n') && !Rephraser.ScopeSensitive(okText)
                            && okText == string.Join(' ', ok.Sources.Select(s => s.Quote)))
                            okText = await Rephraser.ApplyAsync(llmProvider, okText, cleanMsg, ct);
                        // Koşul/tutar içeren cevap NestLM'e yeniden yazdırılmaz; bunun yerine NestLM yalnızca kısa bir giriş cümlesi yazar,
                        // kaynak cümleler aynen kalır (Rephraser.IntroAsync denetimi: sayı, olumsuzluk, vaat, soru yok).
                        string label = PolicyAnswerer.SourceLabel(ok);
                        if (policyRephrase && ok.Kind == "policy_question" && okText == ok.Text && !System.Text.RegularExpressions.Regex.IsMatch(cleanMsg, @"\w*\d\w*"))
                        {
                            string? intro = await Rephraser.IntroAsync(llmProvider, okText, cleanMsg, ct);
                            if (intro != null) { okText = intro + " " + okText; label += " · NestLM"; }
                        }
                        else if (okText != ok.Text) label += " · NestLM";
                        // Şikâyet sorusu ("ürün ezik gelirse"): kural cevabına fotoğraflı iade için giriş bağlantısı ya da iade yolu eklenir (yalnızca metin).
                        string? hint = ok.Kind == "faq" || KnowledgeRouting.IsFreshReturnShippingQuestion(folded)
                            ? null : CustomerOrderAssistant.ReturnHint(kbDb, st.Value.StoreId, ticketId, cleanMsg, DateTimeOffset.UtcNow);
                        return new PolicyPrediction(false, "", label, hint == null ? okText : okText + " " + hint, res.Kb?.Probability ?? 1.0);
                    }
                    // WooCommerce widget sohbetini Manavınız ile aynı ConversationAgent beyni üzerinden çalıştır.
                    WooAgentTurn? wooAgentTurn = null;
                    // Sabit cevaplı mesajlar (selamlama, para/talimat isteği…) ConversationAgent'a ve dil modeline hiç gitmez.
                    if (sitePred == null && pendingReason == "" && quick == null && widgetResolver.GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
                    {
                        try
                        {
                            if (widgetResolver.Resolve(st.Value.StoreId) is WooCommerceConnector agentWoo)
                            {
                                using var agentDb = new StoreDb(ManavDbPath(), dbPath);
                                long agentUid = WooCustomerAuth.BoundCustomer(agentDb, st.Value.StoreId, ticketId, DateTimeOffset.UtcNow) ?? 0;
                                var widgetAgent = new ConversationAgent(() => new StoreDb(ManavDbPath(), dbPath), llmProvider);
                                wooAgentTurn = await widgetAgent.HandleWooCommerceAsync(
                                    agentDb, st.Value.StoreId, ticketId, agentUid, cleanMsg, agentWoo, projectRoot, st.Value.StoreName, ct, storeCart);
                                if (wooAgentTurn.Handled && wooAgentTurn.Products != null)
                                    widgetProducts = wooAgentTurn.Products;
                                if (wooAgentTurn.Handled && wooAgentTurn.CartSyncTokens is { Count: > 0 })
                                    widgetCartSync = wooAgentTurn.CartSyncTokens;
                                if (wooAgentTurn.Handled && wooAgentTurn.RefreshBalance)
                                    widgetRefreshBalance = true;
                            }
                        }
                        catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
                    }
                    // Müşteri aktarımı sipariş asistanının sorusuna "evet" diyerek onayladı: yeniden sorulmaz.
                    if (wooAgentTurn is { Handled: true, Escalate: true }) acceptedHandoff = true;
                    AssistantReply? orderReply = null;
                    if (sitePred == null && wooAgentTurn is not { Handled: true } && !humanRequested && !isGreeting && !isThanks && pendingReason == "" && quick == null && widgetResolver.GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
                    {
                        using var toolDb = new StoreDb(ManavDbPath(), dbPath);
                        IStoreConnector? wooConnector = null;
                        try { wooConnector = widgetResolver.Resolve(st.Value.StoreId); } catch (StoreError) { }
                        orderReply = wooConnector == null ? null : await CustomerOrderAssistant.TryHandleAsync(toolDb, st.Value.StoreId, ticketId, cleanMsg,
                            widgetIntentModel, wooConnector, widgetResolver.GetActionLevel(st.Value.StoreId), DateTimeOffset.UtcNow, ct,
                            wooAgentTurn?.Tool is { } nt && nt.StartsWith("intent:", StringComparison.Ordinal) ? nt["intent:".Length..] : null);
                    }
                    // Anonim widget yalnızca mağazanın canlı, salt okuma kataloğunu sorgular.
                    // Prompt 06: anlamsal ürün arama (BM25 + e5), canlı fiyat/stok ve "Sepete ekle" belirteçleri. Politika sözcüğü içeren soru ürün aramasına gitmez.
                    // Kısa, kural sözcüğü içermeyen mesaj ("domates", "2 kilo domates") de ürün aramasına gider; sonuç boşsa kural cevabına düşülür.
                    if (sitePred == null && wooAgentTurn is not { Handled: true } && !humanRequested && !isGreeting && !isThanks && pendingReason == "" && orderReply == null && quick == null && (wantsNewOrder || ShopAssistant.MaybeProductName(cleanMsg))
                        && widgetResolver.GetConnectionInfo(st.Value.StoreId).ConnectorType == "woocommerce")
                    {
                        try
                        {
                            if (widgetResolver.Resolve(st.Value.StoreId) is WooCommerceConnector shopWoo)
                            {
                                using var shopDb = new StoreDb(ManavDbPath(), dbPath);
                                var smart = ShopAssistant.LooksLikeFreshnessQuestion(cleanMsg)
                                    ? await ShopAssistant.FreshnessAsync(shopDb, db, st.Value.StoreId, ticketId, cleanMsg, shopWoo, projectRoot, WidgetAnswerability.Value, ct)
                                    : await ShopAssistant.SearchAsync(shopDb, st.Value.StoreId, ticketId, cleanMsg, shopWoo, projectRoot, ct);
                                if (care) productMiss = null;
                                else if (!listProducts()) productMiss = null;
                                else if (smart is { Miss: true }) productMiss = ShopAssistant.LooksLikeProductQuestion(cleanMsg) ? smart.Text : null;   // yalnız ürün adına benzeyen kısa mesajda "bulamadım" denmez; kural yolu sürer
                                else if (smart != null)
                                {
                                    smartAnswer = smart.Text; widgetProducts = smart.Products;
                                    // Tazelik bilgisi mağaza sayfalarında yoksa aktarım teklifi (evet/hayır) bekler; "taze" iddiası kurulmaz.
                                    if (smart.OfferHandoff)
                                    {
                                        using var offer = db.CreateCommand();
                                        offer.CommandText = "INSERT INTO widget_handoff_pending(ticket_id,store_id,reason,confidence) VALUES($id,$s,$r,$c) ON CONFLICT(ticket_id) DO UPDATE SET reason=excluded.reason,confidence=excluded.confidence";
                                        offer.Parameters.AddWithValue("$id", ticketId); offer.Parameters.AddWithValue("$s", st.Value.StoreId);
                                        offer.Parameters.AddWithValue("$r", "Tazelik bilgisi mağaza sayfalarında yok"); offer.Parameters.AddWithValue("$c", 0.5);
                                        offer.ExecuteNonQuery();
                                    }
                                }
                            }
                        }
                        catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
                    }
                    string? catalogAnswer = smartAnswer;
                    if (orderReply?.Tool == "return_form") widgetAction = "return_form";
                    // Prompt 05: mağaza site sayfalarını öğrendiyse politika sorusu ortak cevaplayıcıdan (PDF + site, hibrit arama,
                    // cevaplanabilirlik, sadakat, çelişki ve talimat denetimi). Cevap yoksa eski akış aynen sürer.
                    if (sitePred == null && hasSite && wooAgentTurn is not { Handled: true } && !humanRequested && !isGreeting && !isThanks && pendingReason == "" && orderReply == null && catalogAnswer == null && quick == null)
                    {
                        using var kbDb = new StoreDb(ManavDbPath(), dbPath);
                        siteResult ??= PolicyAnswerer.Answer(kbDb, db, st.Value.StoreId, 0, cleanMsg, projectRoot, WidgetAnswerability.Value, KnowledgeService.ModeFromEnv(), []);
                        sitePred = await SitePrediction(kbDb, siteResult);
                    }
                    PolicyPrediction PdfOrMiss()
                    {
                        // Site öğrenen mağazada ortak cevaplayıcı zaten "cevap yok" dedi; eski başlık sınıflandırıcısının tahmini ("SSS: …") müşteriye gösterilmez.
                        if (hasSite && !PdfKnowledgeService.ContainsIncidentEscalationCue(cleanMsg))
                            return productMiss != null ? new PolicyPrediction(false, "", "Canlı Ürün Kataloğu", productMiss, 1.0)
                                : new PolicyPrediction(true, siteResult?.Reply is { Escalate: true } none ? none.EscalationReason : "Öğrenilen sayfalarda ve belgelerde bu sorunun cevabı yok", "Temsilci", "", 0.5);
                        var pdf = PdfKnowledgeService.AnswerFromStoreKnowledge(db, st.Value.StoreId, st.Value.StoreName, GetOrLoadStoreModel(db, st.Value.StoreId, st.Value.StoreName), cleanMsg);
                        // Ürün araması boş döndüyse ve belgelerde de cevap yoksa "bulamadım" cevabı verilir (temsilci teklifi yerine).
                        return pdf.Escalate && productMiss != null ? new PolicyPrediction(false, "", "Canlı Ürün Kataloğu", productMiss, 1.0) : pdf;
                    }
                    var pred = quick != null ? new PolicyPrediction(false, "", "NestAI", quick, 1.0)
                        : wooAgentTurn is { Handled: true }
                        ? new PolicyPrediction(wooAgentTurn.Escalate, wooAgentTurn.EscalationReason ?? "", wooAgentTurn.Category, wooAgentTurn.Answer, 1.0)
                        : sitePred != null ? sitePred : orderReply != null
                        ? new PolicyPrediction(orderReply.Escalate, orderReply.Reason, orderReply.Category, orderReply.Answer, 1.0)
                        : acceptedHandoff
                        ? new PolicyPrediction(true, pendingReason, "Temsilci", "", pendingConfidence)
                        : declinedHandoff
                            ? new PolicyPrediction(false, "", "Temsilci", "Aktarımı iptal ettim. Buradan yardımcı olmaya devam edebilirim.", 1.0)
                        : pendingReason != ""
                            ? new PolicyPrediction(false, "", "Temsilci", "Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır yazabilirsiniz.", 1.0)
                        : isGreeting
                            ? new PolicyPrediction(false, "", "Karşılama", $"Merhaba! {st.Value.StoreName} destek asistanıyım. Ürün arama, sepete ekleme, sipariş durumu, iade ve kargo konularında yardımcı olabilirim.", 1.0)
                        : isThanks
                            ? new PolicyPrediction(false, "", "Karşılama", "Rica ederim. Başka bir sorunuz olursa buradayım.", 1.0)
                        : humanRequested
                        ? new PolicyPrediction(true, "Müşteri açıkça insan desteği istedi", "Temsilci", "", 1.0)
                        : catalogAnswer != null
                            ? new PolicyPrediction(false, "", "Canlı Ürün Kataloğu", catalogAnswer, 1.0)
                        : PdfOrMiss();
                    if (care && pred.Escalate && !acceptedHandoff && !humanRequested && !pred.Reason.StartsWith("Çelişki", StringComparison.Ordinal) && !pred.Reason.StartsWith("Güvenlik", StringComparison.Ordinal))
                        pred = new PolicyPrediction(false, "", "NestAI", KnowledgeRouting.CareReply, 1.0);

                    // Katı korumalar nedeniyle temsilciye düşecek mesajları önce NestLM + ConversationAgent akışıyla yanıtlamayı dene.
                    // Kural/destek sorusunda (gizlilik, fatura, iletişim…) ürün listesi gösterilmez; yalnızca kural sinyali olmayan mesajda ürün araması denenir.
                    if (pred.Escalate && !acceptedHandoff && !humanRequested && orderReply == null && quick == null && !ShopAssistant.LooksLikePolicyQuestion(cleanMsg))
                    {
                        if (widgetResolver.Resolve(st.Value.StoreId) is WooCommerceConnector fallbackWoo)
                        {
                            try
                            {
                                using var shopDb = new StoreDb(ManavDbPath(), dbPath);
                                var smart = await ShopAssistant.SearchAsync(shopDb, st.Value.StoreId, ticketId, cleanMsg, fallbackWoo, projectRoot, ct);
                                // Site öğrenen mağazada son çare ürün listesi yalnızca mesajda gerçekten bir ürün adı geçiyorsa gösterilir ("glutensiz ekmek tarifi" → avokado değil).
                                if (smart != null && smart.Products.Count > 0 && (!hasSite || listProducts() && !cleanMsg.Contains("tarif", StringComparison.OrdinalIgnoreCase)))
                                {
                                    widgetProducts = smart.Products;
                                    pred = new PolicyPrediction(false, "", "Canlı Ürün Kataloğu", smart.Text, 0.9);
                                }
                            }
                            catch { }
                        }
                    }
                    // Site bilgisi varsa ortak cevaplayıcının kararı geçerlidir. PDF'ten serbest yanıt üretmek denetlenmiş bir cevapsızlığı aşmamalı.
                    if (pred.Escalate && !hasSite && !acceptedHandoff && !humanRequested && orderReply == null && storeLlm.HasFlag(LlmMode.Cascade) && !HasLearnedSite())
                    {
                        var chunkRows = PdfKnowledgeService.SearchChunks(db, st.Value.StoreId, cleanMsg, topK: 3).ToList();
                        var chunks = chunkRows
                            .Select(c => $"[{c.SectionTitle}] {c.ChunkText}")
                            .ToArray();
                        string context = chunks.Length > 0 ? string.Join("\n", chunks) : "Mağaza adı: " + st.Value.StoreName;
                        string sys = $"Sen {st.Value.StoreName} mağazasının Türkçe müşteri destek asistanı NestAI'sın. " +
                                     "Yalnızca verilen mağaza bilgisindeki olguları kullanarak 1-2 cümlelik kısa, net ve doğal Türkçe yanıt ver; bilgi yoksa uydurma.";
                        var llmReply = await llmProvider.CompleteAsync(sys, $"Mağaza bilgisi:\n{context}\n\nMüşteri mesajı: {cleanMsg}", [], ct);
                        string free = llmReply?.Content?.Trim() ?? "";
                        if (chunks.Length > 0 && free.Length is > 0 and <= 600 && !free.Contains("http", StringComparison.OrdinalIgnoreCase) && !SiteKnowledge.LooksLikeInstruction(free)
                            && Faithfulness.Check(free, chunkRows.Select(c => c.ChunkText), null, out _))
                            pred = new PolicyPrediction(false, "", "Mağaza Belgeleri · NestLM", free, 0.85);
                    }
                    bool HasLearnedSite()
                    {
                        // Sipariş akışı ön aramayı atladıysa da sitenin öğrenilmiş olup olmadığını doğrula.
                        using var kbDb = new StoreDb(ManavDbPath(), dbPath);
                        return SiteKnowledge.HasContent(kbDb, st.Value.StoreId);
                    }

                    if (pred.Escalate && !acceptedHandoff)
                    {
                        using var queue = db.CreateCommand();
                        queue.CommandText = "INSERT INTO widget_handoff_pending(ticket_id,store_id,reason,confidence) VALUES($id,$s,$r,$c) ON CONFLICT(ticket_id) DO UPDATE SET reason=excluded.reason,confidence=excluded.confidence";
                        queue.Parameters.AddWithValue("$id", ticketId);
                        queue.Parameters.AddWithValue("$s", st.Value.StoreId);
                        queue.Parameters.AddWithValue("$r", pred.Reason);
                        queue.Parameters.AddWithValue("$c", pred.Confidence);
                        queue.ExecuteNonQuery();
                        pred = new PolicyPrediction(false, "", "Temsilci", (orderReply is { Escalate: true } ? orderReply.Answer + " " : humanRequested ? "Sizi bir müşteri temsilcisine bağlayabilirim. " : "Bu soruyu güvenle yanıtlayamadım. ")
                            + "Müşteri temsilcisine aktarılmak ister misiniz? Evet veya hayır yazabilirsiniz.", 1.0);
                    }

                    if (!pred.Escalate)
                    {
                        bool showSource = pred.CategoryTitle is not ("NestAI" or "Karşılama" or "Sipariş" or "Temsilci" or "Adres" or "Adres Güncelleme" or "Sipariş İptali");
                        AddMsg(
                            "NestAI",
                            showSource ? $"{pred.Answer}\n(Kaynak: {pred.CategoryTitle})" : pred.Answer,
                            pred.CategoryTitle,
                            pred.Confidence
                        );
                        using var up = db.CreateCommand();
                        up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
                        up.Parameters.AddWithValue("$u", now);
                        up.Parameters.AddWithValue("$id", ticketId);
                        up.ExecuteNonQuery();
                    }
                    else
                    {
                        state = "TEMSILCI";
                        HelpNestMetrics.Handoff("widget");
                        escalationReason = pred.Reason;
                        int chunkCount = PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId);
                        var recent = new List<string>();
                        using (var history = db.CreateCommand())
                        {
                            history.CommandText = "SELECT sender,message FROM ticket_messages WHERE ticket_id=$id ORDER BY id DESC LIMIT 8";
                            history.Parameters.AddWithValue("$id", ticketId);
                            using var rows = history.ExecuteReader();
                            while (rows.Read()) recent.Add($"{rows.GetString(0)}: {rows.GetString(1)}");
                        }
                        recent.Reverse();
                        string contextSummary =
                            $"Kanal: Harici Widget ({st.Value.StoreName}) | PDF Bilgi Tabanı: {chunkCount} parça | " +
                            $"Güven Skoru: %{Math.Round(pred.Confidence * 100)} | Son Müşteri Sorusu: \"{cleanMsg}\" | " +
                            $"Otomatik Aktarım Nedeni: {pred.Reason} | Son konuşma: {string.Join(" | ", recent)[..Math.Min(1200, string.Join(" | ", recent).Length)]}";

                        AddMsg(
                            "Sistem",
                            $"Onayınızla görüşmeniz müşteri temsilcisine aktarıldı ({pred.Reason}).",
                            "Otomatik Temsilci Aktarımı",
                            pred.Confidence
                        );

                        using var up = db.CreateCommand();
                        up.CommandText = """
                            UPDATE tickets
                            SET state='TEMSILCI', escalation_reason=$r, context_summary=$cs, updated_at=$u
                            WHERE id=$id
                            """;
                        up.Parameters.AddWithValue("$r", escalationReason);
                        up.Parameters.AddWithValue("$cs", contextSummary);
                        up.Parameters.AddWithValue("$u", now);
                        up.Parameters.AddWithValue("$id", ticketId);
                        up.ExecuteNonQuery();
                    }
                }
                else
                {
                    using var up = db.CreateCommand();
                    up.CommandText = "UPDATE tickets SET updated_at=$u WHERE id=$id";
                    up.Parameters.AddWithValue("$u", now);
                    up.Parameters.AddWithValue("$id", ticketId);
                    up.ExecuteNonQuery();
                }
            }

            // 3. Mark resolved by customer
            if (body.TryGetProperty("resolved", out var resEl) && resEl.ValueKind == JsonValueKind.True && state == "AI")
            {
                state = "COZULDU";
                AddMsg("Sistem", "Müşteri sorununun mağaza bilgi tabanı asistanı tarafından çözüldüğünü onayladı.", "Çözüldü");
                using var up = db.CreateCommand();
                up.CommandText = "UPDATE tickets SET state='COZULDU', updated_at=$u WHERE id=$id";
                up.Parameters.AddWithValue("$u", now);
                up.Parameters.AddWithValue("$id", ticketId);
                up.ExecuteNonQuery();
            }

            // 4. Rating (1..5)
            if (body.TryGetProperty("rating", out var rateEl) && rateEl.ValueKind == JsonValueKind.Number)
            {
                int rVal = rateEl.GetInt32();
                if (rVal is >= 1 and <= 5)
                {
                    rating = rVal;
                    using var up = db.CreateCommand();
                    up.CommandText = "UPDATE tickets SET rating=$r WHERE id=$id";
                    up.Parameters.AddWithValue("$r", rVal);
                    up.Parameters.AddWithValue("$id", ticketId);
                    up.ExecuteNonQuery();
                }
            }

            // Müşteri bir şey yaptıysa (mesaj, SSS, çözüldü, puan) panel anında haberdar olur; boş yoklama olay üretmez.
            if (!rehearsal && (!string.IsNullOrEmpty(message) || body.TryGetProperty("faqId", out _) || body.TryGetProperty("resolved", out _) || body.TryGetProperty("rating", out _)))
                TicketEvents.Publish(st.Value.StoreId, ticketId);

            var allMessages = new List<object>();
            using (var mcmd = db.CreateCommand())
            {
                mcmd.CommandText = """
                    SELECT sender, message, category, confidence, created_at
                    FROM ticket_messages
                    WHERE ticket_id=$tid
                    ORDER BY id
                    """;
                mcmd.Parameters.AddWithValue("$tid", ticketId);
                using var mr = mcmd.ExecuteReader();
                while (mr.Read())
                {
                    allMessages.Add(new
                    {
                        sender = mr.GetString(0),
                        message = mr.GetString(1),
                        category = mr.GetString(2),
                        confidence = mr.IsDBNull(3) ? (double?)null : mr.GetDouble(3),
                        createdAt = mr.GetString(4)
                    });
                }
            }

            return Results.Ok(new
            {
                ticketId,
                state,
                rating,
                escalationReason,
                action = widgetAction,
                products = widgetProducts?.Select(p => new { id = p.Id, name = p.Name, priceKurus = p.PriceKurus, inStock = p.InStock, quantity = p.Quantity, token = p.Token }),
                cartSync = widgetCartSync,
                refreshBalance = widgetRefreshBalance,
                messages = allMessages
            });
        }

        // Standalone embeddable script
        app.MapGet("/widget.js", (HttpRequest req) =>
        {
            string key = req.Query["key"].ToString().Trim();
            string host = $"{req.Scheme}://{req.Host}";
            // Eklenti seti Prompt 02: mağazanın widget görünümü (konum ve renk). Anahtar geçersizse varsayılan görünüm.
            string side = "right", color = "#2f6f4f";
            using (var wdb = new StoreDb(ManavDbPath(), dbPath))
            {
                long wStore = wdb.Number("SELECT coalesce((SELECT id FROM hn.stores WHERE widget_key=$p0),0)", key);
                if (wStore > 0)
                {
                    var appearance = SiteConnectApi.WidgetSettings(wdb, wStore);
                    side = appearance.Position == "left" ? "left" : "right";
                    color = appearance.Color;
                }
            }
            string js = $$"""
            (() => {
              const KEY = {{JsonSerializer.Serialize(key)}};
              const HOST = {{JsonSerializer.Serialize(host)}};
              if (!KEY) { console.warn("HelpNest: Widget API anahtarı eksik."); return; }
              const btn = document.createElement("button");
              btn.textContent = "Destek";
              btn.setAttribute("aria-label", "Destek sohbetini aç");
              Object.assign(btn.style, {position:"fixed",{{side}}:"20px",bottom:"20px",zIndex:9999,padding:"11px 18px",borderRadius:"999px",border:"0",background:{{JsonSerializer.Serialize(color)}},color:"#fff",fontWeight:"600",font:"600 15px system-ui,sans-serif",cursor:"pointer",boxShadow:"0 6px 18px rgba(0,0,0,.18)"});
              const box = document.createElement("iframe");
              // Prompt 10: WordPress eklentisi oturum açmış müşteri için sunucuda imzalı, ≤ 10 dk geçerli anahtar yazar (window.HelpNestCustomer.token).
              const CT = (window.HelpNestCustomer && typeof window.HelpNestCustomer.token === "string") ? window.HelpNestCustomer.token : "";
              // Sohbet çerçevesi ilk tıklamada yüklenir: sayfa açılışını yavaşlatmaz.
              // Prompt 06: sayfanın kökeni, sepete ekleme mesajının hedef kökeni olarak çerçeveye verilir (postMessage).
              const SRC = `${HOST}/embed.html?key=${encodeURIComponent(KEY)}&po=${encodeURIComponent(location.origin)}` + (CT ? `#ct=${encodeURIComponent(CT)}` : "");
              Object.assign(box.style, {position:"fixed",bottom:"76px",border:"1px solid #cbd5e1",borderRadius:"18px",zIndex:9999,display:"none",background:"#fff",boxShadow:"0 20px 45px rgba(0,0,0,.2)",boxSizing:"border-box"});
              // Dar ekranda (≤ 480 px) pencere iki kenardan 8 px boşlukla tam genişlik ve ekran yüksekliğine sığar; geniş ekranda 380 × 540 px.
              const SIDE = {{JsonSerializer.Serialize(side)}};
              const place = () => {
                const h = `min(540px, ${Math.max(320, window.innerHeight - 92)}px)`;
                if (window.innerWidth <= 480) Object.assign(box.style, {left:"8px",right:"auto",width:`${window.innerWidth - 16}px`,height:h});   // iframe "auto" genişlikte 300 px kalır, bu yüzden açık genişlik
                else Object.assign(box.style, {left:SIDE === "left" ? "20px" : "auto",right:SIDE === "right" ? "20px" : "auto",width:"380px",height:h});
              };
              place(); window.addEventListener("resize", place);
              btn.onclick = () => { if (!box.src) box.src = SRC; box.style.display = box.style.display === "none" ? "block" : "none"; };
              document.body.append(btn, box);
            })();
            """;
            return Results.Content(js, "application/javascript; charset=utf-8");
        });
    }
}
