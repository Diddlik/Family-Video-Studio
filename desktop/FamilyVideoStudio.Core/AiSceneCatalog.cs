using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

public sealed class AiSceneCatalog
{
    /// <summary>2: scenes carry speech detected from syllable rhythm and pauses; older catalogs miss poems.</summary>
    public const int CurrentFormatVersion = 4; // 4: face_cameras from one question per image and a majority over all spoken scenes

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

    /// <summary>In spoken scenes: every camera that shows the speaker's face from the front.</summary>
    [JsonPropertyName("face_cameras")]
    public List<string> FaceCameras { get; set; } = [];

    [JsonPropertyName("avoid_cameras")]
    public List<string> AvoidCameras { get; set; } = [];

    [JsonPropertyName("highlight")]
    public double Highlight { get; set; } = 0.5;

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = "";
}

public static class AiSceneCatalogBuilder
{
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
            return loaded is { FormatVersion: AiSceneCatalog.CurrentFormatVersion } && loaded.SyncDigest == project.Draft.SyncDigest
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

    public static string ClassifyAudioType(MediaSignalAnalysis analysis, int startFrame, int endFrame)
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
        var detectedScenes = SceneDetector.DetectScenes(project, analysis);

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
        var speechImages = new List<(int Scene, string Camera, string Name, byte[] Jpeg)>();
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

            // Pick the sharpest/most stable frame per covering camera inside this detected scene!
            var covering = FindCoveringSourcesForScene(report, analysis, project.Recordings, f0, f1);
            var grabTasks = covering.Select(item =>
                FrameGrabber.GrabRecordingFrameJpegAsync(
                    project, item.RecordingId, item.Source.SourceIndex, item.Source.Video!.StreamIndex,
                    item.BestFrame, 0, 384, ct)).ToArray();
            var grabbed = await Task.WhenAll(grabTasks);

            var images = new List<byte[]>();
            var labels = new List<string>();
            for (var k = 0; k < covering.Count; k++)
            {
                if (grabbed[k] is { Length: > 0 } bytes)
                {
                    images.Add(bytes);
                    labels.Add($"{trackByRec[covering[k].RecordingId]} ({covering[k].Name})");
                    if (audioType == "speech")
                        speechImages.Add((scenes.Count, trackByRec[covering[k].RecordingId], covering[k].Name, bytes));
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
                    "Beschreibe knapp was passiert (z.B. Gedicht/Ansage am Mikrofon, Klavierspiel, Applaus, Verbeugung, Strand, Kinder spielen, Autofahrt, verwackelt/verdeckt) " +
                    (audioType == "speech"
                        ? "In dieser Szene wird gesprochen (Gedicht oder Ansage). best_camera ist die Kamera, die das Gesicht der vortragenden Person am deutlichsten von vorne zeigt, nicht die Kamera mit der schönsten Totale.\n"
                        : "und welche Kamera das Motiv am besten zeigt.\n") +
                    "Gib genau dieses JSON zurück: {\"activity\":\"kurze Beschreibung\",\"best_camera\":\"V1|V2|...\",\"avoid_cameras\":[],\"highlight\":0.0-1.0,\"notes\":\"kurzer Grund\"}";

                try
                {
                    var json = await ollama.ChatJsonAsync(model, sys, prompt, images, ct);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("activity", out var aEl) && aEl.GetString() is { Length: > 0 } act)
                        entry.Activity = act;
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
        // 3. Face cameras for spoken scenes: one simple question per image (small models judge single images far
        //    better than comparisons), then a majority over all spoken scenes, because the cameras stand still.
        var votes = new List<(int Scene, string Camera, bool Front)>();
        for (var i = 0; i < speechImages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (sceneIdx, camera, name, jpeg) = speechImages[i];
            progress?.Report(new AnalysisProgress(2, 2, $"KI-Gesichtsprüfung {i + 1}/{speechImages.Count}",
                i / (double)speechImages.Count * 100.0, i, speechImages.Count));
            var prompt =
                $"Bild von Kamera {camera} ({name}). Schau auf die Person im Bild. Wie ist ihr Gesicht zur Kamera ausgerichtet? " +
                "front = beide Augen und das ganze Gesicht sind zu sehen, die Person blickt ungefähr in Richtung Kamera. " +
                "profile = Seitenansicht, nur ein Auge oder halbes Gesicht. back = Hinterkopf. none = keine Person. " +
                "Antworte als JSON {\"face\":\"front|profile|back|none\"}";
            try
            {
                var json = OllamaClient.ExtractJsonObject(await ollama.ChatJsonAsync(model, "Antworte ausschließlich als JSON.", prompt, [jpeg], ct));
                if (json is null) continue;
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("face", out var fEl) && fEl.ValueKind == JsonValueKind.String)
                    votes.Add((sceneIdx, camera, fEl.GetString() == "front"));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or HttpRequestException)
            {
                // A single unanswered image just has no vote.
            }
        }
        foreach (var (sceneIdx, faces) in FaceCamerasByMajority(votes))
        {
            var scene = scenes[sceneIdx];
            scene.FaceCameras = faces;
            if (faces.Count > 0 && (scene.BestCamera is null || !faces.Contains(scene.BestCamera)))
                scene.BestCamera = faces[0];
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

    /// <summary>
    /// Face cameras per spoken scene: a camera counts if it showed a front face in more than half of all its
    /// images across the spoken scenes. One misjudged image does not turn a side camera into a face camera.
    /// </summary>
    public static Dictionary<int, List<string>> FaceCamerasByMajority(IReadOnlyList<(int Scene, string Camera, bool Front)> votes)
    {
        var frontCameras = votes
            .GroupBy(v => v.Camera)
            .Where(g => g.Count(v => v.Front) * 2 > g.Count())
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        return votes
            .GroupBy(v => v.Scene)
            .ToDictionary(
                g => g.Key,
                g => g.Select(v => v.Camera).Where(frontCameras.Contains).Distinct().Order(StringComparer.Ordinal).ToList());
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
