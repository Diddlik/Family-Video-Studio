using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

/// <summary>A scene of the scene track (ticket 11): what happens (music, speech, applause, quiet) and why it starts here.</summary>
public sealed class SceneSpan
{
    public const string Music = "music";
    public const string Speech = "speech";
    public const string Applause = "applause";
    public const string Quiet = "quiet";
    public const string Ambient = "ambient";

    public static readonly string[] Kinds = [Music, Speech, Applause, Quiet, Ambient];

    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = Music;

    /// <summary>Why the scene starts here: file boundary, change of sound, change of picture, or "von Hand".</summary>
    [JsonPropertyName("reason")]
    public string Reason { get; set; } = "";

    /// <summary>The camera the analysis suggests for this scene, or null.</summary>
    [JsonPropertyName("camera")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Camera { get; set; }

    public SceneSpan Clone() => (SceneSpan)MemberwiseClone();

    public static string KindLabel(string kind) => kind switch
    {
        Music => "Musik", Speech => "Sprache / Ansage", Applause => "Applaus", Quiet => "Pause", Ambient => "Umgebung", _ => kind,
    };

    /// <summary>The section marking a scene proposes: music is protected, the rest may be shortened.</summary>
    public static string SectionKind(string kind) => kind switch
    {
        Music => "music", Speech => "announcement", Applause => "applause", Ambient => "break", _ => "break",
    };
}

/// <summary>The scenes of one synchronisation, as detected and then corrected by the user. Saved with the project.</summary>
public sealed class SceneTrack
{
    [JsonPropertyName("sync_digest")]
    public string SyncDigest { get; set; } = "";

    [JsonPropertyName("scenes")]
    public List<SceneSpan> Scenes { get; set; } = [];

    /// <summary>True once the user changed a boundary or a label; a new analysis then does not replace the track.</summary>
    [JsonPropertyName("edited")]
    public bool Edited { get; set; }

    public SceneTrack Clone() => new() { SyncDigest = SyncDigest, Edited = Edited, Scenes = Scenes.Select(s => s.Clone()).ToList() };
}

public static class SceneTrackEngine
{
    /// <summary>A run of music longer than this is not treated as one piece (e.g. wind noise on a holiday video).</summary>
    public const double MaxMusicUnitSeconds = 6 * 60;

    /// <summary>Builds the track from sound and picture alone (no Ollama needed); a scene catalog only adds camera hints.</summary>
    public static SceneTrack Build(ProjectDocument project, MediaSignalAnalysis analysis, AiSceneCatalog? catalog = null)
    {
        var report = project.Synchronization ?? throw new InvalidOperationException("Das Projekt ist noch nicht synchronisiert.");
        var scenes = SceneDetector.DetectScenes(project, analysis)
            .Select(s => new SceneSpan
            {
                StartFrame = s.StartFrame,
                EndFrame = s.EndFrame,
                Kind = SceneSpan.Kinds.Contains(s.AudioType) ? s.AudioType : SceneSpan.Music,
                Reason = ReasonLabel(s.BoundaryReason),
            })
            .ToList();
        foreach (var scene in scenes)
            scene.Camera = SuggestCamera(project, analysis, catalog, scene);
        return new SceneTrack { SyncDigest = project.Draft?.SyncDigest ?? analysis.SyncDigest, Scenes = scenes };
    }

    /// <summary>The project's scene track if it belongs to the current synchronisation, else null.</summary>
    public static SceneTrack? Current(ProjectDocument project) =>
        project.Scenes is { } track && project.Draft is { } draft && track.SyncDigest == draft.SyncDigest && track.Scenes.Count > 0 ? track : null;

    /// <summary>
    /// The scenes the automatic cut works on: the user's track, otherwise the AI catalog, otherwise fresh detection.
    /// </summary>
    public static List<SceneSpan> ScenesFor(ProjectDocument project, MediaSignalAnalysis analysis, AiSceneCatalog? catalog = null)
    {
        if (Current(project) is { } track) return track.Scenes;
        if (catalog is { Scenes.Count: > 0 } && catalog.SyncDigest == project.Draft?.SyncDigest)
            return catalog.Scenes.Select(s => new SceneSpan
            {
                StartFrame = s.StartFrame, EndFrame = s.EndFrame, Reason = s.BoundaryReason,
                Kind = SceneSpan.Kinds.Contains(s.AudioType) ? s.AudioType : SceneSpan.Music,
            }).ToList();
        return Build(project, analysis).Scenes;
    }

    public const string FileBoundaryReason = "Clip-Grenze";

    /// <summary>What kind of change starts a scene, in words for the tooltip (the kind itself is shown separately).</summary>
    private static string ReasonLabel(string reason) => reason switch
    {
        _ when reason.StartsWith("Audio-Wechsel", StringComparison.Ordinal) => "Tonwechsel",
        "Visueller Szenenwechsel" => "Bildwechsel",
        "Abschnitt" => "lange Szene geteilt",
        _ => reason,
    };

