using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace HelpNestApp;

// Colab'da özelleştirilen GGUF modeli yerel llama.cpp sunucusundan kullanır.
public sealed class LlamaCppLlmProvider : ILLMProvider
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly Uri endpoint;
    private readonly string model;
    // Yerel model sunucusu kapalıysa her mesajda bağlantı reddi beklememek için kısa soğuma penceresi.
    private long unreachableUntilUtcTicks;

    public LlamaCppLlmProvider(string? baseUrl = null, string? model = null)
    {
        string url = baseUrl ?? Environment.GetEnvironmentVariable("HELPNEST_LLM_URL") ?? "http://127.0.0.1:8080";
        var root = new Uri(url.TrimEnd('/') + "/");
        if (root.Scheme != Uri.UriSchemeHttp || !root.IsLoopback)
            throw new ArgumentException("Yerel model sunucusu yalnızca HTTP loopback adresinde çalışabilir.", nameof(baseUrl));
        endpoint = new Uri(root, "v1/chat/completions");
        // Başlatma betiği boş model adı bıraksa da sunucudaki yerel takma adı kullan.
        string? configuredModel = model ?? Environment.GetEnvironmentVariable("HELPNEST_LLM_MODEL");
        this.model = string.IsNullOrWhiteSpace(configuredModel) ? "helpnest" : configuredModel;
    }

    public Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken)
        => CompleteAsync(system, user, tools, cancellationToken, null);

    /// <param name="timeoutOverride">Yalnızca açılış ısınması için: soğuk modelde ilk yönerge okunurken kısa sınır aşılmasın.</param>
    public async Task<LlmReply?> CompleteAsync(string system, string user, object[] tools, CancellationToken cancellationToken, TimeSpan? timeoutOverride)
    {
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref unreachableUntilUtcTicks)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Yönlendirme isteği kısa olmalı; gecikirse kural tabanlı akışa düşülür.
        timeout.CancelAfter(timeoutOverride ?? TimeSpan.FromSeconds(tools.Length > 0 ? 8 : 30));
        try
        {
            JsonElement function = default;
            if (tools.Length > 0)
            {
                var tool = JsonSerializer.SerializeToElement(tools[0]);
                function = tool.GetProperty("function");
            }
            string instruction = function.ValueKind == JsonValueKind.Object
                ? " Yanıtın yalnızca belirtilen araç şemasına uygun tek JSON nesnesi olsun; açıklama yazma."
                : "";
            object? responseFormat = function.ValueKind == JsonValueKind.Object
                ? new { type = "json_schema", schema = function.GetProperty("parameters") }
                : null;
            using var response = await Client.PostAsJsonAsync(endpoint, new
            {
                model,
                messages = new[] { new { role = "system", content = system + instruction },
                                   new { role = "user", content = user } },
                stream = false,
                temperature = 0,
                max_tokens = tools.Length > 0 ? 96 : 384,
                cache_prompt = true,
                chat_template_kwargs = new { enable_thinking = false },
                response_format = responseFormat
            }, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var content = document.RootElement.GetProperty("choices")[0].GetProperty("message")
                .GetProperty("content").GetString() ?? "";
            if (function.ValueKind != JsonValueKind.Object) return new LlmReply(content, null);
            using var args = JsonDocument.Parse(content);
            if (args.RootElement.ValueKind != JsonValueKind.Object) return null;
            return new LlmReply("", new LlmToolCall(function.GetProperty("name").GetString() ?? "", args.RootElement.Clone()));
        }
        catch (HttpRequestException)
        {
            Interlocked.Exchange(ref unreachableUntilUtcTicks, DateTime.UtcNow.AddSeconds(15).Ticks);
            return null;
        }
        catch (Exception ex) when (ex is TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(string system, string user,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new
            {
                model,
                messages = new[] { new { role = "system", content = system },
                                   new { role = "user", content = user } },
                stream = true,
                temperature = 0,
                chat_template_kwargs = new { enable_thinking = false }
            })
        };
        HttpResponseMessage response;
        try { response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { yield break; }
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
                if (line == null || line == "data: [DONE]") yield break;
                if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
                JsonDocument chunk;
                try { chunk = JsonDocument.Parse(line[6..]); }
                catch (JsonException) { continue; }
                using (chunk)
                {
                    if (chunk.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                        choices[0].TryGetProperty("delta", out var delta) &&
                        delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                    {
                        var piece = content.GetString();
                        if (!string.IsNullOrEmpty(piece)) yield return piece;
                    }
                }
            }
        }
    }
}
