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

    public TitleSpan Clone() => new() { Id = Id, Text = Text, StartFrame = StartFrame, EndFrame = EndFrame, Style = Style with { } };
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

/// <summary>A piece of film time where a title is visible, with its fades. Times are seconds of the film.</summary>
public sealed record TitleEvent(TitleSpan Title, int Layer, double StartSec, double EndSec, int FadeInMs, int FadeOutMs);

/// <summary>Builds ASS subtitles from the titles: the live monitor (mpv) and the export (ffmpeg) both render them with libass.</summary>
public static class TitleRenderer
{
    public const int ReferenceWidth = 1920;
    public const int ReferenceHeight = 1080;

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
        var events = new List<TitleEvent>();
        for (var layer = 0; layer < titles.Count; layer++)
        {
            var t = titles[layer];
            if (string.IsNullOrWhiteSpace(t.Text)) continue;
            var pieces = new List<(double Start, double End, bool Head, bool Tail)>();
            foreach (var (outStart, os, oe) in segments)
            {
                var a = Math.Max(t.StartFrame, os);
                var b = Math.Min(t.EndFrame, oe);
                if (a >= b) continue;
                var start = outStart + (a - os) / (double)fps;
                var end = outStart + (b - os) / (double)fps;
                if (pieces.Count > 0 && Math.Abs(pieces[^1].End - start) < 1e-6)
                    pieces[^1] = (pieces[^1].Start, end, pieces[^1].Head, b == t.EndFrame);
                else
                    pieces.Add((start, end, a == t.StartFrame, b == t.EndFrame));
            }
            foreach (var p in pieces)
            {
                var ms = (int)Math.Round((p.End - p.Start) * 1000);
                var fadeIn = p.Head ? Math.Min(t.Style.FadeInMs, ms / 2) : 0;
                var fadeOut = p.Tail ? Math.Min(t.Style.FadeOutMs, ms / 2) : 0;
                events.Add(new TitleEvent(t, layer, p.Start, p.End, fadeIn, fadeOut));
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
            sb.Append($"Dialogue: {e.Layer},{Time(e.StartSec)},{Time(e.EndSec)},{(s.Box ? "Box" : "Text")},,0,0,0,,")
              .Append('{').Append(Overrides(s, e.FadeInMs, e.FadeOutMs)).Append('}')
              .Append(Escape(e.Title.Text))
              .Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>The ASS document for a list of film clips, as the export and the live monitor need it.</summary>
    public static string? BuildAss(IReadOnlyList<TitleSpan>? titles, IEnumerable<MediaSpan> clips, int fps) =>
        titles is { Count: > 0 } ? BuildAss(Events(titles, FilmSegments(clips, fps), fps)) : null;

    private static string Overrides(TitleStyle s, int fadeIn, int fadeOut)
    {
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var an = s.Align switch { "left" => 4, "right" => 6, _ => 5 };
        var x = Math.Clamp(s.X, 0, 1) * ReferenceWidth;
        var y = Math.Clamp(s.Y, 0, 1) * ReferenceHeight;
        var sb = new StringBuilder();
        sb.Append($"\\an{an}\\pos({N(x)},{N(y)})\\fn{s.Font.Replace(",", "").Replace("\\", "")}\\fs{s.Size}")
          .Append($"\\b{(s.Bold ? 1 : 0)}\\i{(s.Italic ? 1 : 0)}\\c{Colour(s.Color)}");
        if (s.Box)
        {
            var alpha = (int)Math.Round(255 * (1 - Math.Clamp(s.BoxOpacity, 0, 1)));
            sb.Append($"\\3c{Colour(s.BoxColor)}\\3a&H{alpha:X2}&\\bord{N(s.Outline)}\\shad0");
        }
        else
        {
            sb.Append($"\\3c{Colour(s.OutlineColor)}\\bord{N(s.Outline)}\\shad{N(s.Shadow)}");
        }
        if (fadeIn > 0 || fadeOut > 0)
            sb.Append($"\\fad({fadeIn},{fadeOut})");
        return sb.ToString();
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
