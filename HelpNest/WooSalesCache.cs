using System.Collections.Concurrent;
using System.Globalization;

namespace HelpNestApp;

/// <summary>
/// İçgörüler → talep tahmini için WooCommerce günlük satış özeti önbelleği. Her açılışta son 150 günün bütün siparişlerini
/// REST'ten sayfa sayfa çekmek binlerce siparişte ~1 dakika sürüyor ve WordPress panelinin 20 saniyelik isteği zaman aşımına
/// düşüyordu. Özet (gün × ürün × adet) HelpNest veritabanında tutulur; yenileme arka planda yapılır ve istek en çok
/// <see cref="Wait"/> kadar bekler. Yalnızca sayılar saklanır: müşteri, adres ya da sipariş içeriği tutulmaz.
/// </summary>
public static class WooSalesCache
{
    /// <summary>İsteğin yenilemeyi beklediği en uzun süre; sonra eldeki özet (yoksa "hazırlanıyor") döner.</summary>
    public static TimeSpan Wait { get; set; } = TimeSpan.FromSeconds(12);
    /// <summary>Bu süreden yeni bir özet varsa yalnızca son günler yeniden çekilir; daha eskiyse tamamı.</summary>
    public static TimeSpan FullRefreshAfter { get; set; } = TimeSpan.FromHours(12);
    /// <summary>Kısmi yenilemede geriye dönük yeniden okunan gün sayısı (geç gelen durum değişiklikleri için).</summary>
    public const int OverlapDays = 3;

    static readonly ConcurrentDictionary<long, Task> Running = new();

    public static void EnsureSchema(StoreDb db) => SchemaOnce.Run(db, "WooSalesCache", () => db.Execute("""
        CREATE TABLE IF NOT EXISTS hn.woo_sales_daily(
            store_id INTEGER NOT NULL, day TEXT NOT NULL, product_id INTEGER NOT NULL, sku TEXT NOT NULL, name TEXT NOT NULL, qty REAL NOT NULL,
            PRIMARY KEY(store_id, day, product_id));
        CREATE TABLE IF NOT EXISTS hn.woo_sales_sync(
            store_id INTEGER PRIMARY KEY, from_day TEXT NOT NULL, full_at TEXT NOT NULL, synced_at TEXT NOT NULL, synthetic INTEGER NOT NULL DEFAULT 0);
        """));

    /// <summary>Arka planda yenilemeyi başlatır (mağaza başına tek iş). Elde özet varsa beklemeden döner: eski özet hemen
    /// gösterilir, yenisi bir sonraki açılışta gelir. Özet yoksa (ilk açılış) en çok <see cref="Wait"/> bekler; yenileme hata
    /// verdiyse hatayı fırlatır.</summary>
    public static async Task RefreshAsync(Func<StoreDb> openDb, long store, WooCommerceConnector woo, DateTime fromUtc, CancellationToken ct)
    {
        bool had = HasData(openDb, store);
        var task = Running.GetOrAdd(store, s => Task.Run(async () =>
        {
            try { await SyncAsync(openDb, s, woo, fromUtc.Date); }
            finally { Running.TryRemove(s, out _); }
        }));
        if (had) return;
        await Task.WhenAny(task, Task.Delay(Wait, ct));
        if (task.IsFaulted && !HasData(openDb, store)) throw task.Exception!.GetBaseException();
    }

    /// <summary>Mağazanın süren yenilemesi (yoksa tamamlanmış görev). Testler ve kapanış için.</summary>
    public static Task Pending(long store) => Running.TryGetValue(store, out var t) ? t : Task.CompletedTask;

    static bool HasData(Func<StoreDb> openDb, long store)
    {
        using var db = openDb(); EnsureSchema(db);
        return db.Number("SELECT count(*) FROM hn.woo_sales_sync WHERE store_id=$p0", store) > 0;
    }

    static async Task SyncAsync(Func<StoreDb> openDb, long store, WooCommerceConnector woo, DateTime fromDay)
    {
        DateTime? fullAt = null, syncedAt = null; DateTime storedFrom = fromDay;
        using (var db = openDb())
        {
            EnsureSchema(db);
            var row = db.Rows("SELECT from_day, full_at, synced_at FROM hn.woo_sales_sync WHERE store_id=$p0", store).FirstOrDefault();
            if (row != null)
            {
                storedFrom = DateTime.Parse((string)row["from_day"]!, CultureInfo.InvariantCulture);
                fullAt = DateTime.Parse((string)row["full_at"]!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                syncedAt = DateTime.Parse((string)row["synced_at"]!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            }
        }
        var now = DateTime.UtcNow;
        bool full = fullAt == null || now - fullAt > FullRefreshAfter || storedFrom > fromDay;
        var after = full ? fromDay : syncedAt!.Value.Date.AddDays(-OverlapDays);
        var (sales, synthetic) = await woo.ListDailySalesAsync(after, full ? 60 : 20, CancellationToken.None);
        using (var db = openDb())
        {
            EnsureSchema(db);
            db.Begin();
            string cut = DateOnly.FromDateTime(full ? DateTime.MinValue : after).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            db.Execute("DELETE FROM hn.woo_sales_daily WHERE store_id=$p0 AND day >= $p1", store, cut);
            foreach (var (pid, (sku, name, daily)) in sales)
                foreach (var (day, qty) in daily)
                    db.Execute("INSERT OR REPLACE INTO hn.woo_sales_daily(store_id, day, product_id, sku, name, qty) VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
                        store, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), pid, sku, name, qty);
            string ts = now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            db.Execute("""
                INSERT INTO hn.woo_sales_sync(store_id, from_day, full_at, synced_at, synthetic) VALUES($p0,$p1,$p2,$p2,$p3)
                ON CONFLICT(store_id) DO UPDATE SET from_day=CASE WHEN $p4 THEN $p1 ELSE from_day END, full_at=CASE WHEN $p4 THEN $p2 ELSE full_at END,
                    synced_at=$p2, synthetic=CASE WHEN $p4 THEN $p3 ELSE max(synthetic, $p3) END
                """, store, fromDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ts, synthetic ? 1 : 0, full ? 1 : 0);
            db.Commit();
        }
    }

    /// <summary>Önbellekteki özet; <see cref="WooCommerceConnector.ListDailySalesAsync"/> ile aynı biçim. Özet yoksa null.</summary>
    public static (Dictionary<long, (string Sku, string Name, Dictionary<DateOnly, double> Daily)> Sales, bool Synthetic)? Read(StoreDb db, long store, DateTime fromUtc)
    {
        EnsureSchema(db);
        var sync = db.Rows("SELECT synthetic FROM hn.woo_sales_sync WHERE store_id=$p0", store).FirstOrDefault();
        if (sync == null) return null;
        var res = new Dictionary<long, (string, string, Dictionary<DateOnly, double>)>();
        foreach (var r in db.Rows("SELECT day, product_id, sku, name, qty FROM hn.woo_sales_daily WHERE store_id=$p0 AND day >= $p1",
                     store, fromUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
        {
            long pid = Convert.ToInt64(r["product_id"]);
            if (!res.TryGetValue(pid, out var e)) res[pid] = e = ((string)r["sku"]!, (string)r["name"]!, []);
            e.Item3[DateOnly.ParseExact((string)r["day"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture)] = Convert.ToDouble(r["qty"]);
        }
        return (res, Convert.ToInt64(sync["synthetic"]) == 1);
    }
}
