using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

/// <summary>
/// A text the user wrote, shown over the picture. Start and end are concert frames, so a title stays with
/// its moment when something before it is cut out. A title inside a cut is hidden, not deleted.
/// </summary>
public sealed class TitleSpan
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("style")]
    public TitleStyle Style { get; set; } = new();

    /// <summary>
    /// Keyframes (Ticket 24), ordered by time. When there are any, they decide position, size, opacity and rotation;
    /// before the first and after the last the title holds still. Null: the style alone.
    /// </summary>
    [JsonPropertyName("keyframes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TitleKeyframe>? Keyframes { get; set; }

    public TitleSpan Clone() => new()
    {
        Id = Id, Text = Text, StartFrame = StartFrame, EndFrame = EndFrame, Style = Style with { },
        Keyframes = Keyframes?.Select(k => k with { }).ToList(),
    };

    public bool IsAnimated => Keyframes is { Count: > 0 };

    /// <summary>Position, size, opacity and rotation <paramref name="offsetMs"/> after the title starts.</summary>
    public TitleState StateAt(int offsetMs)
    {
        if (Keyframes is not { Count: > 0 } keys)
            return new TitleState(Style.X, Style.Y, Style.Scale, Style.Opacity, Style.Rotation);
        if (offsetMs <= keys[0].OffsetMs) return keys[0].State;
        for (var i = 1; i < keys.Count; i++)
        {
            if (offsetMs > keys[i].OffsetMs) continue;
            var (a, b) = (keys[i - 1], keys[i]);
            var t = (offsetMs - a.OffsetMs) / (double)Math.Max(1, b.OffsetMs - a.OffsetMs);
            if (b.Easing == TitleKeyframe.Smooth) t = t * t * (3 - 2 * t);
            return TitleState.Lerp(a.State, b.State, t);
        }
        return keys[^1].State;
    }

    /// <summary>
    /// Sets the values at <paramref name="offsetMs"/>. With keyframes it adds or changes the keyframe there
    /// (like CapCut: changing an animated title records a keyframe); without, it changes the still style.
    /// </summary>
    public void SetStateAt(int offsetMs, TitleState state, bool addKeyframe)
    {
        if (!addKeyframe && !IsAnimated)
        {
            Style = Style with { X = state.X, Y = state.Y, Scale = state.Scale, Opacity = state.Opacity, Rotation = state.Rotation };
            return;
        }
        var keys = Keyframes ??= [];
        var existing = keys.FindIndex(k => k.OffsetMs == offsetMs);
        var easing = existing >= 0 ? keys[existing].Easing : TitleKeyframe.Smooth;
        var key = TitleKeyframe.From(offsetMs, state, easing);
        if (existing >= 0) keys[existing] = key;
        else keys.Add(key);
        keys.Sort((p, q) => p.OffsetMs.CompareTo(q.OffsetMs));
    }
}

/// <summary>What keyframes animate. X and Y as share of the frame (may lie outside 0–1 for fly-ins), scale 1 = 100 %, rotation in degrees clockwise.</summary>
public readonly record struct TitleState(double X, double Y, double Scale, double Opacity, double Rotation)
{
    public static TitleState Lerp(TitleState a, TitleState b, double t) => new(
        a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Scale + (b.Scale - a.Scale) * t,
        a.Opacity + (b.Opacity - a.Opacity) * t, a.Rotation + (b.Rotation - a.Rotation) * t);
}

public sealed record TitleKeyframe
{
    public const string Linear = "linear";
    public const string Smooth = "smooth";

    /// <summary>Milliseconds after the title starts.</summary>
    [JsonPropertyName("offset_ms")] public int OffsetMs { get; init; }
    [JsonPropertyName("x")] public double X { get; init; } = 0.5;
    [JsonPropertyName("y")] public double Y { get; init; } = 0.5;
    [JsonPropertyName("scale")] public double Scale { get; init; } = 1;
    [JsonPropertyName("opacity")] public double Opacity { get; init; } = 1;
    [JsonPropertyName("rotation")] public double Rotation { get; init; }
    /// <summary>How the values move from the previous keyframe to this one: linear or smooth (ease in and out).</summary>
    [JsonPropertyName("easing")] public string Easing { get; init; } = Smooth;

    [JsonIgnore] public TitleState State => new(X, Y, Scale, Opacity, Rotation);

    public static TitleKeyframe From(int offsetMs, TitleState s, string easing) => new()
    {
        OffsetMs = offsetMs, X = Math.Round(s.X, 4), Y = Math.Round(s.Y, 4), Scale = Math.Round(s.Scale, 3),
        Opacity = Math.Round(s.Opacity, 3), Rotation = Math.Round(s.Rotation, 2), Easing = easing,
    };
}

/// <summary>Look and placement of a title. Sizes are pixels of a 1920×1080 frame and scale with the export size.</summary>
public sealed record TitleStyle
{
    [JsonPropertyName("font")] public string Font { get; init; } = "Segoe UI";
    [JsonPropertyName("size")] public int Size { get; init; } = 72;
    [JsonPropertyName("color")] public string Color { get; init; } = "#FFFFFF";
    [JsonPropertyName("bold")] public bool Bold { get; init; }
    [JsonPropertyName("italic")] public bool Italic { get; init; }
    [JsonPropertyName("outline")] public double Outline { get; init; } = 3;
    [JsonPropertyName("outline_color")] public string OutlineColor { get; init; } = "#000000";
    [JsonPropertyName("shadow")] public double Shadow { get; init; } = 2;
    [JsonPropertyName("box")] public bool Box { get; init; }
    [JsonPropertyName("box_color")] public string BoxColor { get; init; } = "#000000";
    [JsonPropertyName("box_opacity")] public double BoxOpacity { get; init; } = 0.6;
    /// <summary>left, center or right: which side of the text sits at <see cref="X"/>.</summary>
    [JsonPropertyName("align")] public string Align { get; init; } = "center";
    /// <summary>Anchor of the text as a share of the frame width, 0 = left edge.</summary>
    [JsonPropertyName("x")] public double X { get; init; } = 0.5;
    /// <summary>Vertical middle of the text as a share of the frame height, 0 = top edge.</summary>
    [JsonPropertyName("y")] public double Y { get; init; } = 0.5;
    [JsonPropertyName("scale")] public double Scale { get; init; } = 1;
    [JsonPropertyName("opacity")] public double Opacity { get; init; } = 1;
    /// <summary>Degrees clockwise.</summary>
    [JsonPropertyName("rotation")] public double Rotation { get; init; }
    [JsonPropertyName("fade_in_ms")] public int FadeInMs { get; init; } = 300;
    [JsonPropertyName("fade_out_ms")] public int FadeOutMs { get; init; } = 300;

    public static readonly IReadOnlyList<(string Name, TitleStyle Style)> Presets =
    [
        ("Kinotitel", new TitleStyle { Font = "Georgia", Size = 110, Bold = true, Outline = 2, Shadow = 4, Y = 0.45, FadeInMs = 600, FadeOutMs = 600 }),
        ("Untertitel", new TitleStyle { Size = 54, Outline = 3, Shadow = 1, Y = 0.88 }),
        ("Bauchbinde", new TitleStyle { Size = 50, Bold = true, Outline = 14, Shadow = 0, Box = true, Align = "left", X = 0.06, Y = 0.82 }),
    ];

    public static TitleStyle Default => Presets[0].Style;
}

/// <summary>
/// A piece of film time where a title is visible, with its fades. Times are seconds of the film.
/// <paramref name="Parts"/> maps the piece back to the title's own time (milliseconds after its start);
/// a piece that runs over a cut has two parts.
/// </summary>
public sealed record TitleEvent(TitleSpan Title, int Layer, double StartSec, double EndSec, int FadeInMs, int FadeOutMs,
    IReadOnlyList<(double FilmStart, double FilmEnd, int OffsetStartMs, int OffsetEndMs)>? Parts = null,
    int TitleDurationMs = 0);

/// <summary>Builds ASS subtitles from the titles: the live monitor (mpv) and the export (ffmpeg) both render them with libass.</summary>
public static class TitleRenderer
{
    public const int ReferenceWidth = 1920;
    public const int ReferenceHeight = 1080;

    /// <summary>Animated titles are cut into pieces of this length; within a piece libass moves linearly.</summary>
    private const int SampleMs = 100;

    /// <summary>Film pieces in order: where each kept span of concert frames lands in the film.</summary>
    public static IReadOnlyList<(double OutStartSec, int OriginalStart, int OriginalEnd)> FilmSegments(IEnumerable<MediaSpan> clips, int fps)
    {
        var list = new List<(double, int, int)>();
        var cursor = 0.0;
        foreach (var clip in clips)
        {
            if (clip.EndFrame <= clip.StartFrame) continue;
            list.Add((cursor, clip.StartFrame, clip.EndFrame));
            cursor += (clip.EndFrame - clip.StartFrame) / (double)fps;
        }
        return list;
    }

    /// <summary>
    /// Where the titles show in the film. A title cut through by a removed part shows in pieces;
    /// it fades in only where it really starts and fades out only where it really ends.
    /// </summary>
    public static List<TitleEvent> Events(
        IReadOnlyList<TitleSpan> titles, IReadOnlyList<(double OutStartSec, int OriginalStart, int OriginalEnd)> segments, int fps)
    {
        int Ms(int frames) => (int)Math.Round(frames * 1000.0 / fps);
        var events = new List<TitleEvent>();
        for (var layer = 0; layer < titles.Count; layer++)
        {
            var t = titles[layer];
            if (string.IsNullOrWhiteSpace(t.Text)) continue;
            var pieces = new List<(double Start, double End, bool Head, bool Tail, List<(double, double, int, int)> Parts)>();
            foreach (var (outStart, os, oe) in segments)
            {
                var a = Math.Max(t.StartFrame, os);
                var b = Math.Min(t.EndFrame, oe);
                if (a >= b) continue;
                var start = outStart + (a - os) / (double)fps;
                var end = outStart + (b - os) / (double)fps;
                var part = (start, end, Ms(a - t.StartFrame), Ms(b - t.StartFrame));
                if (pieces.Count > 0 && Math.Abs(pieces[^1].End - start) < 1e-6)
                {
                    pieces[^1].Parts.Add(part);
                    pieces[^1] = (pieces[^1].Start, end, pieces[^1].Head, b == t.EndFrame, pieces[^1].Parts);
                }
                else
                    pieces.Add((start, end, a == t.StartFrame, b == t.EndFrame, [part]));
            }
            foreach (var p in pieces)
            {
                var ms = (int)Math.Round((p.End - p.Start) * 1000);
                var fadeIn = p.Head ? Math.Min(t.Style.FadeInMs, ms / 2) : 0;
                var fadeOut = p.Tail ? Math.Min(t.Style.FadeOutMs, ms / 2) : 0;
                events.Add(new TitleEvent(t, layer, p.Start, p.End, fadeIn, fadeOut, p.Parts, Ms(t.EndFrame - t.StartFrame)));
            }
        }
        return events;
    }

    /// <summary>The ASS document for the events, or null when no title is visible.</summary>
    public static string? BuildAss(IReadOnlyList<TitleEvent> events)
    {
        if (events.Count == 0) return null;
        var sb = new StringBuilder();
        sb.Append("[Script Info]\nScriptType: v4.00+\n")
          .Append($"PlayResX: {ReferenceWidth}\nPlayResY: {ReferenceHeight}\n")
          .Append("WrapStyle: 2\nScaledBorderAndShadow: yes\n\n")
          .Append("[V4+ Styles]\n")
          .Append("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n")
          // BorderStyle 1: outline and shadow. BorderStyle 3: an opaque box in the outline colour.
          .Append("Style: Text,Segoe UI,72,&H00FFFFFF,&H00FFFFFF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,3,2,5,0,0,0,1\n")
          .Append("Style: Box,Segoe UI,72,&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,3,12,0,5,0,0,0,1\n\n")
          .Append("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
        foreach (var e in events.OrderBy(e => e.StartSec).ThenBy(e => e.Layer))
        {
            var s = e.Title.Style;
            var head = $"Dialogue: {e.Layer},{{0}},{{1}},{(s.Box ? "Box" : "Text")},,0,0,0,,";
            var text = Escape(e.Title.Text);
            if (!e.Title.IsAnimated || e.Parts is null)
            {
                var state = e.Title.StateAt(0);
                sb.Append(string.Format(head, Time(e.StartSec), Time(e.EndSec)))
                  .Append('{').Append(StaticTags(s)).Append(Placement(state, null)).Append(AlphaTags(s, state.Opacity));
                if (e.FadeInMs > 0 || e.FadeOutMs > 0) sb.Append($"\\fad({e.FadeInMs},{e.FadeOutMs})");
                sb.Append('}').Append(text).Append('\n');
                continue;
            }
            foreach (var (a, b, fa, fb) in Samples(e))
            {
                if (Time(fa) == Time(fb)) continue;
                var (sa, sb2) = (Faded(e, a), Faded(e, b));
                sb.Append(string.Format(head, Time(fa), Time(fb)))
                  .Append('{').Append(StaticTags(s)).Append(Placement(sa, sb2)).Append(AlphaTags(s, sa.Opacity))
                  .Append("\\t(").Append(ScaleRotation(sb2)).Append(AlphaTags(s, sb2.Opacity)).Append(')')
                  .Append('}').Append(text).Append('\n');
            }
        }
        return sb.ToString();
    }

    /// <summary>The ASS document for a list of film clips, as the export and the live monitor need it.</summary>
    public static string? BuildAss(IReadOnlyList<TitleSpan>? titles, IEnumerable<MediaSpan> clips, int fps) =>
        titles is { Count: > 0 } ? BuildAss(Events(titles, FilmSegments(clips, fps), fps)) : null;

    /// <summary>
    /// Preview-only ASS dialogue lines showing whether each moment of the Original timeline is kept or cut away.
    /// Colors use ASS BGR order: green #154D38 = &amp;H384D15&amp;, red #8C1D18 = &amp;H181D8C&amp;.
    /// </summary>
    public static string BuildOriginalStatusAssEvents(DraftDocument draft, SyncReport sync)
    {
        var fps = Math.Max(1, sync.Fps);
        var origin = sync.StartFrame;
        var sb = new StringBuilder();
        var spans = new List<(int Start, int End, bool Kept)>();
        foreach (var clip in draft.Video)
            if (clip.EndFrame > clip.StartFrame)
                spans.Add((clip.StartFrame, clip.EndFrame, true));
        foreach (var cut in draft.Cuts)
            if (cut.EndFrame > cut.StartFrame)
                spans.Add((cut.StartFrame, cut.EndFrame, false));

        foreach (var (start, end, kept) in spans.OrderBy(s => s.Start))
        {
            var t0 = Time((start - origin) / (double)fps);
            var t1 = Time((end - origin) / (double)fps);
            if (t0 == t1) continue;
            var bg = kept ? "&H384D15&" : "&H181D8C&";
            var label = kept ? "✓ IM ENDCLIP" : "✕ WEGGESCHNITTEN";
            sb.Append($"Dialogue: 99,{t0},{t1},Box,,0,0,0,,")
              .Append($"{{\\an9\\pos(1880,42)\\fnSegoe UI\\fs36\\b1\\c&HFFFFFF&\\3c{bg}\\bord12\\shad0}}")
              .Append(label)
              .Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Sample points of an animated event: every <see cref="SampleMs"/>, at every keyframe and at the fade edges,
    /// as (title ms from, title ms to, film s from, film s to).
    /// </summary>
    private static IEnumerable<(int A, int B, double FilmA, double FilmB)> Samples(TitleEvent e)
    {
        var marks = new SortedSet<int>(e.Title.Keyframes!.Select(k => k.OffsetMs)) { e.FadeInMs, e.TitleDurationMs - e.FadeOutMs };
        foreach (var (filmStart, filmEnd, offA, offB) in e.Parts!)
        {
            var points = new SortedSet<int> { offA, offB };
            for (var m = offA - offA % SampleMs + SampleMs; m < offB; m += SampleMs) points.Add(m);
            foreach (var m in marks) if (m > offA && m < offB) points.Add(m);
            var list = points.ToList();
            double Film(int ms) => filmStart + (filmEnd - filmStart) * (ms - offA) / Math.Max(1, offB - offA);
            for (var i = 0; i + 1 < list.Count; i++)
                yield return (list[i], list[i + 1], Film(list[i]), Film(list[i + 1]));
        }
    }

    /// <summary>The keyframed state with the fades folded into its opacity.</summary>
    private static TitleState Faded(TitleEvent e, int ms)
    {
        var state = e.Title.StateAt(ms);
        var durationMs = e.TitleDurationMs;
        var factor = 1.0;
        if (e.FadeInMs > 0) factor *= Math.Clamp(ms / (double)e.FadeInMs, 0, 1);
        if (e.FadeOutMs > 0) factor *= Math.Clamp((durationMs - ms) / (double)e.FadeOutMs, 0, 1);
        return state with { Opacity = state.Opacity * factor };
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string StaticTags(TitleStyle s)
    {
        var an = s.Align switch { "left" => 4, "right" => 6, _ => 5 };
        var sb = new StringBuilder();
        sb.Append($"\\an{an}\\fn{s.Font.Replace(",", "").Replace("\\", "")}\\fs{s.Size}")
          .Append($"\\b{(s.Bold ? 1 : 0)}\\i{(s.Italic ? 1 : 0)}\\c{Colour(s.Color)}");
        if (s.Box)
            sb.Append($"\\3c{Colour(s.BoxColor)}\\bord{N(s.Outline)}\\shad0");
        else
            sb.Append($"\\3c{Colour(s.OutlineColor)}\\bord{N(s.Outline)}\\shad{N(s.Shadow)}");
        return sb.ToString();
    }

    /// <summary>\pos or \move, then size and rotation of the start state.</summary>
    private static string Placement(TitleState from, TitleState? to)
    {
        double Px(double v) => Math.Clamp(v, -0.5, 1.5) * ReferenceWidth;
        double Py(double v) => Math.Clamp(v, -0.5, 1.5) * ReferenceHeight;
        var position = to is { } t && (Math.Abs(t.X - from.X) > 1e-6 || Math.Abs(t.Y - from.Y) > 1e-6)
            ? $"\\move({N(Px(from.X))},{N(Py(from.Y))},{N(Px(t.X))},{N(Py(t.Y))})"
            : $"\\pos({N(Px(from.X))},{N(Py(from.Y))})";
        return position + ScaleRotation(from);
    }

    private static string ScaleRotation(TitleState s)
    {
        var sb = new StringBuilder();
        if (Math.Abs(s.Scale - 1) > 1e-6) sb.Append($"\\fscx{N(s.Scale * 100)}\\fscy{N(s.Scale * 100)}");
        else sb.Append("\\fscx100\\fscy100");
        // ASS turns counter-clockwise; the app speaks of clockwise degrees.
        sb.Append($"\\frz{N(s.Rotation == 0 ? 0 : -s.Rotation)}");
        return sb.ToString();
    }

    /// <summary>Transparency of text, outline or box and shadow for an opacity; the box keeps its own transparency on top.</summary>
    private static string AlphaTags(TitleStyle s, double opacity)
    {
        var o = Math.Clamp(opacity, 0, 1);
        string A(double visible) => $"&H{(int)Math.Round(255 * (1 - Math.Clamp(visible, 0, 1))):X2}&";
        return s.Box
            ? $"\\1a{A(o)}\\3a{A(o * Math.Clamp(s.BoxOpacity, 0, 1))}"
            : $"\\1a{A(o)}\\3a{A(o)}\\4a{A(o * 0.5)}";
    }

    /// <summary>#RRGGBB to the ASS form &amp;HBBGGRR&amp;.</summary>
    internal static string Colour(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            h = "FFFFFF";
        return $"&H{h[4..6]}{h[2..4]}{h[0..2]}&".ToUpperInvariant();
    }

    /// <summary>ASS reads braces as tags and backslashes as commands; line breaks become \N.</summary>
    internal static string Escape(string text) => text
        .Replace("\\", "⧵")
        .Replace("{", "｛").Replace("}", "｝")
        .Replace("\r\n", "\n").Replace("\n", "\\N");

    private static string Time(double seconds)
    {
        var cs = (long)Math.Round(Math.Max(0, seconds) * 100);
        return $"{cs / 360000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}";
    }
}
