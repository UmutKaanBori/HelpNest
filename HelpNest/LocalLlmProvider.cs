using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace HelpNestApp;

public sealed record LlmToolCall(string Name, JsonElement Arguments);
public sealed record LlmReply(string Content, LlmToolCall? ToolCall);

public interface ILLMProvider
{
    Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken);
    IAsyncEnumerable<string> StreamAsync(string system, string user, CancellationToken cancellationToken);
}

// Tek HttpClient ve keep_alive kullanılır; her mesajda modeli yeniden yükleme isteği yapılmaz.
public sealed class OllamaLlmProvider : ILLMProvider
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly string model;
    private readonly Uri endpoint;

    public OllamaLlmProvider(string? model = null, string? baseUrl = null)
    {
        this.model = model ?? Environment.GetEnvironmentVariable("HELPNEST_LLM_MODEL") ?? "";
        var url = baseUrl ?? Environment.GetEnvironmentVariable("HELPNEST_LLM_URL") ?? "http://127.0.0.1:11434";
        endpoint = new Uri(new Uri(url.TrimEnd('/') + "/"), "api/chat");
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(model);

    public async Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken)
    {
        if (!IsConfigured) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(tools.Length > 0 ? 8 : 30));
        try
        {
            using var response = await Client.PostAsJsonAsync(endpoint, new
            {
                model,
                messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
                tools,
                stream = false,
                keep_alive = "60m",
                options = new { temperature = 0.1, num_predict = tools.Length > 0 ? 96 : 384 }
            }, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
            if (!doc.RootElement.TryGetProperty("message", out var message)) return null;
            var content = message.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
            if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
            {
                foreach (var call in calls.EnumerateArray())
                {
                    if (!call.TryGetProperty("function", out var function)) continue;
                    var name = function.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (!function.TryGetProperty("arguments", out var arguments)) continue;
                    // Ollama sürümlerinde arguments nesne veya JSON metni olabilir.
                    if (arguments.ValueKind == JsonValueKind.String)
                    {
                        using var parsed = JsonDocument.Parse(arguments.GetString() ?? "{}");
                        return new LlmReply(content, new LlmToolCall(name, parsed.RootElement.Clone()));
                    }
                    if (arguments.ValueKind == JsonValueKind.Object)
                        return new LlmReply(content, new LlmToolCall(name, arguments.Clone()));
                }
            }
            return new LlmReply(content, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(string system, string user, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!IsConfigured) yield break;
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new
            {
                model,
                messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
                stream = true,
                keep_alive = "60m"
            })
        };
        HttpResponseMessage response;
        try { response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (HttpRequestException) { yield break; }
        using (response)
        {
            if (!response.IsSuccessStatusCode) yield break;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try { line = await reader.ReadLineAsync(cancellationToken); }
                catch (IOException) { yield break; }
                if (line == null) yield break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonDocument document;
                try { document = JsonDocument.Parse(line); }
                catch (JsonException) { continue; }
                using (document)
                {
                    if (document.RootElement.TryGetProperty("message", out var message)
                        && message.TryGetProperty("content", out var content)
                        && content.ValueKind == JsonValueKind.String)
                    {
                        var piece = content.GetString();
                        if (!string.IsNullOrEmpty(piece)) yield return piece;
                    }
                }
            }
        }
    }
}
