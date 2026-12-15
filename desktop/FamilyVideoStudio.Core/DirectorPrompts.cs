using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

/// <summary>A saved direction prompt (ticket 14), shared by all projects; may remember the preset and the target time.</summary>
public sealed class PromptTemplate
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("prompt")] public string Prompt { get; set; } = "";

    [JsonPropertyName("preset")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Preset { get; set; }

    [JsonPropertyName("target_minutes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetMinutes { get; set; }

    [JsonPropertyName("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// The prompt templates, stored locally next to the projects (<c>regie-vorlagen.json</c>). Names are unique,
/// ignoring case; every change is written at once and atomically.
/// </summary>
public sealed class PromptTemplateStore
{
    public const string FileName = "regie-vorlagen.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;

    public PromptTemplateStore(string directory) => _path = Path.Combine(directory, FileName);

    /// <summary>All templates, sorted by name. A missing or broken file gives an empty list.</summary>
    public List<PromptTemplate> All()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            var list = JsonSerializer.Deserialize<List<PromptTemplate>>(File.ReadAllText(_path), JsonOptions) ?? [];
            return list.Where(t => !string.IsNullOrWhiteSpace(t.Name))
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public PromptTemplate? Find(string name) =>
        All().FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Saves a template. An existing one of the same name is replaced only with <paramref name="overwrite"/>.</summary>
    public void Save(PromptTemplate template, bool overwrite)
    {
        var name = CheckName(template.Name);
        if (string.IsNullOrWhiteSpace(template.Prompt)) throw new ArgumentException("Der Prompt ist leer.");
        var list = All();
        var existing = list.FindIndex(t => SameName(t.Name, name));
        if (existing >= 0 && !overwrite) throw new InvalidOperationException($"Es gibt schon eine Vorlage „{list[existing].Name}“.");
        if (existing >= 0) list.RemoveAt(existing);
        list.Add(new PromptTemplate
        {
            Name = name, Prompt = template.Prompt.Trim(), Preset = template.Preset, TargetMinutes = template.TargetMinutes,
            UpdatedAt = DateTimeOffset.Now,
        });
        Write(list);
    }

    public void Rename(string oldName, string newName)
    {
        var name = CheckName(newName);
        var list = All();
        var template = list.FirstOrDefault(t => SameName(t.Name, oldName)) ?? throw new InvalidOperationException($"Vorlage „{oldName}“ nicht gefunden.");
        if (list.Any(t => t != template && SameName(t.Name, name))) throw new InvalidOperationException($"Es gibt schon eine Vorlage „{name}“.");
        template.Name = name;
        template.UpdatedAt = DateTimeOffset.Now;
        Write(list);
    }

    public bool Delete(string name)
    {
        var list = All();
        var removed = list.RemoveAll(t => SameName(t.Name, name)) > 0;
        if (removed) Write(list);
        return removed;
    }

    private static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    private static string CheckName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Die Vorlage braucht einen Namen.");
        if (name.Length > 80) throw new ArgumentException("Der Name ist zu lang (höchstens 80 Zeichen).");
        return name;
    }

    private void Write(List<PromptTemplate> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(list, JsonOptions) + "\n");
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch { }
        }
    }
}

/// <summary>One run of the AI direction, kept in the project so earlier prompts stay traceable (ticket 14).</summary>
public sealed class DirectorRun
{
    [JsonPropertyName("at")] public DateTimeOffset At { get; set; }
    [JsonPropertyName("prompt")] public string Prompt { get; set; } = "";
    [JsonPropertyName("preset")] public string Preset { get; set; } = "";

    [JsonPropertyName("target_minutes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TargetMinutes { get; set; }

    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("shots")] public int Shots { get; set; }
    [JsonPropertyName("kept_seconds")] public double KeptSeconds { get; set; }
    [JsonPropertyName("summary")] public string Summary { get; set; } = "";

    /// <summary>Digest of the draft the run produced: tells whether the current draft still is its result.</summary>
    [JsonPropertyName("draft_digest")] public string DraftDigest { get; set; } = "";
}

public static class DirectorHistory
{
    public const int MaxEntries = 50;

    /// <summary>Records a finished run, newest first, keeping at most <see cref="MaxEntries"/>.</summary>
    public static DirectorRun Record(ProjectDocument project, string prompt, EditPreset preset, double? targetSeconds, AiDirectorResult result)
    {
        var fps = project.Synchronization?.Fps ?? 25;
        var run = new DirectorRun
        {
            At = DateTimeOffset.Now,
            Prompt = prompt.Trim(),
            Preset = preset.Id,
            TargetMinutes = targetSeconds is { } t ? Math.Round(t / 60.0, 2) : null,
            Model = result.Model,
            Shots = result.ShotCount,
            KeptSeconds = Math.Round((double)result.KeptFrames / fps, 1),
            Summary = result.Summary,
            DraftDigest = project.Draft?.Digest ?? "",
        };
        var list = project.DirectorHistory ??= [];
        list.Insert(0, run);
        if (list.Count > MaxEntries) list.RemoveRange(MaxEntries, list.Count - MaxEntries);
        return run;
    }

    /// <summary>True if the project's current draft is exactly what this run produced.</summary>
    public static bool MatchesCurrentDraft(ProjectDocument project, DirectorRun run) =>
        project.Draft is { Digest: { Length: > 0 } digest } && digest == run.DraftDigest;
}
