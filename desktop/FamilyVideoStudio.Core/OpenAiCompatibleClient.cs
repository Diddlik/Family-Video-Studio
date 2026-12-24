using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FamilyVideoStudio.Core;

/// <summary>
/// Client for local OpenAI-compatible inference servers (Strata, LM Studio, llama-server, vLLM, etc.).
/// Speaks GET /v1/models and POST /v1/chat/completions with base64 vision images.
/// </summary>
public sealed class OpenAiCompatibleClient : IOllamaClient
{
    private readonly HttpClient _http;
    private readonly string? _apiKey;
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _capabilities = new(StringComparer.OrdinalIgnoreCase);

    public string BaseUrl { get; }

    public OpenAiCompatibleClient(
        string baseUrl = "http://127.0.0.1:47831",
        string? apiKey = null,
        HttpMessageHandler? handler = null)
    {
        BaseUrl = NormalizeBaseUrl(baseUrl);
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public static string NormalizeBaseUrl(string? baseUrl)
    {
        var trimmed = (baseUrl ?? "http://127.0.0.1:47831").Trim().TrimEnd('/');
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^3].TrimEnd('/');
        return trimmed;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, $"{BaseUrl}{relativePath}")
        {
            Content = content,
        };
        if (_apiKey is not null)
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        return req;
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(4));

        using var request = CreateRequest(HttpMethod.Get, "/v1/models");
        using var response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);

        var models = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idEl) || idEl.GetString() is not { Length: > 0 } id)
                    continue;
                models.Add(id);
                _capabilities[id] = ParseCapabilities(item, id);
            }
        }

        return models
            .OrderByDescending(IsVisionCapable)
            .ThenBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool IsVisionCapable(string modelId) =>
        _capabilities.TryGetValue(modelId, out var caps)
            ? caps.Contains("vision", StringComparer.OrdinalIgnoreCase)
            : OllamaClient.IsLikelyVisionModel(modelId);

    private static IReadOnlyList<string> ParseCapabilities(JsonElement modelElement, string modelId)
    {
        if (modelElement.TryGetProperty("architecture", out var arch)
            && arch.ValueKind == JsonValueKind.Object
            && arch.TryGetProperty("input_modalities", out var mods)
            && mods.ValueKind == JsonValueKind.Array)
        {
            var caps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mods.EnumerateArray())
            {
                var value = m.GetString();
                if (string.Equals(value, "text", StringComparison.OrdinalIgnoreCase))
                    caps.Add("completion");
                else if (string.Equals(value, "image", StringComparison.OrdinalIgnoreCase))
                    caps.Add("vision");
            }
            if (caps.Count > 0)
                return caps.ToList();
        }

        return OllamaClient.IsLikelyVisionModel(modelId)
            ? ["completion", "vision"]
            : ["completion"];
    }

    public async Task<IReadOnlyList<string>> GetCapabilitiesAsync(string model, CancellationToken ct = default)
    {
        if (_capabilities.TryGetValue(model, out var cached))
            return cached;

        try
        {
            await ListModelsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            // Fall back to name heuristic below.
        }

        if (_capabilities.TryGetValue(model, out cached))
            return cached;

        return OllamaClient.IsLikelyVisionModel(model)
            ? ["completion", "vision"]
            : ["completion"];
    }

    public async Task<string> ChatJsonAsync(
        string model,
        string systemPrompt,
        string userPrompt,
        IReadOnlyList<byte[]>? jpegImages = null,
        CancellationToken ct = default)
    {
        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt },
        };

        if (jpegImages is { Count: > 0 })
        {
            var parts = new List<object>
            {
                new { type = "text", text = userPrompt },
            };
            foreach (var img in jpegImages)
            {
                parts.Add(new
                {
                    type = "image_url",
                    image_url = new { url = $"data:image/jpeg;base64,{Convert.ToBase64String(img)}" },
                });
            }
            messages.Add(new { role = "user", content = parts });
        }
        else
        {
            messages.Add(new { role = "user", content = userPrompt });
        }

        var fullPayload = new
        {
            model,
            temperature = 0.2,
            response_format = new { type = "json_object" },
            chat_template_kwargs = new { enable_thinking = false },
            messages,
        };

        using var response = await SendChatRequestAsync(fullPayload, ct).ConfigureAwait(false);
        HttpResponseMessage activeResponse = response;
        HttpResponseMessage? retryResponse = null;

        try
        {
            if (activeResponse.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            {
                var minimalPayload = new
                {
                    model,
                    temperature = 0.2,
                    messages,
                };
                retryResponse = await SendChatRequestAsync(minimalPayload, ct).ConfigureAwait(false);
                activeResponse = retryResponse;
            }

            if (!activeResponse.IsSuccessStatusCode)
            {
                var errBody = await activeResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                throw new InvalidOperationException($"KI-Server-Fehler ({(int)activeResponse.StatusCode}): {errBody}");
            }

            await using var stream = await activeResponse.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("message", out var msg))
            {
                var text = ReadMessageContent(msg);
                if (!string.IsNullOrWhiteSpace(text))
                    return OllamaClient.ExtractJsonObject(text) ?? text.Trim();

                foreach (var fallbackField in new[] { "reasoning_content", "reasoning" })
                {
                    if (msg.TryGetProperty(fallbackField, out var rEl) && rEl.ValueKind == JsonValueKind.String
                        && OllamaClient.ExtractJsonObject(rEl.GetString()) is { } fromReasoning)
                    {
                        return fromReasoning;
                    }
                }
                return "";
            }

            throw new InvalidOperationException("Der KI-Server lieferte keine gültige Antwort.");
        }
        finally
        {
            retryResponse?.Dispose();
        }
    }

    private async Task<HttpResponseMessage> SendChatRequestAsync(object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var request = CreateRequest(HttpMethod.Post, "/v1/chat/completions", content);
        return await _http.SendAsync(request, ct).ConfigureAwait(false);
    }

    private static string? ReadMessageContent(JsonElement msg)
    {
        if (!msg.TryGetProperty("content", out var contentEl))
            return null;

        if (contentEl.ValueKind == JsonValueKind.String)
            return contentEl.GetString();

        if (contentEl.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in contentEl.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object
                    && part.TryGetProperty("text", out var textEl)
                    && textEl.ValueKind == JsonValueKind.String)
                {
                    sb.Append(textEl.GetString());
                }
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        return null;
    }

    public Task PullModelAsync(
        string model,
        IProgress<OllamaPullProgress>? progress = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Modelle können nur über Ollama direkt heruntergeladen werden. Lade das Modell direkt im OpenAI-kompatiblen Server (z. B. Strata).");
}
