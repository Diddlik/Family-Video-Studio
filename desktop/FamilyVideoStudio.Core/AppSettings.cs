using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AiProviderKind
{
    Ollama,
    OpenAiCompatible,
}

public sealed class AppSettings
{
    [JsonPropertyName("ai_provider")]
    public AiProviderKind AiProvider { get; set; } = AiProviderKind.Ollama;

    [JsonPropertyName("ollama_url")]
    public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";

    [JsonPropertyName("openai_url")]
    public string OpenAiUrl { get; set; } = "http://127.0.0.1:47831";

    [JsonPropertyName("openai_api_key")]
    public string? OpenAiApiKey { get; set; }

    [JsonPropertyName("selected_model")]
    public string? SelectedModel { get; set; }

    [JsonPropertyName("projects_directory")]
    public string? ProjectsDirectory { get; set; }

    [JsonPropertyName("last_project_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastProjectId { get; set; }

    [JsonIgnore]
    public string EffectiveAiUrl => AiProvider == AiProviderKind.OpenAiCompatible ? OpenAiUrl : OllamaUrl;

    [JsonIgnore]
    public string ProviderDisplayName => AiProvider == AiProviderKind.OpenAiCompatible ? "OpenAI-kompatibel" : "Ollama";

    public AppSettings Clone() => new()
    {
        AiProvider = AiProvider,
        OllamaUrl = OllamaUrl,
        OpenAiUrl = OpenAiUrl,
        OpenAiApiKey = OpenAiApiKey,
        SelectedModel = SelectedModel,
        ProjectsDirectory = ProjectsDirectory,
        LastProjectId = LastProjectId,
    };

    public IOllamaClient CreateAiClient(HttpMessageHandler? handler = null) =>
        AiProvider == AiProviderKind.OpenAiCompatible
            ? new OpenAiCompatibleClient(
                string.IsNullOrWhiteSpace(OpenAiUrl) ? "http://127.0.0.1:47831" : OpenAiUrl,
                OpenAiApiKey,
                handler)
            : new OllamaClient(
                string.IsNullOrWhiteSpace(OllamaUrl) ? "http://127.0.0.1:11434" : OllamaUrl,
                handler);
}

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string FilePath { get; }

    public AppSettingsStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? DefaultFilePath()
            : Path.GetFullPath(filePath);
    }

    public static string DefaultFilePath()
    {
        var projectsDir = ProjectStore.DefaultProjectsDirectory();
        var rootDir = Path.GetDirectoryName(projectsDir) ?? projectsDir;
        return Path.Combine(rootDir, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new AppSettings();
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = FilePath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, FilePath, overwrite: true);
    }
}
