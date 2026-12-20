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
    // Eski gömülü mağaza (Manavınız vitrini, /magaza/widget, /iade, /kayit) kaldırıldı; sohbet ve iade akışları WooCommerce testlerinde (ChatCartTests, WooReturnsTests) sınanır.
    long uid;using(var db=new StoreDb(store,hn)){db.Execute("INSERT INTO kullanicilar(ad,email,sifre,adres) VALUES('Test Customer','customer','x','Test Mahallesi Sokak 12 İstanbul')");uid=db.Number("SELECT max(id) FROM kullanicilar");}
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




