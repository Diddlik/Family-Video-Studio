using System.Text.Json;
using System.Text.RegularExpressions;

namespace FamilyVideoStudio.Core;

public sealed partial class ProjectStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
    };

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex ProjectIdRegex();

    public string DirectoryPath { get; }

    public ProjectStore(string? directoryPath = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directoryPath)
            ? DefaultProjectsDirectory()
            : Path.GetFullPath(directoryPath);
        Directory.CreateDirectory(DirectoryPath);
    }

    public static string DefaultProjectsDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "share");
        }
        return Path.Combine(localAppData, "Family Video Studio", "Projekte");
    }

    public IReadOnlyList<ProjectSummary> ListProjects()
    {
        var results = new List<ProjectSummary>();
        if (!Directory.Exists(DirectoryPath))
            return results;

        foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.json"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (!ProjectIdRegex().IsMatch(stem))
                continue;
            try
            {
                var doc = Read(stem);
                results.Add(new ProjectSummary
                {
                    Id = doc.Id,
                    Name = doc.Name,
                    HasDraft = doc.Draft is not null,
                    RecordingCount = doc.Recordings.Count,
                });
            }
            catch
            {
                // Ignore unreadable project files during directory listing.
            }
        }

        return results
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .ToList();
    }

    public ProjectDocument Read(string projectId)
    {
        if (!ProjectIdRegex().IsMatch(projectId))
            throw new ArgumentException("Ungültige Projekt-ID.", nameof(projectId));

        var path = Path.Combine(DirectoryPath, $"{projectId}.json");
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ProjectDocument>(json, JsonOptions)
            ?? throw new InvalidDataException("Die Projektdatei konnte nicht gelesen werden.");
    }

    public ProjectDocument SaveAtomic(ProjectDocument project)
    {
        if (!ProjectIdRegex().IsMatch(project.Id))
            throw new ArgumentException("Ungültige Projekt-ID.");

        project.Revision += 1;
        var target = Path.Combine(DirectoryPath, $"{project.Id}.json");
        var temp = Path.Combine(DirectoryPath, $".{project.Id}.{Guid.NewGuid():N}.tmp");
        try
        {
            var payload = JsonSerializer.Serialize(project, JsonOptions) + "\n";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(payload);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { }
            }
        }
        return project;
    }
}
