using System.Net.Http.Json;
using System.Text.Json;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;

static class SmokeTests
{
    public static async Task Run()
    {
        string adminUrl=Environment.GetEnvironmentVariable("HELPNEST_SMOKE_ADMIN_URL")??"http://127.0.0.1:5090";
        string shopUrl=Environment.GetEnvironmentVariable("HELPNEST_SMOKE_SHOP_URL")??"http://127.0.0.1:8000";
        using var http=new HttpClient {BaseAddress=new Uri(adminUrl)};
        void Check(bool ok,string what){if(!ok)throw new Exception(what);Console.WriteLine("PASS "+what);}
        string name="smoke-"+Guid.NewGuid().ToString("N");
        using var registration=await http.PostAsJsonAsync("/api/auth/register",new{fullName="Smoke Owner",storeName="Smoke Store",username=name,password="test-password-123"});
        var registered=await registration.Content.ReadFromJsonAsync<JsonElement>();
        Check(registration.IsSuccessStatusCode,"real owner registration");
        http.DefaultRequestHeaders.Authorization=new("Bearer",registered.GetProperty("token").GetString());
        Check(registered.GetProperty("store").GetProperty("widgetKey").GetString()=="","widget key stays unavailable before policy upload");
        using var dashboard=await http.GetAsync("/api/dashboard");Check(dashboard.IsSuccessStatusCode,"real owner dashboard loads");
        using var policy=await http.GetAsync("/api/commerce/policy");Check(policy.IsSuccessStatusCode,"commerce policy loads");
        var pdf=new PdfDocumentBuilder();var page=pdf.AddPage(PageSize.A4);var font=pdf.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("Returns are accepted within fourteen days. Shipping is free above 500 TL.",12,new PdfPoint(40,750),font);
        byte[] policyBytes=pdf.Build();
        using var form=new MultipartFormDataContent();form.Add(new ByteArrayContent(policyBytes),"file","policy.pdf");
        using var upload=await http.PostAsync("/api/policies/pdf",form);var result=await upload.Content.ReadAsStringAsync();Check(upload.IsSuccessStatusCode,"PDF extraction and policy indexing: "+result);
        string indexState="";for(int i=0;i<30&&indexState!="hazir"&&indexState!="hata";i++){if(i>0)await Task.Delay(1000);indexState=(await http.GetFromJsonAsync<JsonElement>("/api/knowledge/index-status")).GetProperty("state").GetString()!;}
        Check(indexState=="hazir",$"background search index reports ready after PDF upload ({indexState})");
        var activated=await http.GetFromJsonAsync<JsonElement>("/api/auth/me");
        string widgetKey=activated.GetProperty("store").GetProperty("widgetKey").GetString()!;
        Check(widgetKey.StartsWith("HN-"),"policy upload activates integration key");
        long firstProposal=JsonSerializer.Deserialize<JsonElement>(result).GetProperty("proposalId").GetInt64();
        using var newerForm=new MultipartFormDataContent();newerForm.Add(new ByteArrayContent(policyBytes),"file","policy-v2.pdf");
        using var newerUpload=await http.PostAsync("/api/policies/pdf",newerForm);
        Check(newerUpload.IsSuccessStatusCode,"new PDF creates new policy proposal version");
        var versions=await http.GetFromJsonAsync<JsonElement>("/api/policies/proposals");
        Check(versions.EnumerateArray().Any(p=>p.GetProperty("id").GetInt64()==firstProposal&&p.GetProperty("status").GetString()=="SUPERSEDED"),"older pending policy version is superseded");
        using var staleApproval=await http.PostAsJsonAsync($"/api/policies/proposals/{firstProposal}/approve",new{acceptConflicts=false});
        Check((int)staleApproval.StatusCode==409,"superseded policy cannot be activated");
        using var shop=new HttpClient {BaseAddress=new Uri(shopUrl)};
        var storefrontPage=await shop.GetStringAsync("/");
        Check(!storefrontPage.Contains("id=\"widget-tool\"",StringComparison.Ordinal)
            && storefrontPage.Contains("id=\"tool-title\"",StringComparison.Ordinal),
            "customer widget shows contextual steps without an action selector");
        var merchantPage=await shop.GetStringAsync("/magaza-yonetim");
        Check(merchantPage.Contains("Mağaza vitrini")&&!merchantPage.Contains("Admin girişi")&&!merchantPage.Contains("login-form"),"merchant panel opens without login form");
        using var demoSession=await shop.PostAsJsonAsync("/api/merchant/demo-session",new{});
        Check(demoSession.IsSuccessStatusCode,"local merchant panel receives automatic demo session");
        var demoToken=(await demoSession.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        using var demoOrders=new HttpRequestMessage(HttpMethod.Get,"/api/merchant/orders");
        demoOrders.Headers.Authorization=new("Bearer",demoToken);
        using var demoOrdersResponse=await shop.SendAsync(demoOrders);
        Check(demoOrdersResponse.IsSuccessStatusCode,"automatic demo session can read merchant orders");
        using var remoteOrigin=new HttpRequestMessage(HttpMethod.Post,"/api/merchant/demo-session");
        remoteOrigin.Headers.Add("Origin","https://example.invalid");
        using var remoteOriginResponse=await shop.SendAsync(remoteOrigin);
        Check((int)remoteOriginResponse.StatusCode==403,"foreign origin cannot obtain demo admin session");
        using var wrongPort=await http.PostAsJsonAsync("/api/merchant/demo-session",new{});
        Check((int)wrongPort.StatusCode==403,"HelpNest port cannot obtain demo admin session");
        using var alternateMerchantPage=await shop.GetAsync("/magaza/yonetim");
        Check(alternateMerchantPage.IsSuccessStatusCode,"merchant admin alternate address opens");
        using var anonymousMerchantBind=await shop.PostAsJsonAsync("/api/merchant/widget-connection",new{baseUrl=adminUrl,widgetKey,enabled=true});
        Check((int)anonymousMerchantBind.StatusCode==401,"merchant integration rejects anonymous activation");
        shop.DefaultRequestHeaders.Authorization=new("Bearer",registered.GetProperty("token").GetString());
        var unbound=await shop.GetFromJsonAsync<JsonElement>("/api/merchant/widget-connection");
        Check(!unbound.GetProperty("connected").GetBoolean(),"local storefront remains unbound before merchant setup");
        string setupKey=widgetKey;
        using var invalidBinding=await shop.PostAsJsonAsync("/api/merchant/widget-connection",new{baseUrl=adminUrl,widgetKey="HN-0000-0000-0000",enabled=true});
        Check((int)invalidBinding.StatusCode==403,"merchant connection rejects another widget key");
        using var merchantBind=await shop.PostAsJsonAsync("/api/merchant/widget-connection",new{baseUrl=adminUrl,widgetKey=setupKey,enabled=true});
        Check(merchantBind.IsSuccessStatusCode,"owner connects local storefront with HelpNest address and widget key");
        var connected=await shop.GetFromJsonAsync<JsonElement>("/api/merchant/widget-connection");
        Check(connected.GetProperty("connected").GetBoolean()&&connected.GetProperty("baseUrl").GetString()==adminUrl,"merchant panel retains verified widget settings");
        using var disabled=await shop.PostAsJsonAsync("/api/merchant/widget-connection",new{baseUrl=adminUrl,widgetKey=setupKey,enabled=false});
        var hiddenWidget=await shop.GetFromJsonAsync<JsonElement>("/magaza/widget-durum");
        Check(disabled.IsSuccessStatusCode&&!hiddenWidget.GetProperty("connected").GetBoolean(),"merchant can hide storefront widget without removing connection");
        using var reenabled=await shop.PostAsJsonAsync("/api/merchant/widget-connection",new{baseUrl=adminUrl,widgetKey=setupKey,enabled=true});
        Check(reenabled.IsSuccessStatusCode,"merchant can show verified widget again");
        shop.DefaultRequestHeaders.Authorization=null;
        var html=await shop.GetStringAsync("/");Check(html.Contains("widget-tool-form")&&html.Contains("return-description"),"store serves commerce widget and return description");
        var admin=await http.GetStringAsync("/");Check(admin.Contains("commerce-policy-form")&&!admin.Contains("C# Yapay Zeka Modeli Eğitimi"),"owner UI serves policy controls without prohibited heading");
        using var userResponse=await shop.PostAsJsonAsync("/kayit",new{ad="Smoke Customer",username=name,sifre="test-password-123"});var customer=await userResponse.Content.ReadFromJsonAsync<JsonElement>();Check(userResponse.IsSuccessStatusCode,"real customer registration");
        shop.DefaultRequestHeaders.Authorization=new("Bearer",customer.GetProperty("token").GetString());
        using var started=await shop.PostAsJsonAsync("/magaza/widget/start",new{});var ticket=await started.Content.ReadFromJsonAsync<JsonElement>();
        using var chat=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=ticket.GetProperty("ticketId").GetString(),message="İade yapmak istiyorum"});
        var conversation=await chat.Content.ReadFromJsonAsync<JsonElement>();Check(chat.IsSuccessStatusCode&&conversation.GetProperty("suggestedTool").GetString()=="create_return","real widget routes return intent");
        using var publicAttempt=await http.PostAsJsonAsync("/api/widget/chat",new{key=widgetKey,ticketId=ticket.GetProperty("ticketId").GetString()});
        Check((int)publicAttempt.StatusCode==403,"public widget key cannot read authenticated commerce conversation");
        using var anonStart=await http.PostAsJsonAsync("/api/widget/start",new{key=widgetKey});
        string anonTicket=(await anonStart.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticketId").GetString()!;
        using var humanChat=await http.PostAsJsonAsync("/api/widget/chat",new{key=widgetKey,ticketId=anonTicket,message="Canlı temsilciyle görüşmek istiyorum"});
        var humanJson=await humanChat.Content.ReadFromJsonAsync<JsonElement>();
        Check(humanJson.GetProperty("state").GetString()=="AI"&&humanJson.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!.Contains("aktarılmak ister misiniz"),"anonymous widget asks before human handoff");
        using var humanApproval=await http.PostAsJsonAsync("/api/widget/chat",new{key=widgetKey,ticketId=anonTicket,message="Evet"});
        var approvedHuman=await humanApproval.Content.ReadFromJsonAsync<JsonElement>();
        Check(approvedHuman.GetProperty("state").GetString()=="TEMSILCI","anonymous widget transfers after consent");
        var humanDashboard=await http.GetFromJsonAsync<JsonElement>("/api/dashboard");
        Check(humanDashboard.GetProperty("tickets").EnumerateArray().Any(t=>t.GetProperty("id").GetString()==anonTicket),"representative dashboard receives handoff");
        using var representative=new HttpClient {BaseAddress=new Uri(shopUrl)};
        representative.DefaultRequestHeaders.Authorization=new("Bearer",demoToken);
        // Canlı görüşme (SSE): müşteri widget'ı temsilci yanıtını yoklama beklemeden olay olarak alır.
        using var sseClient=new HttpClient {BaseAddress=new Uri(adminUrl),Timeout=Timeout.InfiniteTimeSpan};
        using(var badKey=await sseClient.GetAsync($"/api/widget/events?key=yanlis&ticketId={anonTicket}")) Check((int)badKey.StatusCode==404,"widget event stream rejects a wrong widget key");
        using var sseRes=await sseClient.GetAsync($"/api/widget/events?key={Uri.EscapeDataString(widgetKey!)}&ticketId={Uri.EscapeDataString(anonTicket)}",HttpCompletionOption.ResponseHeadersRead);
        Check(sseRes.IsSuccessStatusCode&&sseRes.Content.Headers.ContentType?.MediaType=="text/event-stream","widget opens a live event stream for its conversation");
        using var sseReader=new StreamReader(await sseRes.Content.ReadAsStreamAsync());
        async Task<string> NextEvent(){using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(10));string ev="",data="";
            while(true){var line=await sseReader.ReadLineAsync(cts.Token)??"";if(line.StartsWith("event:"))ev=line[6..].Trim();else if(line.StartsWith("data:"))data=line[5..].Trim();else if(line==""&&ev!="")return ev+"|"+data;}}
        Check((await NextEvent()).StartsWith("ready"),"widget event stream is ready");
        using var agentReply=await representative.PostAsJsonAsync($"/api/tickets/{anonTicket}/reply",new{message="Merhaba, talebinizi inceliyorum."});
        Check(agentReply.IsSuccessStatusCode,"merchant panel can send a reply to an escalated conversation");
        string replyEvent=await NextEvent();
        Check(replyEvent=="changed|"+anonTicket,$"representative reply is pushed to the customer widget as a live event ({replyEvent})");
        using var customerPoll=await http.PostAsJsonAsync("/api/widget/chat",new{key=widgetKey,ticketId=anonTicket});
        var customerView=await customerPoll.Content.ReadFromJsonAsync<JsonElement>();
        Check(customerView.GetProperty("messages").EnumerateArray().Any(m=>m.GetProperty("sender").GetString()=="Müşteri Temsilcisi"
            &&m.GetProperty("message").GetString()=="Merhaba, talebinizi inceliyorum."),"representative reply reaches customer widget");
        using var closeHuman=await representative.PostAsJsonAsync($"/api/tickets/{anonTicket}/close",new{});
        Check(closeHuman.IsSuccessStatusCode,"representative can close transferred conversation");
        using var rated=await http.PostAsJsonAsync("/api/widget/chat",new{key=widgetKey,ticketId=anonTicket,rating=5});
        Check(rated.IsSuccessStatusCode,"customer rating is persisted after representative close");
        var measured=await http.GetFromJsonAsync<JsonElement>("/api/dashboard");
        var measuredStats=measured.GetProperty("stats");
        Check(measuredStats.GetProperty("escalated").GetInt64()>=1&&measuredStats.GetProperty("aiResolved").GetInt64()==0,
            "representative-closed ticket is never counted as NestAI resolution");
        Check(measuredStats.GetProperty("satisfactionPercent").GetDouble()==100,
            "dashboard satisfaction uses real 4-5 star customer ratings");

