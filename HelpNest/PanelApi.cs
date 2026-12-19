using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HelpNestApp;

/// <summary>
/// Tek HelpNest paneli (Prompt 07): Gelen Kutusu, kurulum sihirbazı, ekip, raporlar ve modeller.
/// Her uç nokta mağaza kimliğini yalnızca doğrulanmış oturumdan alır (<paramref name="storeOf"/>); istekteki storeId'ye güvenilmez.
/// </summary>
public static class PanelApi
{
    public sealed record Caller(long StoreId, long UserId, string StoreName);

    static readonly string[] SetupSteps = ["connect", "knowledge", "test", "publish"];

    public static void EnsureSchema(SqliteConnection db) => SchemaOnce.Run(db, "PanelApi", () =>
    {
        using var c = db.CreateCommand();
        c.CommandText = """
            CREATE TABLE IF NOT EXISTS setup_progress (
                store_id INTEGER NOT NULL, step TEXT NOT NULL, completed_at TEXT NOT NULL, PRIMARY KEY (store_id, step));
            CREATE TABLE IF NOT EXISTS setup_started (store_id INTEGER PRIMARY KEY, started_at TEXT NOT NULL);
            """;
        c.ExecuteNonQuery();
    });

    static List<Dictionary<string, object?>> Rows(SqliteConnection db, string sql, params (string, object?)[] p)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in p) c.Parameters.AddWithValue(k, v ?? DBNull.Value);
        using var r = c.ExecuteReader();
        var list = new List<Dictionary<string, object?>>();
        while (r.Read())
        {
            var d = new Dictionary<string, object?>();
            for (int i = 0; i < r.FieldCount; i++) d[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
            list.Add(d);
        }
        return list;
    }

    static int Exec(SqliteConnection db, string sql, params (string, object?)[] p)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in p) c.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return c.ExecuteNonQuery();
    }

    static DateTime Parse(object? v) => DateTime.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : DateTime.UtcNow;

    /// <summary>Gelen Kutusu durumu: ai, waiting (temsilci bekliyor), agent (temsilcide), resolved.</summary>
    public static string InboxStatus(string state, bool agentReplied, bool customerWaiting) => state switch
    {
        "COZULDU" or "KAPATILDI" => "resolved",
        "TEMSILCI" => agentReplied && !customerWaiting ? "agent" : "waiting",
        _ => "ai",
    };

    public static void Map(WebApplication app, string root, Func<SqliteConnection> open, Func<HttpRequest, Caller?> storeOf)
    {
        using (var db = open()) EnsureSchema(db);
        HandoffRiskModel? risk = null; bool riskLoaded = false;
        double? Risk(string text)
        {
            if (!riskLoaded) { risk = HandoffRiskModel.TryLoad(root); riskLoaded = true; }
            return risk == null || text.Length == 0 ? null : Math.Round(risk.Probability(text), 3);
        }

        // ---------- Gelen Kutusu ----------
        app.MapGet("/api/inbox", (string? status, string? q, HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            using var db = open();
            var tickets = Rows(db, """
                SELECT t.id, t.customer_name, t.state, t.escalation_reason, t.created_at, t.updated_at,
                  (SELECT message FROM ticket_messages m WHERE m.ticket_id=t.id ORDER BY m.id DESC LIMIT 1) last_message,
                  (SELECT sender FROM ticket_messages m WHERE m.ticket_id=t.id ORDER BY m.id DESC LIMIT 1) last_sender,
                  (SELECT message FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender='Müşteri' ORDER BY m.id LIMIT 1) first_customer,
                  (SELECT created_at FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender='Müşteri' ORDER BY m.id DESC LIMIT 1) last_customer_at,
                  EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender='Müşteri Temsilcisi') agent_replied
                FROM tickets t WHERE t.store_id=$s AND EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender='Müşteri')
                ORDER BY t.updated_at DESC LIMIT 300
                """, ("$s", me.StoreId));
            var now = DateTime.UtcNow;
            // Arama görüşmenin bütün mesajlarında yapılır (yalnızca son mesajda değil): ilk mesajdaki sipariş numarası ya da kod da bulunur.
            var trCmp = System.Globalization.CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
            const System.Globalization.CompareOptions ci = System.Globalization.CompareOptions.IgnoreCase;
            HashSet<string>? textHits = null;
            if (!string.IsNullOrWhiteSpace(q))
            {
                string needle = q.Trim();
                textHits = Rows(db, "SELECT m.ticket_id, m.message FROM ticket_messages m JOIN tickets t ON t.id=m.ticket_id WHERE t.store_id=$s", ("$s", me.StoreId))
                    .Where(r => trCmp.IndexOf(Convert.ToString(r["message"]) ?? "", needle, ci) >= 0)
                    .Select(r => Convert.ToString(r["ticket_id"])!).ToHashSet();
            }
            var list = tickets.Select(t =>
            {
                bool replied = Convert.ToInt64(t["agent_replied"]) == 1;
                bool waiting = Equals(t["last_sender"], "Müşteri");
                string st = InboxStatus(Convert.ToString(t["state"]) ?? "", replied, waiting);
                double waitMin = st is "waiting" or "agent" && waiting ? Math.Round((now - Parse(t["last_customer_at"])).TotalMinutes, 1) : 0;
                return new
                {
                    id = Convert.ToString(t["id"]), customer = Convert.ToString(t["customer_name"]), status = st, state = Convert.ToString(t["state"]),
                    escalationReason = Convert.ToString(t["escalation_reason"]) ?? "", lastMessage = Convert.ToString(t["last_message"]) ?? "",
                    waitingMinutes = waitMin, updatedAt = Convert.ToString(t["updated_at"]), risk = Risk(Convert.ToString(t["first_customer"]) ?? ""),
                };
            }).Where(t => string.IsNullOrEmpty(status) || t.status == status)
              .Where(t => string.IsNullOrWhiteSpace(q) || textHits!.Contains(t.id ?? "") || trCmp.IndexOf(t.customer + " " + t.lastMessage + " " + t.escalationReason, q.Trim(), ci) >= 0)
              // Öncelik: temsilci bekleyen > riskli > en yeni
              .OrderBy(t => t.status == "waiting" ? 0 : t.status == "agent" ? 1 : t.status == "ai" ? 2 : 3)
              .ThenByDescending(t => t.status == "ai" ? t.risk ?? 0 : t.waitingMinutes).ToList();
            return Results.Ok(new { tickets = list, counts = list.GroupBy(t => t.status).ToDictionary(g => g.Key, g => g.Count()) });
        });

        app.MapGet("/api/inbox/{ticketId}", (string ticketId, HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            using var db = open();
            var t = Rows(db, "SELECT id, customer_name, state, escalation_reason, context_summary, rating, created_at FROM tickets WHERE id=$t AND store_id=$s",
                ("$t", ticketId), ("$s", me.StoreId)).SingleOrDefault();
            if (t == null) return Results.NotFound(new { detail = "Görüşme bulunamadı." });
            // Temsilciye aktarılan görüşmelerde önceki AI sohbeti gizlenir; yalnızca aktarım sebebi ve sonrası gösterilir.
            var handoffRow = Rows(db, "SELECT COALESCE(MAX(id), 0) hid FROM ticket_messages WHERE ticket_id=$t AND category='handoff'", ("$t", ticketId)).FirstOrDefault();
            long handoffId = handoffRow != null ? Convert.ToInt64(handoffRow["hid"]) : 0;
            var msgs = (handoffId > 0
                ? Rows(db, "SELECT id, sender, message, meta, created_at FROM ticket_messages WHERE ticket_id=$t AND id>=$h ORDER BY id", ("$t", ticketId), ("$h", handoffId))
                : Rows(db, "SELECT id, sender, message, meta, created_at FROM ticket_messages WHERE ticket_id=$t ORDER BY id", ("$t", ticketId)))
                .Select(m =>
                {
                    JsonElement? meta = null;
                    if (m["meta"] is string s && s.Length > 0) { try { meta = JsonSerializer.Deserialize<JsonElement>(s); } catch (JsonException) { } }
                    return new { id = Convert.ToInt64(m["id"]), sender = Convert.ToString(m["sender"]), message = Convert.ToString(m["message"]), meta, createdAt = Convert.ToString(m["created_at"]) };
                }).ToList();
            string first = msgs.FirstOrDefault(m => m.sender == "Müşteri")?.message ?? "";
            IntentFeedback.EnsureSchema(db);
            var label = Rows(db, "SELECT label FROM intent_feedback WHERE ticket_id=$t", ("$t", ticketId)).FirstOrDefault();
            return Results.Ok(new
            {
                id = ticketId, customer = Convert.ToString(t["customer_name"]), state = Convert.ToString(t["state"]),
                escalationReason = Convert.ToString(t["escalation_reason"]) ?? "", contextSummary = Convert.ToString(t["context_summary"]) ?? "",
                rating = t["rating"], createdAt = Convert.ToString(t["created_at"]), risk = Risk(first), intentLabel = label?["label"], messages = msgs,
            });
        });

        // Canlı gelen kutusu (SSE): mağazanın herhangi bir görüşmesi değişince "changed" olayı (yalnızca görüşme kimliği).
        // EventSource başlık gönderemediği için panel bunu fetch ile okur (Authorization başlığı korunur).
        app.MapGet("/api/inbox/events", (HttpRequest req, CancellationToken ct) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            return TypedResults.ServerSentEvents(TicketEvents.Stream(me.StoreId, null, ct));
        });

        // Temsilci görüşmeyi üstlenir: asistan bu görüşmede durur.
        app.MapPost("/api/inbox/{ticketId}/claim", (string ticketId, HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            using var db = open();
            var state = Rows(db, "SELECT state FROM tickets WHERE id=$t AND store_id=$s", ("$t", ticketId), ("$s", me.StoreId)).SingleOrDefault()?["state"] as string;
            if (state == null) return Results.NotFound(new { detail = "Görüşme bulunamadı." });
            if (state is not ("AI" or "TEMSILCI")) return Results.Conflict(new { detail = "Kapanmış görüşme üstlenilemez." });
            string now = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Exec(db, "UPDATE tickets SET state='TEMSILCI', updated_at=$u WHERE id=$t AND store_id=$s", ("$u", now), ("$t", ticketId), ("$s", me.StoreId));
            Exec(db, "INSERT INTO ticket_messages(ticket_id,sender,message,created_at) VALUES($t,'Sistem','Görüşmeyi müşteri temsilcisi üstlendi.',$u)",
                ("$t", ticketId), ("$u", now));
            TicketEvents.Publish(me.StoreId, ticketId);
            return Results.Ok(new { ok = true });
        });

        // ---------- Entegrasyonlar: kurulum sihirbazı ----------
        object Setup(SqliteConnection db, long store)
        {
            var done = Rows(db, "SELECT step, completed_at FROM setup_progress WHERE store_id=$s", ("$s", store))
                .ToDictionary(r => Convert.ToString(r["step"])!, r => Convert.ToString(r["completed_at"]));
            var started = Rows(db, "SELECT started_at FROM setup_started WHERE store_id=$s", ("$s", store)).FirstOrDefault()?["started_at"] as string;
            long chunks = Convert.ToInt64(Rows(db, "SELECT count(*) n FROM store_policy_chunks WHERE store_id=$s", ("$s", store))[0]["n"]);
            string? next = SetupSteps.FirstOrDefault(s => !done.ContainsKey(s));
            double? minutes = started != null && done.TryGetValue("publish", out var pub) ? Math.Round((Parse(pub) - Parse(started)).TotalMinutes, 1) : null;
            return new
            {
                steps = SetupSteps.Select(s => new { step = s, done = done.ContainsKey(s), completedAt = done.GetValueOrDefault(s) }),
                next, startedAt = started, setupMinutes = minutes, hints = new { knowledgeChunks = chunks },
            };
        }
        app.MapGet("/api/setup", (HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            using var db = open();
            return Results.Ok(Setup(db, me.StoreId));
        });
        app.MapPost("/api/setup/{step}", (string step, HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            if (!SetupSteps.Contains(step)) return Results.BadRequest(new { detail = "Bilinmeyen kurulum adımı." });
            using var db = open();
            int idx = Array.IndexOf(SetupSteps, step);
            var done = Rows(db, "SELECT step FROM setup_progress WHERE store_id=$s", ("$s", me.StoreId)).Select(r => Convert.ToString(r["step"])).ToHashSet();
            if (SetupSteps.Take(idx).Any(s => !done.Contains(s))) return Results.Conflict(new { detail = "Önceki kurulum adımları tamamlanmalı." });
            if (step == "knowledge" && Convert.ToInt64(Rows(db, "SELECT count(*) n FROM store_policy_chunks WHERE store_id=$s", ("$s", me.StoreId))[0]["n"]) == 0)
                return Results.Conflict(new { detail = "Önce politika belgesi yükleyin veya SSS ekleyin." });
            string now = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Exec(db, "INSERT OR IGNORE INTO setup_started(store_id, started_at) VALUES($s,$u)", ("$s", me.StoreId), ("$u", now));
            Exec(db, "INSERT OR REPLACE INTO setup_progress(store_id, step, completed_at) VALUES($s,$p,$u)", ("$s", me.StoreId), ("$p", step), ("$u", now));
            return Results.Ok(Setup(db, me.StoreId));
        });
        app.MapPost("/api/setup/start", (HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            using var db = open();
            Exec(db, "INSERT OR IGNORE INTO setup_started(store_id, started_at) VALUES($s,$u)", ("$s", me.StoreId),
                ("$u", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            return Results.Ok(Setup(db, me.StoreId));
        });

        // ---------- Ekip (iskelet; davet ve roller Prompt 08) ----------
        app.MapGet("/api/team", (HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            using var db = open();
            var owner = Rows(db, "SELECT u.full_name, u.username FROM users u JOIN stores s ON s.owner_id=u.id WHERE s.id=$s", ("$s", me.StoreId)).FirstOrDefault();
            var authorized = Rows(db, "SELECT authorized_name, role_title FROM store_authorized_faces WHERE store_id=$s ORDER BY id", ("$s", me.StoreId));
            return Results.Ok(new
            {
                members = new[] { new { name = Convert.ToString(owner?["full_name"]), username = Convert.ToString(owner?["username"]), role = "owner" } }
                    .Concat(authorized.Select(a => new { name = Convert.ToString(a["authorized_name"]), username = "", role = Convert.ToString(a["role_title"]) ?? "yetkili" })),
                note = "Davet, rol değiştirme ve oturum iptali Prompt 08'de bağlanacak.",
            });
        });

        // ---------- Raporlar ----------
        app.MapGet("/api/reports", (string? from, string? to, HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            string f = DateTime.TryParse(from, CultureInfo.InvariantCulture, DateTimeStyles.None, out var fd) ? fd.ToString("yyyy-MM-dd") : DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd");
            string t = DateTime.TryParse(to, CultureInfo.InvariantCulture, DateTimeStyles.None, out var td) ? td.AddDays(1).ToString("yyyy-MM-dd") : DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd");
            using var db = open();
            var rows = Rows(db, """
                SELECT t.id, t.state, t.escalation_reason, t.rating, t.created_at,
                  EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender='Müşteri Temsilcisi') agent,
                  (SELECT min(created_at) FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender='Müşteri') first_customer,
                  (SELECT min(created_at) FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender<>'Müşteri' AND m.id >
                      (SELECT min(id) FROM ticket_messages x WHERE x.ticket_id=t.id AND x.sender='Müşteri')) first_reply
                FROM tickets t WHERE t.store_id=$s AND t.created_at >= $f AND t.created_at < $t
                  AND EXISTS(SELECT 1 FROM ticket_messages m WHERE m.ticket_id=t.id AND m.sender='Müşteri')
                """, ("$s", me.StoreId), ("$f", f), ("$t", t));
            int total = rows.Count;
            bool Escalated(Dictionary<string, object?> r) => (Convert.ToString(r["escalation_reason"]) ?? "") != "" || Convert.ToInt64(r["agent"]) == 1 || Equals(r["state"], "TEMSILCI");
            int escalated = rows.Count(Escalated);
            int resolvedByAi = rows.Count(r => !Escalated(r) && Equals(r["state"], "COZULDU"));
            var ratings = rows.Where(r => r["rating"] != null).Select(r => Convert.ToDouble(r["rating"])).ToList();
            var replySec = rows.Where(r => r["first_reply"] != null && r["first_customer"] != null).Select(r => (Parse(r["first_reply"]) - Parse(r["first_customer"])).TotalSeconds).OrderBy(x => x).ToList();
            var reasons = rows.Where(Escalated).GroupBy(r => (Convert.ToString(r["escalation_reason"]) ?? "") is var s && s.Length > 0 ? (s.Length > 60 ? s[..60] + "…" : s) : "Temsilci doğrudan yanıtladı")
                .Select(g => new { reason = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(8);
            return Results.Ok(new
            {
                from = f, to = t, conversations = total,
                aiOnlyRate = total == 0 ? (double?)null : Math.Round((double)(total - escalated) / total, 3),
                handoffRate = total == 0 ? (double?)null : Math.Round((double)escalated / total, 3),
                resolvedRate = total == 0 ? (double?)null : Math.Round((double)rows.Count(r => Equals(r["state"], "COZULDU")) / total, 3),
                resolvedByAi,
                medianFirstReplySeconds = replySec.Count == 0 ? (double?)null : Math.Round(replySec[replySec.Count / 2], 1),
                averageRating = ratings.Count == 0 ? (double?)null : Math.Round(ratings.Average(), 2), ratingCount = ratings.Count,
                handoffReasons = reasons,
                empty = total == 0,
            });
        });

        // Cevaplanamayan soru kümeleri (bilgi boşlukları)
        app.MapGet("/api/reports/clusters", (HttpRequest req) =>
        {
            var me = storeOf(req);
            if (me == null) return Results.Unauthorized();
            var emb = EmbeddingModel.TryLoad(root, out var embStatus);
            if (emb == null) return Results.Ok(new { available = false, reason = "Embedding modeli yok: " + embStatus, clusters = Array.Empty<object>() });
            using var db = open();
            // Müşteri mesajı, ardından gelen asistan mesajı aktarım teklifi veya "bulamadım" ise.
            var items = Rows(db, """
                SELECT c.message, c.created_at FROM ticket_messages c JOIN tickets t ON t.id=c.ticket_id
                WHERE t.store_id=$s AND c.sender='Müşteri' AND length(c.message) >= 6 AND EXISTS(
                  SELECT 1 FROM ticket_messages n WHERE n.ticket_id=c.ticket_id AND n.id=(SELECT min(id) FROM ticket_messages z WHERE z.ticket_id=c.ticket_id AND z.id>c.id)
                    AND n.sender<>'Müşteri' AND (n.message LIKE '%bulamadım%' OR n.message LIKE '%aktarılmak ister misiniz%' OR n.message LIKE '%temsilcimize aktarıldı%'))
                ORDER BY c.id DESC LIMIT 400
                """, ("$s", me.StoreId)).Select(r => (Convert.ToString(r["message"])!, Parse(r["created_at"]))).ToList();
            if (items.Count < 4) return Results.Ok(new { available = true, reason = $"Kümeleme için en az 4 cevaplanamayan soru gerekir (şu an {items.Count}).", clusters = Array.Empty<object>(), items = items.Count });
            var (clusters, k, sil) = QuestionClustering.Cluster(items, emb, DateTime.UtcNow);
            return Results.Ok(new { available = true, reason = "", items = items.Count, k, silhouette = sil, clusters });
        });

        app.MapGet("/api/reports/handoff-risk", (HttpRequest req) =>
        {
            if (storeOf(req) == null) return Results.Unauthorized();
            var path = Path.Combine(root, "ml", "handoff_risk", "metrics.json");
            return File.Exists(path) ? Results.Text(File.ReadAllText(path), "application/json") : Results.NotFound();
        });

        // ---------- Modeller ----------
        app.MapGet("/api/models", (HttpRequest req) =>
        {
            if (storeOf(req) == null) return Results.Unauthorized();
            string Read(string rel) { var p = Path.Combine(root, rel); return File.Exists(p) ? File.ReadAllText(p) : ""; }
            return Results.Ok(new
            {
                registry = ModelRegistry.Load(root).Models.Select(m => new
                {
                    m.Name, m.Version, m.Task, m.Status, m.File, m.SizeBytes, m.CreatedAt, m.Calibration, m.Thresholds, m.Metrics, m.ModelCard,
                    verified = ModelRegistry.Verify(root, m, out var vs), verification = vs,
                }),
                latestEval = Read(Path.Combine("eval", "results", "latest.md")),
                experiment = Read(Path.Combine("docs", "deney-raporu.md")),
            });
        });
    }
}
