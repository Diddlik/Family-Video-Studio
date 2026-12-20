using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

/// <summary>
/// A free sound track (ticket 32): music or spoken commentary from a file of its own. It starts at a concert frame,
/// so it stays with its moment when something before it is cut out, and from there it runs through the film without
/// being cut. It plays at its own volume next to the master sound; synchronous sound (a recorder) is a recording instead.
/// </summary>
public sealed class AudioTrack
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    /// <summary>Absolute stream index of the sound in the file (a video file can carry several).</summary>
    [JsonPropertyName("stream_index")]
    public int StreamIndex { get; set; }

    /// <summary>Length of the sound in the file, in seconds.</summary>
    [JsonPropertyName("duration_seconds")]
    public double DurationSeconds { get; set; }

    /// <summary>The concert frame where the track starts; inside a removed part it starts where the film goes on.</summary>
    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("muted")]
    public bool Muted { get; set; }

    public AudioTrack Clone() => new()
    {
        Id = Id, Name = Name, Path = Path, StreamIndex = StreamIndex, DurationSeconds = DurationSeconds, StartFrame = StartFrame, Muted = Muted,
    };
}

/// <summary>Where a track sounds in the exported film, in seconds; <see cref="FadeStart"/> is set when the film ends before the track.</summary>
public sealed record AudioTrackPlacement(AudioTrack Track, double Start, double End, double? FadeStart);

public static class AudioTrackPlanner
{
    public const int MaxTracks = 2;

    /// <summary>A track that is still playing when the film ends fades out over this time.</summary>
    public const double FadeOutSeconds = 3.0;

    private const int SampleRate = 48_000;

    /// <summary>
    /// Film time of a concert frame (without cards): inside a kept part where it lands, inside a removed part where the film
    /// goes on after it. Null when nothing of the film comes after the frame.
    /// </summary>
    public static double? FilmTime(DraftDocument draft, int frame, int fps)
    {
        foreach (var (outStart, os, oe) in TitleRenderer.FilmSegments(draft.Video, fps))
        {
            if (frame < os) return outStart;
            if (frame < oe) return outStart + (frame - os) / (double)fps;
        }
        return null;
    }

    /// <summary>The tracks that sound in the exported film, with their times; muted tracks and tracks after the film are left out.</summary>
    public static List<AudioTrackPlacement> Place(DraftDocument draft, int fps)
    {
        var result = new List<AudioTrackPlacement>();
        if (draft.AudioTracks is not { Count: > 0 } tracks) return result;
        foreach (var track in tracks)
            if (!track.Muted && PlaceOne(draft, track, fps) is { } placement)
                result.Add(placement);
        return result;
    }

    /// <summary>Where one track would sound in the film, also when it is muted; null when it lies after the film.</summary>
    public static AudioTrackPlacement? PlaceOne(DraftDocument draft, AudioTrack track, int fps)
    {
        if (track.DurationSeconds <= 0 || FilmTime(draft, track.StartFrame, fps) is not { } film) return null;
        var timing = CardTiming.Of(draft, fps);
        var total = timing.TotalSeconds;
        var start = timing.FilmOffset + film;
        if (start >= total - 1e-6) return null;
        var natural = start + track.DurationSeconds;
        var end = Math.Min(natural, total);
        double? fade = natural > total + 1e-6 ? Math.Max(start, total - FadeOutSeconds) : null;
        return new AudioTrackPlacement(track, start, end, fade);
    }

