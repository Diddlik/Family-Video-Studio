using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class TitleTests
{
    private static MediaSpan Clip(int start, int end, string rec) => new() { StartFrame = start, EndFrame = end, Recording = rec, SourceIndex = 0, StreamIndex = 0 };

    // Film: frames 0–100 (camera A), cut 100–200, then 200–250 (A) and 250–300 (B). 25 fps.
    private static readonly MediaSpan[] Film = [Clip(0, 100, "a"), Clip(200, 250, "a"), Clip(250, 300, "b")];

    private static TitleSpan Title(int start, int end, string text = "Für Elise") =>
        new() { Text = text, StartFrame = start, EndFrame = end, Style = new TitleStyle { FadeInMs = 300, FadeOutMs = 300 } };

    [Fact]
    public void Events_FollowTheContentAcrossCutsAndCameraChanges()
    {
        var segments = TitleRenderer.FilmSegments(Film, 25);
        var events = TitleRenderer.Events([Title(210, 290), Title(120, 180), Title(50, 150)], segments, 25);

        // 210–290 sits after the cut: film 4.4–7.6 s, one event although the camera changes at 250.
        var song = Assert.Single(events, e => e.Layer == 0);
        Assert.Equal(4.4, song.StartSec, 6);
        Assert.Equal(7.6, song.EndSec, 6);
        Assert.Equal((300, 300), (song.FadeInMs, song.FadeOutMs));
        // 120–180 lies wholly in the cut: hidden, but kept in the draft.
        Assert.DoesNotContain(events, e => e.Layer == 1);
        // 50–150 loses its end to the cut: it shows 2–4 s and does not fade out at the cut.
        var cutOff = Assert.Single(events, e => e.Layer == 2);
        Assert.Equal((2.0, 4.0), (cutOff.StartSec, cutOff.EndSec));
        Assert.Equal((300, 0), (cutOff.FadeInMs, cutOff.FadeOutMs));
    }

    [Fact]
    public void Ass_PlacesStylesAndEscapesTheText()
    {
        var title = Title(0, 50, "Lied {3}\nzweite Zeile");
        title.Style = title.Style with { Color = "#FFD700", Align = "left", X = 0.1, Y = 0.8, Bold = true, Font = "Georgia" };

        var ass = TitleRenderer.BuildAss([title], Film, 25)!;

        Assert.Contains("PlayResX: 1920", ass);
        Assert.Contains(@"Dialogue: 0,0:00:00.00,0:00:02.00,Text,,0,0,0,,{\an4\pos(192,864)\fnGeorgia\fs72\b1\i0\c&H00D7FF&", ass);
        Assert.Contains(@"\fad(300,300)}Lied ｛3｝\Nzweite Zeile", ass);
        Assert.Null(TitleRenderer.BuildAss([Title(120, 180)], Film, 25));
        Assert.Null(TitleRenderer.BuildAss(null, Film, 25));
    }

    [Fact]
    public void Ass_BoxUsesTheBoxStyleWithItsOpacity()
    {
        var title = Title(0, 50);
        title.Style = TitleStyle.Presets.Single(p => p.Name == "Bauchbinde").Style with { BoxOpacity = 0.5, BoxColor = "#102030" };

        var ass = TitleRenderer.BuildAss([title], Film, 25)!;

        Assert.Contains(",Box,,0,0,0,,", ass);
        Assert.Contains(@"\3c&H302010&\3a&H80&", ass);
    }
}
