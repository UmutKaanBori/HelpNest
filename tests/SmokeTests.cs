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
        using var http=new HttpClient {BaseAddress=new Uri("http://127.0.0.1:5090")};
        void Check(bool ok,string what){if(!ok)throw new Exception(what);Console.WriteLine("PASS "+what);}
        string name="smoke-"+Guid.NewGuid().ToString("N");
        using var registration=await http.PostAsJsonAsync("/api/auth/register",new{fullName="Smoke Owner",storeName="Smoke Store",username=name,password="test-password-123"});
        var registered=await registration.Content.ReadFromJsonAsync<JsonElement>();
        Check(registration.IsSuccessStatusCode,"real owner registration");
        string retryName="retry-"+Guid.NewGuid().ToString("N");
        using var invalidFace=await http.PostAsJsonAsync("/api/auth/register",new {fullName="Retry Owner",storeName="Retry Store",username=retryName,password="test-password-123",authorizedFaces=new[]{new {authorizedName="Test Person",roleTitle="Owner",frames=new[]{"bad1","bad2","bad3","bad4"}}}});
        Check((int)invalidFace.StatusCode==400,"invalid face frames reject registration");
        using var retry=await http.PostAsJsonAsync("/api/auth/register",new {fullName="Retry Owner",storeName="Retry Store",username=retryName,password="test-password-123"});
        Check(retry.IsSuccessStatusCode,"failed face enrollment leaves username available for retry");
        http.DefaultRequestHeaders.Authorization=new("Bearer",registered.GetProperty("token").GetString());
        using var binding=await http.PostAsJsonAsync("/api/store/bind-commerce",new{});Check(binding.IsSuccessStatusCode,"owner binds commerce store");
        using var dashboard=await http.GetAsync("/api/dashboard");Check(dashboard.IsSuccessStatusCode,"real owner dashboard loads");
        using var policy=await http.GetAsync("/api/commerce/policy");Check(policy.IsSuccessStatusCode,"commerce policy loads");
        var pdf=new PdfDocumentBuilder();var page=pdf.AddPage(PageSize.A4);var font=pdf.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("Returns are accepted within fourteen days. Shipping is free above 500 TL.",12,new PdfPoint(40,750),font);
        using var form=new MultipartFormDataContent();form.Add(new ByteArrayContent(pdf.Build()),"file","policy.pdf");
        using var upload=await http.PostAsync("/api/policies/pdf",form);var result=await upload.Content.ReadAsStringAsync();Check(upload.IsSuccessStatusCode,"PDF extraction and policy indexing: "+result);
        using var shop=new HttpClient {BaseAddress=new Uri("http://127.0.0.1:8000")};
        var html=await shop.GetStringAsync("/");Check(html.Contains("widget-tool-form")&&html.Contains("return-description"),"store serves commerce widget and return description");
        var admin=await http.GetStringAsync("/");Check(admin.Contains("commerce-policy-form")&&!admin.Contains("C# Yapay Zeka Modeli Eğitimi"),"owner UI serves policy controls without prohibited heading");
        using var userResponse=await shop.PostAsJsonAsync("/kayit",new{ad="Smoke Customer",username=name,sifre="test-password-123"});var customer=await userResponse.Content.ReadFromJsonAsync<JsonElement>();Check(userResponse.IsSuccessStatusCode,"real customer registration");
        shop.DefaultRequestHeaders.Authorization=new("Bearer",customer.GetProperty("token").GetString());
        using var started=await shop.PostAsJsonAsync("/magaza/widget/start",new{});var ticket=await started.Content.ReadFromJsonAsync<JsonElement>();
        using var chat=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=ticket.GetProperty("ticketId").GetString(),message="İade yapmak istiyorum"});
        var conversation=await chat.Content.ReadFromJsonAsync<JsonElement>();Check(chat.IsSuccessStatusCode&&conversation.GetProperty("suggestedTool").GetString()=="create_return","real widget routes return intent");
        using var publicAttempt=await http.PostAsJsonAsync("/api/widget/chat",new{key=registered.GetProperty("store").GetProperty("widgetKey").GetString(),ticketId=ticket.GetProperty("ticketId").GetString()});
        Check((int)publicAttempt.StatusCode==403,"public widget key cannot read authenticated commerce conversation");

        // Requirement 2: Verify NO manual agent button exists in storefront widget or embed widget, and manual requestAgent is ignored
        Check(!html.Contains("support-agent-btn")&&!html.Contains("Temsilciye Bağlan"),"storefront widget has no manual connect-to-agent button");
        var embedHtml=await http.GetStringAsync("/embed.html");
        Check(!embedHtml.Contains("agent-btn"),"embed widget has no manual connect-to-agent button");
        using var manualEscalationAttempt=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=ticket.GetProperty("ticketId").GetString(),requestAgent=true});
        var manualState=(await manualEscalationAttempt.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString();
        Check(manualState=="AI","manual requestAgent flag cannot force agent escalation");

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

        using var http2=new HttpClient {BaseAddress=new Uri("http://127.0.0.1:5090")};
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

        var extractedCommercePolicy=await http2.GetFromJsonAsync<JsonElement>("/api/commerce/policy");
        Check(extractedCommercePolicy.GetProperty("returnDays").GetInt32()==10&&extractedCommercePolicy.GetProperty("freeShipping").GetInt64()==75000,"numeric commerce rules extracted from registration PDF (10 days, 750 TL)");

        // Widget answers strictly from the uploaded PDF (750 TL free shipping)
        using var started2=await shop.PostAsJsonAsync("/magaza/widget/start",new{});
        string t2=(await started2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticketId").GetString()!;
        using var inScopeRes=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=t2,message="Kaç TL üzeri alışverişte kargo ücretsiz?"});
        var inScopeJson=await inScopeRes.Content.ReadFromJsonAsync<JsonElement>();
        string lastBotMsg=inScopeJson.GetProperty("messages").EnumerateArray().Last().GetProperty("message").GetString()!;
        Check(inScopeJson.GetProperty("state").GetString()=="AI"&&lastBotMsg.Contains("750"),"widget answers strictly from store's uploaded PDF policy (750 TL)");

        // Out-of-PDF / unresolvable question automatically escalates with full context summary
        using var outScopeRes=await shop.PostAsJsonAsync("/magaza/widget/chat",new{ticketId=t2,message="Kripto para veya çek ile taksitli kurumsal ödeme kabul ediyor musunuz?"});
        var outScopeJson=await outScopeRes.Content.ReadFromJsonAsync<JsonElement>();
        Check(outScopeJson.GetProperty("state").GetString()=="TEMSILCI","out-of-PDF question automatically escalates to live representative");

        var dashAfterEsc=await http2.GetFromJsonAsync<JsonElement>("/api/dashboard");
        var escalatedTicket=dashAfterEsc.GetProperty("tickets").EnumerateArray().First(x=>x.GetProperty("id").GetString()==t2);
        Check(escalatedTicket.GetProperty("contextSummary").GetString()!.Contains("Smoke Customer"),"escalated ticket carries full customer & order context summary");

        Console.WriteLine("SUCCESS: full-host smoke tests");
    }
}
