using System.Text.Json;

namespace HelpNestApp;

// Yönetim paneli: özet ekranı, widget anahtarı, temsilci görüşme işlemleri ve PanelApi.
sealed partial class HelpNestEndpoints
{
    void MapPanel()
    {
        app.MapGet("/api/dashboard", (HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();
            long storeId = st.Value.StoreId;

            var policies = LoadStorePolicies(db, storeId)
                .Select(p => new { key = p.Key, title = p.Title, policyText = p.PolicyText })
                .ToList();

            var faqs = LoadStoreFaqs(db, storeId)
                .Select(f => new { id = f.Id, question = f.Question, answer = f.Answer })
                .ToList();

            long totalTickets = 0, aiResolved = 0, escalated = 0, activeQueue = 0, ratingCount = 0, positiveRatings = 0;
            double? avgRating = null;
            using (var scmd = db.CreateCommand())
            {
                scmd.CommandText = """
                    SELECT
                        COUNT(*),
                        COUNT(CASE WHEN state='COZULDU' AND escalation_reason='' AND NOT EXISTS
                            (SELECT 1 FROM ticket_messages rep WHERE rep.ticket_id=tickets.id AND rep.sender='Müşteri Temsilcisi') THEN 1 END),
                        COUNT(CASE WHEN escalation_reason<>'' OR state IN ('TEMSILCI','KAPATILDI') OR EXISTS
                            (SELECT 1 FROM ticket_messages rep WHERE rep.ticket_id=tickets.id AND rep.sender='Müşteri Temsilcisi') THEN 1 END),
                        COUNT(CASE WHEN state='TEMSILCI' THEN 1 END),
                        AVG(rating),
                        COUNT(rating),
                        COUNT(CASE WHEN rating>=4 THEN 1 END)
                    FROM tickets
                    WHERE store_id=$s AND (state='TEMSILCI' OR EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=tickets.id AND m.sender='Müşteri'))
                    """;
                scmd.Parameters.AddWithValue("$s", storeId);
                using var r = scmd.ExecuteReader();
                if (r.Read())
                {
                    totalTickets = r.GetInt64(0);
                    aiResolved = r.GetInt64(1);
                    escalated = r.GetInt64(2);
                    activeQueue = r.GetInt64(3);
                    avgRating = r.IsDBNull(4) ? null : Math.Round(r.GetDouble(4), 2);
                    ratingCount = r.GetInt64(5);
                    positiveRatings = r.GetInt64(6);
                }
            }

            var tickets = new List<object>();
            using (var tcmd = db.CreateCommand())
            {
                tcmd.CommandText = """
                    SELECT id, customer_name, state, escalation_reason, context_summary, rating, created_at, updated_at
                    FROM tickets
                    WHERE store_id=$s AND (state='TEMSILCI' OR EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=tickets.id AND m.sender='Müşteri'))
                    ORDER BY CASE WHEN state='TEMSILCI' THEN 0 ELSE 1 END, updated_at DESC
                    LIMIT 40
                    """;
                tcmd.Parameters.AddWithValue("$s", storeId);
                using var r = tcmd.ExecuteReader();
                var rawTickets = new List<(string Id, string Customer, string State, string Reason, string ContextSummary, int? Rating, string Created, string Updated)>();
                while (r.Read())
                {
                    rawTickets.Add((
                        r.GetString(0),
                        r.GetString(1),
                        r.GetString(2),
                        r.GetString(3),
                        r.IsDBNull(4) ? "" : r.GetString(4),
                        r.IsDBNull(5) ? null : r.GetInt32(5),
                        r.GetString(6),
                        r.GetString(7)
                    ));
                }
                r.Close();

                foreach (var t in rawTickets)
                {
                    // Temsilciye aktarılan görüşmelerde önceki AI sohbeti yerine yalnızca aktarım sebebi ve sonrası gösterilir.
                    long handoffId = 0;
                    using (var hcmd = db.CreateCommand())
                    {
                        hcmd.CommandText = "SELECT COALESCE(MAX(id), 0) FROM ticket_messages WHERE ticket_id=$tid AND category='handoff'";
                        hcmd.Parameters.AddWithValue("$tid", t.Id);
                        handoffId = Convert.ToInt64(hcmd.ExecuteScalar());
                    }

                    var msgs = new List<object>();
                    using var mcmd = db.CreateCommand();
                    mcmd.CommandText = handoffId > 0
                        ? "SELECT sender, message, category, confidence, created_at FROM ticket_messages WHERE ticket_id=$tid AND id>=$hid ORDER BY id"
                        : "SELECT sender, message, category, confidence, created_at FROM ticket_messages WHERE ticket_id=$tid ORDER BY id";
                    mcmd.Parameters.AddWithValue("$tid", t.Id);
                    if (handoffId > 0) mcmd.Parameters.AddWithValue("$hid", handoffId);
                    using var mr = mcmd.ExecuteReader();
                    while (mr.Read())
                    {
                        msgs.Add(new
                        {
                            sender = mr.GetString(0),
                            message = mr.GetString(1),
                            category = mr.GetString(2),
                            confidence = mr.IsDBNull(3) ? (double?)null : mr.GetDouble(3),
                            createdAt = mr.GetString(4)
                        });
                    }
                    tickets.Add(new
                    {
                        id = t.Id,
                        customerName = t.Customer,
                        state = t.State,
                        escalationReason = t.Reason,
                        contextSummary = t.ContextSummary,
                        rating = t.Rating,
                        createdAt = t.Created,
                        updatedAt = t.Updated,
                        messages = msgs
                    });
                }
            }

            string modelTrainedAt = "";
            double modelAccuracy = 0;
            int modelSamples = 0;
            using (var mcmd = db.CreateCommand())
            {
                mcmd.CommandText = "SELECT model_trained_at, model_accuracy, model_samples FROM stores WHERE id=$id";
                mcmd.Parameters.AddWithValue("$id", storeId);
                using var mr = mcmd.ExecuteReader();
                if (mr.Read())
                {
                    modelTrainedAt = mr.GetString(0);
                    modelAccuracy = mr.GetDouble(1);
                    modelSamples = mr.GetInt32(2);
                }
            }

            var policyDocuments = PdfKnowledgeService.ListStoreDocuments(db, storeId);
            int pdfChunkCount = PdfKnowledgeService.CountStoreChunks(db, storeId);

            return Results.Ok(new
            {
                store = new
                {
                    id = storeId,
                    storeName = st.Value.StoreName,
                    widgetKey = st.Value.WidgetKey,
                    modelTrainedAt,
                    modelAccuracy,
                    modelSamples,
                    pdfChunkCount
                },
                policies,
                policyDocuments,
                faqs,
                stats = new
                {
                    totalTickets,
                    aiResolved,
                    escalated,
                    activeQueue,
                    avgRating,
                    ratingCount,
                    satisfactionPercent = ratingCount > 0 ? Math.Round(100.0 * positiveRatings / ratingCount, 1) : (double?)null
                },
                tickets
            });
        });

        app.MapPost("/api/store/regenerate-key", (HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            string newKey = GenerateWidgetKey();
            if (PdfKnowledgeService.CountStoreChunks(db, st.Value.StoreId) == 0)
                return Results.Conflict(new { detail = "Entegrasyon anahtarı için önce mağaza politikası PDF'ini yükleyin." });
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE stores SET widget_key=$k WHERE id=$id";
            cmd.Parameters.AddWithValue("$k", newKey);
            cmd.Parameters.AddWithValue("$id", st.Value.StoreId);
            cmd.ExecuteNonQuery();

            return Results.Ok(new { widgetKey = newKey });
        });

        // ================= CUSTOMER REPRESENTATIVE (MÜŞTERİ TEMSİLCİSİ) ACTIONS =================
        app.MapPost("/api/tickets/{ticketId}/reply", (string ticketId, JsonElement body, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            string msg = StrProp(body, "message").Trim();
            if (string.IsNullOrEmpty(msg))
                return Results.BadRequest(new { detail = "Yanıt metni boş olamaz." });

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            using (var chk = db.CreateCommand())
            {
                chk.CommandText = "SELECT state FROM tickets WHERE id=$id AND store_id=$s";
                chk.Parameters.AddWithValue("$id", ticketId);
                chk.Parameters.AddWithValue("$s", st.Value.StoreId);
                var cur = chk.ExecuteScalar() as string;
                if (cur == null) return Results.NotFound(new { detail = "Talep bulunamadı." });
                if (cur is not ("AI" or "TEMSILCI"))
                    return Results.Conflict(new { detail = "Kapanmış görüşmeye yanıt gönderilemez." });
            }

            string now = NowStr();
            using (var ins = db.CreateCommand())
            {
                ins.CommandText = """
                    INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
                    VALUES ($tid, 'Müşteri Temsilcisi', $msg, 'agent', 1.0, $c)
                    """;
                ins.Parameters.AddWithValue("$tid", ticketId);
                ins.Parameters.AddWithValue("$msg", msg);
                ins.Parameters.AddWithValue("$c", now);
                ins.ExecuteNonQuery();
            }

            using (var up = db.CreateCommand())
            {
                up.CommandText = "UPDATE tickets SET state='TEMSILCI', updated_at=$u WHERE id=$id AND store_id=$s";
                up.Parameters.AddWithValue("$u", now);
                up.Parameters.AddWithValue("$id", ticketId);
                up.Parameters.AddWithValue("$s", st.Value.StoreId);
                up.ExecuteNonQuery();
            }

            TicketEvents.Publish(st.Value.StoreId, ticketId);
            return Results.Ok(new { ok = true });
        });

        // Tek HelpNest paneli (Gelen Kutusu, kurulum, ekip, raporlar, modeller): mağaza yalnızca oturumdan türetilir.
        PanelApi.Map(app, projectRoot, OpenDb, req =>
        {
            var a = RequireAuth(req);
            if (a == null) return null;
            using var db = OpenDb();
            var st = GetStoreByOwner(db, a.Value.UserId);
            return st == null ? null : new PanelApi.Caller(st.Value.StoreId, a.Value.UserId, st.Value.StoreName);
        });

        // Temsilcinin niyet etiketi (veri çarkı): mesaj kişisel veriden arındırılarak intent_feedback tablosuna yazılır.
        app.MapPost("/api/tickets/{ticketId}/intent-feedback", (string ticketId, JsonElement body, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();
            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();
            try
            {
                return IntentFeedback.Record(db, st.Value.StoreId, ticketId, StrProp(body, "intent"), auth.Value.UserId)
                    ? Results.Ok(new { ok = true })
                    : Results.NotFound(new { detail = "Talep bulunamadı." });
            }
            catch (StoreError e) { return Results.Json(new { detail = e.Message }, statusCode: e.Status); }
        });

        app.MapPost("/api/tickets/{ticketId}/close", (string ticketId, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            string now = NowStr();
            using (var up = db.CreateCommand())
            {
                up.CommandText = "UPDATE tickets SET state='COZULDU', updated_at=$u WHERE id=$id AND store_id=$s";
                up.Parameters.AddWithValue("$u", now);
                up.Parameters.AddWithValue("$id", ticketId);
                up.Parameters.AddWithValue("$s", st.Value.StoreId);
                if (up.ExecuteNonQuery() == 0)
                    return Results.NotFound(new { detail = "Talep bulunamadı." });
            }

            using (var ins = db.CreateCommand())
            {
                ins.CommandText = """
                    INSERT INTO ticket_messages (ticket_id, sender, message, category, confidence, created_at)
                    VALUES ($tid, 'Sistem', 'Görüşme müşteri temsilcisi tarafından çözümlenerek kapatıldı.', 'system', 1.0, $c)
                    """;
                ins.Parameters.AddWithValue("$tid", ticketId);
                ins.Parameters.AddWithValue("$c", now);
                ins.ExecuteNonQuery();
            }

            TicketEvents.Publish(st.Value.StoreId, ticketId);
            return Results.Ok(new { ok = true });
        });

        // Yalnızca tamamlanmış (çözülmüş/kapatılmış) görüşmeler mesajları ve ajan durumuyla birlikte silinebilir.
        app.MapDelete("/api/tickets/{ticketId}", (string ticketId, HttpRequest req) =>
        {
            var auth = RequireAuth(req);
            if (auth == null) return Results.Unauthorized();

            using var db = OpenDb();
            var st = GetStoreByOwner(db, auth.Value.UserId);
            if (st == null) return Results.NotFound();

            using (var chk = db.CreateCommand())
            {
                chk.CommandText = "SELECT state FROM tickets WHERE id=$id AND store_id=$s";
                chk.Parameters.AddWithValue("$id", ticketId);
                chk.Parameters.AddWithValue("$s", st.Value.StoreId);
                var cur = chk.ExecuteScalar() as string;
                if (cur == null) return Results.NotFound(new { detail = "Görüşme bulunamadı." });
                if (cur is not ("COZULDU" or "KAPATILDI"))
                    return Results.Conflict(new { detail = "Yalnızca tamamlanmış görüşmeler silinebilir." });
            }

            using (var commerceDb = new StoreDb(ManavDbPath(), dbPath))
            {
                commerceDb.Initialize();
                if (commerceDb.Number("SELECT count(*) FROM iadeler WHERE ticket_id=$p0 AND karar='INCELEMEDE'", ticketId) > 0)
                    return Results.Conflict(new { detail = "Bu görüşmeye bağlı incelemedeki iade var; önce iadeyi sonuçlandırın." });
                commerceDb.Execute("DELETE FROM agent_conversations WHERE ticket=$p0", ticketId);
                commerceDb.Execute("DELETE FROM customer_tickets WHERE ticket=$p0", ticketId);
            }

            using var tx = db.BeginTransaction();
            using (var del = db.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM ticket_messages WHERE ticket_id=$id; DELETE FROM tickets WHERE id=$id AND store_id=$s;";
                del.Parameters.AddWithValue("$id", ticketId);
                del.Parameters.AddWithValue("$s", st.Value.StoreId);
                del.ExecuteNonQuery();
            }
            tx.Commit();
            TicketEvents.Publish(st.Value.StoreId, ticketId);
            return Results.Ok(new { ok = true });
        });
    }
}