        // Requirement 2: Verify NO manual agent button exists in storefront widget or embed widget, and manual requestAgent is ignored
        Check(!html.Contains("support-agent-btn")&&!html.Contains("Temsilciye Bağlan"),"storefront widget has no manual connect-to-agent button");
        var embedHtml=await http.GetStringAsync("/embed.html");
        Check(!embedHtml.Contains("agent-btn"),"embed widget has no manual connect-to-agent button");
        Check(embedHtml.Contains("rating-select"),"embedded widget lets customers rate completed conversations");
        using var manualEscalationAttempt=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=ticket.GetProperty("ticketId").GetString(),requestAgent=true});
        var manualState=(await manualEscalationAttempt.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString();
        Check(manualState=="AI","manual requestAgent flag cannot force agent escalation");
        string customerTicket=ticket.GetProperty("ticketId").GetString()!;
        using var takeover=await representative.PostAsJsonAsync($"/api/tickets/{customerTicket}/reply",new{message="Bu görüşmeyi devraldım."});
        Check(takeover.IsSuccessStatusCode,"merchant reply can take over an open AI conversation");
        using var takeoverPoll=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=customerTicket});
        var takeoverView=await takeoverPoll.Content.ReadFromJsonAsync<JsonElement>();
        Check(takeoverView.GetProperty("state").GetString()=="TEMSILCI"
            &&takeoverView.GetProperty("messages").EnumerateArray().Any(m=>m.GetProperty("message").GetString()=="Bu görüşmeyi devraldım."),
            "customer sees takeover reply and AI stops");

        // Requirement 3: Store registration WITH multipart PDF upload, chunking, vector store indexing & strict PDF grounding
        string pdfStoreUser="pdfowner-"+Guid.NewGuid().ToString("N");
        var regPdf=new PdfDocumentBuilder();var p1=regPdf.AddPage(PageSize.A4);var f1=regPdf.AddStandard14Font(Standard14Font.Helvetica);
        p1.AddText("1. Iade Politikasi:",13,new PdfPoint(40,770),f1);
        p1.AddText("Teslimattan itibaren 10 gun icinde faturasiz iade kabul edilir.",11,new PdfPoint(40,748),f1);
        p1.AddText("2. Kargo ve Ucretsiz Kargo Limiti:",13,new PdfPoint(40,715),f1);
        p1.AddText("Standart kargo ucreti 59.90 TL olup 750 TL ve uzeri siparislerde ucretsiz kargo uygulanir.",11,new PdfPoint(40,693),f1);

        using var regForm=new MultipartFormDataContent();
        regForm.Add(new StringContent("PDF Store Owner"),"fullName");
        regForm.Add(new StringContent("Organik Pazar"),"storeName");
        regForm.Add(new StringContent(pdfStoreUser),"username");
        regForm.Add(new StringContent("test-password-123"),"password");
        regForm.Add(new ByteArrayContent(regPdf.Build()),"policyPdf","organik_politika.pdf");

        using var http2=new HttpClient {BaseAddress=new Uri(adminUrl)};
        using var pdfRegRes=await http2.PostAsync("/api/auth/register",regForm);
        var pdfRegJson=await pdfRegRes.Content.ReadFromJsonAsync<JsonElement>();
        Check(pdfRegRes.IsSuccessStatusCode,"store registration with multipart PDF policy succeeds");

        string owner2Token=pdfRegJson.GetProperty("token").GetString()!;
        string store2Key=pdfRegJson.GetProperty("store").GetProperty("widgetKey").GetString()!;
        http2.DefaultRequestHeaders.Authorization=new("Bearer",owner2Token);

        using var bind2=await http2.PostAsJsonAsync("/api/store/bind-commerce",new{});Check(bind2.IsSuccessStatusCode,"second store binds commerce");
        var dash2=await http2.GetFromJsonAsync<JsonElement>("/api/dashboard");
        int chunkCount=dash2.GetProperty("store").GetProperty("pdfChunkCount").GetInt32();
        Check(chunkCount>=2&&dash2.GetProperty("policyDocuments").GetArrayLength()==1,$"PDF chunked and indexed into store vector store ({chunkCount} chunks)");

        var beforeApproval=await http2.GetFromJsonAsync<JsonElement>("/api/commerce/policy");
        Check(beforeApproval.GetProperty("returnDays").GetInt32()!=10&&beforeApproval.GetProperty("freeShipping").GetInt64()!=75000,"unapproved PDF rules do not change money policy");
        var proposals=await http2.GetFromJsonAsync<JsonElement>("/api/policies/proposals");
        long proposalId=proposals.EnumerateArray().First().GetProperty("id").GetInt64();
        Check(proposals[0].GetProperty("rules").GetProperty("returnDays").GetInt32()==10&&proposals[0].GetProperty("rules").GetProperty("freeShippingKurus").GetInt64()==75000,"numeric rules proposed from registration PDF");
        using var wrongOwnerApproval=await http.PostAsJsonAsync($"/api/policies/proposals/{proposalId}/approve",new{acceptConflicts=false});
        Check((int)wrongOwnerApproval.StatusCode==404,"other store owner cannot approve PDF rules");
        using var approval=await http2.PostAsJsonAsync($"/api/policies/proposals/{proposalId}/approve",new{acceptConflicts=false});
        Check(approval.IsSuccessStatusCode,"store owner approves extracted rules");
        var extractedCommercePolicy=await http2.GetFromJsonAsync<JsonElement>("/api/commerce/policy");
        Check(extractedCommercePolicy.GetProperty("returnDays").GetInt32()==10&&extractedCommercePolicy.GetProperty("freeShipping").GetInt64()==75000,"approved PDF rules activate (10 days, 750 TL)");

        // Widget answers strictly from the uploaded PDF (750 TL free shipping)
        using var started2=await shop.PostAsJsonAsync("/magaza/widget/start",new{});
        string t2=(await started2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticketId").GetString()!;
        using var inScopeRes=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=t2,message="Kaç TL üzeri alışverişte kargo ücretsiz?"});
        Check(inScopeRes.IsSuccessStatusCode,"second store widget policy responds");
        var inScopeJson=await inScopeRes.Content.ReadFromJsonAsync<JsonElement>();
        string lastBotMsg=inScopeJson.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!;
        Check(inScopeJson.GetProperty("state").GetString()=="AI"&&lastBotMsg.Contains("750"),"widget answers strictly from store's uploaded PDF policy (750 TL)");

        // PDF dışı soruda önce müşterinin aktarım onayı alınır.
        using var outScopeRes=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=t2,message="Kripto para veya çek ile taksitli kurumsal ödeme kabul ediyor musunuz?"});
        var outScopeJson=await outScopeRes.Content.ReadFromJsonAsync<JsonElement>();
        Check(outScopeJson.GetProperty("state").GetString()=="AI"&&outScopeJson.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!.Contains("aktarılmak ister misiniz"),"out-of-PDF question asks for human handoff consent");
        using var outScopeApproval=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=t2,message="Evet"});
        var approvedOutScope=await outScopeApproval.Content.ReadFromJsonAsync<JsonElement>();
        Check(approvedOutScope.GetProperty("state").GetString()=="TEMSILCI","out-of-PDF question transfers after approval");

        var dashAfterEsc=await http2.GetFromJsonAsync<JsonElement>("/api/dashboard");
        var escalatedTicket=dashAfterEsc.GetProperty("tickets").EnumerateArray().First(x=>x.GetProperty("id").GetString()==t2);
        Check(escalatedTicket.GetProperty("contextSummary").GetString()!.Contains("Smoke Customer"),"escalated ticket carries full customer & order context summary");

        // Log denetimi için işaretli mesaj: CI ve yerel koşu sunucu logunda bu dizgenin geçmediğini doğrular.
        using var marker=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=t2,message="HN-LOG-MARKER-7f3a test.kisi@example.com 05559998877"});
        Check((int)marker.StatusCode<500,"log marker message accepted");
        await WooSmoke.Run(http, policyBytes, Check);
        Console.WriteLine("SUCCESS: full-host smoke tests");
    }
}
