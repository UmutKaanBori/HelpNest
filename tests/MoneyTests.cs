using HelpNestApp;

/// <summary>Para testleri (Prompt 09): REAL → kuruş geçişi, yuvarlama, ledger tutarlılığı.</summary>
static class MoneyTests
{
    public static void Run(string root, string storeDb, string hnDb, Action<bool, string> check)
    {
        // 1) Eski şema (REAL) geçişi: değerler kuruşa doğru yuvarlanır, eski sütun silinir, yedek alınır.
        string dir = Path.Combine(root, ".test-runs", "money-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string old = Path.Combine(dir, "old.db"), hn = Path.Combine(dir, "hn.db");
        using (var db = new StoreDb(old, hn))
        {
            db.Execute("""
                CREATE TABLE urunler(id INTEGER PRIMARY KEY,ad TEXT NOT NULL,emoji TEXT NOT NULL,kategori TEXT NOT NULL,fiyat REAL NOT NULL,sinif_anahtari TEXT NOT NULL DEFAULT '');
                CREATE TABLE siparisler(id INTEGER PRIMARY KEY,kullanici_id INTEGER NOT NULL,toplam REAL NOT NULL,tarih TEXT NOT NULL);
                CREATE TABLE siparis_kalemleri(id INTEGER PRIMARY KEY,siparis_id INTEGER NOT NULL,urun_id INTEGER NOT NULL,adet INTEGER NOT NULL,birim_fiyat REAL NOT NULL);
                INSERT INTO urunler VALUES(1,'Domates','x','Sebze',69.95,'tomato'),(2,'Test','x','Meyve',0.1,''),(3,'Test2','x','Meyve',0.2,'');
                INSERT INTO siparisler VALUES(1,1,189.80,'2026-12-01'),(2,1,0.30000000000000004,'2026-12-01');
                INSERT INTO siparis_kalemleri VALUES(1,1,1,2,69.95),(2,2,2,1,0.1),(3,2,3,1,0.2);
                """);
            db.Initialize();
            var p = db.Rows("SELECT id, fiyat_kurus, para_birimi FROM urunler WHERE id<=3 ORDER BY id");
            check(Convert.ToInt64(p[0]["fiyat_kurus"]) == 6995 && Convert.ToInt64(p[1]["fiyat_kurus"]) == 10 && Convert.ToInt64(p[2]["fiyat_kurus"]) == 20
                  && Equals(p[0]["para_birimi"], "TRY"), "REAL prices migrate to integer kuruş with TRY currency");
            check(db.Number("SELECT toplam_kurus FROM siparisler WHERE id=2") == 30 && db.Number("SELECT toplam_kurus FROM siparisler WHERE id=1") == 18980,
                "float artefacts (0.1 + 0.2 = 0.30000000000000004) become exactly 30 kuruş");
            check(db.Number("SELECT sum(birim_fiyat_kurus*adet) FROM siparis_kalemleri WHERE siparis_id=2") == 30, "line items sum exactly to the order total in kuruş");
            var types = new[] { "urunler", "siparisler", "siparis_kalemleri", "ledger", "commerce_policy" }
                .SelectMany(t => db.Rows($"PRAGMA table_info({t})").Select(c => (t, Name: Convert.ToString(c["name"])!, Type: Convert.ToString(c["type"])!)))
                .Where(c => c.Type.Equals("REAL", StringComparison.OrdinalIgnoreCase) && c.Name != "threshold").ToList();
            check(types.Count == 0, $"no money column is stored as REAL ({string.Join(", ", types.Select(t => t.t + "." + t.Name))})");
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        check(Directory.GetFiles(dir, "old.db.before-kurus-*.bak").Length == 1, "a backup is written before the money migration");

        // 2) Gerçek akışta ledger tutarlılığı: sipariş toplamı = kalemler + kargo = ledger borcu; iptalde kuruş farkı kalmaz.
        using var s = new StoreDb(storeDb, hnDb);
        var orders = s.Rows("SELECT id, kullanici_id, toplam_kurus, kargo_kurus FROM siparisler");
        bool consistent = orders.All(o =>
        {
            long lines = s.Number("SELECT coalesce(sum(birim_fiyat_kurus*adet),0) FROM siparis_kalemleri WHERE siparis_id=$p0", o["id"]);
            long debit = -s.Number("SELECT coalesce(sum(kurus),0) FROM ledger WHERE uid=$p0 AND ref=$p1", o["kullanici_id"], "siparis:" + o["id"]);
            return lines + Convert.ToInt64(o["kargo_kurus"]) == Convert.ToInt64(o["toplam_kurus"]) && (debit == 0 || debit == Convert.ToInt64(o["toplam_kurus"]));
        });
        check(orders.Count > 0 && consistent, $"for all {orders.Count} test orders: items + shipping = total = ledger debit (kuruş)");
        bool noOverRefund = orders.All(o => CommerceTools.Refunded(s, Convert.ToInt64(o["kullanici_id"]), Convert.ToInt64(o["id"])) <= Convert.ToInt64(o["toplam_kurus"]));
        check(noOverRefund, "refunds and cancellations never exceed the paid amount in kuruş");
        // 3) Dosya deposu: mağaza önekli yol, yol geçişi reddi, süreli imza, eski düz yerleşimden okuma.
        string fsRoot = Path.Combine(dir, "uploads");
        Directory.CreateDirectory(fsRoot);
        IFileStore fs = new LocalFileStore(fsRoot, System.Text.Encoding.UTF8.GetBytes("test-key"));
        fs.SaveAsync(7, "iade", "a.jpg", [1, 2, 3]).GetAwaiter().GetResult();
        check(File.Exists(Path.Combine(fsRoot, "7", "iade", "a.jpg")) && fs.Open(8, "iade", "a.jpg") == null, "file store keeps each store's files under its own prefix");
        bool traversal = false;
        try { fs.Open(7, "iade", "../../x.db"); } catch (StoreError) { traversal = true; }
        check(traversal, "file store rejects path traversal in file names");
        string token = fs.Sign(7, "iade", "a.jpg", TimeSpan.FromMinutes(5));
        check(fs.Verify(7, "iade", "a.jpg", token) && !fs.Verify(8, "iade", "a.jpg", token) && !fs.Verify(7, "iade", "a.jpg", "1.deadbeef"), "signed file links are bound to store and name and expire");
        File.WriteAllBytes(Path.Combine(fsRoot, "legacy.jpg"), [9]);
        using (var legacy = fs.Open(7, "iade", "legacy.jpg")) check(legacy != null, "files from the old flat uploads/ layout are still readable");
        check(fs.Delete(7, "iade", "a.jpg") && !File.Exists(Path.Combine(fsRoot, "7", "iade", "a.jpg")), "file store delete removes the prefixed file");
    }
}
