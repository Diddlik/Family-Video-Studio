using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

/// <summary>One transition: kind, direction (wipe and slide) and length.</summary>
public sealed record TransitionSpec
{
    public const string None = "none";
    public const string Crossfade = "crossfade";
    public const string Black = "black";
    public const string White = "white";
    public const string Wipe = "wipe";
    public const string Slide = "slide";

    public static readonly string[] Kinds = [None, Crossfade, Black, White, Wipe, Slide];
    public static readonly string[] Directions = ["left", "right", "up", "down"];

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = Crossfade;

    [JsonPropertyName("direction")]
    public string Direction { get; init; } = "left";

    [JsonPropertyName("duration_ms")]
    public int DurationMs { get; init; } = 500;

    [JsonIgnore]
    public bool IsNone => Kind == None;

    /// <summary>The ffmpeg <c>xfade</c> transition.</summary>
    [JsonIgnore]
    public string XfadeName => Kind switch
    {
        Black => "fadeblack",
        White => "fadewhite",
        Wipe => "wipe" + Direction,
        Slide => "slide" + Direction,
        _ => "fade",
    };

    [JsonIgnore]
    public string Label => Kind switch
    {
        None => "Harter Schnitt",
        Crossfade => "Überblenden",
        Black => "Schwarzblende",
        White => "Weißblende",
        Wipe => $"Wischen {DirectionLabel(Direction)}",
        Slide => $"Schieben {DirectionLabel(Direction)}",
        _ => Kind,
    };

    public static string KindLabel(string kind) => new TransitionSpec { Kind = kind, Direction = "" }.Label.Trim();

    public static string DirectionLabel(string direction) => direction switch
    {
        "left" => "nach links", "right" => "nach rechts", "up" => "nach oben", "down" => "nach unten", _ => "",
    };
}

/// <summary>A transition chosen for one cut point; <see cref="Frame"/> is where the clip before it ends (concert frame).</summary>
public sealed record TransitionOverride(
    [property: JsonPropertyName("frame")] int Frame,
    [property: JsonPropertyName("spec")] TransitionSpec Spec);

