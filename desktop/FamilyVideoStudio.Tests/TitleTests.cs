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
        Assert.Contains(@"Dialogue: 0,0:00:00.00,0:00:02.00,Text,,0,0,0,,{\an4\fnGeorgia\fs72\b1\i0\c&H00D7FF&", ass);
        Assert.Contains(@"\pos(192,864)\fscx100\fscy100\frz0\1a&H00&", ass);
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
        Assert.Contains(@"\3c&H302010&", ass);
        Assert.Contains(@"\3a&H80&", ass);
    }

    private static TitleSpan Moving(int start, int end, params TitleKeyframe[] keys)
    {
        var t = Title(start, end);
        t.Keyframes = keys.ToList();
        return t;
    }

    [Fact]
    public void StateAt_InterpolatesLinearAndSmooth_AndHoldsOutsideTheKeyframes()
    {
        var t = Moving(0, 100,
            new TitleKeyframe { OffsetMs = 1000, X = 0.2 },
            new TitleKeyframe { OffsetMs = 3000, X = 0.6, Easing = TitleKeyframe.Linear },
            new TitleKeyframe { OffsetMs = 4000, X = 1.0, Scale = 2 });

        Assert.Equal(0.2, t.StateAt(0).X, 6);       // before the first keyframe: hold
        Assert.Equal(0.4, t.StateAt(2000).X, 6);    // linear half way
        Assert.Equal(0.8, t.StateAt(3500).X, 6);    // smooth half way is still the middle …
        Assert.True(t.StateAt(3250).X < 0.7);       // … but starts slower than linear
        Assert.Equal(2.0, t.StateAt(3999 + 500).Scale, 6); // after the last: hold
    }

    [Fact]
    public void SetStateAt_ChangesTheStyleOrRecordsAKeyframe()
    {
        var t = Title(0, 100);
        t.SetStateAt(500, new TitleState(0.3, 0.4, 1.5, 1, 10), addKeyframe: false);
        Assert.Null(t.Keyframes);
        Assert.Equal((0.3, 1.5, 10.0), (t.Style.X, t.Style.Scale, t.Style.Rotation));

        t.SetStateAt(2000, new TitleState(0.9, 0.4, 1, 1, 0), addKeyframe: true);
        t.SetStateAt(500, new TitleState(0.1, 0.4, 1, 1, 0), addKeyframe: true);
        t.SetStateAt(2000, new TitleState(0.8, 0.4, 1, 1, 0), addKeyframe: true); // same time: replaced
        Assert.NotNull(t.Keyframes);
        Assert.Equal([500, 2000], t.Keyframes.Select(k => k.OffsetMs));
        Assert.Equal(0.8, t.Keyframes[1].X);
    }

    [Fact]
    public void Ass_AnimatedTitleMovesInShortStepsAndFoldsTheFadesIntoItsOpacity()
    {
        var t = Moving(0, 50,
            new TitleKeyframe { OffsetMs = 0, X = 0.2, Easing = TitleKeyframe.Linear },
            new TitleKeyframe { OffsetMs = 2000, X = 0.8, Rotation = 90, Easing = TitleKeyframe.Linear });

        var lines = TitleRenderer.BuildAss([t], Film, 25)!.Split('\n').Where(l => l.StartsWith("Dialogue")).ToList();

        Assert.Equal(20, lines.Count); // 2 s in 100 ms steps
        Assert.StartsWith("Dialogue: 0,0:00:00.00,0:00:00.10,", lines[0]);
        Assert.Contains(@"\move(384,540,441.6,540)", lines[0]);
        Assert.Contains(@"\1a&HFF&", lines[0]);                 // fading in from invisible
        Assert.Contains(@"\t(\fscx100\fscy100\frz-4.5\1a&HAA&", lines[0]); // a third visible after 100 of 300 ms, 4.5° turned
        Assert.Contains(@"\move(1478.4,540,1536,540)", lines[^1]);
        Assert.DoesNotContain(@"\fad", lines[0]);
    }

    [Fact]
    public void Ass_AnimatedTitleJumpsWithItsContentOverACut()
    {
        // 50–250 runs over the cut 100–200. Moving left to right over 8 s, it is at 25 % when the cut starts
        // and at 75 % when the film goes on after the cut.
        var t = Moving(50, 250,
            new TitleKeyframe { OffsetMs = 0, X = 0, Easing = TitleKeyframe.Linear },
            new TitleKeyframe { OffsetMs = 8000, X = 1, Easing = TitleKeyframe.Linear });

        var lines = TitleRenderer.BuildAss([t], Film, 25)!.Split('\n').Where(l => l.StartsWith("Dialogue")).ToList();

        Assert.Contains(lines, l => l.StartsWith("Dialogue: 0,0:00:03.90,0:00:04.00,") && l.Contains(@"\move(456,540,480,540)"));
        Assert.Contains(lines, l => l.StartsWith("Dialogue: 0,0:00:04.00,0:00:04.10,") && l.Contains(@"\move(1440,540,1464,540)"));
    }
}
