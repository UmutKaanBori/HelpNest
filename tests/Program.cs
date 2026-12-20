using Microsoft.AspNetCore.Builder; using Microsoft.AspNetCore.Hosting; using Microsoft.AspNetCore.Http; using Microsoft.Extensions.Logging; using Microsoft.Extensions.DependencyInjection;
using HelpNestApp;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

if(args.Contains("--smoke")){ await SmokeTests.Run(); return; }
if(args.Contains("--pilot")){ Environment.ExitCode = await PilotTests.Run(Directory.GetCurrentDirectory(), args); return; }
if(args.Contains("--isolation")){ Environment.ExitCode = await IsolationTests.Run(); return; }
if(args.Contains("--site-eval")){ Environment.ExitCode = SiteEval.Run(Directory.GetCurrentDirectory()); return; }
if(args.Contains("--product-eval")){ Environment.ExitCode = ProductEval.Run(Directory.GetCurrentDirectory()); return; }
if(args.Contains("--rephrase-eval")){ Environment.ExitCode = RephraseEval.Run(Directory.GetCurrentDirectory()); return; }
if(args.Contains("--chatfix")){ SQLitePCL.Batteries_V2.Init(); int bad=0, ok=0; await ChatFixTests.Run(Directory.GetCurrentDirectory(), (v,l)=>{ if(v){ok++; Console.WriteLine("PASS "+l);} else {bad++; Console.WriteLine("FAIL "+l);} }); Console.WriteLine($"{(bad==0?"SUCCESS":"FAILED")}: {ok} passed, {bad} failed"); Environment.ExitCode = bad==0?0:1; return; }
if(args.Contains("--chatcart")){ SQLitePCL.Batteries_V2.Init(); int bad=0, ok=0; await ChatCartTests.Run(Directory.GetCurrentDirectory(), (v,l)=>{ if(v){ok++; Console.WriteLine("PASS "+l);} else {bad++; Console.WriteLine("FAIL "+l);} }); Console.WriteLine($"{(bad==0?"SUCCESS":"FAILED")}: {ok} passed, {bad} failed"); Environment.ExitCode = bad==0?0:1; return; }
if(args.Contains("--wooreturns")){ SQLitePCL.Batteries_V2.Init(); int bad=0, ok=0; await WooReturnsTests.Run(Directory.GetCurrentDirectory(), (v,l)=>{ if(v){ok++; Console.WriteLine("PASS "+l);} else {bad++; Console.WriteLine("FAIL "+l);} }); Console.WriteLine($"{(bad==0?"SUCCESS":"FAILED")}: {ok} passed, {bad} failed"); Environment.ExitCode = bad==0?0:1; return; }
SQLitePCL.Batteries_V2.Init();
Environment.SetEnvironmentVariable("HELPNEST_LLM_MODEL", "");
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
    CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY,ticket_id TEXT,sender TEXT,message TEXT,category TEXT,confidence REAL,created_at TEXT);
    CREATE TABLE hn.store_faqs(id INTEGER,store_id INTEGER,question TEXT,answer TEXT);
    CREATE TABLE hn.store_policies(store_id INTEGER,policy_key TEXT,title TEXT,policy_text TEXT,updated_at TEXT,UNIQUE(store_id,policy_key));
    """);
}
var builder=WebApplication.CreateBuilder();builder.WebHost.UseUrls("http://127.0.0.1:18891");builder.Logging.ClearProviders();builder.Services.AddHttpClient();
var app=builder.Build();
app.Use(async (ctx,next)=> {try{await next(ctx);}catch(StoreError e){ctx.Response.StatusCode=e.Status;await ctx.Response.WriteAsJsonAsync(new {detail=e.Message});}});
app.MapPost("/api/chat", (JsonElement body) => body.GetProperty("stream").GetBoolean()
    ? Results.Text("{\"message\":{\"content\":\"Mer\"},\"done\":false}\n{\"message\":{\"content\":\"haba\"},\"done\":true}\n", "application/x-ndjson")
    : Results.Json(new { message = new { content = "", tool_calls = new[] { new { function = new { name = "route_message", arguments = new { action = "order", product = "Muz", quantity = 1 } } } } } }));
app.MapPost("/v1/chat/completions", (JsonElement body) =>
{
    if (body.GetProperty("model").GetString() is not ("helpnest" or "helpnest-test")) return Results.BadRequest();
    return body.GetProperty("stream").GetBoolean()
        ? Results.Text("data: {\"choices\":[{\"delta\":{\"content\":\"Mer\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"haba\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream")
        : Results.Json(new { choices = new[] { new { message = new { content = "{\"action\":\"order\",\"product\":\"Muz\",\"quantity\":1}" } } } });
});
var analyzer=new TestAnalyzer();
StoreApi.Map(app,Directory.GetCurrentDirectory(),hn,req=>req.Headers.Authorization=="Bearer owner"?1L:null,analyzer);
PanelApi.Map(app,Directory.GetCurrentDirectory(),()=>{var c=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={hn}");c.Open();return c;},req=>req.Headers.TryGetValue("X-Panel-Store",out var v)&&long.TryParse(v,out var s)?new PanelApi.Caller(s,99,"Test"):null);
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
    await Send("/api/store/connection?storeId=1", token:null, method:"GET", expected:401);
    await Send("/api/store/connection", new{storeId=1,connectorType="manav_local"}, expected:401);
    await Send("/api/store/connection/test?storeId=1", expected:401);
    Check(true,"mağaza bağlantı ayarları yalnızca mağaza sahibine açıktır");
    using (var fakeHttp = new HttpClient(new WooHandler()))
    {
        var woo = new WooCommerceConnector("http://127.0.0.1:8888", "ck_test:cs_test", fakeHttp);
        var catalog = JsonSerializer.SerializeToElement(await woo.SearchProductsAsync(1,"Muz"));
        Check(catalog.GetProperty("products")[0].GetProperty("fiyat_kurus").GetInt64()==6050,
            "WooCommerce ürün fiyatı kuruşa çevrilir");
        var stock = JsonSerializer.SerializeToElement(await woo.GetProductStockAsync(1,12));
        Check(stock.GetProperty("inStock").GetBoolean()&&stock.GetProperty("stok").GetInt64()==3,
            "WooCommerce stok durumu gerçek API yanıtından okunur");
        Check(WooHandler.SawSignedLocalRequest, "Yerel WooCommerce HTTP isteği OAuth imzasıyla gönderilir");
        var secureWoo = new WooCommerceConnector("https://store.example", "ck_test:cs_test", fakeHttp);
        await secureWoo.SearchProductsAsync(1, "Muz");
        Check(WooHandler.SawBasicHttpsRequest, "HTTPS WooCommerce isteği Basic kimlik doğrulamasıyla gönderilir");
        try { await woo.GetOrdersAsync(1,2); throw new Exception("Müşteri doğrulaması olmadan sipariş açıldı."); }
        catch (UnsupportedConnectorOperationException) { Check(true,"doğrulanmamış WooCommerce sipariş erişimi kapalı"); }
    }
    try { new WooCommerceConnector("http://example.com", "ck_test:cs_test"); throw new Exception("Uzak HTTP kabul edildi."); }
    catch (StoreError) { Check(true,"uzak WooCommerce anahtarları için HTTPS zorunlu"); }
    var wooSettings=await Send("/api/store/connection",new{connectorType="woocommerce",apiBaseUrl="http://127.0.0.1:8888",credentialRef="HELPNEST_WOO_TEST"},token:"owner");
    Check(wooSettings.GetProperty("allowedTools").GetArrayLength()==2,"WooCommerce bağlantısında yalnızca güvenli katalog araçları açık");
    Check(wooSettings.GetProperty("status").GetString()=="not_tested", "kaydedilen bağlantı test edilmeden doğrulandı gösterilmez");
    await Send("/api/store/connection",new{connectorType="woocommerce",apiBaseUrl="http://127.0.0.1:8888",credentialRef="HELPNEST_WOO_TEST",allowedTools=new[]{"cancel_order"}},token:"owner",expected:400);
    Check(true,"WooCommerce için doğrulanmamış parasal araç açılamaz");
    await Send("/api/store/connection",new{connectorType="manav_local"},token:"owner");
    await Send("/magaza/widget/tools/account",new{},expected:401);Check(true,"anonymous tools denied");
    var user=await Send("/kayit",new{ad="Test Customer",username="customer",sifre="password123"});string token=user.GetProperty("token").GetString()!;long uid=user.GetProperty("id").GetInt64();
    var other=await Send("/kayit",new{ad="Other Customer",username="other",sifre="password123"});string stranger=other.GetProperty("token").GetString()!;
    await Send("/siparisler/"+uid,token:stranger,method:"GET",expected:403);Check(true,"cross-user orders denied");
    await Send("/me/adres",new{address="kısa"},token,method:"PUT",expected:400);
    await Send("/me/adres",new{address="Test Mahallesi Sokak 12 İstanbul"},token,method:"PUT");
    Check((await Send("/me",token:token,method:"GET")).GetProperty("adres").GetString()=="Test Mahallesi Sokak 12 İstanbul","storefront can save the delivery address checkout requires");
    object[] items=[new{urun_id=1,adet=2}];
    var quote=await Tool("quote_order",new{kalemler=items},token);long total=quote.GetProperty("total").GetInt64();
    Check(quote.GetProperty("remaining").GetInt64()==11010&&quote.GetProperty("suggestions").GetArrayLength()>0,"shipping gap and completion recommendations");
    await Tool("create_order",new{kalemler=items,confirmed=true,expectedTotal=1},token,expected:409);Check(await Balance(token)==100000,"stale quote cannot debit");
    var orderBody=new{kalemler=items,confirmed=true,expectedTotal=total};string key=Guid.NewGuid().ToString();
    var created=await Tool("create_order",orderBody,token,key);long sid=created.GetProperty("siparis_id").GetInt64();
    await Send("/api/merchant/orders",token:stranger,method:"GET",expected:401);
    var adminOrders=await Send("/api/merchant/orders",token:"owner",method:"GET");
    Check(adminOrders.EnumerateArray().Any(o=>o.GetProperty("id").GetInt64()==sid &&
        o.GetProperty("kalemler").EnumerateArray().Any(k=>k.GetProperty("urun_ad").GetString()=="Domates") &&
        !string.IsNullOrWhiteSpace(o.GetProperty("tarih").GetString())),
        "merchant admin sees scoped order time and line items");
    var replay=await Tool("create_order",orderBody,token,key);Check(replay.GetProperty("siparis_id").GetInt64()==sid&&await Balance(token)==100000-total,"checkout replay debits exactly once");
    await Tool("create_order",new{kalemler=items,confirmed=true,expectedTotal=total+1},token,key,409);Check(true,"idempotency payload mismatch rejected");
    await Tool("cancel_order",new{orderId=sid},stranger,expected:404);Check(true,"cross-user cancellation denied");
    long line;using(var db=new StoreDb(store,hn))line=db.Number("SELECT id FROM siparis_kalemleri WHERE siparis_id=$p0",sid);
    await Return(line,stranger,404);
    analyzer.Label="rottenbanana";
    var wrongProduct=await Return(line,token,422);
    Check(wrongProduct.GetProperty("detail").GetString()!.Contains("Algılanan: çürük muz",StringComparison.OrdinalIgnoreCase),"wrong product image is rejected with detected class");
    using(var db=new StoreDb(store,hn)) Check(db.Number("SELECT count(*) FROM iadeler WHERE kalem_id=$p0",line)==0,"wrong product never creates return or refund");
    analyzer.Label="rottentomato";
    analyzer.Confidence=0.99;var approved=await Return(line,token);Check(approved.GetProperty("karar").GetString()=="ONAYLANDI","high-confidence matching damaged product auto-approved");
    Check(await Balance(token)==100000-total+13990,"auto return credits item amount");
    using(var db=new StoreDb(store,hn))Check(db.Text("SELECT state FROM hn.tickets WHERE id=$p0",approved.GetProperty("ticketId").GetString())=="AI","auto approval never escalates to agent");
    await Return(line,token,409);
    await Tool("cancel_order",new{orderId=sid},token);Check(await Balance(token)==100000,"cancel after partial refund only credits remainder");
    await Tool("cancel_order",new{orderId=sid},token,expected:409);Check(await Balance(token)==100000,"repeat cancellation cannot double-credit");
    var second=await Tool("create_order",orderBody,token);long sid2=second.GetProperty("siparis_id").GetInt64();using(var db=new StoreDb(store,hn))line=db.Number("SELECT id FROM siparis_kalemleri WHERE siparis_id=$p0",sid2);
    analyzer.Confidence=0.2;var pending=await Return(line,token);Check(pending.GetProperty("karar").GetString()=="INCELEMEDE"&&await Balance(token)==100000-total,"low confidence preserves balance and queues review");
    var failedChecks=pending.GetProperty("kontroller").EnumerateArray().Where(c=>!c.GetProperty("passed").GetBoolean()).Select(c=>c.GetProperty("key").GetString()).ToArray();
    Check(failedChecks.SequenceEqual(new[]{"confidence"}),"return response explains exactly which check failed");
    using(var db=new StoreDb(store,hn))Check(db.Text("SELECT escalation_reason FROM hn.tickets WHERE id=$p0",pending.GetProperty("ticketId").GetString()).StartsWith("Model güveni"),"agent queue reason names the failed check");
    var overview=await Send("/api/ml/overview",token:"owner",method:"GET");
    Check(overview.GetProperty("returns").GetArrayLength()==2&&overview.GetProperty("models").GetArrayLength()==2,"ML overview lists returns for calibration and model cards");
    await Send("/api/ml/overview",token:token,method:"GET",expected:401);Check(true,"ML overview is owner-only");
    using(var pre=new MultipartFormDataContent())
    {
        pre.Add(new ByteArrayContent(Photo()),"foto","photo.jpg");pre.Add(new StringContent(line.ToString()),"kalem_id");
        using var preReq=new HttpRequestMessage(HttpMethod.Post,"/iade/on-analiz"){Content=pre};preReq.Headers.Authorization=new("Bearer",token);
        using var preRes=await client.SendAsync(preReq);var preJson=JsonSerializer.Deserialize<JsonElement>(await preRes.Content.ReadAsStringAsync());
        Check(preRes.IsSuccessStatusCode&&!preJson.TryGetProperty("guven",out _)&&!preJson.TryGetProperty("confidence",out _),"photo pre-check never reveals the refund confidence");
    }
    long rid;using(var db=new StoreDb(store,hn)){rid=db.Number("SELECT id FROM iadeler WHERE kalem_id=$p0",line);Check(db.Text("SELECT state FROM hn.tickets WHERE id=$p0",pending.GetProperty("ticketId").GetString())=="TEMSILCI","review includes agent ticket");}
    await Tool("cancel_return",new{returnId=rid},stranger,expected:409);
    await Tool("cancel_return",new{returnId=rid},token);await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},"owner",expected:409);Check(true,"withdrawn return cannot be approved");
    await Return(line,token);using(var db=new StoreDb(store,hn))rid=db.Number("SELECT max(id) FROM iadeler WHERE kalem_id=$p0",line);
    await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},stranger,expected:401);
    await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},"owner");
    await Send($"/api/commerce/returns/{rid}/review",new{decision="ONAYLANDI"},"owner",expected:409);
    Check(await Balance(token)==100000-total+13990,"agent approval credits exactly once");
    using(var db=new StoreDb(store,hn))db.Execute("UPDATE siparisler SET durum='KARGODA' WHERE id=$p0",sid2);
    await Tool("change_address",new{orderId=sid2,address="Başka Mahallesi Sokak 34 Ankara"},token,expected:409);
    await Tool("cancel_order",new{orderId=sid2},token,expected:409);Check(true,"shipped orders block cancellation and address edits");
    var huge=new{kalemler=new[]{new{urun_id=1,adet=1000}}};var hugeQuote=await Tool("quote_order",huge,token);
    await Tool("create_order",new{kalemler=huge.kalemler,confirmed=true,expectedTotal=hugeQuote.GetProperty("total").GetInt64()},token,expected:400);Check(true,"insufficient funds rejected");
    var parallelKey=Guid.NewGuid().ToString();var parallel=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Tool("create_order",orderBody,token,parallelKey)));
    Check(parallel.Select(x=>x.GetProperty("siparis_id").GetInt64()).Distinct().Count()==1,"concurrent retries create one order");
    long preparedId=parallel[0].GetProperty("siparis_id").GetInt64();
    await Send($"/api/merchant/orders/{preparedId}/deliver",new{},"owner",expected:409);
    using(var db=new StoreDb(store,hn))db.Execute("UPDATE siparisler SET tarih=datetime('now','-6 seconds') WHERE id=$p0",preparedId);
    var preparedOrders=await Send("/api/merchant/orders",token:"owner",method:"GET");
    Check(preparedOrders.EnumerateArray().Any(o=>o.GetProperty("id").GetInt64()==preparedId && o.GetProperty("durum").GetString()=="HAZIR" && o.GetProperty("hazir_tarihi").GetString()!=""),"order becomes prepared five seconds after creation");
    await Send($"/api/merchant/orders/{preparedId}/deliver",new{},stranger,expected:401);
    await Send($"/api/merchant/orders/{preparedId}/deliver",new{},"owner");
    await Send($"/api/merchant/orders/{preparedId}/deliver",new{},"owner",expected:409);
    var deliveredOrders=await Send("/api/merchant/orders",token:"owner",method:"GET");
    Check(deliveredOrders.EnumerateArray().Any(o=>o.GetProperty("id").GetInt64()==preparedId && o.GetProperty("durum").GetString()=="TESLIM_EDILDI" && o.GetProperty("teslim_tarihi").GetString()!=""),"delivery needs one merchant approval and records its time");
    var currentBalance=await Balance(token);Check(currentBalance>=0,"balance remains nonnegative");
    var merchantOrder=await Tool("create_order",orderBody,token);
    long merchantId=merchantOrder.GetProperty("siparis_id").GetInt64();
    await Send($"/api/merchant/orders/{merchantId}/address",new{address="Yeni Mahalle No 8 Ankara"},stranger,expected:401);
    await Send($"/api/merchant/orders/{merchantId}/address",new{address="Yeni Mahalle No 8 Ankara"},"owner");
    using(var db=new StoreDb(store,hn))Check(db.Text("SELECT adres FROM siparisler WHERE id=$p0",merchantId)=="Yeni Mahalle No 8 Ankara","merchant representative can correct prepared order address");
    await Send($"/api/merchant/orders/{merchantId}/cancel",new{},stranger,expected:401);
    await Send($"/api/merchant/orders/{merchantId}/cancel",new{},"owner");
    Check(await Balance(token)==currentBalance,"merchant cancellation returns paid balance");
    string modelDir=Path.Combine(Directory.GetCurrentDirectory(),"model");
    bool HasModel(string file){bool ok=File.Exists(Path.Combine(modelDir,file));if(!ok)Console.WriteLine($"SKIP {file} bulunamadı; bu görsel model testi atlandı (CI'da model dosyası yoksa beklenir).");return ok;}
    if(HasModel("best.onnx")) using(var vision=new VisionService(Directory.GetCurrentDirectory())){var actual=vision.Classify(Photo());Check(double.IsFinite(actual.Confidence)&&actual.Confidence>=0&&actual.Confidence<=1,"real ONNX model executes in C#");}
    var chatTicket=await Send("/magaza/widget/start",new{},token);
    var chat=await Send("/magaza/widget/chat",new{ticketId=chatTicket.GetProperty("ticketId").GetString(),message="Sipariş vermek istiyorum"},token);
    Check(chat.GetProperty("conversation").GetProperty("missing").GetString()=="product"&&
        chat.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!.Contains("Hangi ürünü"),
        "generic order request asks for product without an action menu");
    await Send("/magaza/widget/chat",new{ticketId=chatTicket.GetProperty("ticketId").GetString()},stranger,expected:404);
    Check(true,"cross-customer conversation access denied");
    {
        // Canlı görüşme (SSE): panel aboneliği mesaj eklenince "changed" olayını görüşme kimliğiyle alır; yetkisiz istek reddedilir.
        string liveTicket=chatTicket.GetProperty("ticketId").GetString()!;
        using(var unauth=await client.GetAsync("/api/inbox/events")) Check(unauth.StatusCode==System.Net.HttpStatusCode.Unauthorized,"inbox event stream requires a panel session");
        using var sseReq=new HttpRequestMessage(HttpMethod.Get,"/api/inbox/events");sseReq.Headers.Add("X-Panel-Store","1");
        using var sseRes=await client.SendAsync(sseReq,HttpCompletionOption.ResponseHeadersRead);
        Check(sseRes.Content.Headers.ContentType?.MediaType=="text/event-stream","inbox event stream is served as text/event-stream");
        using var sseReader=new StreamReader(await sseRes.Content.ReadAsStreamAsync());
        async Task<string> NextEvent(TimeSpan max){using var cts=new CancellationTokenSource(max);string ev="",data="";
            while(true){var line=await sseReader.ReadLineAsync(cts.Token)??"";if(line.StartsWith("event:"))ev=line[6..].Trim();else if(line.StartsWith("data:"))data=line[5..].Trim();else if(line==""&&ev!="")return ev+"|"+data;}}
        Check((await NextEvent(TimeSpan.FromSeconds(5))).StartsWith("ready"),"inbox event stream opens with a ready event");
        var sw=System.Diagnostics.Stopwatch.StartNew();
        _=Send("/magaza/widget/chat",new{ticketId=liveTicket,message="Merhaba"},token);
        var got=await NextEvent(TimeSpan.FromSeconds(5));
        Check(got=="changed|"+liveTicket,$"a customer message reaches the agent panel as a live event ({got}, {sw.ElapsedMilliseconds} ms)");
        Check(TicketEvents.Subscribers>=1,"the open stream is registered as a subscriber");
    }
    {
        // Olay merkezi: widget aboneliği yalnızca kendi görüşmesini, panel aboneliği mağazanın tümünü alır; başka mağaza hiçbir şey almaz.
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task<List<string>> Take(IAsyncEnumerable<System.Net.ServerSentEvents.SseItem<string>> s,int n){var l=new List<string>();await foreach(var e in s.WithCancellation(cts.Token)){l.Add(e.EventType+":"+e.Data);if(l.Count==n)break;}return l;}
        var widgetTask=Take(TicketEvents.Stream(77,"t-a",cts.Token),2);
        var panelTask=Take(TicketEvents.Stream(77,null,cts.Token),3);
        var otherTask=Take(TicketEvents.Stream(78,null,cts.Token,TimeSpan.FromMilliseconds(100)),2);
        await Task.Delay(100);
        TicketEvents.Publish(77,"t-b");await Task.Delay(50);TicketEvents.Publish(77,"t-a");
        var w=await widgetTask;var pnl=await panelTask;var o=await otherTask;
        Check(w.SequenceEqual(new[]{"ready:","changed:t-a"}),"widget stream receives only its own conversation ("+string.Join(",",w)+")");
        Check(pnl.SequenceEqual(new[]{"ready:","changed:t-b","changed:t-a"}),"panel stream receives every conversation of its store ("+string.Join(",",pnl)+")");
        Check(o.SequenceEqual(new[]{"ready:","ping:"}),"another store's stream gets no events, only a heartbeat ("+string.Join(",",o)+")");
    }
    using(var db=new StoreDb(store,hn)) db.Execute("UPDATE kullanicilar SET adres='' WHERE id=$p0",uid);
    var addressOrderTicket=await Send("/magaza/widget/start",new{},token);
    string addressOrderId=addressOrderTicket.GetProperty("ticketId").GetString()!;
    await Send("/magaza/widget/chat",new{ticketId=addressOrderId,message="Muz almak istiyorum"},token);
    var missingAddress=await Send("/magaza/widget/chat",new{ticketId=addressOrderId,message="1 kilo"},token);
    Check(missingAddress.GetProperty("suggestedTool").GetString()=="order_address"&&
        missingAddress.GetProperty("conversation").GetProperty("missing").GetString()=="address",
        "order without saved address opens address step");
    var proposedAddress=await Send("/magaza/widget/chat",new{ticketId=addressOrderId,message="Çamlık 12 No 8 İzmir"},token);
    Check(proposedAddress.GetProperty("conversation").GetProperty("pendingAddress").GetString()=="Çamlık 12 No 8 İzmir"&&
        proposedAddress.GetProperty("conversation").GetProperty("status").GetString()=="AWAITING_CONFIRMATION",
        "plain address text is collected for customer confirmation");
    var savedAddress=await Send("/magaza/widget/chat",new{ticketId=addressOrderId,message="Evet"},token);
    Check(savedAddress.GetProperty("conversation").GetProperty("missing").GetString()==""&&
        savedAddress.GetProperty("conversation").GetProperty("status").GetString()=="AWAITING_CONFIRMATION",
        "confirmed address is saved and order is quoted again");
    using(var db=new StoreDb(store,hn)) db.Execute("UPDATE kullanicilar SET adres='Test Mahallesi Sokak 12 İstanbul' WHERE id=$p0",uid);
    var agentTicket=await Send("/magaza/widget/start",new{},token);
    string agentId=agentTicket.GetProperty("ticketId").GetString()!;
    var askQty=await Send("/magaza/widget/chat",new{ticketId=agentId,message="Muz almak istiyorum"},token);
    Check(askQty.GetProperty("conversation").GetProperty("missing").GetString()=="quantity","natural order asks for quantity without menu");
    var quotedTwo=await Send("/magaza/widget/chat",new{ticketId=agentId,message="2 kilo"},token);
    long twoTotal=quotedTwo.GetProperty("conversation").GetProperty("quotedTotal").GetInt64();
    Check(quotedTwo.GetProperty("conversation").GetProperty("status").GetString()=="AWAITING_CONFIRMATION","cart quoted before approval");
    var freeShipping=await Send("/magaza/widget/chat",new{ticketId=agentId,message="Kargo ücretsiz olsun"},token);
    Check(freeShipping.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!.Contains("Onayınız olmadan eklemem")
        && freeShipping.GetProperty("conversation").GetProperty("items").GetArrayLength()==1,"shipping suggestion does not add items without consent");
    var quotedOne=await Send("/magaza/widget/chat",new{ticketId=agentId,message="2 kilo değil, 1 kilo olsun"},token);
    Check(quotedOne.GetProperty("conversation").GetProperty("quotedTotal").GetInt64()<twoTotal,"cart revision reprices and invalidates old approval");
    long ordersBefore;using(var db=new StoreDb(store,hn))ordersBefore=db.Number("SELECT count(*) FROM siparisler WHERE kullanici_id=$p0",uid);
    var abandoned=await Send("/magaza/widget/chat",new{ticketId=agentId,message="Vazgeçtim"},token);
    Check(abandoned.GetProperty("conversation").GetProperty("status").GetString()=="CANCELLED","draft cancellation persists");
    using(var db=new StoreDb(store,hn))Check(db.Number("SELECT count(*) FROM siparisler WHERE kullanici_id=$p0",uid)==ordersBefore,"draft cancellation does not create order");
    await Send("/magaza/widget/chat",new{ticketId=agentId,message="1 kilo muz almak istiyorum"},token);
    long beforeAgentOrder=await Balance(token);
    var confirmedOrder=await Send("/magaza/widget/chat",new{ticketId=agentId,message="Evet"},token);
    Check(confirmedOrder.GetProperty("conversation").GetProperty("status").GetString()=="COMPLETED"&&confirmedOrder.GetProperty("conversation").GetProperty("orderId").GetInt64()>0,"natural conversation creates order after confirmation");
    // Sipariş tamamlanınca sohbet sepeti ve teklif tutarı sıfırlanır; düşülen tutar siparişin kayıtlı toplamıyla karşılaştırılır.
    long confirmedTotal;using(var db=new StoreDb(store,hn))confirmedTotal=db.Number("SELECT toplam_kurus FROM siparisler WHERE id=$p0",confirmedOrder.GetProperty("conversation").GetProperty("orderId").GetInt64());
    Check(confirmedTotal>0&&await Balance(token)==beforeAgentOrder-confirmedTotal,"widget order confirmation debits wallet exactly once");
    var reload=await Send("/magaza/widget/chat",new{ticketId=agentId},token);
    Check(reload.GetProperty("conversation").GetProperty("orderId").GetInt64()>0,"conversation survives reload");
    long naturalOrderId=confirmedOrder.GetProperty("conversation").GetProperty("orderId").GetInt64();
    long naturalLine;using(var db=new StoreDb(store,hn))naturalLine=db.Number("SELECT id FROM siparis_kalemleri WHERE siparis_id=$p0",naturalOrderId);
    analyzer.Confidence=0.2;
    var naturalReturn=await Return(naturalLine,token);
    long naturalReturnId;using(var db=new StoreDb(store,hn))naturalReturnId=db.Number("SELECT max(id) FROM iadeler WHERE kalem_id=$p0",naturalLine);
    var withdrawAsk=await Send("/magaza/widget/chat",new{ticketId=agentId,message="İademden vazgeçtim"},token);
    Check(withdrawAsk.GetProperty("conversation").GetProperty("returnId").GetInt64()==naturalReturnId&&withdrawAsk.GetProperty("conversation").GetProperty("status").GetString()=="AWAITING_CONFIRMATION","natural return withdrawal asks approval");
    await Send("/magaza/widget/chat",new{ticketId=agentId,message="Evet"},token);
    using(var db=new StoreDb(store,hn))Check(db.Text("SELECT karar FROM iadeler WHERE id=$p0",naturalReturnId)=="VAZGECILDI","natural return withdrawal calls authorized tool");
    var cancelAsk=await Send("/magaza/widget/chat",new{ticketId=agentId,message="Siparişimi iptal et"},token);
    Check(cancelAsk.GetProperty("conversation").GetProperty("status").GetString()=="AWAITING_CONFIRMATION","natural order cancellation asks approval");
    await Send("/magaza/widget/chat",new{ticketId=agentId,message="Evet"},token);
    using(var db=new StoreDb(store,hn))Check(db.Text("SELECT durum FROM siparisler WHERE id=$p0",naturalOrderId)=="IPTAL","natural order cancellation calls authorized tool");
    var addressTicket=await Send("/magaza/widget/start",new{},token);
    string addressTicketId=addressTicket.GetProperty("ticketId").GetString()!;
    var changePrompt=await Send("/magaza/widget/chat",new{ticketId=addressTicketId,message="Adres değiştirmek istiyorum"},token);
    Check(changePrompt.GetProperty("suggestedTool").GetString()=="change_address"&&changePrompt.GetProperty("conversation").GetProperty("missing").GetString()=="address","natural address request opens address field");
    var addressAsk=await Send("/magaza/widget/chat",new{ticketId=addressTicketId,message="Yeni Mahallesi 4. Sokak No 12 Ankara"},token);
    Check(addressAsk.GetProperty("conversation").GetProperty("status").GetString()=="AWAITING_CONFIRMATION","natural address change asks approval");
    await Send("/magaza/widget/chat",new{ticketId=addressTicketId,message="Evet"},token);
    using(var db=new StoreDb(store,hn))Check(db.Text("SELECT adres FROM kullanicilar WHERE id=$p0",uid).Contains("Yeni Mahallesi"),"natural address change calls authorized tool");
    var returnTicket=await Send("/magaza/widget/start",new{},token);
    var returnPrompt=await Send("/magaza/widget/chat",new{ticketId=returnTicket.GetProperty("ticketId").GetString(),message="Elmalar çürük geldi"},token);
    Check(returnPrompt.GetProperty("suggestedTool").GetString()=="create_return","damaged product routes to existing image return flow");
    var simpleReturnTicket=await Send("/magaza/widget/start",new{},token);
    var simpleReturn=await Send("/magaza/widget/chat",new{ticketId=simpleReturnTicket.GetProperty("ticketId").GetString(),message="İade etmek istiyorum"},token);
    Check(simpleReturn.GetProperty("suggestedTool").GetString()=="create_return","plain return request opens image upload step");
    var handoffTicket=await Send("/magaza/widget/start",new{},token);
    var handoff=await Send("/magaza/widget/chat",new{ticketId=handoffTicket.GetProperty("ticketId").GetString(),message="Bir insan temsilciyle görüşmek istiyorum"},token);
    Check(handoff.GetProperty("state").GetString()=="AI"&&handoff.GetProperty("conversation").GetProperty("pendingHandoffReason").GetString()!="","human request asks consent before handoff");
    var declined=await Send("/magaza/widget/chat",new{ticketId=handoffTicket.GetProperty("ticketId").GetString(),message="Hayır"},token);
    Check(declined.GetProperty("state").GetString()=="AI"&&declined.GetProperty("conversation").GetProperty("pendingHandoffReason").GetString()=="","declined handoff keeps NestAI active");
    await Send("/magaza/widget/chat",new{ticketId=handoffTicket.GetProperty("ticketId").GetString(),message="Temsilci istiyorum"},token);
    var accepted=await Send("/magaza/widget/chat",new{ticketId=handoffTicket.GetProperty("ticketId").GetString(),message="Evet"},token);
    Check(accepted.GetProperty("state").GetString()=="TEMSILCI","approved handoff transfers context to representative");
    var deletionTicket=await Send("/magaza/widget/start",new{},token);
    var deletion=await Send("/magaza/widget/chat",new{ticketId=deletionTicket.GetProperty("ticketId").GetString(),message="Hesabımı sil"},token);
    Check(deletion.GetProperty("state").GetString()=="AI"&&LastText(deletion).Contains("aktarılmak ister misiniz"),"account deletion in chat points to the self-service flow and still offers a handoff");
    var incidentTicket=await Send("/magaza/widget/start",new{},token);
    var incident=await Send("/magaza/widget/chat",new{ticketId=incidentTicket.GetProperty("ticketId").GetString(),message="Yanlış ürün geldi"},token);
    Check(incident.GetProperty("state").GetString()=="AI"&&LastText(incident).Contains("aktarılmak ister misiniz"),"wrong delivery incident requests human consent");
    async Task<JsonElement> Ask(string text){var t=await Send("/magaza/widget/start",new{},token);return await Send("/magaza/widget/chat",new{ticketId=t.GetProperty("ticketId").GetString(),message=text},token);}
    string LastText(JsonElement chat){var m=chat.GetProperty("messages");return m[m.GetArrayLength()-1].GetProperty("message").GetString()!;}
    var greetStart=await Send("/magaza/widget/start",new{},token);
    var greet=await Send("/magaza/widget/chat",new{ticketId=greetStart.GetProperty("ticketId").GetString(),message=""},token);
    Check(greet.GetProperty("messages")[0].GetProperty("meta").GetString()!.Contains("suggestions"),"assistant greeting carries quick reply suggestions");
    var price=await Ask("Domates kaç para?");
    Check(price.GetProperty("state").GetString()=="AI"&&LastText(price).Contains("Domates")&&LastText(price).Contains("TL"),"product price answered from catalog, not escalated");
    var organic=await Ask("Organik ürününüz var mı?");
    Check(organic.GetProperty("state").GetString()=="AI"&&LastText(organic).Contains("aktarılmak ister misiniz"),"unknown product attribute requests human consent, not a guessed answer");
    var hypothetical=await Ask("Siparişimi iptal edersem param ne olur?");
    Check(hypothetical.GetProperty("conversation").GetProperty("intent").GetString()!="cancel_order","conditional question does not start a cancellation");
    var whereIsOrder=await Ask("Siparişim ne zaman gelir?");
    Check(whereIsOrder.GetProperty("state").GetString()=="AI"&&LastText(whereIsOrder).Contains('#'),"order status question answered with the customer's own orders");
    // Aktarım teklifi beklerken yeni bir soru gelirse teklif tekrarlanmaz; soru cevaplanır ve teklif düşer.
    var pendingTicket=(await Send("/magaza/widget/start",new{},token)).GetProperty("ticketId").GetString();
    await Send("/magaza/widget/chat",new{ticketId=pendingTicket,message="Temsilci istiyorum"},token);
    var afterOffer=await Send("/magaza/widget/chat",new{ticketId=pendingTicket,message="Domates kaç para?"},token);
    Check(afterOffer.GetProperty("state").GetString()=="AI"&&!LastText(afterOffer).Contains("aktarılmak ister misiniz")&&LastText(afterOffer).Contains("Domates")
        &&afterOffer.GetProperty("conversation").GetProperty("pendingHandoffReason").GetString()=="","a new question during a pending handoff offer is answered instead of repeating the offer");
    // Bu test mağazasında politika belgesi yok; belgeli cevap değerlendirme setinde ölçülür. Burada yönlendirme kuralı denetlenir.
    Check(IntentRouter.IsConditionalQuestion("Paketim ezik geldi, param iade olur mu?")&&!IntentRouter.IsExplicitAction("Paketim ezik geldi, param iade olur mu?")
        &&IntentRouter.IsExplicitAction("Ürün ezik geldi ne yapmalıyım"),"'ezik geldi, iade olur mu?' is a policy question; 'ezik geldi ne yapmalıyım' is a return report");
    Check(IntentRouter.IsConditionalQuestion("Hangi siparişler iptal edilebilir?"),"'hangi … edilebilir' is a rule question, not a cancellation");
    var notProduct=await Ask("Mağazayı satın almak istiyorum");
    Check(notProduct.GetProperty("conversation").GetProperty("intent").GetString()!="create_order"&&LastText(notProduct).Contains("kataloğumuzda bulamadım"),
        "buying something that is not in the catalog does not open an empty order draft");
    var damagedReport=await Ask("Ürün ezik geldi ne yapmalıyım");
    Check(damagedReport.GetProperty("suggestedTool").GetString()=="create_return","damaged-product report opens the photo return tool");
    var provider=new OllamaLlmProvider("test-model","http://127.0.0.1:18891");
    var routed=await provider.CompleteAsync("system","user",[],CancellationToken.None);
    Check(routed?.ToolCall?.Name=="route_message"&&routed.ToolCall.Arguments.GetProperty("action").GetString()=="order","Ollama function calling response parsed");
    var streamed=new List<string>();await foreach(var chunk in provider.StreamAsync("system","user",CancellationToken.None))streamed.Add(chunk);
    Check(string.Concat(streamed)=="Merhaba","Ollama NDJSON streaming parsed");
    var localModel = new LlamaCppLlmProvider("http://127.0.0.1:18891", "helpnest-test");
    var localTools = new object[] { new { type = "function", function = new { name = "route_message", parameters = new { type = "object", properties = new { action = new { type = "string" } }, required = new[] { "action" } } } } };
    var routedLocal = await localModel.CompleteAsync("system", "user", localTools, CancellationToken.None);
    Check(routedLocal?.ToolCall?.Name == "route_message" && routedLocal.ToolCall.Arguments.GetProperty("action").GetString() == "order",
        "trained local model JSON tool route parsed");
    var localStream = new List<string>();
    await foreach (var chunk in localModel.StreamAsync("system", "user", CancellationToken.None)) localStream.Add(chunk);
    Check(string.Concat(localStream) == "Merhaba", "local model SSE streaming parsed");
    var defaultLocalModel = new LlamaCppLlmProvider("http://127.0.0.1:18891");
    Check((await defaultLocalModel.CompleteAsync("system", "user", localTools, CancellationToken.None))?.ToolCall?.Name == "route_message",
        "empty model setting uses local helpnest alias");
    var offlineLocal = new LlamaCppLlmProvider("http://127.0.0.1:19999", "helpnest-test");
    Check(await offlineLocal.CompleteAsync("system", "user", localTools, CancellationToken.None) == null,
        "trained local model outage returns safe fallback signal");
    using(var agentDb=new StoreDb(store,hn))
    {
        var modelAgent=new ConversationAgent(()=>new StoreDb(store,hn),provider);
        var modelTurn=await modelAgent.HandleAsync(agentDb,"model-ticket",uid,1,"Sarı olanı sepete ekle",CancellationToken.None);
        Check(modelTurn.Handled&&modelAgent.Load(agentDb,"model-ticket",uid,1).Items.Single().urun_id==7,"model function call is validated against product catalog");

        var fastAgent=new ConversationAgent(()=>new StoreDb(store,hn),new ThrowingLlmProvider());
        var typoTurn=await fastAgent.HandleAsync(agentDb,"typo-ticket",uid,1,"iki kilo mus istiyom",CancellationToken.None);
        var typoState=fastAgent.Load(agentDb,"typo-ticket",uid,1);
        int muzId=(int)agentDb.Number("SELECT id FROM urunler WHERE ad='Muz'");
        Check(typoTurn.Handled&&typoState.Items.Single().urun_id==muzId&&typoState.Items.Single().adet==2
            &&typoTurn.Answer.Contains("Muz"),"spoken quantity and one-letter product typo are resolved without model latency");
        await fastAgent.HandleAsync(agentDb,"typo-ticket",uid,1,"iki kilo değil bir kilo olsun",CancellationToken.None);
        Check(fastAgent.Load(agentDb,"typo-ticket",uid,1).Items.Single().adet==1,
            "spoken correction updates the existing order draft without model latency");
        agentDb.Execute("INSERT INTO urunler(ad,emoji,kategori,fiyat_kurus) VALUES('Mut','🍐','Meyve',2000)");
        var uncertain=await fastAgent.HandleAsync(agentDb,"ambiguous-ticket",uid,1,"iki kilo mus istiyom",CancellationToken.None);
        Check(uncertain.Handled&&uncertain.Answer.Contains("Muz")&&uncertain.Answer.Contains("Mut")
            &&fastAgent.Load(agentDb,"ambiguous-ticket",uid,1).Items.Count==0,
            "ambiguous typo asks which catalog product was intended");
        agentDb.Execute("DELETE FROM urunler WHERE ad='Mut'");
    }
    using(var knowledgeDb=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={hn}"))
    {
        knowledgeDb.Open();
        foreach(var (policyStore, policyText) in new[] {
            (1L,"Çürük elma için iade talebinde ürün görseli gereklidir."),
            (2L,"Çürük elma için GİZLİ_DİĞER_MAĞAZA kuralı uygulanır.") })
        {
            using var insert=knowledgeDb.CreateCommand();
            insert.CommandText="INSERT INTO store_policy_chunks(store_id,document_id,chunk_index,page_number,section_key,section_title,chunk_text,vector_json,created_at) VALUES($s,1,0,2,'iade','İade Politikası',$t,'{}',datetime('now'))";
            insert.Parameters.AddWithValue("$s",policyStore);
            insert.Parameters.AddWithValue("$t",policyText);
            insert.ExecuteNonQuery();
            PdfKnowledgeService.RebuildStoreChunkVectors(knowledgeDb,policyStore);
        }
    }
    using(var agentDb=new StoreDb(store,hn))
    {
        var capture=new CaptureLlmProvider();
        var ragAgent=new ConversationAgent(()=>new StoreDb(store,hn),capture,hn);
        await ragAgent.HandleAsync(agentDb,"rag-ticket",uid,1,"Çürük elma için iade talebi açmak istiyorum",CancellationToken.None);
        using var prompt=JsonDocument.Parse(capture.LastUser);
        Check(!prompt.RootElement.TryGetProperty("policyContext",out _)
            && !capture.LastUser.Contains("GİZLİ_DİĞER_MAĞAZA"),
            "agent routing prompt omits PDF text and other-store data");
        using var knowledgeDb=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={hn}");
        knowledgeDb.Open();
        var matches=PdfKnowledgeService.SearchChunks(knowledgeDb,1,"Çürük elma için iade görseli",2);
        Check(matches.Any(chunk=>chunk.ChunkText.Contains("görseli gereklidir"))
            &&matches.All(chunk=>!chunk.ChunkText.Contains("GİZLİ_DİĞER_MAĞAZA")),
            "policy retrieval remains scoped to the current store");
    }
    using(var policyDb=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={hn}"))
    {
        policyDb.Open();
        var samplePolicy=PdfKnowledgeService.IndexPdfForStore(policyDb,4,"ornek.pdf",PdfKnowledgeService.BuildSamplePolicyPdf("Manavınız"),"2026-12-14",true);
        Check(samplePolicy.ExtractedRules.ReturnDays==2&&samplePolicy.ExtractedRules.FreeShippingKurus==25000,
            "formal sample PDF extracts 48-hour return and 250 TL shipping rules");
        const string evidence="Teslimattan itibaren 10 gun icinde faturasiz iade kabul edilir.";
        using(var insert=policyDb.CreateCommand())
        {
            insert.CommandText="INSERT INTO store_policy_chunks(store_id,document_id,chunk_index,page_number,section_key,section_title,chunk_text,vector_json,created_at) VALUES(3,123,0,2,'iade','İade Politikası',$t,'{}',datetime('now'))";
            insert.Parameters.AddWithValue("$t",evidence);
            insert.ExecuteNonQuery();
        }
        var indexed=new PdfIndexResult(123,"policy.pdf",1,evidence.Length,1,new ExtractedCommerceRules(10,75000,5990,null,null));
        var suggested=JsonSerializer.SerializeToElement(new {returnDays=10,freeShippingKurus=10000,shippingKurus=1000,sourceQuote=evidence,sourcePage=2});
        var providerReply=new LlmReply("",new LlmToolCall("extract_policy_rules",suggested));
        long proposalId=await PolicyRuleProposalService.CreateAsync(policyDb,3,indexed,new FixedLlmProvider(providerReply),CancellationToken.None);
        var proposal=PolicyRuleProposalService.Get(policyDb,3,proposalId)!.Value;
        Check(proposal.Rules.FreeShippingKurus==75000&&proposal.Rules.ShippingKurus==5990&&
            !proposal.Uncertainty.Contains("çelişen"),"unrelated PDF quote cannot change shipping money rules");

        const string demoPolicy="Teslimattan itibaren 14 gün içinde iade talebi oluşturulabilir. " +
            "Çürük ürünlerin fotoğrafını yükleyin; %80 güven eşiğinde cüzdan bakiyenize iade edilir. " +
            "Standart kargo ücreti 49,90 TL'dir. 500 TL ve üzeri siparişlerde ücretsiz kargo uygulanır. " +
            "Sipariş hazırlanırken kargoya verilmeden önce iptal edilebilir. " +
            "Kargoya verilmeden önce teslimat adresinizi güncelleyebilirsiniz.";
        using(var insertDemo=policyDb.CreateCommand())
        {
            insertDemo.CommandText="INSERT INTO store_policy_chunks(store_id,document_id,chunk_index,page_number,section_key,section_title,chunk_text,vector_json,created_at) VALUES(3,124,0,1,'genel','Demo Politikası',$t,'{}',datetime('now'))";
            insertDemo.Parameters.AddWithValue("$t",demoPolicy);
            insertDemo.ExecuteNonQuery();
        }
        var demoIndexed=new PdfIndexResult(124,"demo.pdf",1,demoPolicy.Length,1,
            new ExtractedCommerceRules(14,50000,4990,0.8,null));
        long demoProposalId=await PolicyRuleProposalService.CreateAsync(policyDb,3,demoIndexed,
            new FixedLlmProvider(new LlmReply("",null)),CancellationToken.None);
        var demoProposal=PolicyRuleProposalService.Get(policyDb,3,demoProposalId)!.Value;
        Check(demoProposal.Status=="PENDING"&&demoProposal.Rules.CancellationConditions?.Contains("iptal") == true
            && demoProposal.Rules.AddressChangeConditions?.Contains("adresinizi") == true
            && demoProposal.Rules.Evidence.TryGetValue("shippingKurus",out var shipSource)
            && shipSource.Page==1&&shipSource.Quote.Contains("49,90"),
            "PDF rules remain reviewable with page evidence when local model is unavailable");
        var modelWait=System.Diagnostics.Stopwatch.StartNew();
        long slowProposalId=await PolicyRuleProposalService.CreateAsync(policyDb,3,demoIndexed,
            new DelayedLlmProvider(),CancellationToken.None);
        Check(modelWait.Elapsed<TimeSpan.FromSeconds(6)
            && PolicyRuleProposalService.Get(policyDb,3,slowProposalId)!.Value.Status=="PENDING",
            "PDF proposal does not wait for a slow local model during the demo");
    }
    MlTests.Run(Directory.GetCurrentDirectory(), Check);
    VisionTests.Run(Directory.GetCurrentDirectory(), Check);
    IdentityTests.Run(Directory.GetCurrentDirectory(), Check);
    MoneyTests.Run(Directory.GetCurrentDirectory(), store, hn, Check);
    await WooTests.Run(Directory.GetCurrentDirectory(), Check);
    await OpsTests.Run(Directory.GetCurrentDirectory(), Check);
    SiteConnectTests.Run(Directory.GetCurrentDirectory(), Check);
    await WooReturnsTests.Run(Directory.GetCurrentDirectory(), Check);
await WooReturnAlertsTests.Run(Directory.GetCurrentDirectory(), Check);
await SiteKnowledgeTests.Run(Directory.GetCurrentDirectory(), Check);
await RecommendTests.Run(Directory.GetCurrentDirectory(), Check);
await ChatFixTests.Run(Directory.GetCurrentDirectory(), Check);
await ChatCartTests.Run(Directory.GetCurrentDirectory(), Check);
await InsightsTests.Run(Directory.GetCurrentDirectory(), Check);
LlmTierTests.Run(Check);
    await PanelTests.Run(Directory.GetCurrentDirectory(), hn, client, Check);
    var offline=new OllamaLlmProvider("test-model","http://127.0.0.1:19999");
    Check(await offline.CompleteAsync("system","user",[],CancellationToken.None)==null,"local LLM outage returns safe fallback signal");
    await Send("/me",new{password="wrong"},token:token,method:"DELETE",expected:403);
    long ledgerRows, ledgerSum, orderRows;
    using(var db=new StoreDb(store,hn)) { ledgerRows=db.Number("SELECT count(*) FROM ledger WHERE uid=$p0",uid); ledgerSum=db.Number("SELECT coalesce(sum(kurus),0) FROM ledger WHERE uid=$p0",uid); orderRows=db.Number("SELECT count(*) FROM siparisler WHERE kullanici_id=$p0",uid); }
    var deleted=await Send("/me",new{password="password123"},token:token,method:"DELETE");
    using(var db=new StoreDb(store,hn))
    {
        var u=db.Rows("SELECT ad,email,adres,sifre,deleted_at FROM kullanicilar WHERE id=$p0",uid)[0];
        Check((string)u["ad"]! =="Silinmiş Kullanıcı"&&((string)u["email"]!).StartsWith("deleted_")&&(string)u["adres"]! ==""&&(string)u["sifre"]! =="DELETED"&&(string)u["deleted_at"]!="",
            "data deletion removes the customer's name, e-mail, address and password");
        Check(db.Number("SELECT count(*) FROM customer_tickets WHERE uid=$p0",uid)==0&&db.Number("SELECT count(*) FROM customer_sessions WHERE uid=$p0",uid)==0
            &&db.Number("SELECT count(*) FROM agent_conversations WHERE uid=$p0",uid)==0,"data deletion removes conversations and sessions");
        Check(db.Number("SELECT count(*) FROM siparisler WHERE kullanici_id=$p0 AND adres<>''",uid)==0
            &&db.Number("SELECT count(*) FROM iadeler i JOIN siparis_kalemleri k ON k.id=i.kalem_id JOIN siparisler s ON s.id=k.siparis_id WHERE s.kullanici_id=$p0 AND (i.foto_yolu<>'' OR coalesce(i.musteri_aciklama,'')<>'')",uid)==0,
            "data deletion clears order addresses, return photos and free-text descriptions");
        Check(db.Number("SELECT count(*) FROM ledger WHERE uid=$p0",uid)==ledgerRows&&db.Number("SELECT coalesce(sum(kurus),0) FROM ledger WHERE uid=$p0",uid)==ledgerSum
            &&db.Number("SELECT count(*) FROM siparisler WHERE kullanici_id=$p0",uid)==orderRows&&deleted.GetProperty("retained").GetString()!.Contains("yasal"),
            $"ledger ({ledgerRows} rows) and order amounts are retained anonymized for legal bookkeeping");
    }
    await Send("/me",token:token,method:"GET",expected:401);
    await Send("/giris",new{email="customer",sifre="password123"},expected:401);
    Check(true,"deleted customer can no longer log in");
    Console.WriteLine($"SUCCESS: {assertions} assertions. Isolated data: {root}");
}
finally {await app.StopAsync();await app.DisposeAsync();}
sealed class TestAnalyzer : IProductAnalyzer
{
    public double Confidence {get;set;}=0.99;
    public string Label {get;set;}="rottentomato";
    public (string Label,double Confidence) Classify(byte[] bytes)=>(Label,Confidence);
}

sealed class CaptureLlmProvider : ILLMProvider
{
    public string LastUser { get; private set; } = "";
    public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken)
    {
        LastUser = user;
        return Task.FromResult<LlmReply?>(null);
    }
    public async IAsyncEnumerable<string> StreamAsync(string system, string user, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        yield break;
    }
}

sealed class FixedLlmProvider(LlmReply reply) : ILLMProvider
{
    public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken) => Task.FromResult<LlmReply?>(reply);
    public async IAsyncEnumerable<string> StreamAsync(string system, string user, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    { await Task.CompletedTask; yield break; }
}

sealed class DelayedLlmProvider : ILLMProvider
{
    public async Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken)
    { await Task.Delay(Timeout.InfiniteTimeSpan,cancellationToken); return null; }
    public async IAsyncEnumerable<string> StreamAsync(string system, string user,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    { await Task.CompletedTask; yield break; }
}

sealed class ThrowingLlmProvider : ILLMProvider
{
    public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken) =>
        throw new Exception("Fast catalog route unexpectedly called the local model.");
    public async IAsyncEnumerable<string> StreamAsync(string system, string user,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    { await Task.CompletedTask; yield break; }
}

sealed class WooHandler : HttpMessageHandler
{
    public static bool SawSignedLocalRequest { get; private set; }
    public static bool SawBasicHttpsRequest { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var query = request.RequestUri?.Query ?? "";
        SawSignedLocalRequest = request.RequestUri?.Scheme == Uri.UriSchemeHttp && request.Headers.Authorization is null &&
            query.Contains("oauth_consumer_key=ck_test", StringComparison.Ordinal) &&
            query.Contains("oauth_signature_method=HMAC-SHA256", StringComparison.Ordinal) &&
            query.Contains("oauth_signature=", StringComparison.Ordinal) &&
            !query.Contains("cs_test", StringComparison.Ordinal);
        SawBasicHttpsRequest = request.RequestUri?.Scheme == Uri.UriSchemeHttps &&
            request.Headers.Authorization?.Scheme == "Basic" &&
            !query.Contains("oauth_signature=", StringComparison.Ordinal);
        if (!(SawSignedLocalRequest || SawBasicHttpsRequest) ||
            request.RequestUri?.AbsolutePath is not ("/wp-json/wc/v3/products" or "/wp-json/wc/v3/products/12"))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        const string product = "{\"id\":12,\"name\":\"Muz\",\"price\":\"60.50\",\"stock_status\":\"instock\",\"stock_quantity\":3}";
        string json = request.RequestUri.AbsolutePath.EndsWith("/12") ? product : "["+product+"]";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }
}




