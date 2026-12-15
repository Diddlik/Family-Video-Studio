using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public class TitleCardTests
{
    [Fact]
    public void Timing_OverTheFilmKeepsTheLength_AloneAddsToIt()
    {
        var draft = new DraftDocument { Video = [new MediaSpan { StartFrame = 0, EndFrame = 250 }] };
        draft.Intro = new TitleCard { DurationMs = 3000 };
        draft.Outro = new TitleCard { DurationMs = 2000, Audio = TitleCard.AudioSilence };

        var t = CardTiming.Of(draft, 25);

        Assert.Equal((10.0, 0.0, 3.0), (t.FilmSeconds, t.IntroStart, t.IntroSeconds));
        Assert.Equal((10.0, 2.0), (t.OutroStart, t.OutroSeconds));
        Assert.Equal(12.0, t.TotalSeconds);
        Assert.Equal(0.0, t.FilmOffset);
    }

    [Fact]
    public void KenBurns_IsAnFfmpegExpressionOverTheOutputFrames()
    {
        var kb = new KenBurns { From = new KenBurnsView(1, 0.5, 0.5), To = new KenBurnsView(1.5, 0.3, 0.5), Easing = TitleKeyframe.Linear };

        Assert.Equal("1+(0.5)*min(1,on/99)", TitleCardRenderer.KenBurnsExpr(kb, 100, v => v.Zoom));
        Assert.Equal("0.5", TitleCardRenderer.KenBurnsExpr(kb, 100, v => v.Y));
        Assert.Contains("*(3-2*", TitleCardRenderer.KenBurnsExpr(kb with { Easing = TitleKeyframe.Smooth }, 100, v => v.X));
    }

    [Fact]
    public void CardText_IsTimedOverTheWholeCard()
    {
        var ass = TitleCardRenderer.BuildAss(new TitleCard { Text = "Sommerkonzert", DurationMs = 4000 }, 25)!;
        Assert.Contains("Dialogue: 0,0:00:00.00,0:00:04.00,", ass);
        Assert.Contains("}Sommerkonzert", ass);
        Assert.Null(TitleCardRenderer.BuildAss(new TitleCard { Text = " " }, 25));
    }

    [Fact]
    public async Task PictureCardWithKenBurnsAndText_RendersAllFramesWithTransparency()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fvs-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var image = Path.Combine(dir, "bild.png");
            Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc=s=640x480:d=1", "-frames:v", "1", image);
            var project = new ProjectDocument { Synchronization = new SyncReport { Fps = 25 } };
            var card = new TitleCard
            {
                Text = "Sommer ⧸ {Konzert}", Background = TitleCard.BackgroundImage, ImagePath = image, DurationMs = 2000,
                KenBurns = new KenBurns(),
            };
            var layer = Path.Combine(dir, "card.mkv");

            await TitleCardRenderer.RenderLayerAsync(project, card, intro: true, 320, 180, layer, CancellationToken.None);
            var cover = Path.Combine(dir, "cover.jpg");
            await TitleCardRenderer.RenderCoverAsync(layer, card, 320, 180, cover, CancellationToken.None);

            var probe = Run("ffprobe", "-v", "error", "-count_frames", "-show_entries", "stream=pix_fmt,nb_read_frames,width", "-of", "csv=p=0", layer);
            Assert.Equal("320,yuva420p,50", probe.Trim());
            Assert.True(new FileInfo(cover).Length > 1000);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FilmPieces_AreTheClipsUnderTheCard()
    {
        var project = new ProjectDocument
        {
            Synchronization = new SyncReport { Fps = 25 },
            Draft = new DraftDocument { Video = [new MediaSpan { StartFrame = 0, EndFrame = 30, Recording = "a" }, new MediaSpan { StartFrame = 100, EndFrame = 200, Recording = "b" }] },
        };
        var card = new TitleCard { DurationMs = 2000 }; // 50 frames

        var intro = CardPreviewRenderer.FilmPieces(project, intro: true, card);
        var outro = CardPreviewRenderer.FilmPieces(project, intro: false, card);

        Assert.Equal([("a", 0, 30), ("b", 0, 20)], intro.Select(p => (p.Clip.Recording!, p.Skip, p.Count)));
        Assert.Equal([("b", 50, 50)], outro.Select(p => (p.Clip.Recording!, p.Skip, p.Count)));
    }

    private static string Run(string exe, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err.Result);
        return output;
    }
}
