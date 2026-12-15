using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

/// <summary>One saved state of a project: v1, v2, … with an optional name.</summary>
public sealed record ProjectVersionInfo(int Number, string? Name, DateTime CreatedUtc, int FilmFrames, int Fps)
{
    /// <summary>"v2 – Probe für Oma" or, without a name, "v1 – 15.12.2026 14:30".</summary>
    public string Label => $"v{Number} – {(string.IsNullOrWhiteSpace(Name) ? CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("de-DE")) : Name)}";
}

/// <summary>
/// Versions of a project: full snapshots of the project file in <c>Versionen/&lt;id&gt;/v&lt;n&gt;.json</c> next to the projects.
/// A snapshot holds synchronization and draft together, so a restored cut always fits its synchronization.
/// </summary>
public sealed class ProjectVersions(ProjectStore store)
{
    private sealed class VersionFile
    {
        [JsonPropertyName("number")] public int Number { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("created_utc")] public DateTime CreatedUtc { get; set; }
        [JsonPropertyName("project")] public ProjectDocument Project { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private string Folder(string projectId) => Path.Combine(store.DirectoryPath, "Versionen", projectId);

    public IReadOnlyList<ProjectVersionInfo> List(string projectId)
    {
        var folder = Folder(projectId);
        if (!Directory.Exists(folder)) return [];
        var list = new List<ProjectVersionInfo>();
        foreach (var file in Directory.EnumerateFiles(folder, "v*.json"))
        {
            try
            {
                var v = ReadFile(file);
                list.Add(Info(v));
            }
            catch
            {
                // An unreadable version file is skipped, like unreadable projects in the project list.
            }
        }
        return list.OrderBy(v => v.Number).ToList();
    }

    /// <summary>Saves the project as it is now as the next version.</summary>
    public ProjectVersionInfo Create(ProjectDocument project, string? name)
    {
        var folder = Folder(project.Id);
        Directory.CreateDirectory(folder);
        var number = List(project.Id).Select(v => v.Number).DefaultIfEmpty(0).Max() + 1;
        var file = new VersionFile
        {
            Number = number,
            Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
            CreatedUtc = DateTime.UtcNow,
            Project = Clone(project),
        };
        var path = Path.Combine(folder, $"v{number}.json");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(file, JsonOptions));
        File.Move(temp, path, overwrite: false);
        return Info(file);
    }

    /// <summary>
    /// The project as it was in version <paramref name="number"/>, ready to be saved over the current one.
    /// The current state is first kept as a new version, so restoring never loses work.
    /// </summary>
    public ProjectDocument Restore(ProjectDocument current, int number)
    {
        var version = ReadFile(PathOf(current.Id, number));
        Create(current, $"Stand vor Wiederherstellung von v{number}");
        var restored = version.Project;
        restored.Id = current.Id;
        restored.Name = current.Name;
        restored.Revision = current.Revision; // SaveAtomic counts on from the current file
        return restored;
    }

    public void Delete(string projectId, int number) => File.Delete(PathOf(projectId, number));

    private string PathOf(string projectId, int number)
    {
        var path = Path.Combine(Folder(projectId), $"v{number}.json");
        return File.Exists(path) ? path : throw new FileNotFoundException($"Version v{number} gibt es nicht mehr.");
    }

    private static VersionFile ReadFile(string path) =>
        JsonSerializer.Deserialize<VersionFile>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidDataException("Die Version konnte nicht gelesen werden.");

    private static ProjectVersionInfo Info(VersionFile v) => new(
        v.Number, v.Name, v.CreatedUtc,
        v.Project.Draft?.Video.Sum(c => c.EndFrame - c.StartFrame) ?? 0,
        v.Project.Synchronization?.Fps ?? 25);

    internal static ProjectDocument Clone(ProjectDocument project) =>
        JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(project, JsonOptions), JsonOptions)!;
}

public sealed partial class ProjectStore
{
    /// <summary>
    /// "Speichern unter": a copy of the project under a new id and name, with its analysis caches,
    /// so the copy can be cut on without analysing again. Versions and the last export stay with the original.
    /// </summary>
    public ProjectDocument SaveAs(ProjectDocument project, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Gib einen Namen für die Kopie an.");
        var copy = ProjectVersions.Clone(project);
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = name.Trim();
        copy.Revision = 0;
        copy.FinalExport = null;
        foreach (var suffix in new[] { ".signal-analysis.json", ".ai-catalog.json" })
        {
            var source = Path.Combine(DirectoryPath, project.Id + suffix);
            if (File.Exists(source))
                File.Copy(source, Path.Combine(DirectoryPath, copy.Id + suffix));
        }
        return SaveAtomic(copy);
    }
}
