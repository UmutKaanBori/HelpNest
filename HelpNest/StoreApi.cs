using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;

namespace HelpNestApp;
public static class StoreApi
{
    public static void Map(WebApplication app,string root,string helpnest,Func<HttpRequest,long?> ownerStore,IProductAnalyzer? analyzer=null)
    {
        var file=Environment.GetEnvironmentVariable("MANAV_DB")??Path.Combine(root,"manav_v2.db");
        var uploads=Path.Combine(Path.GetDirectoryName(file)!,"uploads"); Directory.CreateDirectory(uploads);
        StoreDb Open()=>new(file,helpnest);
        using(var db=Open()) { db.Initialize(); var legacyStore=CommerceTools.Store(db); if(legacyStore>0) db.Execute("UPDATE siparisler SET store_id=$p0 WHERE store_id=0",legacyStore); }
        var vision=new VisionService(root); app.Lifetime.ApplicationStopped.Register(vision.Dispose);
        var sessions=new ConcurrentDictionary<string,(long Id,DateTime Expiry)>();
        long User(HttpRequest req)
        {
            var token=req.Headers.Authorization.ToString();
            if(!token.StartsWith("Bearer ")||!sessions.TryGetValue(token[7..],out var session)||session.Expiry<DateTime.UtcNow) throw new StoreError(401,"Oturum açın.");
            return session.Id;
        }
        object Session(StoreDb db,long uid)
        {
            var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); sessions[token]=(uid,DateTime.UtcNow.AddHours(8));
            var user=db.Rows("SELECT id,ad,email,rol,adres FROM kullanicilar WHERE id=$p0",uid).Single(); user["token"]=token; return user;
        }
        long RequireStore(StoreDb db) { var id=CommerceTools.Store(db); if(id==0) throw new StoreError(400,"Önce mağaza widget bağlantısını yapılandırın."); return id; }
        void OwnTicket(StoreDb db,long uid,string ticket,long store)
        {
            if(db.Number("SELECT count(*) FROM customer_tickets WHERE ticket=$p0 AND uid=$p1 AND store_id=$p2",ticket,uid,store)!=1) throw new StoreError(404,"Destek oturumu bulunamadı.");
        }
        string Start(StoreDb db,long uid,long store)
        {
            var ticket=Guid.NewGuid().ToString("N");
            db.Execute("INSERT INTO hn.tickets(id,store_id,customer_name,created_at,updated_at) SELECT $p0,$p1,ad,datetime('now'),datetime('now') FROM kullanicilar WHERE id=$p2",ticket,store,uid);
            db.Execute("INSERT INTO customer_tickets VALUES($p0,$p1,$p2)",ticket,uid,store); return ticket;
        }
        void Message(StoreDb db,string ticket,string sender,string message) => db.Execute("INSERT INTO hn.ticket_messages(ticket_id,sender,message,created_at) VALUES($p0,$p1,$p2,datetime('now'))",ticket,sender,message);
        object Chat(StoreDb db,string ticket,string suggestedTool="")=>new {ticketId=ticket,suggestedTool,state=db.Text("SELECT state FROM hn.tickets WHERE id=$p0",ticket),messages=db.Rows("SELECT sender,message FROM hn.ticket_messages WHERE ticket_id=$p0 ORDER BY id",ticket)};
        app.MapGet("/saglik",()=>Results.Ok(new {durum="hazir",backend=".NET",visionReady=File.Exists(Path.Combine(root,"model","best.onnx"))}));
        app.MapGet("/urunler",()=> { using var db=Open(); return Results.Ok(db.Rows("SELECT * FROM urunler")); });
        app.MapPost("/kayit",(JsonElement b)=>
        {
            string name=CommerceTools.S(b,"ad"),login=CommerceTools.S(b,"username"),password=CommerceTools.S(b,"sifre"); if(login=="") login=CommerceTools.S(b,"email"); login=login.ToLowerInvariant();
            if(name.Length<2||name.Length>100||login.Length<3||login.Length>200||password.Length<6||password.Length>200) throw new StoreError(400,"Ad, kullanıcı adı ve en az 6 karakterli şifre girin.");
            using var db=Open(); db.Begin();
            if(db.Number("SELECT count(*) FROM kullanicilar WHERE email=$p0",login)>0) throw new StoreError(409,"Kullanıcı adı kayıtlı.");
            long uid=db.Number("INSERT INTO kullanicilar(ad,email,sifre) VALUES($p0,$p1,$p2); SELECT last_insert_rowid()",name,login,StoreDb.Hash(password));
            // Explicit demo seed; never infer deposits from a balance read.
            db.Execute("INSERT INTO ledger VALUES($p0,'demo',100000)",uid); db.Commit(); return Results.Ok(Session(db,uid));
        });
        app.MapPost("/giris",(JsonElement b)=> { using var db=Open(); var rows=db.Rows("SELECT id,sifre FROM kullanicilar WHERE email=$p0",CommerceTools.S(b,"email").ToLowerInvariant()); if(rows.Count!=1||!StoreDb.Verify(CommerceTools.S(b,"sifre"),(string)rows[0]["sifre"]!)) throw new StoreError(401,"Kullanıcı adı veya şifre hatalı."); return Results.Ok(Session(db,Convert.ToInt64(rows[0]["id"]))); });
        app.MapGet("/me",(HttpRequest req)=> { long uid=User(req); using var db=Open(); return Results.Ok(db.Rows("SELECT id,ad,email,rol,adres FROM kullanicilar WHERE id=$p0",uid).Single()); });
        app.MapPost("/cikis",(HttpRequest req)=> {sessions.TryRemove(req.Headers.Authorization.ToString().Replace("Bearer ",""),out _); return Results.Ok(new {ok=true});});
        app.MapGet("/cuzdan",(HttpRequest req)=> {long uid=User(req); using var db=Open(); return Results.Ok(new {kurus=CommerceTools.Balance(db,uid)});});
        app.MapGet("/siparisler/{uid:long}",(long uid,HttpRequest req)=> {if(uid!=User(req)) throw new StoreError(403,"Erişim reddedildi."); using var db=Open(); return Results.Ok(CommerceTools.Orders(db,uid));});
        app.MapGet("/iadelerim/{uid:long}",(long uid,HttpRequest req)=> {if(uid!=User(req)) throw new StoreError(403,"Erişim reddedildi."); using var db=Open(); return Results.Ok(CommerceTools.Returns(db,uid));});
        app.MapPost("/siparis",(JsonElement b,HttpRequest req)=> {long uid=User(req); using var db=Open(); return Results.Ok(CommerceTools.Execute(db,uid,"create_order",b,req.Headers["Idempotency-Key"].ToString()));});
        app.MapGet("/magaza/widget-durum",()=>
        {
            using var db=Open(); long store=CommerceTools.Store(db); if(store==0) return Results.Ok(new {connected=false});
            var row=db.Rows("SELECT store_name,widget_key FROM hn.stores WHERE id=$p0",store).Single();
            return Results.Ok(new {connected=true,config=new {storeId=store,storeName=row["store_name"],faqs=db.Rows("SELECT id,question,answer FROM hn.store_faqs WHERE store_id=$p0",store)}});
        });
        // Binding is owner-authenticated, not writable by arbitrary customers with a public key.
        app.MapPost("/api/store/bind-commerce",(HttpRequest req)=> {var store=ownerStore(req)??throw new StoreError(401,"Mağaza sahibi oturumu gerekli."); using var db=Open(); db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_api_key',(SELECT widget_key FROM hn.stores WHERE id=$p0)) ON CONFLICT(anahtar) DO UPDATE SET deger=excluded.deger",store); return Results.Ok(new {ok=true});});
        app.MapPost("/magaza/widget-bagla",()=>Results.Json(new {detail="Mağaza bağlantısını HelpNest yönetim panelinden yapın."},statusCode:403));
        app.MapDelete("/magaza/widget-bagla",()=>Results.StatusCode(403));
        app.MapPost("/magaza/widget/start",(HttpRequest req)=> {var uid=User(req); using var db=Open(); db.Begin(); var ticket=Start(db,uid,RequireStore(db)); Message(db,ticket,"HelpNest AI","Sipariş, iade, adres ve hesap işlemleri için aşağıdaki işlem menüsünü kullanabilirsiniz."); db.Commit(); return Results.Ok(new {ticketId=ticket,state="AI"});});
        app.MapPost("/magaza/widget/chat",(JsonElement b,HttpRequest req)=>
        {
            var uid=User(req); using var db=Open(); long store=RequireStore(db); string ticket=CommerceTools.S(b,"ticketId"); OwnTicket(db,uid,ticket,store);
            string message=CommerceTools.S(b,"message"); string suggestedTool="";
            if(message.Length>4000) throw new StoreError(400,"Mesaj çok uzun.");
            if(message!="" && db.Text("SELECT state FROM hn.tickets WHERE id=$p0",ticket) is "COZULDU" or "KAPATILDI") throw new StoreError(409,"Görüşme kapalı. Yeni görüşme başlatın.");
            if(message!="")
            {
                Message(db,ticket,"Müşteri",message);
                if(db.Text("SELECT state FROM hn.tickets WHERE id=$p0",ticket)=="TEMSILCI") return Results.Ok(Chat(db,ticket,suggestedTool));
                var lower=message.ToLower(new System.Globalization.CultureInfo("tr-TR"));
                suggestedTool = lower.Contains("iade") && (lower.Contains("vazgeç")||lower.Contains("iptal")) ? "cancel_return"
                    : lower.Contains("iade") ? "create_return" : lower.Contains("sipariş") && lower.Contains("iptal") ? "cancel_order"
                    : lower.Contains("sipariş") && (lower.Contains("ver")||lower.Contains("oluştur")) ? "create_order"
                    : lower.Contains("sipariş") ? "orders" : lower.Contains("adres") ? "change_address"
                    : lower.Contains("hesap")||lower.Contains("bakiye") ? "account" : "";
                if(lower.Contains("bakiye")) Message(db,ticket,"HelpNest AI",$"Bakiyeniz: {CommerceTools.Balance(db,uid)/100m:0.00} TL. Hesap menüsünden adresinizi görebilirsiniz.");
                else if(lower.Contains("sipariş")||lower.Contains("iade")||lower.Contains("adres")) Message(db,ticket,"HelpNest AI","İşlem menüsünden ilgili aracı seçin. Sipariş için sepetinizi kullanın; iade için sipariş kalemini, açıklamayı ve görseli seçin. Para hareketleri yalnızca açık işlem onayınızla yapılır.");
                else
                {
                    var policies=db.Rows("SELECT policy_key,title,policy_text FROM hn.store_policies WHERE store_id=$p0",store).Select(p=>new PolicyInput((string)p["policy_key"]!,(string)p["title"]!,(string)p["policy_text"]!)).ToList();
                    var model=PolicyMlEngine.Load(store,Environment.GetEnvironmentVariable("HELPNEST_MODELS_DIR")??Path.Combine(root,"helpnest_models"));
                    var prediction=PolicyMlEngine.Predict(model,message);
                    Message(db,ticket,"HelpNest AI",prediction.Answer);
                    if(prediction.Escalate) db.Execute("UPDATE hn.tickets SET state='TEMSILCI',escalation_reason=$p0,updated_at=datetime('now') WHERE id=$p1",prediction.Reason,ticket);
                }
            }
            long faq=CommerceTools.N(b,"faqId"); if(faq>0) {var answer=db.Text("SELECT answer FROM hn.store_faqs WHERE id=$p0 AND store_id=$p1",faq,store); if(answer!="") Message(db,ticket,"HelpNest AI",answer);}
            if(b.TryGetProperty("requestAgent",out var agent)&&agent.ValueKind==JsonValueKind.True) db.Execute("UPDATE hn.tickets SET state='TEMSILCI',escalation_reason='Müşteri isteği',updated_at=datetime('now') WHERE id=$p0",ticket);
            if(b.TryGetProperty("resolved",out var solved)&&solved.ValueKind==JsonValueKind.True) db.Execute("UPDATE hn.tickets SET state='COZULDU',updated_at=datetime('now') WHERE id=$p0",ticket);
            var rating=CommerceTools.N(b,"rating"); if(rating>=1&&rating<=5) db.Execute("UPDATE hn.tickets SET rating=$p0 WHERE id=$p1",rating,ticket);
            return Results.Ok(Chat(db,ticket,suggestedTool));
        });
        app.MapGet("/magaza/widget/tools",(HttpRequest req)=> {User(req); return Results.Ok(ToolCatalog.Definitions());});
        app.MapPost("/magaza/widget/tools/{name}",(string name,JsonElement b,HttpRequest req)=>
        {
            var uid=User(req); using var db=Open();
            string ticket=CommerceTools.S(b,"ticketId"); if(ticket!="") OwnTicket(db,uid,ticket,RequireStore(db));
            var result=CommerceTools.Execute(db,uid,name,b,req.Headers["Idempotency-Key"].ToString());
            if(ticket!=""&&name is not ("account" or "orders" or "returns" or "quote_order")) { var resultJson=JsonSerializer.SerializeToElement(result); Message(db,ticket,"HelpNest AI",CommerceTools.S(resultJson,"message")); }
            return Results.Ok(result);
        });
        app.MapPost("/iade",async (HttpRequest req)=>
        {
            var uid=User(req); var form=await req.ReadFormAsync();
            if(!long.TryParse(form["kalem_id"],out var line)) throw new StoreError(400,"Sipariş kalemi gerekli.");
            string description=form["aciklama"].ToString().Trim(),ticket=form["ticketId"].ToString();
            if(description.Length<5||description.Length>2000) throw new StoreError(400,"İade açıklaması 5–2000 karakter olmalıdır.");
            var photo=form.Files.GetFile("foto")??throw new StoreError(400,"Ürün görseli gerekli.");
            if(photo.Length>8*1024*1024) throw new StoreError(400,"Görsel en fazla 8 MB olabilir.");
            using var db=Open(); var store=RequireStore(db);
            var rows=db.Rows("SELECT k.*,s.tarih,s.durum,u.sinif_anahtari FROM siparis_kalemleri k JOIN siparisler s ON s.id=k.siparis_id JOIN urunler u ON u.id=k.urun_id WHERE k.id=$p0 AND s.kullanici_id=$p1 AND s.store_id=$p2",line,uid,store);
            if(rows.Count!=1) throw new StoreError(404,"Sipariş kalemi bulunamadı.");
            using var memory=new MemoryStream(); await photo.CopyToAsync(memory); var bytes=memory.ToArray(); var analysis=(analyzer??vision).Classify(bytes);
            string filename=Guid.NewGuid().ToString("N")+".jpg";
            // Re-encode image to remove metadata and reject non-image payloads.
            using(var image=VisionService.Decode(bytes)) await SixLabors.ImageSharp.ImageExtensions.SaveAsJpegAsync(image,Path.Combine(uploads,filename));
            try
            {
                db.Begin();
                if(db.Text("SELECT durum FROM siparisler WHERE id=$p0",rows[0]["siparis_id"])=="IPTAL") throw new StoreError(409,"İptal edilen sipariş için iade açılamaz.");
                if(db.Number("SELECT count(*) FROM iadeler WHERE kalem_id=$p0 AND karar!='VAZGECILDI'",line)>0) throw new StoreError(409,"Bu ürün için iade zaten mevcut.");
                if(db.Number("SELECT count(*) FROM ledger WHERE uid=$p0 AND ref=$p1",uid,"iade:"+line)>0) throw new StoreError(409,"Bu ürünün tutarı zaten iade edildi.");
                var policy=CommerceTools.Policy(db,store);
                bool inWindow=db.Number("SELECT count(*) FROM siparisler WHERE id=$p0 AND julianday('now')-julianday(tarih) BETWEEN 0 AND $p1",rows[0]["siparis_id"],policy.ReturnDays)==1;
                bool paid=db.Number("SELECT count(*) FROM ledger WHERE uid=$p0 AND ref=$p1 AND kurus<0",uid,"siparis:"+rows[0]["siparis_id"])==1;
                var expected=Convert.ToString(rows[0]["sinif_anahtari"]);
                bool approved=policy.ReturnsEnabled&&inWindow&&paid&&!string.IsNullOrEmpty(expected)&&analysis.Label=="rotten"+expected&&analysis.Confidence>=policy.Threshold;
                if(ticket!="") OwnTicket(db,uid,ticket,store); else ticket=Start(db,uid,store);
                var decision=approved?"ONAYLANDI":"INCELEMEDE";
                long amount=db.Number("SELECT round(birim_fiyat*100)*adet FROM siparis_kalemleri WHERE id=$p0",line);
                string reason=approved?$"İadeniz onaylandı; {amount/100m:0.00} TL bakiyenize aktarıldı.":"Görsel, açıklama ve politika kontrolü temsilci incelemesine aktarıldı.";
                db.Execute("INSERT INTO iadeler(kalem_id,foto_yolu,ai_tahmin,guven,karar,aciklama,tarih,musteri_aciklama,ticket_id,policy_snapshot) VALUES($p0,$p1,$p2,$p3,$p4,$p5,datetime('now'),$p6,$p7,$p8)",line,filename,analysis.Label,analysis.Confidence,decision,reason,description,ticket,JsonSerializer.Serialize(new {policy,inWindow,paid}));
                if(approved) db.Execute("INSERT INTO ledger VALUES($p0,$p1,$p2)",uid,"iade:"+line,amount);
                else db.Execute("UPDATE hn.tickets SET state='TEMSILCI',escalation_reason='İade görsel incelemesi',updated_at=datetime('now') WHERE id=$p0",ticket);
                Message(db,ticket,"Müşteri",description); Message(db,ticket,"HelpNest AI",reason+$" Analiz: {analysis.Label}; güven: %{analysis.Confidence*100:0.0}."); db.Commit();
                return Results.Ok(new {karar=decision,aciklama=reason,tahmin=analysis.Label,guven=analysis.Confidence,ticketId=ticket,kurus=CommerceTools.Balance(db,uid)});
            }
            catch { File.Delete(Path.Combine(uploads,filename)); throw; }
        }).DisableAntiforgery();
        app.MapGet("/iade-foto/{filename}",(string filename,HttpRequest req)=>
        {
            var uid=User(req); using var db=Open();
            if(Path.GetFileName(filename)!=filename||db.Number("SELECT count(*) FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.foto_yolu=$p0 AND s.kullanici_id=$p1",filename,uid)==0) throw new StoreError(404,"Görsel bulunamadı.");
            return Results.File(Path.Combine(uploads,filename),"image/jpeg");
        });
        app.MapGet("/api/commerce/returns",(HttpRequest req)=> {long store=ownerStore(req)??throw new StoreError(401,"Yetkili oturumu gerekli."); using var db=Open(); return Results.Ok(db.Rows("SELECT i.*,u.ad musteri FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id JOIN kullanicilar u ON u.id=s.kullanici_id WHERE s.store_id=$p0 ORDER BY i.id DESC",store));});
        app.MapGet("/api/commerce/returns/{id:long}/photo",(long id,HttpRequest req)=> {long store=ownerStore(req)??throw new StoreError(401,"Yetkili oturumu gerekli."); using var db=Open(); var name=db.Text("SELECT foto_yolu FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.id=$p0 AND s.store_id=$p1",id,store); if(name==""||Path.GetFileName(name)!=name) throw new StoreError(404,"Görsel bulunamadı."); return Results.File(Path.Combine(uploads,name),"image/jpeg");});
        app.MapPost("/api/commerce/returns/{id:long}/review",(long id,JsonElement b,HttpRequest req)=>
        {
            long store=ownerStore(req)??throw new StoreError(401,"Yetkili oturumu gerekli."); string decision=CommerceTools.S(b,"decision"); if(decision is not ("ONAYLANDI" or "REDDEDILDI")) throw new StoreError(400,"Geçersiz karar.");
            using var db=Open(); db.Begin(); var rows=db.Rows("SELECT i.*,s.kullanici_id,s.durum,s.id sid,round(k.birim_fiyat*100)*k.adet amount FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE i.id=$p0 AND s.store_id=$p1",id,store);
            if(rows.Count!=1||!Equals(rows[0]["karar"],"INCELEMEDE")||Equals(rows[0]["durum"],"IPTAL")) throw new StoreError(409,"İade incelemeye uygun değil.");
            var row=rows[0]; if(decision=="ONAYLANDI") { if(db.Number("SELECT count(*) FROM ledger WHERE uid=$p0 AND ref=$p1 AND kurus<0",row["kullanici_id"],"siparis:"+row["sid"])!=1) throw new StoreError(409,"Ödeme kaydı bulunamadı."); db.Execute("INSERT INTO ledger VALUES($p0,$p1,$p2)",row["kullanici_id"],"iade:"+row["kalem_id"],row["amount"]); }
            db.Execute("UPDATE iadeler SET karar=$p0,aciklama='Temsilci tarafından incelendi.' WHERE id=$p1",decision,id); Message(db,(string)row["ticket_id"]!,"Müşteri Temsilcisi",decision=="ONAYLANDI"?$"İade onaylandı; {Convert.ToInt64(row["amount"])/100m:0.00} TL bakiyenize aktarıldı.":"İade talebi reddedildi."); db.Commit(); return Results.Ok(new {ok=true});
        });
        app.MapGet("/api/commerce/policy",(HttpRequest req)=> {var store=ownerStore(req)??throw new StoreError(401,"Yetkili oturumu gerekli."); using var db=Open(); return Results.Ok(CommerceTools.Policy(db,store));});
        app.MapPut("/api/commerce/policy",(CommercePolicy p,HttpRequest req)=> {var store=ownerStore(req)??throw new StoreError(401,"Yetkili oturumu gerekli."); if(p.ReturnDays<0||p.ReturnDays>365||!double.IsFinite(p.Threshold)||p.Threshold<0.5||p.Threshold>1||p.FreeShipping<0||p.Shipping<0||p.FreeShipping>100000000||p.Shipping>1000000) throw new StoreError(400,"Politika değerleri geçersiz."); using var db=Open(); db.Execute("INSERT INTO commerce_policy VALUES($p0,$p1,$p2,$p3,$p4,$p5) ON CONFLICT(store_id) DO UPDATE SET return_days=excluded.return_days,threshold=excluded.threshold,free_shipping=excluded.free_shipping,shipping=excluded.shipping,returns_enabled=excluded.returns_enabled",store,p.ReturnDays,p.Threshold,p.FreeShipping,p.Shipping,p.ReturnsEnabled?1:0); return Results.Ok(p);});
    }
}






