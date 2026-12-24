using System.Net;
using System.Text;
using System.Text.Json;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class AiSettingsAndOpenAiClientTests : IDisposable
{
    private readonly string _tempDir;

    public AiSettingsAndOpenAiClientTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-settings-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return responder(request, body);
        }
    }

    [Fact]
    public async Task OpenAiCompatibleClient_ListModelsAndCapabilities_ParsesStrataFormat()
    {
        const string strataModelsJson = """
            {
              "object": "list",
              "data": [
                {
                  "id": "qwen4-35b-a3b-ud-iq4_xs",
                  "object": "model",
                  "owned_by": "strata",
                  "architecture": {
                    "input_modalities": ["text", "image"],
                    "output_modalities": ["text"]
                  }
                }
              ]
            }
            """;

        using var handler = new StubHandler((req, _) =>
        {
            Assert.Equal("/v1/models", req.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(strataModelsJson, Encoding.UTF8, "application/json"),
            };
        });

        var client = new OpenAiCompatibleClient("http://127.0.0.1:47831", handler: handler);
        var models = await client.ListModelsAsync();
        Assert.Equal(["qwen4-35b-a3b-ud-iq4_xs"], models);

        var caps = await client.GetCapabilitiesAsync("qwen4-35b-a3b-ud-iq4_xs");
        Assert.Contains("completion", caps);
        Assert.Contains("vision", caps);
    }

    [Fact]
    public async Task OpenAiCompatibleClient_NormalizesTrailingV1InBaseUrl()
    {
        string? seenPath = null;
        using var handler = new StubHandler((req, _) =>
        {
            seenPath = req.RequestUri!.AbsolutePath;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"object\":\"list\",\"data\":[]}", Encoding.UTF8, "application/json"),
            };
        });

        var client = new OpenAiCompatibleClient("http://127.0.0.1:47831/v1/", handler: handler);
        await client.ListModelsAsync();
        Assert.Equal("/v1/models", seenPath);
    }

    [Fact]
    public async Task OpenAiCompatibleClient_ChatJsonAsync_SendsVisionImageDisablesThinkingAndFallsBackToReasoning()
    {
        string? capturedAuth = null;
        string? capturedBody = null;
        using var handler = new StubHandler((req, body) =>
        {
            Assert.Equal("/v1/chat/completions", req.RequestUri!.AbsolutePath);
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = body;
            var reply = """
                {
                  "choices": [
                    {
                      "message": {
                        "role": "assistant",
                        "content": "",
                        "reasoning_content": "Ergebnis: {\"activity\":\"Strand\",\"highlight\":0.9}"
                      }
                    }
                  ]
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(reply, Encoding.UTF8, "application/json"),
            };
        });

        var client = new OpenAiCompatibleClient("http://127.0.0.1:47831", apiKey: "secret-key", handler: handler);
        var jpegBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var result = await client.ChatJsonAsync("qwen4-35b-a3b-ud-iq4_xs", "sys", "Beschreibe", [jpegBytes]);

        Assert.Equal("Bearer secret-key", capturedAuth);
        Assert.Equal("{\"activity\":\"Strand\",\"highlight\":0.9}", result);

        Assert.NotNull(capturedBody);
        using var sent = JsonDocument.Parse(capturedBody);
        Assert.Equal("json_object", sent.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.False(sent.RootElement.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        var userContent = sent.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(jpegBytes),
            userContent[1].GetProperty("image_url").GetProperty("url").GetString());
    }

    [Fact]
    public async Task OpenAiCompatibleClient_ChatJsonAsync_RetriesMinimalPayloadOn400()
    {
        var bodies = new List<string>();
        using var handler = new StubHandler((_, body) =>
        {
            bodies.Add(body ?? "");
            if (bodies.Count == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":\"unknown field chat_template_kwargs\"}", Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"{\\\"ok\\\":true}\"}}]}", Encoding.UTF8, "application/json"),
            };
        });

        var client = new OpenAiCompatibleClient("http://127.0.0.1:47831", handler: handler);
        var result = await client.ChatJsonAsync("local-model", "sys", "test");

        Assert.Equal(2, bodies.Count);
        Assert.Contains("chat_template_kwargs", bodies[0]);
        Assert.DoesNotContain("chat_template_kwargs", bodies[1]);
        Assert.Equal("{\"ok\":true}", result);
    }

    [Fact]
    public void AppSettingsStore_RoundTripsAllSettingsAtomically()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var store = new AppSettingsStore(path);

        var defaults = store.Load();
        Assert.Equal(AiProviderKind.Ollama, defaults.AiProvider);
        Assert.Equal("http://127.0.0.1:11434", defaults.OllamaUrl);
        Assert.Equal("http://127.0.0.1:47831", defaults.OpenAiUrl);

        var saved = new AppSettings
        {
            AiProvider = AiProviderKind.OpenAiCompatible,
            OllamaUrl = "http://127.0.0.1:11434",
            OpenAiUrl = "http://127.0.0.1:47831",
            OpenAiApiKey = "abc",
            SelectedModel = "qwen4-35b-a3b-ud-iq4_xs",
            ProjectsDirectory = @"D:\MeineProjekte",
        };
        store.Save(saved);

        var loaded = store.Load();
        Assert.Equal(AiProviderKind.OpenAiCompatible, loaded.AiProvider);
        Assert.Equal("http://127.0.0.1:47831", loaded.OpenAiUrl);
        Assert.Equal("abc", loaded.OpenAiApiKey);
        Assert.Equal("qwen4-35b-a3b-ud-iq4_xs", loaded.SelectedModel);
        Assert.Equal(@"D:\MeineProjekte", loaded.ProjectsDirectory);
        Assert.IsType<OpenAiCompatibleClient>(loaded.CreateAiClient());
    }
}
