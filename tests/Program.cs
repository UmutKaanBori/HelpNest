using Microsoft.AspNetCore.Builder; using Microsoft.AspNetCore.Hosting; using Microsoft.AspNetCore.Http; using Microsoft.Extensions.Logging;
using HelpNestApp;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

if(args.Contains("--smoke")){ await SmokeTests.Run(); return; }
SQLitePCL.Batteries_V2.Init();
var root=Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(),".test-runs",Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var hn=Path.Combine(root,"helpnest.db");var store=Path.Combine(root,"store.db");
Environment.SetEnvironmentVariable("MANAV_DB",store);
using(var db=new StoreDb(store,hn))
{
    db.Execute("""
    CREATE TABLE hn.stores(id INTEGER PRIMARY KEY,widget_key TEXT,store_name TEXT);
    INSERT INTO hn.stores VALUES(1,'test-key','Test mağaza');
    CREATE TABLE hn.tickets(id TEXT PRIMARY KEY,store_id INTEGER,customer_name TEXT,state TEXT DEFAULT 'AI',escalation_reason TEXT,rating INTEGER,created_at TEXT,updated_at TEXT);
    CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY,ticket_id TEXT,sender TEXT,message TEXT,created_at TEXT);
    CREATE TABLE hn.store_faqs(id INTEGER,store_id INTEGER,question TEXT,answer TEXT);
    CREATE TABLE hn.store_policies(store_id INTEGER,policy_key TEXT,title TEXT,policy_text TEXT);
    """);
}
var builder=WebApplication.CreateBuilder();builder.WebHost.UseUrls("http://127.0.0.1:18891");builder.Logging.ClearProviders();
var app=builder.Build();
app.Use(async (ctx,next)=> {try{await next(ctx);}catch(StoreError e){ctx.Response.StatusCode=e.Status;await ctx.Response.WriteAsJsonAsync(new {detail=e.Message});}});
var analyzer=new TestAnalyzer();
StoreApi.Map(app,Directory.GetCurrentDirectory(),hn,req=>req.Headers.Authorization=="Bearer owner"?1L:null,analyzer);
using(var db=new StoreDb(store,hn)) db.Execute("INSERT INTO magaza_ayarlari VALUES('widget_api_key','test-key')");
await app.StartAsync();
using var client=new HttpClient { BaseAddress=new Uri("http://127.0.0.1:18891") };
int assertions=0;
void Check(bool value,string label){if(!value)throw new Exception("FAILED: "+label); assertions++;Console.WriteLine("PASS "+label);}
async Task<JsonElement> Send(string path,object? body=null,string? token=null,string? key=null,int expected=200,string method="POST")
{
    using var request=new HttpRequestMessage(new HttpMethod(method),path);
    if(token!=null)request.Headers.Authorization=new("Bearer",token);
    if(key!=null)request.Headers.Add("Idempotency-Key",key);
    if(body!=null)request.Content=JsonContent.Create(body);
    using var response=await client.SendAsync(request);var text=await response.Content.ReadAsStringAsync();
    if((int)response.StatusCode!=expected)throw new Exception($"{path}: expected {expected}, got {(int)response.StatusCode}: {text}");
    return string.IsNullOrWhiteSpace(text)?JsonSerializer.SerializeToElement(new{}):JsonSerializer.Deserialize<JsonElement>(text);
}
async Task<JsonElement> Tool(string name,object body,string token,string? key=null,int expected=200)=>await Send("/magaza/widget/tools/"+name,body,token,key??Guid.NewGuid().ToString(),expected);
async Task<long> Balance(string token)=>(await Send("/cuzdan",token:token,method:"GET")).GetProperty("kurus").GetInt64();
byte[] Photo(){using var im=new Image<Rgb24>(64,64);using var m=new MemoryStream();im.SaveAsJpeg(m);return m.ToArray();}
async Task<JsonElement> Return(long line,string token,int expected=200)
{
    using var form=new MultipartFormDataContent();form.Add(new StringContent(line.ToString()),"kalem_id");form.Add(new StringContent("Ürün bozulmuş ve hasarlı geldi."),"aciklama");form.Add(new ByteArrayContent(Photo()),"foto","photo.jpg");
    using var req=new HttpRequestMessage(HttpMethod.Post,"/iade"){Content=form};req.Headers.Authorization=new("Bearer",token);
    using var response=await client.SendAsync(req);var text=await response.Content.ReadAsStringAsync();
    Check((int)response.StatusCode==expected,$"return status {expected}: {text}");return JsonSerializer.Deserialize<JsonElement>(text);
}
try
{
    await Send("/magaza/widget/tools/account",new{},expected:401);Check(true,"anonymous tools denied");
    var user=await Send("/kayit",new{ad="Test Customer",username="customer",sifre="password123"});string token=user.GetProperty("token").GetString()!;long uid=user.GetProperty("id").GetInt64();
    var other=await Send("/kayit",new{ad="Other Customer",username="other",sifre="password123"});string stranger=other.GetProperty("token").GetString()!;
    await Send("/siparisler/"+uid,token:stranger,method:"GET",expected:403);Check(true,"cross-user orders denied");
    await Tool("change_address",new{address="Test Mahallesi Sokak 12 İstanbul"},token);
    object[] items=[new{urun_id=1,adet=2}];
    var quote=await Tool("quote_order",new{kalemler=items},token);long total=quote.GetProperty("total").GetInt64();
    Check(quote.GetProperty("remaining").GetInt64()==41000&&quote.GetProperty("suggestions").GetArrayLength()==3,"shipping gap and completion recommendations");
    await Tool("create_order",new{kalemler=items,confirmed=true,expectedTotal=1},token,expected:409);Check(await Balance(token)==100000,"stale quote cannot debit");
    var orderBody=new{kalemler=items,confirmed=true,expectedTotal=total};string key=Guid.NewGuid().ToString();
    var created=await Tool("create_order",orderBody,token,key);long sid=created.GetProperty("siparis_id").GetInt64();
    var replay=await Tool("create_order",orderBody,token,key);Check(replay.GetProperty("siparis_id").GetInt64()==sid&&await Balance(token)==100000-total,"checkout replay debits exactly once");
    await Tool("create_order",new{kalemler=items,confirmed=true,expectedTotal=total+1},token,key,409);Check(true,"idempotency payload mismatch rejected");
    await Tool("cancel_order",new{orderId=sid},stranger,expected:404);Check(true,"cross-user cancellation denied");
    long line;using(var db=new StoreDb(store,hn))line=db.Number("SELECT id FROM siparis_kalemleri WHERE siparis_id=$p0",sid);
    await Return(line,stranger,404);
    analyzer.Confidence=0.99;var approved=await Return(line,token);Check(approved.GetProperty("karar").GetString()=="ONAYLANDI","high-confidence matching damaged product auto-approved");
    Check(await Balance(token)==100000-total+9000,"auto return credits item amount");
    using(var db=new StoreDb(store,hn))Check(db.Text("SELECT state FROM hn.tickets WHERE id=$p0",approved.GetProperty("ticketId").GetString())=="AI","auto approval never escalates to agent");
    await Return(line,token,409);
    await Tool("cancel_order",new{orderId=sid},token);Check(await Balance(token)==100000,"cancel after partial refund only credits remainder");
    await Tool("cancel_order",new{orderId=sid},token,expected:409);Check(await Balance(token)==100000,"repeat cancellation cannot double-credit");
    var second=await Tool("create_order",orderBody,token);long sid2=second.GetProperty("siparis_id").GetInt64();using(var db=new StoreDb(store,hn))line=db.Number("SELECT id FROM siparis_kalemleri WHERE siparis_id=$p0",sid2);
    analyzer.Confidence=0.2;var pending=await Return(line,token);Check(pending.GetProperty("karar").GetString()=="INCELEMEDE"&&await Balance(token)==100000-total,"low confidence preserves balance and queues review");
    long rid;using(var db=new StoreDb(store,hn)){rid=db.Number("SELECT id FROM iadeler WHERE kalem_id=$p0",line);Check(db.Text("SELECT state FROM hn.tickets WHERE id=$p0",pending.GetProperty("ticketId").GetString())=="TEMSILCI","review includes agent ticket");}
    await Tool("cancel_return",new{returnId=rid},stranger,expected:409);
    await Tool("cancel_return",new{returnId=rid},token);await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},"owner",expected:409);Check(true,"withdrawn return cannot be approved");
    await Return(line,token);using(var db=new StoreDb(store,hn))rid=db.Number("SELECT max(id) FROM iadeler WHERE kalem_id=$p0",line);
    await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},stranger,expected:401);
    await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},"owner");
    await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},"owner",expected:409);
    Check(await Balance(token)==100000-total+9000,"agent approval credits exactly once");
    using(var db=new StoreDb(store,hn))db.Execute("UPDATE siparisler SET durum='KARGODA' WHERE id=$p0",sid2);
    await Tool("change_address",new{orderId=sid2,address="Başka Mahallesi Sokak 34 Ankara"},token,expected:409);
    await Tool("cancel_order",new{orderId=sid2},token,expected:409);Check(true,"shipped orders block cancellation and address edits");
    var huge=new{kalemler=new[]{new{urun_id=1,adet=1000}}};var hugeQuote=await Tool("quote_order",huge,token);
    await Tool("create_order",new{kalemler=huge.kalemler,confirmed=true,expectedTotal=hugeQuote.GetProperty("total").GetInt64()},token,expected:400);Check(true,"insufficient funds rejected");
    var parallelKey=Guid.NewGuid().ToString();var parallel=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Tool("create_order",orderBody,token,parallelKey)));
    Check(parallel.Select(x=>x.GetProperty("siparis_id").GetInt64()).Distinct().Count()==1,"concurrent retries create one order");
    var currentBalance=await Balance(token);Check(currentBalance>=0,"balance remains nonnegative");
    using(var vision=new VisionService(Directory.GetCurrentDirectory())){var actual=vision.Classify(Photo());Check(double.IsFinite(actual.Confidence)&&actual.Confidence>=0&&actual.Confidence<=1,"real ONNX model executes in C#");}
        using(var vision=new VisionService(Directory.GetCurrentDirectory()))
    {
        try { vision.Face(Convert.ToBase64String(Photo())); throw new Exception("Blank image accepted as face"); }
        catch(StoreError error) { Check(error.Status==400,"real YuNet executes and rejects images without faces"); }
    }
    using(var recognition=new Microsoft.ML.OnnxRuntime.InferenceSession(Path.Combine(Directory.GetCurrentDirectory(),"model","face_recognition_sface_2021dec.onnx"),new Microsoft.ML.OnnxRuntime.SessionOptions {LogSeverityLevel=Microsoft.ML.OnnxRuntime.OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR}))
    {
        var input=new Microsoft.ML.OnnxRuntime.Tensors.DenseTensor<float>(new[]{1,3,112,112});
        using var output=recognition.Run(new[]{Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor(recognition.InputMetadata.Keys.First(),input)});
        Check(output.First().AsEnumerable<float>().Count()==128,"SFace model executes in C# and emits 128-dimensional embeddings");
    }
    var chatTicket=await Send("/magaza/widget/start",new{},token);
    var chat=await Send("/magaza/widget/chat",new{ticketId=chatTicket.GetProperty("ticketId").GetString(),message="Sipariş vermek istiyorum"},token);
    Check(chat.GetProperty("suggestedTool").GetString()=="create_order","Turkish order intent selects commerce tool");
    await Send("/magaza/widget/chat",new{ticketId=chatTicket.GetProperty("ticketId").GetString()},stranger,expected:404);
    Check(true,"cross-customer conversation access denied");
    Console.WriteLine($"SUCCESS: {assertions} assertions. Isolated data: {root}");
}
finally {await app.StopAsync();await app.DisposeAsync();}
sealed class TestAnalyzer : IProductAnalyzer
{
    public double Confidence {get;set;}=0.99;
    public (string Label,double Confidence) Classify(byte[] bytes)=>("rottentomato",Confidence);
}