    /// <summary>
    /// The ffmpeg graph that lays the tracks over the main sound at their original volume (no normalising, no ducking).
    /// Input 0 is the main sound, input i+1 the file of placement i.
    /// </summary>
    public static string MixGraph(IReadOnlyList<AudioTrackPlacement> placements)
    {
        var inv = CultureInfo.InvariantCulture;
        var graph = new StringBuilder();
        var labels = new StringBuilder("[0:a]");
        for (var i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            var delayMs = (long)Math.Round(p.Start * 1000);
            graph.Append($"[{i + 1}:{p.Track.StreamIndex}]aformat=sample_rates={SampleRate}:channel_layouts=stereo,")
                 .Append($"atrim=duration={(p.End - p.Start).ToString("0.000", inv)},asetpts=PTS-STARTPTS,")
                 .Append($"adelay=delays={delayMs}:all=1");
            if (p.FadeStart is { } fade)
                graph.Append($",afade=t=out:st={fade.ToString("0.000", inv)}:d={(p.End - fade).ToString("0.000", inv)}");
            graph.Append($"[t{i}];");
            labels.Append($"[t{i}]");
        }
        graph.Append(labels).Append($"amix=inputs={placements.Count + 1}:duration=first:normalize=0[out]");
        return graph.ToString();
    }

    /// <summary>
    /// The concert frames a placement covers on the timeline: from its start to the moment where the film reaches its end.
    /// The track runs through removed parts, so it can cover them.
    /// </summary>
    public static (int Start, int End) ConcertSpan(DraftDocument draft, AudioTrackPlacement placement, int fps)
    {
        var timing = CardTiming.Of(draft, fps);
        var segments = TitleRenderer.FilmSegments(draft.Video, fps);
        int Frame(double filmSeconds)
        {
            var t = filmSeconds - timing.FilmOffset;
            foreach (var (outStart, os, oe) in segments)
                if (t <= outStart + (oe - os) / (double)fps + 1e-6)
                    return Math.Clamp(os + (int)Math.Round(Math.Max(0, t - outStart) * fps), os, oe);
            return segments.Count > 0 ? segments[^1].OriginalEnd : placement.Track.StartFrame;
        }
        var start = placement.Track.StartFrame;
        return (start, Math.Max(start + 1, Frame(placement.End)));
    }

    /// <summary>Checks the tracks of a draft (number, files, start inside the concert).</summary>
    internal static void Validate(DraftDocument draft, SyncReport report)
    {
        if (draft.AudioTracks is null) return;
        if (draft.AudioTracks.Count == 0) { draft.AudioTracks = null; return; }
        if (draft.AudioTracks.Count > MaxTracks)
            throw new InvalidOperationException($"Höchstens {MaxTracks} zusätzliche Tonspuren sind möglich.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in draft.AudioTracks)
        {
            if (string.IsNullOrWhiteSpace(t.Id) || !ids.Add(t.Id))
                throw new InvalidOperationException("Jede Tonspur braucht eine eigene Kennung.");
            if (string.IsNullOrWhiteSpace(t.Path) || t.StreamIndex < 0 || !(t.DurationSeconds > 0) || !double.IsFinite(t.DurationSeconds))
                throw new InvalidOperationException("Eine Tonspur braucht eine Datei mit Ton.");
            if (t.StartFrame < report.StartFrame || t.StartFrame >= report.EndFrame)
                throw new InvalidOperationException("Eine Tonspur muss im Konzert beginnen.");
        }
    }

    /// <summary>Reads a file for a new track: the first sound stream and its length. Originals are only read.</summary>
    public static async Task<AudioTrack> FromFileAsync(string path, int startFrame, CancellationToken ct = default)
    {
        var probe = await MediaProbe.ProbeAsync(path, ct);
        if (probe.Error is not null)
            throw new InvalidOperationException($"Die Datei kann nicht gelesen werden: {probe.Error}");
        if (probe.AudioStreamIndex is not { } stream || probe.Duration <= 0)
            throw new InvalidOperationException("Die Datei enthält keinen Ton.");
        return new AudioTrack
        {
            Name = System.IO.Path.GetFileNameWithoutExtension(path),
            Path = System.IO.Path.GetFullPath(path),
            StreamIndex = stream,
            DurationSeconds = probe.Duration,
            StartFrame = startFrame,
        };
    }
}
