using System.Net;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>Thinking models fill their context with reasoning on the long direction prompt, so direction uses another model.</summary>
public sealed class DirectorModelChoiceTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Caps = new Dictionary<string, IReadOnlyList<string>>
    {
        ["qwen3-vl:8b"] = ["completion", "vision", "thinking"],
        ["gemma3:12b"] = ["completion", "vision"],
        ["qwen3.5:27b"] = ["completion", "thinking"],
    };

    [Fact]
    public void ThinkingModel_IsReplacedByInstalledModelWithoutThinking()
    {
        var choice = OllamaClient.PickDirectorModel("qwen3-vl:8b", ["qwen3-vl:8b", "qwen3.5:27b", "gemma3:12b"], Caps);

        Assert.Equal("gemma3:12b", choice);
    }

    [Fact]
    public void ModelWithoutThinking_StaysSelected()
    {
        Assert.Equal("gemma3:12b", OllamaClient.PickDirectorModel("gemma3:12b", ["qwen3-vl:8b", "gemma3:12b"], Caps));
    }

    [Fact]
    public void WithoutAlternative_OrUnknownCapabilities_TheSelectedModelIsKept()
    {
        Assert.Equal("qwen3-vl:8b", OllamaClient.PickDirectorModel("qwen3-vl:8b", ["qwen3-vl:8b", "qwen3.5:27b"], Caps));
        Assert.Equal("neu:1b", OllamaClient.PickDirectorModel("neu:1b", ["neu:1b", "gemma3:12b"], Caps));
    }

    [Fact]
    public async Task Capabilities_AreReadFromOllamaShow()
    {
        var client = new OllamaClient("http://ollama.test", new Stub(req =>
        {
            Assert.EndsWith("/api/show", req.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"capabilities\":[\"completion\",\"vision\",\"thinking\"]}"),
            };
        }));

        Assert.Equal(["completion", "vision", "thinking"], await client.GetCapabilitiesAsync("qwen3-vl:8b"));
    }

    [Fact]
    public void SceneAnalysis_UsesAVisionModelWithoutThinking()
    {
        var caps = new Dictionary<string, IReadOnlyList<string>>
        {
            ["qwen3-vl:8b"] = ["completion", "vision", "thinking"],
            ["llama3:8b"] = ["completion"],
            ["gemma3:12b"] = ["completion", "vision"],
        };

        Assert.Equal("gemma3:12b", OllamaClient.PickVisionModel("qwen3-vl:8b", ["qwen3-vl:8b", "llama3:8b", "gemma3:12b"], caps));
        Assert.Equal("qwen3-vl:8b", OllamaClient.PickVisionModel("qwen3-vl:8b", ["qwen3-vl:8b", "llama3:8b"], caps));
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
