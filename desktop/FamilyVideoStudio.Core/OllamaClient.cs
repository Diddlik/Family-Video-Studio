using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

public sealed record OllamaPullProgress(
    string Status,
    double Percent,
    long CompletedBytes,
    long TotalBytes,
    double BytesPerSecond = 0)
{
    public string FormatText()
    {
        if (TotalBytes > 0)
        {
            var doneGb = CompletedBytes / (1024.0 * 1024.0 * 1024.0);
            var totalGb = TotalBytes / (1024.0 * 1024.0 * 1024.0);
            var pct = Math.Clamp((int)Math.Round(Percent), 0, 100);
            var speed = BytesPerSecond >= 1024 * 1024
                ? $" · {BytesPerSecond / (1024.0 * 1024.0):0.0} MB/s"
                : (BytesPerSecond >= 1024 ? $" · {BytesPerSecond / 1024.0:0} KB/s" : "");
            return $"{Status} · {pct} % ({doneGb:0.00} / {totalGb:0.00} GB{speed})";
        }
        return Status;
    }
}

public interface IOllamaClient
{
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default);

    Task<string> ChatJsonAsync(
        string model,
        string systemPrompt,
        string userPrompt,
        IReadOnlyList<byte[]>? jpegImages = null,
        CancellationToken ct = default);

    Task PullModelAsync(
        string model,
        IProgress<OllamaPullProgress>? progress = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetCapabilitiesAsync(string model, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}

public sealed class OllamaClient : IOllamaClient
{
    private static readonly string[] VisionHints = ["vl", "vision", "llava", "gemma3", "minicpm", "moondream", "pixtral", "bakllava"];

    private readonly HttpClient _http;
    public string BaseUrl { get; }

    public OllamaClient(string baseUrl = "http://127.0.0.1:11434", HttpMessageHandler? handler = null)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public static bool IsLikelyVisionModel(string modelName) =>
        VisionHints.Any(h => modelName.Contains(h, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(4));

        var response = await _http.GetAsync($"{BaseUrl}/api/tags", cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);

        var models = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var nameEl) && nameEl.GetString() is { Length: > 0 } name)
                    models.Add(name);
            }
        }

        // Prefer vision-capable models at the top of the list.
        return models
            .OrderByDescending(IsLikelyVisionModel)
            .ThenBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();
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
            messages.Add(new
            {
                role = "user",
                content = userPrompt,
                images = jpegImages.Select(Convert.ToBase64String).ToArray(),
            });
        }
        else
        {
            messages.Add(new { role = "user", content = userPrompt });
        }

        var payload = new
        {
            model,
            stream = false,
            format = "json",
            // Thinking models (qwen3 family) otherwise fill the context with reasoning and return empty content.
            think = false,
            messages,
            options = new { temperature = 0.2, num_ctx = 8192 },
        };

        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync($"{BaseUrl}/api/chat", content, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new InvalidOperationException($"Ollama-Fehler ({(int)response.StatusCode}): {errBody}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("message", out var msg))
        {
            var text = msg.TryGetProperty("content", out var textEl) ? textEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
            // Some thinking models put the whole answer into the reasoning field.
            var thinking = msg.TryGetProperty("thinking", out var thinkEl) ? thinkEl.GetString() : null;
            if (thinking is not null && ExtractJsonObject(thinking) is { } fromThinking) return fromThinking;
            return "";
        }
        throw new InvalidOperationException("Ollama lieferte keine gültige Antwort.");
    }

    /// <summary>What the model can do according to Ollama (e.g. completion, vision, thinking). Empty if unknown.</summary>
    public async Task<IReadOnlyList<string>> GetCapabilitiesAsync(string model, CancellationToken ct = default)
    {
        try
        {
            using var content = new StringContent(JsonSerializer.Serialize(new { model }), Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync($"{BaseUrl}/api/show", content, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return [];
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("capabilities", out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
            return arr.EnumerateArray().Select(e => e.GetString()).OfType<string>().ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return [];
        }
    }

    /// <summary>
    /// The model for the direction step. Thinking models spend their whole context on reasoning for the long
    /// direction prompt and return nothing, so an installed model without thinking is preferred.
    /// </summary>
    public static string PickDirectorModel(
        string selected,
        IReadOnlyList<string> installed,
        IReadOnlyDictionary<string, IReadOnlyList<string>> capabilities)
    {
        static bool Thinks(IReadOnlyDictionary<string, IReadOnlyList<string>> caps, string m) =>
            caps.TryGetValue(m, out var c) && c.Contains("thinking");
        static bool Known(IReadOnlyDictionary<string, IReadOnlyList<string>> caps, string m) =>
            caps.TryGetValue(m, out var c) && c.Count > 0;

        if (!Thinks(capabilities, selected)) return selected;
        return installed.FirstOrDefault(m => m != selected && Known(capabilities, m) && !Thinks(capabilities, m)) ?? selected;
    }

    /// <summary>
    /// The model for the scene analysis: it must see images, and thinking models overflow their context with
    /// several images. Prefers an installed vision model without thinking; otherwise keeps the selection.
    /// </summary>
    public static string PickVisionModel(
        string selected,
        IReadOnlyList<string> installed,
        IReadOnlyDictionary<string, IReadOnlyList<string>> capabilities)
    {
        static bool Has(IReadOnlyDictionary<string, IReadOnlyList<string>> caps, string m, string cap) =>
            caps.TryGetValue(m, out var c) && c.Contains(cap);
        if (!Has(capabilities, selected, "thinking")) return selected;
        return installed.FirstOrDefault(m => m != selected && Has(capabilities, m, "vision") && !Has(capabilities, m, "thinking")) ?? selected;
    }

    /// <summary>The outermost JSON object in a model answer (strips code fences and prose), or null if there is none.</summary>
    public static string? ExtractJsonObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : null;
    }

    public async Task PullModelAsync(
        string model,
        IProgress<OllamaPullProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("Ein Modellname ist erforderlich.", nameof(model));

        var payload = JsonSerializer.Serialize(new { name = model.Trim(), stream = true });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/pull")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new InvalidOperationException($"Modell-Download fehlgeschlagen ({(int)response.StatusCode}): {err}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastReportMs = -500;
        long speedSampleBytes = 0;
        long speedSampleMs = 0;
        double currentBps = 0;
        string? lastDigest = null;
        string? lastStatus = null;

        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var errEl) && errEl.GetString() is { Length: > 0 } errMsg)
                throw new InvalidOperationException($"Ollama-Fehler: {errMsg}");

            var status = root.TryGetProperty("status", out var sEl) ? (sEl.GetString() ?? "Lade …") : "Lade …";
            var digest = root.TryGetProperty("digest", out var dEl) ? dEl.GetString() : null;
            long completed = root.TryGetProperty("completed", out var cEl) && cEl.ValueKind == JsonValueKind.Number ? cEl.GetInt64() : 0;
            long total = root.TryGetProperty("total", out var tEl) && tEl.ValueKind == JsonValueKind.Number ? tEl.GetInt64() : 0;
            var pct = total > 0 ? completed / (double)total * 100.0 : (status == "success" ? 100.0 : 0.0);

            var nowMs = sw.ElapsedMilliseconds;
            if (digest != lastDigest)
            {
                lastDigest = digest;
                speedSampleBytes = completed;
                speedSampleMs = nowMs;
                currentBps = 0;
            }
            else if (nowMs - speedSampleMs >= 400 && completed >= speedSampleBytes)
            {
                currentBps = (completed - speedSampleBytes) / ((nowMs - speedSampleMs) / 1000.0);
                speedSampleBytes = completed;
                speedSampleMs = nowMs;
            }

            var statusChanged = status != lastStatus;
            var isTerminal = status == "success" || (total > 0 && completed >= total);
            if (statusChanged || isTerminal || nowMs - lastReportMs >= 100)
            {
                lastStatus = status;
                lastReportMs = nowMs;
                progress?.Report(new OllamaPullProgress(status, pct, completed, total, currentBps));
            }
        }
    }
}
