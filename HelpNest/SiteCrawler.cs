using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace HelpNestApp;

/// <summary>
/// Site haritası tarayıcısı (eklenti seti Prompt 05): eklentisi olmayan siteler ve demo mağaza için. robots.txt ve sitemap.xml okunur,
/// yalnızca aynı köken (şema + alan adı + port), istekler arasında bekleme, boyut ve sayfa sınırı. SSRF koruması: özel, yerel,
/// bağlantı-yerel ve çok noktaya yayın adresleri engellenir; her yönlendirme ve DNS sonucu yeniden denetlenir. Yerel ağ adreslerine
/// yalnızca geliştirme ortamında, açık izin listesindeki host:port ile gidilir.
/// </summary>
public sealed class SiteCrawler
{
    public const string UserAgent = "HelpNestBot/1.0 (+site ogrenme)";
    public sealed record Skipped(string Url, string Reason);
    public sealed record Result(List<SitePageIn> Pages, List<Skipped> Skips, int Requests);

    readonly Uri start;
    readonly HttpClient http;
    readonly Func<string, CancellationToken, Task<IPAddress[]>> resolve;
    readonly IReadOnlySet<string> devAllow;
    public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(500);
    public int MaxPages { get; init; } = 200;
    public long MaxBytes { get; init; } = 2 * 1024 * 1024;
    public IReadOnlySet<string> SkipKeys { get; init; } = new HashSet<string>();

    /// <summary>IHttpClientFactory'deki adlandırılmış istemci (bkz. Program.cs).</summary>
    public const string HttpClientName = "site-crawler";

