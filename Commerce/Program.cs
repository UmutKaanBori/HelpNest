using Microsoft.Data.Sqlite;
using System.Text.Json;

SQLitePCL.Batteries_V2.Init();
var app = WebApplication.CreateBuilder(args).Build();
var secret = Environment.GetEnvironmentVariable("MANAV_SERVICE_KEY") ?? throw new Exception("Servis anahtarı gerekli");
var file = Environment.GetEnvironmentVariable("MANAV_DB") ?? throw new Exception("Veritabanı yolu gerekli");
app.MapPost("/islem/{action}", (string action, JsonElement body, HttpRequest req) => {
    if (req.Headers["X-Service-Key"] != secret) return Results.Unauthorized();
    using var db = new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file}.ToString());
    db.Open();
    using var tx = db.BeginTransaction(deferred:false);
    SqliteCommand Cmd(string sql, params object[] args) {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        for(int i=0;i<args.Length;i++) cmd.Parameters.AddWithValue("$p"+i,args[i]);
        return cmd;
    }
    long Num(string sql, params object[] args) => Convert.ToInt64(Cmd(sql,args).ExecuteScalar());
    string Str(string key) => body.GetProperty(key).GetString()!;
    int Id(string key) => body.GetProperty(key).GetInt32();
    int uid=Id("uid");
    if(Num("SELECT count(*) FROM kullanicilar WHERE id=$p0",uid)!=1) return Results.NotFound();
    Cmd("CREATE TABLE IF NOT EXISTS ledger(uid INTEGER NOT NULL, ref TEXT NOT NULL, kurus INTEGER NOT NULL, PRIMARY KEY(uid,ref)); CREATE TABLE IF NOT EXISTS checkout(uid INTEGER, key TEXT, payload TEXT, sid INTEGER, PRIMARY KEY(uid,key))").ExecuteNonQuery();
    void Entry(string reference,long cents) => Cmd("INSERT INTO ledger VALUES($p0,$p1,$p2)",uid,reference,cents).ExecuteNonQuery();
    Cmd("INSERT OR IGNORE INTO ledger VALUES($p0,'demo',100000)",uid).ExecuteNonQuery();
    long Balance() => Num("SELECT SUM(kurus) FROM ledger WHERE uid=$p0",uid);
    IResult Done(object result) {tx.Commit(); return Results.Ok(result);}
    if(action=="balance") return Done(new {kurus=Balance()});
    if(action=="order") {
        var key=Str("key");
        var items=body.GetProperty("kalemler");
        var payload=items.GetRawText();
        var previous=Num("SELECT sid FROM checkout WHERE uid=$p0 AND key=$p1",uid,key);
        if(previous>0) return Num("SELECT count(*) FROM checkout WHERE uid=$p0 AND key=$p1 AND payload=$p2",uid,key,payload)==1 ? Done(new {siparis_id=previous}) : Results.Conflict();
        if(items.GetArrayLength()==0) return Results.BadRequest();
        var sid=Num("INSERT INTO siparisler(kullanici_id,toplam,tarih) VALUES($p0,0,datetime('now','localtime'));SELECT last_insert_rowid()",uid);
        long total=0;
        foreach(var item in items.EnumerateArray()){
            int product=item.GetProperty("urun_id").GetInt32(), qty=item.GetProperty("adet").GetInt32();
            long price=Num("SELECT round(fiyat*100) FROM urunler WHERE id=$p0",product);
            if(price<=0 || qty<1 || qty>1000) return Results.BadRequest();
            total=checked(total+price*qty);
            Cmd("INSERT INTO siparis_kalemleri(siparis_id,urun_id,adet,birim_fiyat) VALUES($p0,$p1,$p2,$p3/100.0)",sid,product,qty,price).ExecuteNonQuery();
        }
        if(total>Balance()) return Results.BadRequest(new {detail="Demo bakiye yetersiz."});
        Entry("siparis:"+sid,-total);
        Cmd("UPDATE siparisler SET toplam=$p0/100.0 WHERE id=$p1; INSERT INTO checkout VALUES($p2,$p3,$p4,$p1)",total,sid,uid,key,payload).ExecuteNonQuery();
        return Done(new {siparis_id=sid});
    }
    int line=Id("line");
    long amount=Num("SELECT round(k.birim_fiyat*100)*k.adet FROM siparis_kalemleri k JOIN siparisler s ON s.id=k.siparis_id WHERE k.id=$p0 AND s.kullanici_id=$p1",line,uid);
    if(amount<=0) return Results.NotFound();
    string decision,reason;
    if(action=="review"){
        decision=Str("decision");
        if(decision!="ONAYLANDI" && decision!="REDDEDILDI") return Results.BadRequest();
        reason="Yetkili tarafından incelendi.";
        if(Cmd("UPDATE iadeler SET karar=$p0,aciklama=$p1 WHERE kalem_id=$p2 AND karar='INCELEMEDE'",decision,reason,line).ExecuteNonQuery()!=1) return Results.Conflict();
    } else if(action=="refund"){
        if(Num("SELECT count(*) FROM iadeler WHERE kalem_id=$p0",line)>0) return Results.Conflict();
        var label=Str("label"); var expected=Str("expected"); var confidence=body.GetProperty("confidence").GetDouble();
        (decision,reason)=expected=="" || confidence<0.8 ? ("INCELEMEDE","Yetkili incelemesi gerekiyor.") :
            label=="rotten"+expected ? ("ONAYLANDI","Ürün hasarlı tespit edildi.") :
            ("REDDEDILDI",label=="fresh"+expected ? "Ürün sağlam görünüyor." : "Ürün siparişle uyuşmuyor.");
        Cmd("INSERT INTO iadeler(kalem_id,foto_yolu,ai_tahmin,guven,karar,aciklama,tarih) VALUES($p0,$p1,$p2,$p3,$p4,$p5,datetime('now','localtime'))",line,Str("photo"),label,confidence,decision,reason).ExecuteNonQuery();
    } else return Results.NotFound();
    if(decision=="ONAYLANDI") Entry("iade:"+line,amount);
    return Done(new {karar=decision,aciklama=reason});
});
app.Run();
