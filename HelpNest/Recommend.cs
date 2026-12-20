using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HelpNestApp;

/// <summary>
/// Birlikte alınanlar ve satış katkısı (eklenti seti Prompt 06). Model Python'da eğitilir (ml/recommend/train.py); C# yalnızca
/// kural tablosunu okur. Öneri hiçbir zaman otomatik sepete eklenmez; müşteri onaylar. Fiyat/stok her zaman API'den canlı okunur.
/// </summary>
public static class Recommend
{
    public sealed record Model(string Version, Dictionary<string, List<(string Key, double Score)>> Table, List<string> Popular, Dictionary<string, List<string>> CategoryPopular);

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "Recommend", () => db.Execute("""
        CREATE TABLE IF NOT EXISTS hn.rec_settings(store_id INTEGER PRIMARY KEY, enabled INTEGER NOT NULL DEFAULT 1, holdout_pct INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS hn.rec_events(
            id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL, ticket_id TEXT NOT NULL, customer_hash TEXT NOT NULL DEFAULT '', product_id INTEGER NOT NULL,
            kind TEXT NOT NULL, grp TEXT NOT NULL DEFAULT 'oneri', base_product_id INTEGER NOT NULL DEFAULT 0, at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE INDEX IF NOT EXISTS hn.ix_rec_events ON rec_events(store_id, customer_hash, product_id);
        CREATE TABLE IF NOT EXISTS hn.rec_attributions(
            store_id INTEGER NOT NULL, order_id INTEGER NOT NULL, product_id INTEGER NOT NULL, kind TEXT NOT NULL, quantity REAL NOT NULL, total_kurus INTEGER NOT NULL,
            at TEXT NOT NULL DEFAULT (datetime('now')), PRIMARY KEY(store_id, order_id, product_id));
        CREATE TABLE IF NOT EXISTS hn.rec_models(
            id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL, version TEXT NOT NULL, status TEXT NOT NULL, file TEXT NOT NULL, metrics_json TEXT NOT NULL,
            created_at TEXT NOT NULL DEFAULT (datetime('now')));
        """));

    public static (bool Enabled, int HoldoutPct) Settings(StoreDb db, long store)
    {
        EnsureSchema(db);
        db.Execute("INSERT OR IGNORE INTO hn.rec_settings(store_id) VALUES($p0)", store);
        var r = db.Rows("SELECT enabled, holdout_pct FROM hn.rec_settings WHERE store_id=$p0", store)[0];
        return (Convert.ToInt64(r["enabled"]) == 1, (int)Convert.ToInt64(r["holdout_pct"]));
    }
    public static void SaveSettings(StoreDb db, long store, bool enabled, int holdoutPct)
    {
        if (holdoutPct is not (0 or 10)) throw new StoreError(400, "Bekletme grubu yalnızca %0 ya da %10 olabilir.");
        Settings(db, store);
        db.Execute("UPDATE hn.rec_settings SET enabled=$p1, holdout_pct=$p2 WHERE store_id=$p0", store, enabled ? 1 : 0, holdoutPct);
    }

    /// <summary>Bekletme grubu: oturum kimliğinin özeti ile kararlı atama (aynı görüşme hep aynı grupta).</summary>
    public static bool InHoldout(string ticket, int pct) =>
        pct > 0 && BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes("holdout:" + ticket)), 0) % 100 < (uint)pct;

    public static string CustomerHash(long store, long customerId) => customerId <= 0 ? "" :
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"hn-rec:{store}:{customerId}")))[..16].ToLowerInvariant();

    /// <summary>Ürün anahtarı: SKU "HN-DOMATES" → "domates" (sentetik eğitim verisi), yoksa "id:123" (mağaza verisiyle yeniden eğitim).</summary>
    public static IEnumerable<string> Keys(long productId, string sku)
    {
        string s = sku.Trim().ToLowerInvariant();
        if (s.StartsWith("hn-", StringComparison.Ordinal)) yield return s[3..];
        if (s != "") yield return s;
        yield return "id:" + productId.ToString(CultureInfo.InvariantCulture);
    }

    static readonly ConcurrentDictionary<string, (DateTime Stamp, Model Model)> Models = new();
    public static Model? Load(string file)
    {
        if (!File.Exists(file)) return null;
        var stamp = File.GetLastWriteTimeUtc(file);
        if (Models.TryGetValue(file, out var c) && c.Stamp == stamp) return c.Model;
        var j = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(file));
        var table = j.GetProperty("table").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(x => (x[0].GetString()!, x[1].GetDouble())).ToList());
        var m = new Model(j.GetProperty("version").GetString()!, table, j.GetProperty("popular").EnumerateArray().Select(x => x.GetString()!).ToList(),
            j.GetProperty("category_popular").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(x => x.GetString()!).ToList()));
        Models[file] = (stamp, m);
        return m;
    }

    /// <summary>Mağazanın etkin modeli: yeniden eğitimle etkinleşmiş mağaza modeli, yoksa kayıt defterindeki genel model.</summary>
    public static Model? ForStore(StoreDb db, long store, string root)
    {
        EnsureSchema(db);
        string own = db.Text("SELECT coalesce((SELECT file FROM hn.rec_models WHERE store_id=$p0 AND status='active' ORDER BY id DESC LIMIT 1),'')", store);
        if (own != "" && Load(own) is { } m) return m;
        var reg = ModelRegistry.Load(root).Active("recommend-assoc");
        return reg == null ? null : Load(Path.Combine(root, reg.File));
    }

    /// <summary>Sepete eklenen üründen sonra önerilecek aday anahtarları (kural tablosu sırasıyla). Soğuk başlangıçta kategori popülerliği.</summary>
    public static List<string> Candidates(Model m, IEnumerable<string> addedKeys, string category, int k = 5)
    {
        var keys = addedKeys.ToList();
        var list = keys.SelectMany(a => m.Table.TryGetValue(a, out var l) ? l : []).OrderByDescending(x => x.Score).Select(x => x.Key).ToList();
        if (m.CategoryPopular.TryGetValue(category, out var cp)) list.AddRange(cp);
        return list.Where(x => !keys.Contains(x)).Distinct().Take(k).ToList();
    }

    public static void Log(StoreDb db, long store, string ticket, string customerHash, long productId, string kind, string grp, long baseProduct = 0)
    {
        EnsureSchema(db);
        db.Execute("INSERT INTO hn.rec_events(store_id,ticket_id,customer_hash,product_id,kind,grp,base_product_id) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)",
            store, ticket, customerHash, productId, kind, grp, baseProduct);
    }

    /// <summary>Bu görüşmede öneri yapılabilir mi: açık, bekletme grubunda değil, müşteri daha önce "hayır" demedi.</summary>
    public static (bool Allowed, string Group, string Reason) CanSuggest(StoreDb db, long store, string ticket)
    {
        var (enabled, pct) = Settings(db, store);
        if (!enabled) return (false, "kapali", "öneriler kapalı");
        if (InHoldout(ticket, pct)) return (false, "bekletme", "bekletme grubu");
        if (db.Number("SELECT count(*) FROM hn.rec_events WHERE store_id=$p0 AND ticket_id=$p1 AND kind='oneri_red'", store, ticket) > 0) return (false, "oneri", "müşteri bu görüşmede reddetti");
        return (true, "oneri", "");
    }

    /// <summary>Sipariş webhook'u: son 7 günde aynı müşteriye önerilmiş/sohbetten eklenmiş ürünler siparişle eşleşir (nedensellik değil).</summary>
    static readonly System.Text.RegularExpressions.Regex TicketId = new(@"^[A-Za-z0-9_\-]{16,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);
    /// <summary>Siparişteki "_helpnest_tickets" meta değeri: eklenti, sohbetten sepete eklenen ürünün görüşme kimliğini siparişe yazar (misafir siparişi dahil).</summary>
    public static List<string> OrderTickets(JsonElement order) =>
        order.TryGetProperty("meta_data", out var md) && md.ValueKind == JsonValueKind.Array
            ? md.EnumerateArray().Where(m => m.TryGetProperty("key", out var k) && k.GetString() == "_helpnest_tickets" && m.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
                .SelectMany(m => m.GetProperty("value").GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Where(t => TicketId.IsMatch(t)).Distinct().Take(10).ToList()
            : [];

    /// <summary>
    /// Sipariş kalemlerini sohbet olaylarıyla eşleştirir (aynı ürün, siparişten önceki 7 gün). Eşleşme: aynı giriş yapmış müşteri (özet) ya da siparişe yazılmış
    /// görüşme kimliği. Pencere sipariş tarihine göredir (webhook gecikse ya da sipariş sonradan okunsa da sonuç aynı); kayıt sipariş tarihiyle yazılır. Tekrar çağrılabilir.
    /// </summary>
    public static int Attribute(StoreDb db, long store, JsonElement order, DateTimeOffset now)
    {
        EnsureSchema(db);
        long orderId = order.TryGetProperty("id", out var i) && i.TryGetInt64(out var oi) ? oi : 0;
        long customer = order.TryGetProperty("customer_id", out var c) && c.TryGetInt64(out var ci) ? ci : 0;
        string hash = CustomerHash(store, customer);
        var tickets = OrderTickets(order);
        if (orderId <= 0 || hash == "" && tickets.Count == 0 || !order.TryGetProperty("line_items", out var lines) || lines.ValueKind != JsonValueKind.Array) return 0;
        DateTime at = now.UtcDateTime;
        if (order.TryGetProperty("date_created_gmt", out var dc) && dc.ValueKind == JsonValueKind.String
            && DateTime.TryParse(dc.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created)) at = created;
        string F(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string ticketIn = tickets.Count == 0 ? "0" : "ticket_id IN (" + string.Join(",", tickets.Select((_, k) => "$p" + (5 + k))) + ")";
        int n = 0;
        foreach (var li in lines.EnumerateArray())
        {
            long pid = li.TryGetProperty("product_id", out var p) && p.TryGetInt64(out var pv) ? pv : 0;
            if (pid <= 0) continue;
            var args = new List<object> { store, hash, pid, F(at.AddDays(-7)), F(at.AddHours(1)) };
            args.AddRange(tickets);
            string kind = db.Text($"""
                SELECT coalesce((SELECT kind FROM hn.rec_events WHERE store_id=$p0 AND product_id=$p2 AND kind IN ('oneri_kabul','sohbet_sepet') AND at >= $p3 AND at <= $p4
                AND (($p1 <> '' AND customer_hash=$p1) OR {ticketIn})
                ORDER BY CASE kind WHEN 'oneri_kabul' THEN 0 ELSE 1 END LIMIT 1),'')
                """, args.ToArray());
            if (kind == "") continue;
            double qty = li.TryGetProperty("quantity", out var q) && q.TryGetDouble(out var qv) ? qv : 1;
            long total = li.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.String && decimal.TryParse(t.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var tv) ? (long)Math.Round(tv * 100) : 0;
            n += db.Execute("INSERT OR IGNORE INTO hn.rec_attributions(store_id,order_id,product_id,kind,quantity,total_kurus,at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)", store, orderId, pid, kind, qty, total, F(at));
        }
        return n;
    }

    public sealed record AttributionRow(long OrderId, long ProductId, string Kind, double Quantity, long TotalKurus);

    /// <summary>Verilen siparişlerin asistan katkı kayıtları (sohbetten sepete ekleme ya da öneri kabulü).</summary>
    public static List<AttributionRow> AttributionsFor(StoreDb db, long store, IReadOnlyCollection<long> orderIds)
    {
        EnsureSchema(db);
        var list = new List<AttributionRow>();
        if (orderIds.Count == 0) return list;
        var set = orderIds as ISet<long> ?? orderIds.ToHashSet();
        foreach (var r in db.Rows("SELECT order_id, product_id, kind, quantity, total_kurus FROM hn.rec_attributions WHERE store_id=$p0", store))
        {
            long oid = Convert.ToInt64(r["order_id"]);
            if (!set.Contains(oid)) continue;
            list.Add(new AttributionRow(oid, Convert.ToInt64(r["product_id"]), Convert.ToString(r["kind"]) ?? "", Convert.ToDouble(r["quantity"]), Convert.ToInt64(r["total_kurus"])));
        }
        return list;
    }

    public const string CausalityNote = "Bu sayı öneriden sonra gerçekleşen satışı gösterir; önerinin bu satışa neden olduğunu kanıtlamaz.";

    /// <summary>Wilson aralığı (%95) — kabul oranı için.</summary>
    public static (double Lo, double Hi) Wilson(int k, int n)
    {
        if (n == 0) return (0, 0);
        double z = 1.96, p = (double)k / n, d = 1 + z * z / n, c = p + z * z / (2 * n), w = z * Math.Sqrt(p * (1 - p) / n + z * z / (4.0 * n * n));
        return ((c - w) / d, (c + w) / d);
    }

    public static object Report(StoreDb db, long store, DateTime monthStartUtc)
    {
        EnsureSchema(db);
        string from = monthStartUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to = monthStartUtc.AddMonths(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var rows = db.Rows("SELECT kind, count(*) n, coalesce(sum(total_kurus),0) kurus FROM hn.rec_attributions WHERE store_id=$p0 AND at >= $p1 AND at < $p2 GROUP BY kind", store, from, to);
        long items = rows.Sum(r => Convert.ToInt64(r["n"])), kurus = rows.Sum(r => Convert.ToInt64(r["kurus"]));
        // Deney: öneri gösterilen oturumlar ile bekletme grubu (öneri gösterilmeyen) arasında sohbetten sepete ekleme
        var g = db.Rows("""
            SELECT grp, count(DISTINCT ticket_id) sessions,
                   count(DISTINCT CASE WHEN kind IN ('sohbet_sepet','oneri_kabul') THEN ticket_id END) carted,
                   sum(CASE WHEN kind='oneri' THEN 1 ELSE 0 END) shown, sum(CASE WHEN kind='oneri_kabul' THEN 1 ELSE 0 END) accepted
            FROM hn.rec_events WHERE store_id=$p0 AND at >= $p1 AND at < $p2 AND grp IN ('oneri','bekletme') GROUP BY grp
            """, store, from, to).ToDictionary(r => Convert.ToString(r["grp"])!, r => r);
        object Group(string name)
        {
            if (!g.TryGetValue(name, out var r)) return new { sessions = 0, cartedSessions = 0, cartRate = 0.0, ci = new[] { 0.0, 0.0 } };
            int s = (int)Convert.ToInt64(r["sessions"]), k = (int)Convert.ToInt64(r["carted"]);
            var (lo, hi) = Wilson(k, s);
            return new { sessions = s, cartedSessions = k, cartRate = s == 0 ? 0 : Math.Round((double)k / s, 4), ci = new[] { Math.Round(lo, 4), Math.Round(hi, 4) },
                shown = Convert.ToInt64(r["shown"] ?? 0L), accepted = Convert.ToInt64(r["accepted"] ?? 0L) };
        }
        return new
        {
            month = monthStartUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture), items, totalKurus = kurus,
            byKind = rows.ToDictionary(r => Convert.ToString(r["kind"])!, r => new { items = Convert.ToInt64(r["n"]), totalKurus = Convert.ToInt64(r["kurus"]) }),
            note = CausalityNote, settings = Settings(db, store) is var st ? new { enabled = st.Enabled, holdoutPct = st.HoldoutPct } : null,
            experiment = new { shown = Group("oneri"), holdout = Group("bekletme"),
                note = "Bekletme grubundaki oturumlara öneri gösterilmez. Sentetik veriyle gerçek etki ölçülemez; sonuç pilot mağazada alınır." },
        };
    }

    // ---------- Sepet belirteci (widget → vitrin betiği → WordPress) ----------
    /// <summary>c1.{base64url(json: p ürün, q miktar, t görüşme, x son kullanma, n nonce)}.{hex HMAC-SHA256(link_secret, "cart|" + gövde)}. Fiyat taşınmaz.</summary>
    /// set: sohbet sepeti eşitlemesi; q ürünün mağaza sepetindeki hedef miktarıdır (0 = çıkar), eklenmez.
    public static string CartToken(string linkSecret, long productId, int qty, string ticket, DateTimeOffset expires, bool set = false)
    {
        string n = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        string payload = set
            ? JsonSerializer.Serialize(new { p = productId, q = qty, t = ticket, x = expires.ToUnixTimeSeconds(), n, s = 1 })
            : JsonSerializer.Serialize(new { p = productId, q = qty, t = ticket, x = expires.ToUnixTimeSeconds(), n });
        string body = "c1." + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string mac = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(linkSecret), Encoding.UTF8.GetBytes("cart|" + body))).ToLowerInvariant();
        return body + "." + mac;
    }

    // ---------- Gölge mod ----------
    /// <summary>Yeni model önce gölgede: aynı test bölümünde Hit@3'ü etkin modelden kötüyse etkinleşmez.</summary>
    public static bool ShouldPromote(JsonElement candidateOutput) =>
        candidateOutput.TryGetProperty("promote", out var top) && top.ValueKind is JsonValueKind.True or JsonValueKind.False ? top.GetBoolean()
        : candidateOutput.TryGetProperty("shadow", out var s) && s.ValueKind == JsonValueKind.Object
            ? s.GetProperty("promote").GetBoolean()
            : candidateOutput.GetProperty("test").GetProperty("model").GetProperty("hit_at_3").GetDouble()
              > candidateOutput.GetProperty("test").GetProperty("popular").GetProperty("hit_at_3").GetDouble();

    public static string RegisterCandidate(StoreDb db, long store, string file, JsonElement output)
    {
        EnsureSchema(db);
        bool promote = ShouldPromote(output);
        if (promote) db.Execute("UPDATE hn.rec_models SET status='retired' WHERE store_id=$p0 AND status='active'", store);
        db.Execute("INSERT INTO hn.rec_models(store_id,version,status,file,metrics_json) VALUES($p0,$p1,$p2,$p3,$p4)", store, output.GetProperty("version").GetString(),
            promote ? "active" : "shadow_rejected", file, JsonSerializer.Serialize(new { test = output.GetProperty("test"), shadow = output.TryGetProperty("shadow", out var sh) ? sh : default }));
        return promote ? "active" : "shadow_rejected";
    }
}