    /// <param name="devAllow">Geliştirme ortamında izin verilen yerel host:port listesi (ör. 127.0.0.1:8010). Üretimde boş olmalı.</param>
    /// <param name="http">IHttpClientFactory'den gelen istemci (<see cref="HttpClientName"/>; işleyicisi <see cref="CreateHandler"/>).
    /// Verilmezse tarayıcı kendi istemcisini kurar (testler ve <paramref name="handler"/> ile sahte site).</param>
    public SiteCrawler(string startUrl, IReadOnlySet<string>? devAllow = null, HttpMessageHandler? handler = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null, HttpClient? http = null)
    {
        if (!Uri.TryCreate(startUrl, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || u.UserInfo != "")
            throw new StoreError(400, "Site adresi http(s) ile başlamalı ve kullanıcı bilgisi içermemeli.");
        start = new Uri(u.GetLeftPart(UriPartial.Authority) + "/");
        this.devAllow = devAllow ?? new HashSet<string>();
        this.resolve = resolve ?? ((h, ct) => Dns.GetHostAddressesAsync(h, ct));
        if (http != null) { this.http = http; return; }
        this.http = new HttpClient(handler ?? CreateHandler(this.devAllow));
        ConfigureClient(this.http);
    }

    /// <summary>Tarayıcı istemcisinin ortak ayarları: 20 sn zaman aşımı ve bot kimliği.</summary>
    public static void ConfigureClient(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(20);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    /// <summary>Geliştirme ortamında HELPNEST_CRAWL_ALLOW ile verilen yerel host:port izin listesi; üretimde her zaman boş.</summary>
    public static IReadOnlySet<string> DevAllowFromEnv(bool development) => development
        ? (Environment.GetEnvironmentVariable("HELPNEST_CRAWL_ALLOW") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => s.ToLowerInvariant()).ToHashSet()
        : new HashSet<string>();

    /// <summary>
    /// SSRF korumalı bağlantı işleyicisi: yönlendirme ve çerez yok; DNS yeniden bağlama (rebinding) koruması için
    /// bağlanılan adres de bağlantı anında denetlenir. IHttpClientFactory bu işleyiciyi havuzda tutup belirli aralıklarla yeniler.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(IReadOnlySet<string> allow) => new()
    {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = async (ctx, ct) =>
        {
            var ep = ctx.DnsEndPoint;
            var addrs = IPAddress.TryParse(ep.Host.Trim('[', ']'), out var lit) ? [lit] : await Dns.GetHostAddressesAsync(ep.Host, ct);
            bool allowed = allow.Contains($"{ep.Host}:{ep.Port}".ToLowerInvariant());
            var target = addrs.FirstOrDefault(a => allowed || !IsBlockedAddress(a)) ?? throw new HttpRequestException("SSRF koruması: engelli adres");
            var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(target, ep.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        },
    };

    /// <summary>Engellenen adres: döngü, özel ağlar, bağlantı-yerel (bulut meta veri 169.254.169.254 dahil), CGNAT, çok noktaya yayın, belirsiz.</summary>
    public static bool IsBlockedAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 0 || b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (b[0] & 0xfe) == 0xfc;
        }
        return true;
    }

    /// <summary>Hedef adres denetimi (her istek ve yönlendirmede). İzin yoksa açıklamalı hata metni döner.</summary>
    public async Task<string?> CheckTargetAsync(Uri uri, CancellationToken ct)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "yalnızca http(s)";
        if (!SameOrigin(uri)) return "başka alan adı";
        string hostPort = $"{uri.Host}:{uri.Port}".ToLowerInvariant();
        IPAddress[] addresses;
        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var literal)) addresses = [literal];
        else
        {
            if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
                return devAllow.Contains(hostPort) ? null : "yerel ağ adı engellendi";
            try { addresses = await resolve(uri.Host, ct); } catch (SocketException) { return "alan adı çözülemedi"; }
            if (addresses.Length == 0) return "alan adı çözülemedi";
        }
        if (addresses.Any(IsBlockedAddress) && !devAllow.Contains(hostPort)) return "özel/yerel ağ adresi engellendi (SSRF koruması)";
        return null;
    }

    bool SameOrigin(Uri u) => u.Scheme == start.Scheme && u.Host.Equals(start.Host, StringComparison.OrdinalIgnoreCase) && u.Port == start.Port;

    // WooCommerce sepet/ödeme/hesap ve yönetim sayfaları hiç alınmaz.
    static readonly Regex NeverPaths = new(@"^/(cart|sepet|checkout|odeme|my-account|hesabim|hesap|wp-admin|wp-login\.php|wp-json|feed|magaza-yonetim|magaza/yonetim)(/|$)|[?&](add-to-cart|wc-ajax)=",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static bool IsNeverPath(Uri u) => NeverPaths.IsMatch(u.PathAndQuery);

    // ---------- robots.txt ----------
    public sealed class Robots
    {
        readonly List<(bool Allow, string Rule)> rules = [];
        public List<string> Sitemaps { get; } = [];
        public static Robots Parse(string text)
        {
            var r = new Robots();
            var groups = new List<(List<string> Agents, List<(bool, string)> Rules)>();
            (List<string> Agents, List<(bool, string)> Rules)? cur = null;
            bool lastWasAgent = false;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Split('#')[0].Trim();
                int c = line.IndexOf(':');
                if (c <= 0) continue;
                string field = line[..c].Trim().ToLowerInvariant(), value = line[(c + 1)..].Trim();
                if (field == "sitemap") { r.Sitemaps.Add(value); continue; }
                if (field == "user-agent")
                {
                    if (cur == null || !lastWasAgent) { cur = ([], []); groups.Add(cur.Value); }
                    cur.Value.Agents.Add(value.ToLowerInvariant());
                    lastWasAgent = true;
                    continue;
                }
                lastWasAgent = false;
                if (cur == null) continue;
                if (field == "disallow" && value != "") cur.Value.Rules.Add((false, value));
                else if (field == "allow" && value != "") cur.Value.Rules.Add((true, value));
            }
            var mine = groups.FirstOrDefault(g => g.Agents.Any(a => a != "*" && "helpnestbot".StartsWith(a, StringComparison.Ordinal)));
            if (mine.Agents == null) mine = groups.FirstOrDefault(g => g.Agents.Contains("*"));
            if (mine.Rules != null) r.rules.AddRange(mine.Rules);
            return r;
        }
        static bool Match(string rule, string path)
        {
            string pattern = "^" + Regex.Escape(rule).Replace("\\*", ".*");
            if (pattern.EndsWith("\\$", StringComparison.Ordinal)) pattern = pattern[..^2] + "$";
            return Regex.IsMatch(path, pattern);
        }
        /// <summary>En uzun eşleşen kural kazanır; eşitlikte Allow (RFC 9309).</summary>
        public bool Allowed(string pathAndQuery)
        {
            var best = rules.Where(x => Match(x.Rule, pathAndQuery)).OrderByDescending(x => x.Rule.Length).ThenByDescending(x => x.Allow).FirstOrDefault();
            return best.Rule == null || best.Allow;
        }
    }

    async Task<(HttpStatusCode Status, string Body, string ContentType, string RobotsHeader, Uri Final)?> GetAsync(Uri uri, List<Skipped> skips, CancellationToken ct)
    {
        for (int hop = 0; hop < 5; hop++)
        {
            if (await CheckTargetAsync(uri, ct) is { } why) { skips.Add(new(uri.ToString(), why)); return null; }
            using var res = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } loc)
            {
                uri = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                continue;
            }
            if (res.Content.Headers.ContentLength > MaxBytes) { skips.Add(new(uri.ToString(), "boyut sınırı")); return null; }
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            var buf = new MemoryStream();
            var chunk = new byte[16384];
            int n;
            while ((n = await stream.ReadAsync(chunk, ct)) > 0)
            {
                buf.Write(chunk, 0, n);
                if (buf.Length > MaxBytes) { skips.Add(new(uri.ToString(), "boyut sınırı")); return null; }
            }
            string robotsHeader = res.Headers.TryGetValues("X-Robots-Tag", out var xr) ? string.Join(",", xr) : "";
            return (res.StatusCode, Encoding.UTF8.GetString(buf.ToArray()), res.Content.Headers.ContentType?.MediaType ?? "", robotsHeader, uri);
        }
        skips.Add(new(uri.ToString(), "çok fazla yönlendirme"));
        return null;
    }

    static readonly Regex Loc = new(@"<loc>\s*([^<\s]+)\s*</loc>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex MetaRobots = new(@"<meta[^>]+name\s*=\s*[""']robots[""'][^>]*content\s*=\s*[""']([^""']*)[""']|<meta[^>]+content\s*=\s*[""']([^""']*)[""'][^>]*name\s*=\s*[""']robots[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex TitleTag = new(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex MainTag = new(@"<(main|article)\b[^>]*>(.*)</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex BodyTag = new(@"<body\b[^>]*>(.*)</body\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public async Task<Result> CrawlAsync(CancellationToken ct = default)
    {
        var pages = new List<SitePageIn>();
        var skips = new List<Skipped>();
        int requests = 0;
        async Task Pause() { if (requests > 0 && Delay > TimeSpan.Zero) await Task.Delay(Delay, ct); requests++; }

        await Pause();
        var robotsRes = await GetAsync(new Uri(start, "/robots.txt"), skips, ct);
        var robots = robotsRes is { Status: HttpStatusCode.OK } rr ? Robots.Parse(rr.Body) : Robots.Parse("");
        var sitemapQueue = new Queue<Uri>(robots.Sitemaps.Select(s => Uri.TryCreate(s, UriKind.Absolute, out var u) ? u : null).Where(u => u != null && SameOrigin(u))!);
        if (sitemapQueue.Count == 0) sitemapQueue.Enqueue(new Uri(start, "/sitemap.xml"));
        var urls = new List<Uri>();
        var seenMaps = new HashSet<string>();
        while (sitemapQueue.Count > 0 && seenMaps.Count < 10)
        {
            var map = sitemapQueue.Dequeue();
            if (!seenMaps.Add(map.ToString())) continue;
            await Pause();
            var res = await GetAsync(map, skips, ct);
            if (res is not { Status: HttpStatusCode.OK } ok) continue;
            bool index = ok.Body.Contains("<sitemapindex", StringComparison.OrdinalIgnoreCase);
            foreach (Match m in Loc.Matches(ok.Body))
            {
                if (!Uri.TryCreate(WebUtility.HtmlDecode(m.Groups[1].Value), UriKind.Absolute, out var u)) continue;
                if (!SameOrigin(u)) { skips.Add(new(u.ToString(), "başka alan adı")); continue; }
                if (index) sitemapQueue.Enqueue(u); else if (!urls.Contains(u)) urls.Add(u);
            }
        }
        if (urls.Count == 0) urls.Add(start);

        foreach (var u in urls)
        {
            if (pages.Count >= MaxPages) { skips.Add(new(u.ToString(), "sayfa sınırı")); continue; }
            if (IsNeverPath(u)) { skips.Add(new(u.ToString(), "sepet/ödeme/hesap sayfası")); continue; }
            if (!robots.Allowed(u.PathAndQuery)) { skips.Add(new(u.ToString(), "robots.txt izin vermiyor")); continue; }
            string key = "url:" + u.AbsolutePath.TrimEnd('/');
            if (key == "url:") key = "url:/";
            if (SkipKeys.Contains(key)) { skips.Add(new(u.ToString(), "sahip hariç tuttu")); continue; }
            await Pause();
            var res = await GetAsync(u, skips, ct);
            if (res == null) continue;
            if (res.Value.Status != HttpStatusCode.OK) { skips.Add(new(u.ToString(), "HTTP " + (int)res.Value.Status)); continue; }
            if (!res.Value.ContentType.Contains("html", StringComparison.OrdinalIgnoreCase)) { skips.Add(new(u.ToString(), "HTML değil")); continue; }
            string html = res.Value.Body;
            var meta = MetaRobots.Match(html);
            bool noindex = res.Value.RobotsHeader.Contains("noindex", StringComparison.OrdinalIgnoreCase)
                || (meta.Success && (meta.Groups[1].Value + meta.Groups[2].Value).Contains("noindex", StringComparison.OrdinalIgnoreCase));
            string title = TitleTag.Match(html) is { Success: true } t ? Regex.Replace(WebUtility.HtmlDecode(t.Groups[1].Value), @"\s+", " ").Trim() : u.AbsolutePath;
            title = Regex.Replace(title, @"\s+[·|–-]\s+[^·|–-]+$", "").Trim();
            string kind = Regex.IsMatch(html, @"og:type""\s+content=""product|single-product|itemtype=""https?://schema.org/Product", RegexOptions.IgnoreCase) || Regex.IsMatch(u.AbsolutePath, "/(urun|product)/")
                ? "product" : Regex.IsMatch(u.AbsolutePath, "/(blog|yazi)/") || Regex.IsMatch(html, @"og:type""\s+content=""article", RegexOptions.IgnoreCase) ? "post" : "page";
            string body = MainTag.Match(html) is { Success: true } mm ? mm.Groups[2].Value : BodyTag.Match(html) is { Success: true } bb ? bb.Groups[1].Value : html;
            // İçerik içindeki <h1> sayfa başlığını tekrarlar; bölüm başlığı sayılmaz.
            body = Regex.Replace(body, @"<h1\b[^>]*>.*?</h1\s*>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            pages.Add(new SitePageIn(key, u.ToString(), title, kind, body, noindex));
        }
        return new(pages, skips, requests);
    }
}
