using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

/// <summary>
/// Prompt 11 yük testi (açık döngü): N mağaza, dakikada M widget mesajı, mesajların bir kısmı katalog aracını çağırır.
/// Çalışan sunucuya karşı: dotnet run --project tests/IntegrationTests.csproj -- --load
/// Ortam: HELPNEST_LOAD_URL, HELPNEST_LOAD_STORES (50), HELPNEST_LOAD_PER_MINUTE (1000), HELPNEST_LOAD_SECONDS (120),
/// HELPNEST_LOAD_TOOL_SHARE (0.1), HELPNEST_LOAD_PID (sunucu süreci; CPU/bellek örneklemesi için).
/// Sunucu HELPNEST_RATE_CHAT ve HELPNEST_RATE_AUTH yüksek ayarlanarak başlatılmalı (tek IP'den yük gelir).
/// </summary>
static class LoadTest
{
    static int Env(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v > 0 ? v : fallback;

    public static async Task<int> Run()
    {
        string url = Environment.GetEnvironmentVariable("HELPNEST_LOAD_URL") ?? "http://127.0.0.1:5095";
        int stores = Env("HELPNEST_LOAD_STORES", 50), perMinute = Env("HELPNEST_LOAD_PER_MINUTE", 1000), seconds = Env("HELPNEST_LOAD_SECONDS", 120);
        double toolShare = double.TryParse(Environment.GetEnvironmentVariable("HELPNEST_LOAD_TOOL_SHARE"), System.Globalization.CultureInfo.InvariantCulture, out var ts) ? ts : 0.1;
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 256, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };

        var pdf = new PdfDocumentBuilder(); var page = pdf.AddPage(PageSize.A4); var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("Returns are accepted within fourteen days. Shipping is free above 500 TL. Payment by credit card.", 12, new PdfPoint(40, 750), font);
        byte[] policy = pdf.Build();

        // Kurulum: mağaza sahibi kaydı + PDF + widget anahtarı + mağaza başına 10 görüşme.
        var setup = Stopwatch.StartNew();
        var keys = new ConcurrentBag<(string Key, string[] Tickets)>();
        var setupFailures = new ConcurrentBag<string>();
        using (var gate = new SemaphoreSlim(4))
        {
            await Task.WhenAll(Enumerable.Range(0, stores).Select(async i =>
            {
                await gate.WaitAsync();
                try
                {
                    using var owner = new HttpClient { BaseAddress = http.BaseAddress, Timeout = TimeSpan.FromSeconds(60) };
                    var regSw = Stopwatch.StartNew();
                    using var regRes = await owner.PostAsJsonAsync("/api/auth/register", new { fullName = "Load Owner", storeName = $"Load {i}", username = $"load-{i}-{Guid.NewGuid():N}", password = "load-password-123" });
                    // Kurulum hatası ölçümün parçasıdır: kaydedilir, o mağaza yük dışında kalır.
                    if (!regRes.IsSuccessStatusCode) { setupFailures.Add($"register HTTP {(int)regRes.StatusCode} ({regSw.Elapsed.TotalSeconds:F1} sn)"); return; }
                    var reg = await regRes.Content.ReadFromJsonAsync<JsonElement>();
                    owner.DefaultRequestHeaders.Authorization = new("Bearer", reg.GetProperty("token").GetString());
                    using (var form = new MultipartFormDataContent()) { form.Add(new ByteArrayContent(policy), "file", "policy.pdf"); (await owner.PostAsync("/api/policies/pdf", form)).EnsureSuccessStatusCode(); }
                    string key = (await owner.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("store").GetProperty("widgetKey").GetString()!;
                    var tickets = new List<string>();
                    for (int t = 0; t < 10; t++)
                        tickets.Add((await (await http.PostAsJsonAsync("/api/widget/start", new { key })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticketId").GetString()!);
                    keys.Add((key, tickets.ToArray()));
                }
                finally { gate.Release(); }
            }));
        }
        double setupSec = setup.Elapsed.TotalSeconds;
        Console.WriteLine($"Kurulum: {keys.Count} mağaza, {setupSec:F0} sn, {setupFailures.Count} hata");
        var storeList = keys.ToArray();
        string[] tool = ["Domates var mı?", "Muz fiyatı ne kadar?", "Elma stokta mı?"];
        string[] policyQ = ["İade süresi kaç gün?", "Kaç TL üzeri kargo ücretsiz?", "Hangi ödeme yöntemleri var?", "Kargo ne kadar sürer?", "Ürünü nasıl iade ederim?"];

        // CPU/bellek örneklemesi (sunucu PID'i verilirse).
        var samples = new ConcurrentQueue<(double Cpu, long Mb)>();
        using var stop = new CancellationTokenSource();
        Task sampler = Task.CompletedTask;
        if (int.TryParse(Environment.GetEnvironmentVariable("HELPNEST_LOAD_PID"), out var pid))
            sampler = Task.Run(async () =>
            {
                var proc = Process.GetProcessById(pid);
                var lastCpu = proc.TotalProcessorTime; var lastAt = DateTime.UtcNow;
                while (!stop.IsCancellationRequested)
                {
                    try { await Task.Delay(2000, stop.Token); } catch (OperationCanceledException) { break; }
                    proc.Refresh();
                    var cpu = proc.TotalProcessorTime; var at = DateTime.UtcNow;
                    samples.Enqueue(((cpu - lastCpu).TotalMilliseconds / (at - lastAt).TotalMilliseconds / Environment.ProcessorCount * 100, proc.WorkingSet64 / 1024 / 1024));
                    lastCpu = cpu; lastAt = at;
                }
            });

        int total = perMinute * seconds / 60;
        double intervalMs = 60000.0 / perMinute;
        var results = new ConcurrentBag<(bool Tool, int Status, double Ms)>();
        var rnd = new Random(7);
        var plan = Enumerable.Range(0, total).Select(i => (At: i * intervalMs, Store: rnd.Next(storeList.Length), Ticket: rnd.Next(10), Tool: rnd.NextDouble() < toolShare, Q: rnd.Next(5))).ToArray();
        var run = Stopwatch.StartNew();
        var inflight = new List<Task>(total);
        foreach (var p in plan)
        {
            double wait = p.At - run.Elapsed.TotalMilliseconds;
            if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(wait));
            var (key, tickets) = storeList[p.Store];
            string message = p.Tool ? tool[p.Q % tool.Length] : policyQ[p.Q];
            inflight.Add(Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                int status;
                try { using var r = await http.PostAsJsonAsync("/api/widget/chat", new { key, ticketId = tickets[p.Ticket], message }); await r.Content.ReadAsByteArrayAsync(); status = (int)r.StatusCode; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { status = 0; }
                results.Add((p.Tool, status, sw.Elapsed.TotalMilliseconds));
            }));
        }
        await Task.WhenAll(inflight);
        double elapsed = run.Elapsed.TotalSeconds;
        stop.Cancel(); await sampler;

        static double Pct(List<double> xs, double q) => xs.Count == 0 ? double.NaN : xs[Math.Clamp((int)Math.Ceiling(q * xs.Count) - 1, 0, xs.Count - 1)];
        object Summary(IEnumerable<(bool Tool, int Status, double Ms)> rs)
        {
            var list = rs.ToList(); var ms = list.Select(r => r.Ms).OrderBy(x => x).ToList();
            return new { count = list.Count, errors = list.Count(r => r.Status is 0 or >= 500), non2xx = list.Count(r => r.Status is < 200 or >= 300),
                p50 = Math.Round(Pct(ms, 0.50), 1), p95 = Math.Round(Pct(ms, 0.95), 1), p99 = Math.Round(Pct(ms, 0.99), 1), max = Math.Round(ms.LastOrDefault(), 1) };
        }
        var report = new
        {
            measuredAt = DateTime.UtcNow.ToString("O"), url, storesRequested = stores, stores = storeList.Length, setupSeconds = Math.Round(setupSec, 1),
            setupFailures = setupFailures.ToArray(), perMinute, seconds, toolShare,
            sent = total, elapsedSeconds = Math.Round(elapsed, 1), achievedPerMinute = Math.Round(results.Count / elapsed * 60, 0),
            all = Summary(results), toolCalls = Summary(results.Where(r => r.Tool)), policy = Summary(results.Where(r => !r.Tool)),
            statusCodes = results.GroupBy(r => r.Status).OrderBy(g => g.Key).ToDictionary(g => g.Key.ToString(), g => g.Count()),
            server = samples.IsEmpty ? null : new { cpuPercentAvg = Math.Round(samples.Average(s => s.Cpu), 1), cpuPercentMax = Math.Round(samples.Max(s => s.Cpu), 1), memoryMbMax = samples.Max(s => s.Mb), cores = Environment.ProcessorCount },
            machine = $"{Environment.OSVersion}, {Environment.ProcessorCount} mantıksal çekirdek, .NET {Environment.Version}",
        };
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Directory.CreateDirectory(Path.Combine("eval", "results"));
        File.WriteAllText(Path.Combine("eval", "results", "load-latest.json"), json);
        Console.WriteLine(json);
        return 0;
    }
}
