using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace HelpNestApp;

// All monetary values in the ledger and tool results are integer kuruş.
public sealed class StoreDb : IDisposable
{
    public SqliteConnection Connection { get; }
    public SqliteTransaction? Transaction { get; private set; }
    /// <summary>"hn" olarak eklenen helpnest veritabanı dosyası (SchemaOnce anahtarı için).</summary>
    public string HelpnestFile { get; }
    // Bağlantı havuzu açık: her istekte dosya yeniden açılmaz. Havuzdan gelen bağlantıda busy_timeout ve
    // "hn" eki zaten durur; yalnızca yeni (ya da başka bir helpnest dosyasına bağlı) bağlantıda kurulur.
    // Şema ve geçişler (Initialize) burada değil, açılışta StoreApi.Map içinde bir kez çalışır.
    public StoreDb(string file, string helpnest)
    {
        HelpnestFile = helpnest;
        Connection = new(new SqliteConnectionStringBuilder { DataSource = file, Pooling = true }.ToString());
        Connection.Open();
        var attached = Scalar("SELECT file FROM pragma_database_list WHERE name='hn'") as string;
        if (attached != null && SamePath(attached, helpnest)) return;
        if (attached != null) Execute("DETACH DATABASE hn");
        else Execute("PRAGMA busy_timeout=10000");
        Execute("ATTACH DATABASE $p0 AS hn", helpnest);
    }
    static bool SamePath(string attached, string helpnest)
    {
        try
        {
            return string.Equals(Path.GetFullPath(attached), Path.GetFullPath(helpnest),
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch { return false; }
    }
    public void Begin() => Transaction = Connection.BeginTransaction(deferred: false);
    public void Commit() { Transaction!.Commit(); Transaction.Dispose(); Transaction = null; }
    public SqliteCommand Command(string sql, params object?[] values)
    {
        var c = Connection.CreateCommand(); c.Transaction = Transaction; c.CommandText = sql;
        for (int i=0;i<values.Length;i++) c.Parameters.AddWithValue("$p"+i, values[i] ?? DBNull.Value);
        return c;
    }
    public int Execute(string sql, params object?[] values) { using var c=Command(sql,values); return c.ExecuteNonQuery(); }
    public object? Scalar(string sql, params object?[] values) { using var c=Command(sql,values); return c.ExecuteScalar(); }
    public long Number(string sql, params object?[] values) => Convert.ToInt64(Scalar(sql,values));
    public string Text(string sql, params object?[] values) => Convert.ToString(Scalar(sql,values)) ?? "";
    public List<Dictionary<string,object?>> Rows(string sql, params object?[] values)
    {
        using var c=Command(sql,values); using var r=c.ExecuteReader(); var list=new List<Dictionary<string,object?>>();
        while(r.Read()) { var row=new Dictionary<string,object?>(); for(int i=0;i<r.FieldCount;i++) row[r.GetName(i)]=r.IsDBNull(i)?null:r.GetValue(i); list.Add(row); } return list;
    }
    public void Dispose() { Transaction?.Dispose(); Connection.Dispose(); }
    /// <summary>
    /// Mağaza şeması ve geçişleri. Uygulamada yalnızca açılışta (StoreApi.Map) bir kez çağrılır; istek yollarında çağırmayın.
    /// </summary>
    public void Initialize()
    {
        Execute("""
        CREATE TABLE IF NOT EXISTS kullanicilar(id INTEGER PRIMARY KEY,ad TEXT NOT NULL,email TEXT NOT NULL UNIQUE,sifre TEXT NOT NULL,rol TEXT NOT NULL DEFAULT 'musteri');
        CREATE TABLE IF NOT EXISTS urunler(id INTEGER PRIMARY KEY,ad TEXT NOT NULL,emoji TEXT NOT NULL,kategori TEXT NOT NULL,fiyat_kurus INTEGER NOT NULL,para_birimi TEXT NOT NULL DEFAULT 'TRY',sinif_anahtari TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS siparisler(id INTEGER PRIMARY KEY,kullanici_id INTEGER NOT NULL,toplam_kurus INTEGER NOT NULL,para_birimi TEXT NOT NULL DEFAULT 'TRY',tarih TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS siparis_kalemleri(id INTEGER PRIMARY KEY,siparis_id INTEGER NOT NULL,urun_id INTEGER NOT NULL,adet INTEGER NOT NULL,birim_fiyat_kurus INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS iadeler(id INTEGER PRIMARY KEY,kalem_id INTEGER NOT NULL,foto_yolu TEXT NOT NULL,ai_tahmin TEXT NOT NULL,guven REAL NOT NULL,karar TEXT NOT NULL,aciklama TEXT,tarih TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS magaza_ayarlari(anahtar TEXT PRIMARY KEY,deger TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS ledger(uid INTEGER NOT NULL,ref TEXT NOT NULL,kurus INTEGER NOT NULL,PRIMARY KEY(uid,ref));
        CREATE TABLE IF NOT EXISTS checkout(uid INTEGER,key TEXT,payload TEXT,sid INTEGER,PRIMARY KEY(uid,key));
        CREATE TABLE IF NOT EXISTS tool_requests(uid INTEGER,key TEXT,payload TEXT,result TEXT,PRIMARY KEY(uid,key));
        CREATE TABLE IF NOT EXISTS customer_tickets(ticket TEXT PRIMARY KEY,uid INTEGER NOT NULL,store_id INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS commerce_policy(store_id INTEGER PRIMARY KEY,return_days INTEGER NOT NULL DEFAULT 2,threshold REAL NOT NULL DEFAULT 0.8,free_shipping INTEGER NOT NULL DEFAULT 25000,shipping INTEGER NOT NULL DEFAULT 4990,returns_enabled INTEGER NOT NULL DEFAULT 1);
        """);
        MigrateMoneyToKurus();
        AddColumn("kullanicilar","adres","TEXT NOT NULL DEFAULT ''");
        AddColumn("urunler","stok","INTEGER NOT NULL DEFAULT 100");
        AddColumn("siparisler","durum","TEXT NOT NULL DEFAULT 'HAZIRLANIYOR'");
        AddColumn("siparisler","adres","TEXT NOT NULL DEFAULT ''");
        AddColumn("siparisler","store_id","INTEGER NOT NULL DEFAULT 0");
        AddColumn("siparisler","kargo_kurus","INTEGER NOT NULL DEFAULT 0");
        AddColumn("siparisler","hazir_tarihi","TEXT NOT NULL DEFAULT ''");
        AddColumn("siparisler","teslim_tarihi","TEXT NOT NULL DEFAULT ''");
        AddColumn("iadeler","musteri_aciklama","TEXT NOT NULL DEFAULT ''");
        AddColumn("iadeler","ticket_id","TEXT NOT NULL DEFAULT ''");
        AddColumn("iadeler","policy_snapshot","TEXT NOT NULL DEFAULT ''");
        AddColumn("iadeler","ml_detail","TEXT NOT NULL DEFAULT ''");
        // Sipariş geçmişi, iade ve içgörü sorguları bu sütunlarla süzer/birleştirir; demo geçmişi büyüdükçe tam tarama yavaşlar.
        Execute("""
        CREATE INDEX IF NOT EXISTS idx_siparisler_kullanici ON siparisler(kullanici_id, store_id, id);
        CREATE INDEX IF NOT EXISTS idx_siparisler_store_tarih ON siparisler(store_id, tarih);
        CREATE INDEX IF NOT EXISTS idx_siparis_kalemleri_siparis ON siparis_kalemleri(siparis_id);
        CREATE INDEX IF NOT EXISTS idx_iadeler_kalem ON iadeler(kalem_id);
        CREATE INDEX IF NOT EXISTS idx_iadeler_ticket ON iadeler(ticket_id);
        """);
        string[] names=["Domates","Havuç","Salatalık","Patates","Portakal","Elma","Muz"];
        string[] labels=["tomato","carrot","cucumber","potato","orange","apple","banana"];
        string[] emojis=["🍅","🥕","🥒","🥔","🍊","🍎","🍌"];
        string[] categories=["Sebze","Sebze","Sebze","Sebze","Meyve","Meyve","Meyve"];
        // 14.12.2026 İstanbul hal aralıkları ve perakende ilanları temel alınan demo kg fiyatları.
        long[] prices=[6995,3490,8990,4490,3995,5990,7990]; // kuruş
        if(Number("SELECT count(*) FROM urunler")==0)
            for(int i=0;i<names.Length;i++) Execute("INSERT INTO urunler(ad,emoji,kategori,fiyat_kurus,sinif_anahtari) VALUES($p0,$p1,$p2,$p3,$p4)",names[i],emojis[i],categories[i],prices[i],labels[i]);
        // Eski demo fiyatlarını yalnızca birebir eşleşiyorsa yükselt; elle düzenlenen fiyatlara dokunma.
        long[] oldPrices=[4500,2500,3000,2000,3000,3500,6000];
        for(int i=0;i<labels.Length;i++) Execute("UPDATE urunler SET fiyat_kurus=$p0 WHERE sinif_anahtari=$p1 AND fiyat_kurus=$p2",prices[i],labels[i],oldPrices[i]);
        // Older databases used one placeholder icon and a single category for every product.
        for(int i=0;i<labels.Length;i++) Execute("UPDATE urunler SET emoji=$p0,kategori=$p1 WHERE sinif_anahtari=$p2 AND emoji='🥬' AND kategori='Manav'",emojis[i],categories[i],labels[i]);
    }
    /// <summary>
    /// Tek seferlik geçiş (Prompt 09): REAL TL alanları → INTEGER kuruş. Yuvarlama: round(x*100). Eski sütun yeni sütun doldurulduktan
    /// sonra silinir; böylece hiçbir para alanı ondalıklı sayı olarak kalmaz. Tekrar çalıştırılabilir.
    /// </summary>
    void MigrateMoneyToKurus()
    {
        bool backedUp=false;
        foreach(var (table,oldCol,newCol) in new[]{("urunler","fiyat","fiyat_kurus"),("siparisler","toplam","toplam_kurus"),("siparis_kalemleri","birim_fiyat","birim_fiyat_kurus")})
        {
            var cols=Rows($"PRAGMA table_info({table})").Select(x=>Convert.ToString(x["name"])).ToHashSet();
            if(!cols.Contains(oldCol)) continue;
            // Geçişten önce yedek: <veritabanı>.before-kurus-<zaman>.bak (VACUUM INTO tutarlı bir kopya üretir).
            if(!backedUp && Rows("PRAGMA database_list").FirstOrDefault(r=>Equals(r["name"],"main"))?["file"] is string file && file.Length>0)
            {
                Execute($"VACUUM INTO '{(file+".before-kurus-"+DateTime.UtcNow.ToString("yyyyMMddHHmmss")+".bak").Replace("'","''")}'");
                backedUp=true;
            }
            if(!cols.Contains(newCol)) Execute($"ALTER TABLE {table} ADD COLUMN {newCol} INTEGER NOT NULL DEFAULT 0");
            Execute($"UPDATE {table} SET {newCol}=CAST(round({oldCol}*100) AS INTEGER)");
            Execute($"ALTER TABLE {table} DROP COLUMN {oldCol}");
        }
        AddColumn("urunler","para_birimi","TEXT NOT NULL DEFAULT 'TRY'");
        AddColumn("siparisler","para_birimi","TEXT NOT NULL DEFAULT 'TRY'");
    }
    void AddColumn(string table,string column,string type)
    {
        if(!Rows($"PRAGMA table_info({table})").Any(x=>Equals(x["name"],column))) Execute($"ALTER TABLE {table} ADD COLUMN {column} {type}");
    }
}
public sealed class StoreError(int status,string message) : Exception(message) { public int Status {get;}=status; }
public record CartItem(int urun_id,int adet);
public record CommercePolicy(int ReturnDays,double Threshold,long FreeShipping,long Shipping,bool ReturnsEnabled);
public sealed class CommerceTools
{
    public static readonly string[] Names=["account","orders","returns","quote_order","create_order","cancel_order","change_address","create_return","cancel_return"];
    public static string S(JsonElement b,string key) => b.TryGetProperty(key,out var x)&&x.ValueKind==JsonValueKind.String?x.GetString()!.Trim():"";
    public static long N(JsonElement b,string key) => b.TryGetProperty(key,out var x)&&x.ValueKind==JsonValueKind.Number&&x.TryGetInt64(out var n)?n:0;
    public static long Store(StoreDb db)
    {
        // Yerel vitrinin mağazası, başka bir sahibin son güncellediği bağlantıdan seçilemez.
        return db.Number("SELECT id FROM hn.stores WHERE widget_key=(SELECT deger FROM magaza_ayarlari WHERE anahtar='widget_api_key')");
    }
    public static CommercePolicy Policy(StoreDb db,long store)
    {
        db.Execute("INSERT OR IGNORE INTO commerce_policy(store_id) VALUES($p0)",store);
        var r=db.Rows("SELECT * FROM commerce_policy WHERE store_id=$p0",store)[0];
        return new(Convert.ToInt32(r["return_days"]),Convert.ToDouble(r["threshold"]),Convert.ToInt64(r["free_shipping"]),Convert.ToInt64(r["shipping"]),Convert.ToInt64(r["returns_enabled"])==1);
    }
    // Siparişe yapılan tüm iadeler: kalem iadesi, yönetim panelinden para iadesi ve iptal iadesi.
public static long Refunded(StoreDb db,long uid,long sid) =>
    db.Number("SELECT coalesce(sum(l.kurus),0) FROM ledger l JOIN siparis_kalemleri k ON l.ref='iade:'||k.id WHERE l.uid=$p0 AND k.siparis_id=$p1",uid,sid)
    + db.Number("SELECT coalesce(sum(kurus),0) FROM ledger WHERE uid=$p0 AND (ref LIKE $p1 OR ref=$p2)",uid,"yonetim-iade:"+sid+":%","iptal:"+sid);
public static long Balance(StoreDb db,long uid) => db.Number("SELECT coalesce(sum(kurus),0) FROM ledger WHERE uid=$p0",uid);
    public static void RefreshOrderStatuses(StoreDb db) => db.Execute(
        "UPDATE siparisler SET durum='HAZIR',hazir_tarihi=datetime(tarih,'+5 seconds') WHERE durum='HAZIRLANIYOR' AND tarih<=datetime('now','-5 seconds')");
    public static object Orders(StoreDb db,long uid)
    {
        RefreshOrderStatuses(db);
        var orders=db.Rows("SELECT * FROM siparisler WHERE kullanici_id=$p0 ORDER BY id DESC",uid);
        foreach(var order in orders) order["kalemler"]=db.Rows("SELECT k.*,u.ad urun_ad,u.emoji,(SELECT karar FROM iadeler WHERE kalem_id=k.id ORDER BY id DESC LIMIT 1) iade_durumu FROM siparis_kalemleri k JOIN urunler u ON u.id=k.urun_id WHERE siparis_id=$p0",order["id"]);
        return orders;
    }
    public static object Returns(StoreDb db,long uid) => db.Rows("SELECT i.*,u.ad urun_ad,i.foto_yolu foto_adi FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE s.kullanici_id=$p0 ORDER BY i.id DESC",uid);
    public static (List<CartItem> Items,long Subtotal,long Shipping,object[] Suggestions) Quote(StoreDb db,JsonElement b,CommercePolicy p)
    {
        var items=b.TryGetProperty("kalemler",out var a)?JsonSerializer.Deserialize<List<CartItem>>(a.GetRawText()):null;
        if(items==null||items.Count==0||items.Count>100||items.Any(x=>x.adet<1||x.adet>1000)||items.Select(x=>x.urun_id).Distinct().Count()!=items.Count) throw new StoreError(400,"Geçerli ürün ve adet seçin.");
        long subtotal=0;
        foreach(var item in items) { var price=db.Number("SELECT fiyat_kurus FROM urunler WHERE id=$p0",item.urun_id); if(price<=0) throw new StoreError(400,"Ürün bulunamadı."); subtotal=checked(subtotal+price*item.adet); }
        long remaining=Math.Max(0,p.FreeShipping-subtotal);
        var suggestions=remaining==0?[]:db.Rows("SELECT id,ad,fiyat_kurus kurus FROM urunler WHERE fiyat_kurus>0 ORDER BY fiyat_kurus").Select(r=>new {urun_id=r["id"],ad=r["ad"],adet=(long)Math.Ceiling((decimal)remaining/Convert.ToInt64(r["kurus"])),ek_tutar_kurus=(long)Math.Ceiling((decimal)remaining/Convert.ToInt64(r["kurus"]))*Convert.ToInt64(r["kurus"])}).Where(x=>x.adet<=1000).OrderBy(x=>x.ek_tutar_kurus).Take(3).Cast<object>().ToArray();
        return(items,subtotal,remaining>0?p.Shipping:0,suggestions);
    }
    /// <summary>Kuruş → "1.234,50" (Turkish money format for customer-facing messages).</summary>
    public static string Tl(long kurus)=>(kurus/100m).ToString("N2",System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
    public static object Execute(StoreDb db,long uid,string name,JsonElement b,string key)
    {
        if(!Names.Contains(name)) throw new StoreError(400,"Bilinmeyen araç.");
        db.Begin();
        RefreshOrderStatuses(db);
        var store=Store(db); if(store==0 && name is not ("account" or "orders" or "returns" or "change_address")) throw new StoreError(400,"Mağaza bağlantısı yapılandırılmalı."); var policy=Policy(db,store);
        bool read=name is "account" or "orders" or "returns" or "quote_order";
        var payload=name+":"+b.GetRawText();
        if(!read)
        {
            if(key.Length<8||key.Length>128) throw new StoreError(400,"Geçerli Idempotency-Key gerekli.");
            var old=db.Rows("SELECT * FROM tool_requests WHERE uid=$p0 AND key=$p1",uid,key);
            if(old.Count>0) { if((string)old[0]["payload"]! != payload) throw new StoreError(409,"İşlem anahtarı başka bir istekte kullanılmış."); return JsonSerializer.Deserialize<JsonElement>((string)old[0]["result"]!); }
        }
        object result;
        if(name=="account") result=new { account=db.Rows("SELECT id,ad,email,adres FROM kullanicilar WHERE id=$p0",uid).Single(),kurus=Balance(db,uid)};
        else if(name=="orders") result=Orders(db,uid);
        else if(name=="returns") result=Returns(db,uid);
        else if(name is "quote_order" or "create_order")
        {
            var q=Quote(db,b,policy); var total=q.Subtotal+q.Shipping;
            if(name=="quote_order") result=new {subtotal=q.Subtotal,shipping=q.Shipping,total,remaining=Math.Max(0,policy.FreeShipping-q.Subtotal),suggestions=q.Suggestions};
            else
            {
                if(!b.TryGetProperty("confirmed",out var confirmed)||confirmed.ValueKind!=JsonValueKind.True||N(b,"expectedTotal")!=total) throw new StoreError(409,"Güncel toplamı kontrol edip siparişi onaylayın.");
                if(Balance(db,uid)<total) throw new StoreError(400,$"Yetersiz bakiye. Gerekli: {CommerceTools.Tl(total)} TL; bakiye: {CommerceTools.Tl(Balance(db,uid))} TL.");
                var address=db.Text("SELECT adres FROM kullanicilar WHERE id=$p0",uid);
                if(address.Length<10) throw new StoreError(400,"Önce teslimat adresinizi kaydedin (en az 10 karakter).");
                var sid=db.Number("INSERT INTO siparisler(kullanici_id,toplam_kurus,tarih,adres,store_id,kargo_kurus) VALUES($p0,$p1,datetime('now'),$p2,$p3,$p4); SELECT last_insert_rowid()",uid,total,address,store,q.Shipping);
                foreach(var item in q.Items) db.Execute("INSERT INTO siparis_kalemleri(siparis_id,urun_id,adet,birim_fiyat_kurus) SELECT $p0,id,$p1,fiyat_kurus FROM urunler WHERE id=$p2",sid,item.adet,item.urun_id);
                db.Execute("INSERT INTO ledger VALUES($p0,$p1,$p2)",uid,"siparis:"+sid,-total);
                result=new {siparis_id=sid,kurus=Balance(db,uid),message=$"Sipariş #{sid} oluşturuldu; {CommerceTools.Tl(total)} TL bakiyenizden düşüldü."};
            }
        }
        else if(name=="cancel_order")
        {
            long sid=N(b,"orderId");
            var rows=db.Rows("SELECT * FROM siparisler WHERE id=$p0 AND kullanici_id=$p1 AND store_id=$p2",sid,uid,store);
            if(rows.Count==0) throw new StoreError(404,"Sipariş bulunamadı.");
            if(!Equals(rows[0]["durum"],"HAZIRLANIYOR")) throw new StoreError(409,"Yalnızca hazırlanan sipariş iptal edilebilir.");
            long paid=-db.Number("SELECT kurus FROM ledger WHERE uid=$p0 AND ref=$p1",uid,"siparis:"+sid);
            if(paid<=0) throw new StoreError(409,"Ödeme kaydı bulunamadı; temsilciyle görüşün.");
            long refunded=Refunded(db,uid,sid);
            db.Execute("UPDATE siparisler SET durum='IPTAL' WHERE id=$p0",sid);
            db.Execute("UPDATE iadeler SET karar='VAZGECILDI' WHERE karar='INCELEMEDE' AND kalem_id IN (SELECT id FROM siparis_kalemleri WHERE siparis_id=$p0)",sid);
            db.Execute("INSERT INTO ledger VALUES($p0,$p1,$p2)",uid,"iptal:"+sid,Math.Max(0,paid-refunded));
            result=new {message=$"Sipariş iptal edildi; {CommerceTools.Tl(paid-refunded)} TL bakiyeye aktarıldı.",kurus=Balance(db,uid)};
        }
        else if(name=="change_address")
        {
            string address=S(b,"address"); long sid=N(b,"orderId");
            if(address.Length<10||address.Length>1000) throw new StoreError(400,"Adres 10–1000 karakter olmalıdır.");
            if(sid>0 && db.Execute("UPDATE siparisler SET adres=$p0 WHERE id=$p1 AND kullanici_id=$p2 AND store_id=$p3 AND durum='HAZIRLANIYOR'",address,sid,uid,store)!=1) throw new StoreError(409,"Sipariş adresi yalnızca hazırlık aşamasında değiştirilebilir.");
            db.Execute("UPDATE kullanicilar SET adres=$p0 WHERE id=$p1",address,uid);
            result=new {message="Teslimat adresi güncellendi."};
        }
        else if(name=="cancel_return")
        {
            if(db.Execute("UPDATE iadeler SET karar='VAZGECILDI' WHERE id=$p0 AND karar='INCELEMEDE' AND kalem_id IN (SELECT k.id FROM siparis_kalemleri k JOIN siparisler s ON s.id=k.siparis_id WHERE s.kullanici_id=$p1 AND s.store_id=$p2)",N(b,"returnId"),uid,store)!=1) throw new StoreError(409,"Yalnızca bekleyen iade talebinden vazgeçilebilir; tamamlanan bakiye iadesi iptal edilemez.");
            result=new {message="İade talebinden vazgeçildi."};
        }
        else throw new StoreError(400,"İade için görsel yükleme uç noktasını kullanın.");
        if(!read) db.Execute("INSERT INTO tool_requests VALUES($p0,$p1,$p2,$p3)",uid,key,payload,JsonSerializer.Serialize(result));
        db.Commit(); return result;
    }
}