    /// <summary>
    /// Runs of music scenes that the automatic cut keeps or removes only as a whole, so it never cuts into a piece.
    /// A run counts as a piece only if it looks like one: at most six minutes and half the film, within one camera file,
    /// and next to applause, speech or a pause. Footage that sounds like music all the time (wind, traffic on a holiday
    /// video) is therefore still cut, on scene boundaries.
    /// </summary>
    public static List<(int Start, int End)> MusicUnits(IReadOnlyList<SceneSpan> scenes, int fps)
    {
        var ordered = scenes.OrderBy(s => s.StartFrame).ToList();
        if (ordered.Count == 0) return [];
        var total = ordered[^1].EndFrame - ordered[0].StartFrame;
        var units = new List<(int, int)>();
        var i = 0;
        while (i < ordered.Count)
        {
            if (ordered[i].Kind != SceneSpan.Music) { i++; continue; }
            var first = i;
            while (i + 1 < ordered.Count && ordered[i + 1].Kind == SceneSpan.Music
                   && ordered[i + 1].StartFrame == ordered[i].EndFrame && ordered[i + 1].Reason != FileBoundaryReason)
                i++;
            var (a, b) = (ordered[first].StartFrame, ordered[i].EndFrame);
            var before = first > 0 && ordered[first].Reason != FileBoundaryReason ? ordered[first - 1] : null;
            var after = i + 1 < ordered.Count && ordered[i + 1].Reason != FileBoundaryReason ? ordered[i + 1] : null;
            var framed = before is { Kind: not SceneSpan.Music } || after is { Kind: not SceneSpan.Music };
            if (framed && b - a <= MaxMusicUnitSeconds * fps && b - a <= total / 2)
                units.Add((a, b));
            i++;
        }
        return units;
    }

    /// <summary>Moves the boundary at the start of scene <paramref name="index"/>; both neighbours keep at least one second.</summary>
    public static void MoveBoundary(SceneTrack track, int index, int frame, int fps)
    {
        if (index <= 0 || index >= track.Scenes.Count) throw new ArgumentOutOfRangeException(nameof(index));
        var (before, after) = (track.Scenes[index - 1], track.Scenes[index]);
        frame = Math.Clamp(frame, before.StartFrame + fps, after.EndFrame - fps);
        if (frame <= before.StartFrame || frame >= after.EndFrame) return;
        before.EndFrame = frame;
        after.StartFrame = frame;
        after.Reason = "von Hand";
        track.Edited = true;
    }

    public static void Relabel(SceneTrack track, int index, string kind)
    {
        if (!SceneSpan.Kinds.Contains(kind)) throw new ArgumentException("Unbekannte Szenenart.", nameof(kind));
        track.Scenes[index].Kind = kind;
        track.Edited = true;
    }

    /// <summary>Discards the boundary at the start of scene <paramref name="index"/>: the scene joins the one before it.</summary>
    public static void RemoveBoundary(SceneTrack track, int index)
    {
        if (index <= 0 || index >= track.Scenes.Count) throw new ArgumentOutOfRangeException(nameof(index));
        var before = track.Scenes[index - 1];
        var gone = track.Scenes[index];
        // The longer part decides what the joined scene is.
        if (gone.EndFrame - gone.StartFrame > before.EndFrame - before.StartFrame)
        {
            before.Kind = gone.Kind;
            before.Camera = gone.Camera;
        }
        before.EndFrame = gone.EndFrame;
        track.Scenes.RemoveAt(index);
        track.Edited = true;
    }

    /// <summary>Adds a boundary inside a scene (from the timeline menu); the new scene keeps the kind.</summary>
    public static void SplitAt(SceneTrack track, int frame, int fps)
    {
        var index = track.Scenes.FindIndex(s => s.StartFrame + fps <= frame && frame <= s.EndFrame - fps);
        if (index < 0) throw new InvalidOperationException("Hier ist kein Platz für eine neue Szenengrenze (mindestens 1 s Abstand).");
        var scene = track.Scenes[index];
        var tail = scene.Clone();
        tail.StartFrame = frame;
        tail.Reason = "von Hand";
        scene.EndFrame = frame;
        track.Scenes.Insert(index + 1, tail);
        track.Edited = true;
    }

    /// <summary>The camera with the best picture (and in speech: the face) for a scene; the catalog's choice if it has one.</summary>
    private static string? SuggestCamera(ProjectDocument project, MediaSignalAnalysis analysis, AiSceneCatalog? catalog, SceneSpan scene)
    {
        var mid = (scene.StartFrame + scene.EndFrame) / 2;
        if (catalog?.Scenes.FirstOrDefault(s => s.StartFrame <= mid && mid < s.EndFrame)?.BestCamera is { } label)
        {
            // The catalog names cameras V1, V2, … in project order.
            if (label.StartsWith('V') && int.TryParse(label[1..], out var n) && n >= 1 && n <= project.Recordings.Count)
                return project.Recordings[n - 1].Id;
        }
        string? best = null;
        var bestScore = double.NegativeInfinity;
        foreach (var (rec, samples) in analysis.VideoByRecording)
        {
            var inside = samples.Where(s => s.Frame >= scene.StartFrame && s.Frame < scene.EndFrame).ToList();
            if (inside.Count == 0) continue;
            var score = inside.Average(s => s.Score) + FaceWeighting.Weight(scene.Kind) * inside.Average(s => s.FaceScore);
            if (score > bestScore) (best, bestScore) = (rec, score);
        }
        return best;
    }
}
