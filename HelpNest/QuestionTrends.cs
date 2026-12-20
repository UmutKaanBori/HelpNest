using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>Artış tespiti istatistiği (ml/trends/eval.py ile aynı: son 8 hafta tabanı, NB/Poisson üst kuyruk olasılığı).</summary>
public static class TrendMath
{
    public const double AlphaPrior = 0.15;
    public const int MinCount = 5;

    /// <summary>P(X ≥ x). alpha = 0 → Poisson. Üst kuyruk doğrudan toplanır (küçük olasılıklarda çıkarma hatası olmaz).</summary>
    public static double TailAtLeast(int x, double mu, double alpha)
    {
        if (x <= 0) return 1;
        double LogPmf(int k) => alpha < 1e-9
            ? k * Math.Log(mu) - mu - WooReturnAlerts.LogGammaPublic(k + 1)
            : WooReturnAlerts.LogGammaPublic(k + 1 / alpha) - WooReturnAlerts.LogGammaPublic(1 / alpha) - WooReturnAlerts.LogGammaPublic(k + 1)
              + (1 / alpha) * Math.Log((1 / alpha) / (1 / alpha + mu)) + k * Math.Log(mu / (1 / alpha + mu));
        double sum = 0;
        for (int k = x; k < x + 5000; k++)
        {
            double term = Math.Exp(LogPmf(k));
            sum += term;
            if (k > mu && term < 1e-14 * Math.Max(sum, 1e-300)) break;
        }
        return Math.Min(1, sum);
    }

    public static (double Mean, double Alpha) Baseline(IReadOnlyList<int> hist, string mode)
    {
        double m = Math.Max(hist.Average(), 0.5);
        if (mode == "poisson") return (m, 0);
        double v = hist.Count > 1 ? hist.Sum(h => (h - hist.Average()) * (h - hist.Average())) / (hist.Count - 1) : m;
        double aHat = Math.Max(0, (v - m) / (m * m));
        return (m, Math.Clamp((hist.Count * aHat + hist.Count * AlphaPrior) / (2.0 * hist.Count), 0, 2));
    }

    public static (bool Flag, double P, double Mean, double Alpha) Detect(IReadOnlyList<int> hist, int x, double pThreshold, string mode)
    {
        var (m, a) = Baseline(hist, mode);
        double p = TailAtLeast(x, m, a);
        return (p < pThreshold && x >= MinCount && x >= 1.5 * m, p, m, a);
    }
}

public sealed record TrendSignal(long ClusterId, string Name, int Current, double Baseline, double Ratio, double PValue, string Text, bool NeedsTeaching, double UnansweredRate);
public sealed record ClusterSummary(long Id, string Name, bool Renamed, string[] Examples, int Last7, double Baseline, int Total28, double UnansweredRate, double UnansweredRatePrevious);

/// <summary>
/// Soru eğilimleri (eklenti seti Prompt 07). Müşteri mesajları maskelenir (PiiMasker), e5 ile vektörlenir ve SABİT küme merkezlerine atanır:
/// merkezler ilk 40 mesajda k-means ile kurulur, sonra yalnızca yeni mesaj en yakın merkeze (kosinüs ≥ eşik) atanır, hiçbirine yakın olmayanlar
/// biriktirilir ve yeterince tutarlı bir grup olunca "yeni küme" önerilir. Haftadan haftaya konular kaymaz. Mesaj metni saklanmaz
/// (yalnızca merkez adı için en temsilî 3 mesajın maskelenmiş metni); günlük sayımlar tutulur.
/// </summary>
public static class QuestionTrends
{
    public const int MinMessagesForClusters = 40;
    public const int ProposalSize = 12;
    // ml/trends/eval.py dev seçimi (aynı yanlış alarm bütçesinde en yüksek yakalama)
    public static double PThreshold = 0.1; public static string Mode = "poisson";
    // ml/trends/assign_eval.py: dev'de alan dışı atanma ≤ %10 olan en küçük eşik (e5 kosinüsleri yüksektir; 0,80'de alan dışının tamamı atanıyordu)
    public static double AssignCosine = 0.92;

