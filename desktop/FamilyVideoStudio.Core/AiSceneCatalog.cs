using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

public sealed class AiSceneCatalog
{
    /// <summary>5: multi-frame 512px vision keyframes, structured motif fields, and profile-aware ambient audio.</summary>
    public const int CurrentFormatVersion = 5;

    [JsonPropertyName("format_version")]
    public int FormatVersion { get; set; }

    [JsonPropertyName("sync_digest")]
    public string SyncDigest { get; set; } = "";

    [JsonPropertyName("model")]
    public string Model { get; set; } = "";

    [JsonPropertyName("created_utc")]
    public string CreatedUtc { get; set; } = "";

    [JsonPropertyName("cameras")]
    public List<AiCameraProfile> Cameras { get; set; } = [];

    [JsonPropertyName("scenes")]
    public List<AiSceneEntry> Scenes { get; set; } = [];
}

public sealed class AiCameraProfile
{
    [JsonPropertyName("recording_id")]
    public string RecordingId { get; set; } = "";

    [JsonPropertyName("track_label")]
    public string TrackLabel { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("role")]
    public string Role { get; set; } = "general";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";
}

public sealed class AiSceneEntry
{
    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("audio_type")]
    public string AudioType { get; set; } = "general";

    [JsonPropertyName("boundary_reason")]
    public string BoundaryReason { get; set; } = "";

    [JsonPropertyName("activity")]
    public string Activity { get; set; } = "";

    [JsonPropertyName("best_camera")]
    public string? BestCamera { get; set; }

    [JsonPropertyName("avoid_cameras")]
    public List<string> AvoidCameras { get; set; } = [];

    [JsonPropertyName("highlight")]
    public double Highlight { get; set; } = 0.5;

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = "";

    [JsonPropertyName("category")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Category { get; set; } = "";

    [JsonPropertyName("has_people")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HasPeople { get; set; }

    [JsonPropertyName("quality_note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string QualityNote { get; set; } = "";
}

public static class AiSceneCatalogBuilder
{
    public const int MaxVisionScenes = 320;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string CatalogPath(string projectsDirectory, string projectId) =>
        Path.Combine(projectsDirectory, $"{projectId}.ai-catalog.json");

    public static AiSceneCatalog? TryLoadCached(string projectsDirectory, ProjectDocument project)
    {
        if (project.Draft is null) return null;
        var path = CatalogPath(projectsDirectory, project.Id);
        if (!File.Exists(path)) return null;
        try
        {
            var loaded = JsonSerializer.Deserialize<AiSceneCatalog>(File.ReadAllText(path));
            return loaded is { FormatVersion: >= 4 and <= AiSceneCatalog.CurrentFormatVersion }
                && loaded.SyncDigest == project.Draft.SyncDigest
                ? loaded
                : null;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveCached(string projectsDirectory, string projectId, AiSceneCatalog catalog)
    {
        Directory.CreateDirectory(projectsDirectory);
        var path = CatalogPath(projectsDirectory, projectId);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(catalog, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch { }
        }
    }

    public static string ClassifyAudioType(MediaSignalAnalysis analysis, int startFrame, int endFrame, bool isConcert = true)
    {
        double sumE = 0, sumS = 0, sumO = 0;
        var count = 0;
        foreach (var bin in analysis.AudioBins)
        {
            if (bin.EndFrame <= startFrame || bin.StartFrame >= endFrame) continue;
            sumE += bin.Energy;
            sumS += bin.SpeechActivity;
            sumO += bin.Onset;
            count++;
        }
        if (count == 0) return "general";
        var avgE = sumE / count;
        var avgS = sumS / count;
        var avgO = sumO / count;

        // Speech first: a poem read without a microphone is far quieter than the songs.
        if (avgS >= 0.35 && avgE >= 0.01) return "speech";
        if (avgE < 0.08) return "quiet";
        if (!isConcert) return "ambient";
        if (avgE >= 0.72 && avgO < 0.14) return "applause";
        return "music";
    }

    public static async Task<AiSceneCatalog> BuildAsync(
        ProjectDocument project,
        MediaSignalAnalysis analysis,
        IOllamaClient ollama,
        string model,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken ct = default)
    {
        var report = project.Synchronization
            ?? throw new InvalidOperationException("Das Projekt ist noch nicht synchronisiert.");
        var draft = project.Draft
            ?? throw new InvalidOperationException("Das Projekt hat noch keinen Schnittentwurf.");

        var totalSeconds = Math.Max(1.0, (report.EndFrame - report.StartFrame) / (double)report.Fps);
        // Hybrid Scene-Detect: Clip boundaries + Audio state transitions + Visual scene changes!
        var detectedScenes = SceneDetector.DetectScenes(project, analysis, MaxVisionScenes);

        // 1. Vision Camera Profiles (1 call per camera using 2 representative sharpest frames).
        var cameras = new List<AiCameraProfile>();
        var trackByRec = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < project.Recordings.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var rec = project.Recordings[i];
            var trackLabel = $"V{i + 1}";
            trackByRec[rec.Id] = trackLabel;

            progress?.Report(new AnalysisProgress(1, 2, $"KI-Kameraprofil: {rec.Name}",
                i / (double)Math.Max(1, project.Recordings.Count) * 100.0, i, project.Recordings.Count));

            var frames = await GrabCameraSampleFramesAsync(project, analysis, rec.Id, 2, ct);
            var role = "general";
            var desc = rec.Name;

            if (frames.Count > 0)
            {
                const string sys = "Du bist ein präziser Video-Assistent. Antworte ausschließlich als JSON-Objekt auf Deutsch.";
                var prompt =
                    $"Analysiere diese {frames.Count} Standbilder derselben Kamera '{trackLabel} ({rec.Name})'. " +
                    "Beschreibe knapp die Kameraperspektive (z.B. Frontalansicht von vorne auf Gesicht/Mikrofon, seitliche Ansicht auf Klavier/Hände, Rückenansicht/Totale, Handkamera im Urlaub). " +
                    "Gib genau dieses JSON zurück: {\"role\":\"front|side|back|wide|closeup|handheld\",\"description\":\"max 18 Wörter deutsch\"}";
                try
                {
                    var json = await ollama.ChatJsonAsync(model, sys, prompt, frames, ct);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("role", out var rEl) && rEl.GetString() is { Length: > 0 } r)
                        role = r;
                    if (doc.RootElement.TryGetProperty("description", out var dEl) && dEl.GetString() is { Length: > 0 } d)
                        desc = d;
                }
                catch
                {
                    desc = $"{rec.Name} (Vision-Beschreibung nicht verfügbar)";
                }
            }
            cameras.Add(new AiCameraProfile
            {
                RecordingId = rec.Id,
                TrackLabel = trackLabel,
                Name = rec.Name,
                Role = role,
                Description = desc,
            });
        }
        progress?.Report(new AnalysisProgress(1, 2, "KI-Kameraprofile", 100, project.Recordings.Count, project.Recordings.Count));

        // 2. Vision Analysis per Detected Scene (using each camera's sharpest/most stable frame!).
        var scenes = new List<AiSceneEntry>();
        var camSummaryLines = string.Join("\n", cameras.Select(c => $"- {c.TrackLabel} ({c.Name}): {c.Description}"));
        for (var sIdx = 0; sIdx < detectedScenes.Count; sIdx++)
        {
            ct.ThrowIfCancellationRequested();
            var detected = detectedScenes[sIdx];
            var f0 = detected.StartFrame;
            var f1 = detected.EndFrame;
            var audioType = detected.AudioType;
            var processedSec = (f0 - report.StartFrame) / (double)report.Fps;

            progress?.Report(new AnalysisProgress(2, 2, $"KI-Szene {sIdx + 1}/{detectedScenes.Count} ({detected.BoundaryReason})",
                sIdx / (double)Math.Max(1, detectedScenes.Count) * 100.0, processedSec, totalSeconds));

            // Grab 3 keyframes (Anfang/Mitte/Ende) at 512px for longer single-camera scenes; 1 sharpest 512px frame per camera otherwise.
            var covering = FindCoveringSourcesForScene(report, analysis, project.Recordings, f0, f1);
            var images = new List<byte[]>();
            var labels = new List<string>();
            if (covering.Count == 1 && (f1 - f0) > 5 * report.Fps)
            {
                var item = covering[0];
                var third = (f1 - f0) / 3;
                var windows = new (string Label, int Start, int End)[]
                {
                    ("Anfang", f0, f0 + third),
                    ("Mitte", f0 + third, f0 + 2 * third),
                    ("Ende", f0 + 2 * third, f1),
                };
                var keyframeTasks = windows.Select(w =>
                {
                    var kf = SceneDetector.PickBestFrame(analysis, item.RecordingId, w.Start, w.End);
                    var src = report.Recordings[item.RecordingId].FirstOrDefault(s =>
                        SyncStatus.IsSafe(s.Status) && s.Video is not null && s.Video.StartFrame <= kf && kf < s.Video.EndFrame)
                        ?? item.Source;
                    return FrameGrabber.GrabRecordingFrameJpegAsync(
                        project, item.RecordingId, src.SourceIndex, src.Video!.StreamIndex, kf, 0, 512, ct);
                }).ToArray();
                var grabbedKeyframes = await Task.WhenAll(keyframeTasks);
                for (var k = 0; k < windows.Length; k++)
                {
                    if (grabbedKeyframes[k] is { Length: > 0 } bytes)
                    {
                        images.Add(bytes);
                        labels.Add($"{trackByRec[item.RecordingId]} ({windows[k].Label})");
                    }
                }
            }
            else
            {
                var grabTasks = covering.Select(item =>
                    FrameGrabber.GrabRecordingFrameJpegAsync(
                        project, item.RecordingId, item.Source.SourceIndex, item.Source.Video!.StreamIndex,
                        item.BestFrame, 0, 512, ct)).ToArray();
                var grabbed = await Task.WhenAll(grabTasks);

                for (var k = 0; k < covering.Count; k++)
                {
                    if (grabbed[k] is { Length: > 0 } bytes)
                    {
                        images.Add(bytes);
                        labels.Add($"{trackByRec[covering[k].RecordingId]} ({covering[k].Name})");
                    }
                }
            }

            var entry = new AiSceneEntry
            {
                StartFrame = f0,
                EndFrame = f1,
                AudioType = audioType,
                BoundaryReason = detected.BoundaryReason,
                Activity = audioType switch
                {
                    "speech" => "Sprache / Ansage",
                    "applause" => "Applaus",
                    "quiet" => "Ruhige Pause",
                    "ambient" => "Umgebung / Aktivität",
                    _ => "Aktive Szene / Musik",
                },
                Highlight = audioType == "quiet" ? 0.25 : 0.65,
            };

            if (images.Count > 0)
            {
                const string sys = "Du analysierst erkannte Videoszenen für den automatischen Filmschnitt. Antworte ausschließlich als kompaktes JSON-Objekt auf Deutsch.";
                var imgList = string.Join(", ", labels.Select((lbl, idx) => $"Bild {idx + 1} = {lbl}"));
                var prompt =
                    $"Kameras im Projekt:\n{camSummaryLines}\n\n" +
                    $"Erkannte Szene: {(f0 - report.StartFrame) / (double)report.Fps:0.0}s–{(f1 - report.StartFrame) / (double)report.Fps:0.0}s " +
                    $"(Grund: {detected.BoundaryReason} · Audio: {audioType}).\n" +
                    $"Gezeigte Bilder in Reihenfolge: {imgList}.\n" +
                    "Beschreibe knapp was sichtbar ist (z.B. Personen, Gespräch/Ansage, Auftritt, Musik, Applaus, Strand/Meer, Berge/Wanderweg, Stadt/Architektur, Aussicht, Naturdetail, verwackelt/verdeckt) " +
                    (audioType == "speech" && covering.Count > 1
                        ? "In dieser Szene wird gesprochen (Gedicht oder Ansage). best_camera ist die Kamera, die das Gesicht der vortragenden Person am deutlichsten von vorne zeigt, nicht die Kamera mit der schönsten Totale.\n"
                        : "und bewerte sowohl starke Umgebungs-/Motivaufnahmen ohne Personen als auch Momente mit Menschen ausgewogen.\n") +
                    "Gib genau dieses JSON zurück: {\"activity\":\"kurze Beschreibung\",\"category\":\"personen_und_umgebung|landschaft|personen|architektur|detail|auftritt|uebergang\",\"has_people\":true,\"quality_note\":\"scharf|verwackelt|gegenlicht|verdeckt\",\"best_camera\":\"V1|V2|...\",\"avoid_cameras\":[],\"highlight\":0.0-1.0,\"notes\":\"kurzer Grund\"}";

                try
                {
                    var json = await ollama.ChatJsonAsync(model, sys, prompt, images, ct);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("activity", out var aEl) && aEl.GetString() is { Length: > 0 } act)
                        entry.Activity = act;
                    if (root.TryGetProperty("category", out var catEl) && catEl.GetString() is { Length: > 0 } cat)
                        entry.Category = cat.Trim();
                    if (root.TryGetProperty("has_people", out var hpEl) && hpEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        entry.HasPeople = hpEl.GetBoolean();
                    if (root.TryGetProperty("quality_note", out var qnEl) && qnEl.GetString() is { Length: > 0 } qn)
                        entry.QualityNote = qn.Trim();
                    if (root.TryGetProperty("best_camera", out var bEl) && bEl.GetString() is { Length: > 0 } best)
                        entry.BestCamera = best;
                    if (root.TryGetProperty("notes", out var nEl) && nEl.GetString() is { Length: > 0 } notes)
                        entry.Notes = notes;
                    if (root.TryGetProperty("highlight", out var hEl) && hEl.ValueKind == JsonValueKind.Number)
                        entry.Highlight = Math.Clamp(hEl.GetDouble(), 0.0, 1.0);
                    if (root.TryGetProperty("avoid_cameras", out var avEl) && avEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in avEl.EnumerateArray())
                            if (item.GetString() is { Length: > 0 } s) entry.AvoidCameras.Add(s);
                    }
                }
                catch
                {
                    // Keep deterministic fallback if a single Vision call fails.
                }
            }

            scenes.Add(entry);
        }
        progress?.Report(new AnalysisProgress(2, 2, $"KI-Szenenanalyse fertig ({scenes.Count} Szenen)", 100, totalSeconds, totalSeconds));

        return new AiSceneCatalog
        {
            FormatVersion = AiSceneCatalog.CurrentFormatVersion,
            SyncDigest = draft.SyncDigest,
            Model = model,
            CreatedUtc = DateTime.UtcNow.ToString("O"),
            Cameras = cameras,
            Scenes = scenes,
        };
    }

    private static async Task<List<byte[]>> GrabCameraSampleFramesAsync(
        ProjectDocument project, MediaSignalAnalysis analysis, string recordingId, int count, CancellationToken ct)
    {
        var report = project.Synchronization!;
        if (!report.Recordings.TryGetValue(recordingId, out var sources))
            return [];
        var valid = sources.Where(s => SyncStatus.IsSafe(s.Status) && s.Video is not null).ToList();
        if (valid.Count == 0) return [];

        var results = new List<byte[]>();
        double[] fractions = count == 1 ? [0.5] : [0.25, 0.65];
        foreach (var frac in fractions)
        {
            var src = valid[Math.Min(valid.Count - 1, (int)(frac * valid.Count))];
            var vStart = src.Video!.StartFrame;
            var vEnd = src.Video.EndFrame;
            var windowMid = vStart + (int)((vEnd - vStart) * frac);
            var span = Math.Max(report.Fps, (vEnd - vStart) / 6);
            var bestFrame = SceneDetector.PickBestFrame(analysis, recordingId,
                Math.Max(vStart, windowMid - span), Math.Min(vEnd, windowMid + span));
            var bytes = await FrameGrabber.GrabRecordingFrameJpegAsync(
                project, recordingId, src.SourceIndex, src.Video.StreamIndex, bestFrame, 0, 384, ct);
            if (bytes is { Length: > 0 }) results.Add(bytes);
        }
        return results;
    }

    private static List<(string RecordingId, string Name, SyncSourceReport Source, int BestFrame)> FindCoveringSourcesForScene(
        SyncReport report, MediaSignalAnalysis analysis, List<RecordingEntry> recordings, int startFrame, int endFrame)
    {
        var list = new List<(string, string, SyncSourceReport, int)>();
        foreach (var rec in recordings)
        {
            if (!report.Recordings.TryGetValue(rec.Id, out var sources)) continue;
            var bestFrame = SceneDetector.PickBestFrame(analysis, rec.Id, startFrame, endFrame);
            var match = sources.FirstOrDefault(s =>
                SyncStatus.IsSafe(s.Status) && s.Video is not null
                && s.Video.StartFrame <= bestFrame && bestFrame < s.Video.EndFrame);
            if (match is null)
            {
                var mid = (startFrame + endFrame) / 2;
                match = sources.FirstOrDefault(s =>
                    SyncStatus.IsSafe(s.Status) && s.Video is not null
                    && s.Video.StartFrame <= mid && mid < s.Video.EndFrame);
                bestFrame = mid;
            }
            if (match is not null)
                list.Add((rec.Id, rec.Name, match, bestFrame));
        }
        return list;
    }
}
