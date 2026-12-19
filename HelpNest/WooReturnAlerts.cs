using System.Globalization;
using System.Text.Json;

namespace HelpNestApp;

/// <summary>
/// İade kötüye kullanımı uyarıları (eklenti seti Prompt 04). **Uyarı sistemidir, karar sistemi değildir:** talebin durumunu
/// değiştirmez, müşteriye gösterilmez, müşteri etiketlenmez/kara listeye alınmaz; yalnızca mağaza sahibi ve temsilci görür.
/// Yöntem ve eşikler ml/fraud/RAPOR.md'deki ölçümle (dev bölümü, sentetik veri) seçildi.
/// </summary>
public static class WooReturnAlerts
{
    // Fotoğraf: pHash (ayna dahil), Hamming ≤ 12 (dev'de yanlış alarm ≤ %1). ml/fraud/hash_results.json
    public const int MaxHamming = 12;
    // İade oranı: ampirik Bayes, önsel gücü k = 5, %5 alt sınır > 1,5 × mağaza oranı. ml/fraud/rate_results.json
    public const double PriorStrength = 5, Multiplier = 1.5, Quantile = 0.05;
    public const int BurstCount = 3, BurstDays = 7, QuickMinutes = 30;
    static readonly string[] VisibleRoles = ["owner", "agent"];
    public static bool VisibleTo(string? role) => VisibleRoles.Contains(role);

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "WooReturnAlerts", () =>
    {
        WooReturns.EnsureSchema(db);
        db.Execute("""
            CREATE TABLE IF NOT EXISTS hn.woo_return_photo_hashes(
                store_id INTEGER NOT NULL, return_id INTEGER NOT NULL, n INTEGER NOT NULL, customer_id INTEGER NOT NULL, order_id INTEGER NOT NULL,
                phash INTEGER NOT NULL, phash_mirror INTEGER NOT NULL, dhash INTEGER NOT NULL, created_at TEXT NOT NULL DEFAULT (datetime('now')),
                PRIMARY KEY(store_id, return_id, n));
            CREATE TABLE IF NOT EXISTS hn.woo_return_alerts(
                id INTEGER PRIMARY KEY, store_id INTEGER NOT NULL, return_id INTEGER NOT NULL, kind TEXT NOT NULL, message TEXT NOT NULL,
                detail_json TEXT NOT NULL DEFAULT '{}', created_at TEXT NOT NULL DEFAULT (datetime('now')),
                feedback INTEGER, feedback_by TEXT, feedback_at TEXT);
            CREATE INDEX IF NOT EXISTS hn.ix_woo_return_alerts ON woo_return_alerts(store_id, return_id);
            """);
        if (!db.Rows("PRAGMA hn.table_info(woo_returns)").Any(c => Equals(c["name"], "completed_at")))
            db.Execute("ALTER TABLE hn.woo_returns ADD COLUMN completed_at TEXT NOT NULL DEFAULT ''");
    });

    // ---------- Beta dağılımı alt sınırı (Numerical Recipes betacf + ikiye bölme) ----------
    public static double LogGammaPublic(double x) => LogGamma(x);
    static double LogGamma(double x)
    {
        double[] c = [76.18009172947146, -86.50532032941677, 24.01409824083091, -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5];
        double y = x, tmp = x + 5.5; tmp -= (x + 0.5) * Math.Log(tmp);
        double ser = 1.000000000190015;
        foreach (var ci in c) ser += ci / ++y;
        return -tmp + Math.Log(2.5066282746310005 * ser / x);
    }
    static double BetaCf(double a, double b, double x)
    {
        const double eps = 3e-14, fpmin = 1e-300;
        double qab = a + b, qap = a + 1, qam = a - 1, c = 1, d = 1 - qab * x / qap;
        if (Math.Abs(d) < fpmin) d = fpmin;
        d = 1 / d; double h = d;
        for (int m = 1; m <= 300; m++)
        {
            int m2 = 2 * m;
            double aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1 + aa * d; if (Math.Abs(d) < fpmin) d = fpmin; c = 1 + aa / c; if (Math.Abs(c) < fpmin) c = fpmin; d = 1 / d; h *= d * c;
            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1 + aa * d; if (Math.Abs(d) < fpmin) d = fpmin; c = 1 + aa / c; if (Math.Abs(c) < fpmin) c = fpmin; d = 1 / d;
            double del = d * c; h *= del;
            if (Math.Abs(del - 1) < eps) break;
        }
        return h;
    }
    /// <summary>Düzenlenmiş eksik beta fonksiyonu I_x(a, b) (Beta(a,b) dağılım fonksiyonu).</summary>
    public static double BetaCdf(double x, double a, double b)
    {
        if (x <= 0) return 0; if (x >= 1) return 1;
        double bt = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x));
        return x < (a + 1) / (a + b + 2) ? bt * BetaCf(a, b, x) / a : 1 - bt * BetaCf(b, a, 1 - x) / b;
    }
    public static double BetaQuantile(double q, double a, double b)
    {
        double lo = 0, hi = 1;
        for (int i = 0; i < 100; i++) { double mid = (lo + hi) / 2; if (BetaCdf(mid, a, b) < q) lo = mid; else hi = mid; }
        return (lo + hi) / 2;
    }

    public sealed record RateSignal(bool Flag, double StoreRate, double CustomerRaw, double PosteriorLower, int Orders, int Returns);

    /// <summary>Ampirik Bayes: önsel Beta(m·k, (1−m)·k), sonsal %5 alt sınırı > c·m ise sinyal (en az bir iade).</summary>
    public static RateSignal Rate(int customerOrders, int customerReturns, int storeOrders, int storeReturns)
    {
        double m = Math.Clamp(storeOrders > 0 ? (double)storeReturns / storeOrders : 0.04, 1e-3, 0.9);
        int n = Math.Max(customerOrders, customerReturns), r = customerReturns;
        double lower = BetaQuantile(Quantile, m * PriorStrength + r, (1 - m) * PriorStrength + n - r);
        return new(r >= 1 && lower > Multiplier * m, m, n > 0 ? (double)r / n : 0, lower, n, r);
    }

    static long Signed(ulong v) => unchecked((long)v);
    static ulong Unsigned(long v) => unchecked((ulong)v);

    /// <summary>Talep açıldıktan sonra çağrılır: özetleri kaydeder ve uyarıları üretir. Talebin durumuna dokunmaz.</summary>
    public static async Task<int> AnalyzeAsync(StoreDb db, long store, long returnId, IReadOnlyList<byte[]> cleanPhotos, IWooOrderSource orders,
        DateTimeOffset now, CancellationToken ct = default)
    {
        EnsureSchema(db);
        var r = db.Rows("SELECT customer_id, order_id, line_total_kurus, completed_at, created_at FROM hn.woo_returns WHERE id=$p0 AND store_id=$p1", returnId, store)[0];
        long customer = Convert.ToInt64(r["customer_id"]), order = Convert.ToInt64(r["order_id"]);
        int alerts = 0;
        void Alert(string kind, string message, object detail)
        {
            db.Execute("INSERT INTO hn.woo_return_alerts(store_id,return_id,kind,message,detail_json) VALUES($p0,$p1,$p2,$p3,$p4)",
                store, returnId, kind, message, JsonSerializer.Serialize(detail));
            alerts++;
        }

        // 1) Fotoğraf tekrarı: aynı mağazadaki geçmiş iade fotoğrafları (doğrusal tarama). Aynı talep ve aynı müşterinin aynı
        // siparişi sayılmaz; aynı müşterinin farklı siparişi sayılır. Mağazalar arası karşılaştırma yapılmaz (karar bekliyor).
        var stored = db.Rows("SELECT return_id, n, customer_id, order_id, phash, created_at FROM hn.woo_return_photo_hashes WHERE store_id=$p0 AND return_id<>$p1", store, returnId);
        var reported = new HashSet<long>();
        for (int i = 0; i < cleanPhotos.Count; i++)
        {
            var h = PhotoHash.Compute(cleanPhotos[i]);
            db.Execute("INSERT OR REPLACE INTO hn.woo_return_photo_hashes(store_id,return_id,n,customer_id,order_id,phash,phash_mirror,dhash) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)",
                store, returnId, i + 1, customer, order, Signed(h.PHash), Signed(h.PHashMirror), Signed(h.DHash));
            var best = stored
                .Where(s => !(Convert.ToInt64(s["customer_id"]) == customer && Convert.ToInt64(s["order_id"]) == order))
                .Select(s => (Row: s, D: PhotoHash.Distance(h, Unsigned(Convert.ToInt64(s["phash"])))))
                .Where(x => x.D <= MaxHamming).OrderBy(x => x.D).FirstOrDefault();
            if (best.Row == null || !reported.Add(Convert.ToInt64(best.Row["return_id"]))) continue;
            long other = Convert.ToInt64(best.Row["return_id"]);
            var o = db.Rows("SELECT order_number, created_at FROM hn.woo_returns WHERE id=$p0", other);
            string when = o.Count > 0 && DateTime.TryParse(Convert.ToString(o[0]["created_at"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
                ? dt.ToString("d MMMM", CultureInfo.GetCultureInfo("tr-TR")) : "";
            int similarity = (int)Math.Round((64 - best.D) * 100.0 / 64);
            Alert("foto_tekrari", $"Bu talebin {i + 1}. fotoğrafı {when} tarihli #{(o.Count > 0 ? o[0]["order_number"] : "?")} siparişinin iade talebindeki fotoğrafa çok benziyor (benzerlik %{similarity}).",
                new { photo = i + 1, otherReturnId = other, otherPhoto = Convert.ToInt32(best.Row["n"]), hamming = best.D, similarity, sameCustomer = Convert.ToInt64(best.Row["customer_id"]) == customer });
        }

        // 2) Olağandışı iade oranı (ampirik Bayes) ve ek gerekçeler
        int customerReturns = (int)db.Number("SELECT count(DISTINCT order_id) FROM hn.woo_returns WHERE store_id=$p0 AND customer_id=$p1", store, customer);
        int storeReturns = (int)db.Number("SELECT count(DISTINCT customer_id || ':' || order_id) FROM hn.woo_returns WHERE store_id=$p0", store);
        try
        {
            var (customerOrders, storeOrders) = await orders.CountOrdersAsync(customer, ct);
            var rate = Rate(customerOrders, customerReturns, storeOrders, storeReturns);
            if (rate.Flag)
                Alert("iade_orani", $"Bu müşterinin iade oranı mağaza ortalamasının belirgin üstünde ({rate.Orders} siparişte {rate.Returns} iade; mağaza ortalaması %{rate.StoreRate * 100:0.#}).",
                    new { rate.Orders, rate.Returns, storeRate = Math.Round(rate.StoreRate, 4), posteriorLower = Math.Round(rate.PosteriorLower, 4), method = "ampirik Bayes, Beta önseli" });
        }
        catch (Exception e) when (e is StoreError or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { /* sipariş sayısı alınamazsa oran sinyali üretilmez */ }

        long burst = db.Number("SELECT count(*) FROM hn.woo_returns WHERE store_id=$p0 AND customer_id=$p1 AND created_at >= datetime('now', $p2)", store, customer, $"-{BurstDays} days");
        if (burst >= BurstCount) Alert("kisa_aralik", $"Bu müşteri son {BurstDays} günde {burst} iade talebi açtı.", new { count = burst, days = BurstDays });

        var totals = db.Rows("SELECT line_total_kurus v FROM hn.woo_returns WHERE store_id=$p0 AND id<>$p1", store, returnId).Select(x => Convert.ToInt64(x["v"])).OrderBy(x => x).ToList();
        long amount = Convert.ToInt64(r["line_total_kurus"]);
        if (totals.Count >= 10 && amount >= 3 * totals[totals.Count / 2])
            Alert("yuksek_tutar", $"İade edilen kalemin tutarı ({CommerceTools.Tl(amount)} TL) mağazadaki iade taleplerinin ortanca tutarının 3 katından fazla.", new { amountKurus = amount, medianKurus = totals[totals.Count / 2] });

        if (DateTimeOffset.TryParse(Convert.ToString(r["completed_at"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var completed)
            && (now - completed).TotalMinutes is >= 0 and < QuickMinutes)
            Alert("teslimden_hemen", $"Talep, sipariş tamamlandı olarak işaretlendikten {(int)(now - completed).TotalMinutes} dakika sonra açıldı.", new { minutes = (int)(now - completed).TotalMinutes });
        return alerts;
    }

    public static List<Dictionary<string, object?>> ForReturn(StoreDb db, long store, long returnId)
    {
        EnsureSchema(db);
        return db.Rows("SELECT id, kind, message, detail_json detail, feedback, feedback_at feedbackAt FROM hn.woo_return_alerts WHERE store_id=$p0 AND return_id=$p1 ORDER BY id", store, returnId);
    }

    public static void Feedback(StoreDb db, long store, long returnId, long alertId, bool useful, string actor)
    {
        EnsureSchema(db);
        if (db.Execute("UPDATE hn.woo_return_alerts SET feedback=$p3, feedback_by=$p4, feedback_at=datetime('now') WHERE id=$p0 AND store_id=$p1 AND return_id=$p2",
                alertId, store, returnId, useful ? 1 : 0, actor) != 1)
            throw new StoreError(404, "Uyarı bulunamadı.");
    }

    /// <summary>Gerçek kesinlik: sahibin "yerindeydi" dediği uyarıların, geri bildirim verilen uyarılara oranı (türe göre).</summary>
    public static object Precision(StoreDb db, long store)
    {
        EnsureSchema(db);
        return db.Rows("SELECT kind, count(*) total, sum(CASE WHEN feedback IS NOT NULL THEN 1 ELSE 0 END) rated, sum(CASE WHEN feedback=1 THEN 1 ELSE 0 END) useful FROM hn.woo_return_alerts WHERE store_id=$p0 GROUP BY kind", store);
    }

    public static void DeleteHashes(StoreDb db, long returnId)
    {
        EnsureSchema(db);
        db.Execute("DELETE FROM hn.woo_return_photo_hashes WHERE return_id=$p0", returnId);
    }
}
