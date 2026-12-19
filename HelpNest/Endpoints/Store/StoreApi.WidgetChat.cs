using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

public static partial class StoreApi
{
    // Mağaza içi sohbet widget'ı: oturum, sohbet turu ve müşteri işlem araçları.
    sealed partial class Routes
    {
        void MapWidgetChat()
        {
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
        }
    }
}