    static readonly Regex Unanswered = new(@"bulamadım|yanıtlayamadım|doğrulayabildiğim|tahminde bulunmak istemem|temsilci|aktar", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "QuestionTrends", () => db.Execute("""
        CREATE TABLE IF NOT EXISTS hn.qt_centers(id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL, name TEXT NOT NULL, renamed INTEGER NOT NULL DEFAULT 0, vec BLOB NOT NULL,
            examples_json TEXT NOT NULL DEFAULT '[]', created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE IF NOT EXISTS hn.qt_counts(store_id INTEGER NOT NULL, day TEXT NOT NULL, center_id INTEGER NOT NULL, n INTEGER NOT NULL, unanswered INTEGER NOT NULL, PRIMARY KEY(store_id, day, center_id));
        CREATE TABLE IF NOT EXISTS hn.qt_state(store_id INTEGER PRIMARY KEY, last_message_id INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS hn.qt_pending(id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL, day TEXT NOT NULL, text TEXT NOT NULL, vec BLOB NOT NULL, unanswered INTEGER NOT NULL, created_at TEXT NOT NULL DEFAULT (datetime('now')));
        """));

    static byte[] Pack(float[] v) { var b = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, b, 0, b.Length); return b; }
    static float[] Unpack(object o) { var b = (byte[])o; var v = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, v, 0, b.Length); return v; }
    static float[] Normalize(float[] v) { double n = Math.Sqrt(v.Sum(x => (double)x * x)); return n == 0 ? v : v.Select(x => (float)(x / n)).ToArray(); }

    public static List<(long Id, string Name, float[] Vec, bool Renamed)> Centers(StoreDb db, long store)
    {
        EnsureSchema(db);
        return db.Rows("SELECT id, name, vec, renamed FROM hn.qt_centers WHERE store_id=$p0 ORDER BY id", store).Select(r => (Convert.ToInt64(r["id"]), Convert.ToString(r["name"])!, Unpack(r["vec"]!), Convert.ToInt64(r["renamed"]) == 1)).ToList();
    }

    /// <summary>En yakın merkez; eşik altındaysa -1.</summary>
    public static (int Index, double Cosine) Nearest(IReadOnlyList<float[]> centers, float[] v)
    {
        int best = -1; double bc = -1;
        for (int i = 0; i < centers.Count; i++) { double c = EmbeddingModel.Cosine(v, centers[i]); if (c > bc) { bc = c; best = i; } }
        return (bc >= AssignCosine ? best : -1, bc);
    }

    static string Day(DateTime t) => t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Metindeki kelimeler: (kök anahtarı = katlanmış 5 harf, görünen = özgün yazımlı küçük harf). Durak kelimeler ve kısa kelimeler atılır.</summary>
    static IEnumerable<(string Key, string Display)> Words(string text)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        foreach (Match m in Regex.Matches(text, @"\p{L}+"))
        {
            string disp = m.Value.ToLower(tr), folded = NormalizeWord(disp);
            if (folded.Length < 4 || TurkishText.Tokens(folded).Count == 0) continue;
            yield return (folded.Length > 5 ? folded[..5] : folded, disp);
        }
    }

    static string NormalizeWord(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char raw in text)
        {
            char ch = raw switch { 'İ' => 'i', 'I' => 'i', _ => char.ToLowerInvariant(raw) };
            ch = ch switch { 'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', 'â' => 'a', 'î' => 'i', 'û' => 'u', _ => ch };
            sb.Append(ch is >= 'a' and <= 'z' or >= '0' and <= '9' ? ch : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Küme adı: küme içinde sık, diğer kümelerde seyrek kelimeler (en çok 2; özgün yazımla) ve en temsilî 3 mesaj (örnek olarak ayrıca gösterilir).</summary>
    public static string NameFor(IReadOnlyList<string> members, IReadOnlyList<IReadOnlyList<string>> others)
    {
        var df = new Dictionary<string, int>();
        foreach (var o in others) foreach (var k in o.SelectMany(t => Words(t).Select(w => w.Key)).Distinct()) df[k] = df.GetValueOrDefault(k) + 1;
        var forms = members.SelectMany(t => Words(t).Distinct()).GroupBy(w => w.Key).Select(g => (Key: g.Key, N: g.Count(), Display: g.GroupBy(x => x.Display).OrderByDescending(x => x.Count()).ThenBy(x => x.Key.Length).First().Key))
            .Select(x => (x.Display, Score: x.N / (1.0 + df.GetValueOrDefault(x.Key)))).OrderByDescending(x => x.Score).ThenBy(x => x.Display, StringComparer.Ordinal).Take(2).Select(x => x.Display).ToList();
        string name = string.Join(" ", forms);
        return name.Length == 0 ? "Diğer sorular" : char.ToUpper(name[0], CultureInfo.GetCultureInfo("tr-TR")) + name[1..];
    }

    static (string Name, string[] Examples) Describe(IReadOnlyList<(string Text, float[] Vec)> members, float[] center, IReadOnlyList<IReadOnlyList<string>> others)
    {
        var rep = members.OrderByDescending(m => EmbeddingModel.Cosine(m.Vec, center)).Select(m => m.Text).Distinct().Take(3).ToArray();
        return (NameFor(members.Select(m => m.Text).ToList(), others), rep);
    }

    /// <summary>Yeni müşteri mesajlarını işler: merkez yoksa biriktirir, ≥ 40 olunca merkezleri kurar; varsa sabit merkezlere atar.</summary>
    public static int Update(StoreDb db, long store, EmbeddingModel emb, int max = 2000)
    {
        EnsureSchema(db);
        db.Execute("INSERT OR IGNORE INTO hn.qt_state(store_id) VALUES($p0)", store);
        long last = db.Number("SELECT last_message_id FROM hn.qt_state WHERE store_id=$p0", store);
        var rows = db.Rows("""
            SELECT m.id, m.message, m.created_at,
                   (SELECT n.message FROM hn.ticket_messages n WHERE n.ticket_id=m.ticket_id AND n.id>m.id AND n.sender<>'Müşteri' ORDER BY n.id LIMIT 1) reply
            FROM hn.ticket_messages m JOIN hn.tickets t ON t.id=m.ticket_id
            WHERE t.store_id=$p0 AND m.sender='Müşteri' AND m.id > $p1 ORDER BY m.id LIMIT $p2
            """, store, last, max);
        if (rows.Count == 0) return 0;
        var items = rows.Select(r => (Id: Convert.ToInt64(r["id"]), Text: PiiMasker.Mask(Convert.ToString(r["message"]) ?? ""), Day: DateTime.TryParse(Convert.ToString(r["created_at"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t) ? Day(t) : Day(DateTime.UtcNow),
            Unanswered: r["reply"] is string rep && Unanswered.IsMatch(rep))).Where(i => i.Text.Trim().Length >= 6).ToList();
        var vecs = items.Count == 0 ? [] : emb.EmbedBatch(items.Select(i => i.Text).ToList(), query: true).Select(Normalize).ToArray();
        var centers = Centers(db, store);
        for (int i = 0; i < items.Count; i++)
        {
            int idx = centers.Count == 0 ? -1 : Nearest(centers.Select(c => c.Vec).ToList(), vecs[i]).Index;
            if (idx >= 0) AddCount(db, store, items[i].Day, centers[idx].Id, items[i].Unanswered);
            else db.Execute("INSERT INTO hn.qt_pending(store_id,day,text,vec,unanswered) VALUES($p0,$p1,$p2,$p3,$p4)", store, items[i].Day, items[i].Text, Pack(vecs[i]), items[i].Unanswered ? 1 : 0);
        }
        db.Execute("UPDATE hn.qt_state SET last_message_id=$p1 WHERE store_id=$p0", store, rows.Max(r => Convert.ToInt64(r["id"])));
        if (centers.Count == 0) BuildCenters(db, store);
        return items.Count;
    }

    static void AddCount(StoreDb db, long store, string day, long center, bool unanswered) =>
        db.Execute("""
            INSERT INTO hn.qt_counts(store_id,day,center_id,n,unanswered) VALUES($p0,$p1,$p2,1,$p3)
            ON CONFLICT(store_id,day,center_id) DO UPDATE SET n=n+1, unanswered=unanswered+$p3
            """, store, day, center, unanswered ? 1 : 0);

    /// <summary>İlk kurulum: biriken mesajlardan k-means (k = 3..8, siluet). Merkezler sabittir; sonra yalnızca eklenir.</summary>
    public static bool BuildCenters(StoreDb db, long store)
    {
        var pend = db.Rows("SELECT id, day, text, vec, unanswered FROM hn.qt_pending WHERE store_id=$p0 ORDER BY id", store);
        if (pend.Count < MinMessagesForClusters) return false;
        var vecs = pend.Select(r => Unpack(r["vec"]!)).ToArray(); var texts = pend.Select(r => Convert.ToString(r["text"])!).ToList();
        int bestK = 0; double bestSil = double.MinValue; int[]? bestAssign = null; float[][]? bestCent = null;
        for (int k = 3; k <= Math.Min(8, pend.Count / 5); k++)
        {
            var (assign, cent) = QuestionClustering.KMeans(vecs, k, 11);
            double s = QuestionClustering.Silhouette(vecs, assign, k);
            if (s > bestSil) { bestSil = s; bestK = k; bestAssign = assign; bestCent = cent; }
        }
        if (bestAssign == null) return false;
        var groups = Enumerable.Range(0, bestK).Select(c => Enumerable.Range(0, pend.Count).Where(i => bestAssign[i] == c).ToList()).ToList();
        for (int c = 0; c < bestK; c++)
        {
            if (groups[c].Count == 0) continue;
            var others = groups.Where((_, j) => j != c).Select(g => (IReadOnlyList<string>)g.Select(i => texts[i]).ToList()).ToList();
            var (name, examples) = Describe(groups[c].Select(i => (texts[i], vecs[i])).ToList(), bestCent![c], others);
            var center = Normalize(bestCent[c]);
            db.Execute("INSERT INTO hn.qt_centers(store_id,name,vec,examples_json) VALUES($p0,$p1,$p2,$p3)", store, name, Pack(center), JsonSerializer.Serialize(examples));
            long id = db.Number("SELECT last_insert_rowid()");
            foreach (int i in groups[c]) AddCount(db, store, Convert.ToString(pend[i]["day"])!, id, Convert.ToInt64(pend[i]["unanswered"]) == 1);
        }
        db.Execute("DELETE FROM hn.qt_pending WHERE store_id=$p0", store);
        return true;
    }

    /// <summary>Hiçbir merkeze yeterince yakın olmayan mesajlar ≥ 12 ve birbirine yakınsa yeni küme önerisi (ad ve örneklerle). Sahip onaylarsa merkez eklenir.</summary>
    public static (string Name, string[] Examples, int Size, float[] Vec)? Proposal(StoreDb db, long store)
    {
        var pend = db.Rows("SELECT text, vec FROM hn.qt_pending WHERE store_id=$p0 ORDER BY id DESC LIMIT 300", store);
        if (Centers(db, store).Count == 0 || pend.Count < ProposalSize) return null;
        var vecs = pend.Select(r => Unpack(r["vec"]!)).ToArray(); var texts = pend.Select(r => Convert.ToString(r["text"])!).ToArray();
        var mean = Normalize(Enumerable.Range(0, vecs[0].Length).Select(d => vecs.Average(v => v[d])).ToArray());
        // Ortalama etrafında yoğun grup: eşik altında kalan dağınık mesajlar öneri üretmez
        var close = Enumerable.Range(0, vecs.Length).Where(i => EmbeddingModel.Cosine(vecs[i], mean) >= AssignCosine).ToList();
        if (close.Count < ProposalSize) return null;
        var (name, ex) = Describe(close.Select(i => (texts[i], vecs[i])).ToList(), mean, []);
        return (name, ex, close.Count, mean);
    }

    public static long AcceptProposal(StoreDb db, long store)
    {
        var p = Proposal(db, store) ?? throw new StoreError(409, "Önerilecek yeni bir küme yok.");
        db.Execute("INSERT INTO hn.qt_centers(store_id,name,vec,examples_json) VALUES($p0,$p1,$p2,$p3)", store, p.Name, Pack(p.Vec), JsonSerializer.Serialize(p.Examples));
        long id = db.Number("SELECT last_insert_rowid()");
        var emb = db.Rows("SELECT day, vec, unanswered, id FROM hn.qt_pending WHERE store_id=$p0", store);
        foreach (var r in emb)
            if (EmbeddingModel.Cosine(Unpack(r["vec"]!), p.Vec) >= AssignCosine)
            {
                AddCount(db, store, Convert.ToString(r["day"])!, id, Convert.ToInt64(r["unanswered"]) == 1);
                db.Execute("DELETE FROM hn.qt_pending WHERE id=$p0", r["id"]);
            }
        return id;
    }

    public static void Rename(StoreDb db, long store, long id, string name)
    {
        name = name.Trim();
        if (name.Length is < 2 or > 60) throw new StoreError(400, "Küme adı 2–60 karakter olmalı.");
        if (db.Execute("UPDATE hn.qt_centers SET name=$p2, renamed=1 WHERE id=$p0 AND store_id=$p1", id, store, name) != 1) throw new StoreError(404, "Küme bulunamadı.");
    }

    /// <summary>Günlük sayımlardan 7 günlük pencereler: [0] = son 7 gün (bugün dahil), [1..8] = önceki 8 hafta.</summary>
    public static int[] Windows(IReadOnlyDictionary<string, (int N, int U)> daily, DateTime today, int weeks, out int[] unanswered)
    {
        var res = new int[weeks]; unanswered = new int[weeks];
        for (int w = 0; w < weeks; w++)
            for (int d = 0; d < 7; d++)
            {
                string key = Day(today.AddDays(-(w * 7 + d)));
                if (daily.TryGetValue(key, out var v)) { res[w] += v.N; unanswered[w] += v.U; }
            }
        return res;
    }

    public static string SignalText(string name, int current, double baseline)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        return $"'{name}' soruları bu hafta {(current / baseline).ToString("0.0", tr)} kat arttı (8 haftalık ortalama {baseline.ToString("0.#", tr)}, bu hafta {current}).";
    }

    public static (List<TrendSignal> Signals, List<ClusterSummary> Clusters, string? Insufficient) Analyze(IReadOnlyList<(long Id, string Name, bool Renamed, string[] Examples, Dictionary<string, (int N, int U)> Daily)> clusters, DateTime today)
    {
        var signals = new List<TrendSignal>(); var summaries = new List<ClusterSummary>();
        int totalDays = clusters.SelectMany(c => c.Daily.Keys).Distinct().Count();
        string? insufficient = totalDays < 28 ? $"Soru eğilimleri için en az 4 haftalık mesaj gerekir; şu an {totalDays} günlük veri var." : null;
        foreach (var c in clusters)
        {
            var w = Windows(c.Daily, today, 9, out var un);
            var hist = w.Skip(1).Take(8).ToList(); int cur = w[0];
            double m = Math.Max(hist.Average(), 0.5);
            int tot28 = w.Take(4).Sum(), un28 = un.Take(4).Sum(), tot28p = w.Skip(4).Take(4).Sum(), un28p = un.Skip(4).Take(4).Sum();
            double rate = tot28 == 0 ? 0 : (double)un28 / tot28, ratep = tot28p == 0 ? 0 : (double)un28p / tot28p;
            summaries.Add(new(c.Id, c.Name, c.Renamed, c.Examples, cur, Math.Round(m, 2), tot28, rate, ratep));
            if (insufficient != null) continue;
            var (flag, p, mean, _) = TrendMath.Detect(hist, cur, PThreshold, Mode);
            if (flag) signals.Add(new(c.Id, c.Name, cur, mean, cur / mean, p, SignalText(c.Name, cur, mean), rate >= 0.4 && tot28 >= 5, rate));
        }
        return (signals.OrderByDescending(s => s.Ratio).ToList(), summaries.OrderByDescending(s => s.Total28).ToList(), insufficient);
    }

    public static (List<TrendSignal>, List<ClusterSummary>, string?) ForStore(StoreDb db, long store, DateTime today)
    {
        EnsureSchema(db);
        var clusters = db.Rows("SELECT id, name, renamed, examples_json FROM hn.qt_centers WHERE store_id=$p0 ORDER BY id", store).Select(r =>
        {
            long id = Convert.ToInt64(r["id"]);
            var daily = db.Rows("SELECT day, n, unanswered FROM hn.qt_counts WHERE store_id=$p0 AND center_id=$p1 AND day >= $p2", store, id, Day(today.AddDays(-70)))
                .ToDictionary(x => Convert.ToString(x["day"])!, x => (Convert.ToInt32(x["n"]), Convert.ToInt32(x["unanswered"])));
            return (id, Convert.ToString(r["name"])!, Convert.ToInt64(r["renamed"]) == 1, JsonSerializer.Deserialize<string[]>(Convert.ToString(r["examples_json"])!) ?? [], daily);
        }).ToList();
        return Analyze(clusters, today);
    }
}
