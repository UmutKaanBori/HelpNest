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
        Console.WriteLine("SUCCESS: full-host smoke tests");
    }
}