/// <summary>Transitions of a draft (ticket 26): one rule for camera changes, one for removed parts, and exceptions.</summary>
public sealed class TransitionSettings
{
    [JsonPropertyName("camera")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TransitionSpec? CameraRule { get; set; }

    [JsonPropertyName("cut")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TransitionSpec? CutRule { get; set; }

    [JsonPropertyName("overrides")]
    public List<TransitionOverride> Overrides { get; set; } = [];

    [JsonIgnore]
    public bool IsEmpty => (CameraRule is null || CameraRule.IsNone) && (CutRule is null || CutRule.IsNone) && Overrides.Count == 0;

    public TransitionSettings Clone() => new() { CameraRule = CameraRule, CutRule = CutRule, Overrides = [.. Overrides] };
}

public enum BoundaryKind { CameraChange, Cut }

/// <summary>
/// A place where one clip of the film follows another: a camera change (concert time runs on) or a removed part.
/// <see cref="Index"/> is the index of the clip after it, <see cref="Frame"/> the end of the clip before it.
/// </summary>
public sealed record FilmBoundary(int Index, BoundaryKind Kind, int Frame, int NextFrame);

/// <summary>A transition as it is rendered: <see cref="Half"/> frames on each side of the cut point.</summary>
public sealed record PlannedTransition(FilmBoundary Boundary, TransitionSpec Spec, int Half, bool Exception, MediaSpan? AudioBefore = null, MediaSpan? AudioAfter = null)
{
    public int Frames => Half * 2;
}

public static class TransitionPlanner
{
    public const int MinDurationMs = 100;
    public const int MaxDurationMs = 5000;

    /// <summary>All places in the film where the picture changes. A clip followed by the same camera without a gap is no change.</summary>
    public static List<FilmBoundary> Boundaries(DraftDocument draft)
    {
        var list = new List<FilmBoundary>();
        for (var i = 1; i < draft.Video.Count; i++)
        {
            var (a, b) = (draft.Video[i - 1], draft.Video[i]);
            if (a.EndFrame == b.StartFrame)
            {
                if (a.Recording == b.Recording && a.SourceIndex == b.SourceIndex && a.StreamIndex == b.StreamIndex) continue;
                list.Add(new FilmBoundary(i, BoundaryKind.CameraChange, a.EndFrame, b.StartFrame));
            }
            else
            {
                list.Add(new FilmBoundary(i, BoundaryKind.Cut, a.EndFrame, b.StartFrame));
            }
        }
        return list;
    }

    /// <summary>The transition that applies at a boundary: its exception, otherwise the rule for its kind.</summary>
    public static (TransitionSpec? Spec, bool Exception) SpecFor(TransitionSettings? settings, FilmBoundary boundary)
    {
        if (settings is null) return (null, false);
        if (settings.Overrides.FirstOrDefault(o => o.Frame == boundary.Frame) is { } o) return (o.Spec, true);
        return (boundary.Kind == BoundaryKind.CameraChange ? settings.CameraRule : settings.CutRule, false);
    }

    /// <summary>
    /// The transitions to render. Each is made shorter where a clip is too short or a camera has no picture beyond the
    /// cut point; where nothing is left, the cut stays hard.
    /// </summary>
    public static List<PlannedTransition> Plan(ProjectDocument project)
    {
        var report = project.Synchronization!;
        var draft = project.Draft!;
        var result = new List<PlannedTransition>();
        if (draft.Transitions is not { } settings || settings.IsEmpty) return result;
        List<MediaSpan>? master = null;
        foreach (var boundary in Boundaries(draft))
        {
            var (spec, exception) = SpecFor(settings, boundary);
            if (spec is null || spec.IsNone) continue;
            var (a, b) = (draft.Video[boundary.Index - 1], draft.Video[boundary.Index]);
            var half = (int)Math.Round(spec.DurationMs * report.Fps / 1000.0) / 2;
            half = Math.Min(half, Math.Min(a.EndFrame - a.StartFrame, b.EndFrame - b.StartFrame) / 2);
            MediaSpan? audioA = null, audioB = null;
            while (half > 0)
            {
                // The picture before the cut point runs on, the one after it starts earlier.
                var ok = boundary.Frame + half <= report.EndFrame && boundary.NextFrame - half >= report.StartFrame
                    && Covers(report, a, boundary.Frame - half, boundary.Frame + half)
                    && Covers(report, b, boundary.NextFrame - half, boundary.NextFrame + half);
                if (ok && boundary.Kind == BoundaryKind.Cut)
                {
                    master ??= ConcertDraftEngine.BuildMasterAudio(report);
                    audioA = master.FirstOrDefault(m => m.StartFrame <= boundary.Frame - half && boundary.Frame + half <= m.EndFrame);
                    audioB = master.FirstOrDefault(m => m.StartFrame <= boundary.NextFrame - half && boundary.NextFrame + half <= m.EndFrame);
                    ok = audioA is not null && audioB is not null;
                }
                if (ok) break;
                half--;
            }
            if (half > 0)
                result.Add(new PlannedTransition(boundary, spec, half, exception, audioA, audioB));
        }
        return result;
    }

    /// <summary>Whether the clip's camera file has picture for the concert frames [from, to).</summary>
    internal static bool Covers(SyncReport report, MediaSpan clip, int from, int to)
    {
        if (clip.Recording is null || clip.SourceIndex is null) return true; // black
        if (!report.Recordings.TryGetValue(clip.Recording, out var sources) || clip.SourceIndex.Value >= sources.Count) return false;
        var source = sources[clip.SourceIndex.Value];
        var rate = source.Rate > 0 ? source.Rate : 1.0;
        double At(int frame) => (frame / (double)report.Fps - source.OffsetSeconds) / rate;
        return At(from) >= -1e-6 && At(to) <= source.Duration + 1e-6;
    }

    /// <summary>A film piece: a clip (or the part of it outside its transitions), or a transition between two clips.</summary>
    public abstract record Piece(int Frames);

    public sealed record ClipPiece(MediaSpan Clip, int From, int To) : Piece(To - From);

    /// <summary>Frames <c>[AFrom, AFrom+Frames)</c> of A blend into <c>[BFrom, BFrom+Frames)</c> of B.</summary>
    public sealed record TransitionPiece(PlannedTransition Transition, MediaSpan A, int AFrom, MediaSpan B, int BFrom, int Count) : Piece(Count);

    /// <summary>The picture of the film in order, with its transitions; the film keeps its length.</summary>
    public static List<Piece> VideoPieces(DraftDocument draft, IReadOnlyList<PlannedTransition> plan)
    {
        var byIndex = plan.ToDictionary(t => t.Boundary.Index);
        var pieces = new List<Piece>();
        for (var i = 0; i < draft.Video.Count; i++)
        {
            var clip = draft.Video[i];
            var from = clip.StartFrame + (byIndex.TryGetValue(i, out var before) ? before.Half : 0);
            var after = byIndex.GetValueOrDefault(i + 1);
            var to = clip.EndFrame - (after?.Half ?? 0);
            if (to > from) pieces.Add(new ClipPiece(clip, from, to));
            if (after is not null)
            {
                var next = draft.Video[i + 1];
                pieces.Add(new TransitionPiece(after, clip, clip.EndFrame - after.Half, next, next.StartFrame - after.Half, after.Frames));
            }
        }
        return pieces;
    }

    /// <summary>The sound of the film: at removed parts with a transition, the sound blends too; camera changes leave it alone.</summary>
    public static List<Piece> AudioPieces(DraftDocument draft, IReadOnlyList<PlannedTransition> plan)
    {
        var cuts = plan.Where(t => t.Boundary.Kind == BoundaryKind.Cut).ToList();
        var pieces = new List<Piece>();
        foreach (var clip in draft.Audio)
        {
            var before = cuts.FirstOrDefault(t => t.Boundary.NextFrame == clip.StartFrame);
            var after = cuts.FirstOrDefault(t => t.Boundary.Frame == clip.EndFrame);
            var from = clip.StartFrame + (before?.Half ?? 0);
            var to = clip.EndFrame - (after?.Half ?? 0);
            if (to > from) pieces.Add(new ClipPiece(clip, from, to));
            if (after is not null)
                pieces.Add(new TransitionPiece(after, after.AudioBefore!, clip.EndFrame - after.Half, after.AudioAfter!, after.Boundary.NextFrame - after.Half, after.Frames));
        }
        return pieces;
    }
}
