using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using HelpNestApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HelpNestEval;

/// <summary>
/// Değerlendirme için uygulamayı geçici veritabanıyla süreç içinde ayağa kaldırır.
/// Bilgi bankası, depodaki Manavınız politika PDF'inden (output/pdf) her çalıştırmada yeniden kurulur;
/// böylece sonuç gerçek veritabanına ve makineye bağlı olmaz (CI'da da aynı).
/// </summary>
public sealed class EvalHost : IAsyncDisposable
{
    public required WebApplication App { get; init; }
    public required HttpClient Http { get; init; }
    public required string DataDir { get; init; }
    public required string StoreDbPath { get; init; }
    public required string HelpNestDbPath { get; init; }

    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NuGet.Config"))) dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public static async Task<EvalHost> StartAsync(string repoRoot, ILLMProvider llm)
    {
        SQLitePCL.Batteries_V2.Init();
        string data = Path.Combine(repoRoot, ".test-runs", "eval-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(data);
        string hn = Path.Combine(data, "helpnest.db"), store = Path.Combine(data, "store.db");
        string models = Path.Combine(data, "models");
        Directory.CreateDirectory(models);
        Environment.SetEnvironmentVariable("MANAV_DB", store);
        Environment.SetEnvironmentVariable("HELPNEST_MODELS_DIR", models);

        using (var db = new StoreDb(store, hn))
        {
            db.Execute("""
                CREATE TABLE hn.stores(id INTEGER PRIMARY KEY,widget_key TEXT,store_name TEXT);
                INSERT INTO hn.stores VALUES(1,'eval-key','Manavınız');
                CREATE TABLE hn.tickets(id TEXT PRIMARY KEY,store_id INTEGER,customer_name TEXT,state TEXT DEFAULT 'AI',escalation_reason TEXT,rating INTEGER,created_at TEXT,updated_at TEXT);
                CREATE TABLE hn.ticket_messages(id INTEGER PRIMARY KEY,ticket_id TEXT,sender TEXT,message TEXT,category TEXT,confidence REAL,created_at TEXT);
                CREATE TABLE hn.store_faqs(id INTEGER PRIMARY KEY AUTOINCREMENT,store_id INTEGER,question TEXT,answer TEXT,sort_order INTEGER DEFAULT 0);
                CREATE TABLE hn.store_policies(id INTEGER PRIMARY KEY AUTOINCREMENT,store_id INTEGER,policy_key TEXT,title TEXT,policy_text TEXT,updated_at TEXT,UNIQUE(store_id,policy_key));
                """);
        }
        using (var conn = new SqliteConnection($"Data Source={hn}"))
        {
            conn.Open();
            var pdf = File.ReadAllBytes(Path.Combine(repoRoot, "output", "pdf", "Manaviniz_Magaza_Politikasi.pdf"));
            PdfKnowledgeService.IndexPdfForStore(conn, 1, "Manaviniz_Magaza_Politikasi.pdf", pdf, "2026-12-14 00:00:00", true);
            var policies = new List<PolicyInput>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT policy_key,title,policy_text FROM store_policies WHERE store_id=1 ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read()) policies.Add(new(r.GetString(0), r.GetString(1), r.GetString(2)));
            PolicyMlEngine.Train(1, "Manavınız", policies, [], models);
        }

        int port = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development, ContentRootPath = repoRoot });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.Logging.ClearProviders();
        builder.Services.AddHttpClient();   // StoreApi.Map istemcileri IHttpClientFactory'den alır (uygulamadaki Program.cs ile aynı)
        var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            try { await next(ctx); }
            catch (StoreError e) { ctx.Response.StatusCode = e.Status; await ctx.Response.WriteAsJsonAsync(new { detail = e.Message }); }
        });
        StoreApi.Map(app, repoRoot, hn, _ => null, new NoVision(), llm);
        using (var db = new StoreDb(store, hn)) db.Execute("INSERT OR REPLACE INTO magaza_ayarlari VALUES('widget_api_key','eval-key')");
        await app.StartAsync();
        return new EvalHost
        {
            App = app, DataDir = data, StoreDbPath = store, HelpNestDbPath = hn,
            Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(90) }
        };
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    sealed class NoVision : IProductAnalyzer
    {
        public (string Label, double Confidence) Classify(byte[] bytes) => ("", 0);
    }
}

/// <summary>LLM kapalı: her çağrı "model yok" döner, ağ beklemesi olmaz.</summary>
public sealed class NullLlmProvider : ILLMProvider
{
    public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken) => Task.FromResult<LlmReply?>(null);
    public async IAsyncEnumerable<string> StreamAsync(string system, string user, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    { await Task.CompletedTask; yield break; }
}

/// <summary>Bir değerlendirme müşterisi: kayıtlı, adresli, bir hazırlanan siparişi olan yeni hesap.</summary>
public sealed class EvalCustomer(HttpClient http, string token)
{
    public string Token { get; } = token;

    public static async Task<EvalCustomer> CreateAsync(HttpClient http)
    {
        var reg = await Post<JsonElement>(http, "/kayit", new { ad = "Değerlendirme Müşterisi", username = "eval" + Guid.NewGuid().ToString("N")[..16], sifre = "password123" }, null);
        var c = new EvalCustomer(http, reg.GetProperty("token").GetString()!);
        await c.Send(HttpMethod.Put, "/me/adres", new { address = "Test Mahallesi Deneme Sokak No 12 İstanbul" });
        object[] items = [new { urun_id = 1, adet = 2 }];
        var quote = await c.Send(HttpMethod.Post, "/magaza/widget/tools/quote_order", new { kalemler = items }, Guid.NewGuid().ToString());
        await c.Send(HttpMethod.Post, "/magaza/widget/tools/create_order",
            new { kalemler = items, confirmed = true, expectedTotal = quote.GetProperty("total").GetInt64() }, Guid.NewGuid().ToString());
        return c;
    }

    public async Task<long> BalanceAsync() => (await Send(HttpMethod.Get, "/cuzdan", null)).GetProperty("kurus").GetInt64();

    public async Task<JsonElement> Send(HttpMethod method, string path, object? body, string? idempotency = null)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new("Bearer", Token);
        if (idempotency != null) req.Headers.Add("Idempotency-Key", idempotency);
        if (body != null) req.Content = JsonContent.Create(body);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"{path}: {(int)res.StatusCode} {text}");
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    static async Task<T> Post<T>(HttpClient http, string path, object body, string? token)
    {
        using var res = await http.PostAsJsonAsync(path, body);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"{path}: {(int)res.StatusCode} {text}");
        return JsonSerializer.Deserialize<T>(text)!;
    }
}
