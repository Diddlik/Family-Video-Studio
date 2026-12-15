using System.Diagnostics;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class ExportApprovalTests : IDisposable
{
    private const string Rec1 = "11111111111111111111111111111111";
    private const string Rec2 = "22222222222222222222222222222222";
    private readonly string _tempDir;

    public ExportApprovalTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-approval-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Export_WithoutApproval_IsRejected()
    {
        var project = Project(masterAudioEnd: 150);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ConcertExporter.ExportMp4Async(project, _tempDir, width: 320, height: 180));

        Assert.Contains("frei", ex.Message);
        Assert.Null(project.FinalExport);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "Exporte")));
    }

    [Fact]
    public async Task Export_WithCompleteApprovalOfGaplessDraft_RendersCompleteMp4()
    {
        var project = Project(masterAudioEnd: 150);

        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, width: 320, height: 180);

        Assert.True(File.Exists(info.Path));
        Assert.Equal("complete", info.Mode);
        Assert.Empty(info.Gaps);
        Assert.Equal(project.Draft!.Digest, info.Digest);
        Assert.Same(info, project.FinalExport);
    }

    [Fact]
    public async Task Export_WithApprovalOfEarlierDraft_IsRejected()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var earlier = project.ExportApproval!;

        ConcertDraftEngine.ApplyCut(project, 100, 150, "applause");
        Assert.Null(project.ExportApproval);

        project.ExportApproval = earlier;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ConcertExporter.ExportMp4Async(project, _tempDir, width: 320, height: 180));
        Assert.Contains("frei", ex.Message);
        Assert.Null(project.FinalExport);
    }

    [Fact]
    public async Task Export_WhenDraftContentNoLongerMatchesApprovedDigest_IsRejected()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        // E.g. a hand-edited project file: content changed, stored digest kept.
        project.Draft!.Brightness[Rec1] = 40;

        // The validator runs first, as in the predecessor, and already rejects the changed draft.
        var ex = await Assert.ThrowsAsync<ConcertDraftValidationException>(
            () => ConcertExporter.ExportMp4Async(project, _tempDir, width: 320, height: 180));
        Assert.Contains("aktuellen Projektfassung", ex.Message);
        Assert.Null(project.FinalExport);
    }

    [Fact]
    public async Task DraftWithGaps_CannotBeApprovedOrExportedAsComplete()
    {
        var project = Project(masterAudioEnd: 100);
        Assert.NotEmpty(project.Draft!.Warnings);
        ConcertDraftEngine.MarkPreviewChecked(project);

        var approveEx = Assert.Throws<InvalidOperationException>(
            () => ConcertDraftEngine.ApproveExport(project, incomplete: false));
        Assert.Contains("Quelllücke bei 4,00–6,00 s", approveEx.Message);
        Assert.Contains("unvollständig", approveEx.Message);
        Assert.Null(project.ExportApproval);

        // A stored "complete" approval for a draft with gaps is never valid.
        project.ExportApproval = new ExportApproval { Digest = project.Draft.Digest, Mode = "complete" };
        var exportEx = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ConcertExporter.ExportMp4Async(project, _tempDir, width: 320, height: 180));
        Assert.Contains("frei", exportEx.Message);
        Assert.Null(project.FinalExport);
    }

    [Fact]
    public void GaplessDraft_CannotBeApprovedAsIncomplete()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);

        var ex = Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.ApproveExport(project, incomplete: true));
        Assert.Contains("keine Quelllücken", ex.Message);
        Assert.Null(project.ExportApproval);
    }

    [Fact]
    public async Task DraftWithGaps_ApprovedAsIncomplete_ExportsAndSurvivesReopen()
    {
        var store = new ProjectStore(Path.Combine(_tempDir, "Projekte"));
        var project = Project(masterAudioEnd: 100);
        Assert.Equal(["Ton: 4,00–6,00 s"], ConcertDraftEngine.DescribeSourceGaps(project));

        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: true);
        store.SaveAtomic(project);
        var reopened = store.Read(project.Id);
        Assert.Equal("incomplete", reopened.ExportApproval!.Mode);
        Assert.True(ConcertDraftEngine.IsExportApproved(reopened));

        var info = await ConcertExporter.ExportMp4Async(reopened, store.DirectoryPath, width: 320, height: 180);
        Assert.True(File.Exists(info.Path));
        Assert.Equal("incomplete", info.Mode);
        var gap = Assert.Single(info.Gaps);
        Assert.Equal(("audio", 100, 150), (gap.Kind, gap.ExportStartFrame, gap.ExportEndFrame));

        store.SaveAtomic(reopened);
        var again = store.Read(project.Id);
        Assert.True(ConcertDraftEngine.IsExportApproved(again));
        Assert.Equal(info.Path, again.FinalExport!.Path);
        Assert.Equal(again.Draft!.Digest, again.FinalExport.Digest);

        ConcertDraftEngine.SetBrightness(again, new Dictionary<string, int> { [Rec1] = 20 });
        Assert.False(ConcertDraftEngine.IsExportApproved(again));
    }

    [Fact]
    public async Task Export_WithHevcHighQuality_WritesPlayableHevcToTheChosenPath()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var target = Path.Combine(_tempDir, "Ausgabe ä", "Sommerkonzert.mp4");
        var reports = new List<ExportProgress>();

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, new ExportSettings
        {
            Width = 640, Height = 360, Codec = ExportCodec.Hevc, Quality = ExportQuality.High,
            Speed = ExportSpeed.Fast, AudioBitrateKbps = 128, OutputPath = target,
        }, new SyncProgress(reports));

        Assert.Equal(target, info.Path);
        Assert.Equal("libx265", info.Encoder);
        var probe = Probe(target);
        Assert.Contains("codec_name=hevc", probe);
        Assert.Contains("codec_tag_string=hvc1", probe);
        Assert.Contains("width=640", probe);
        Assert.Contains("height=360", probe);
        Assert.Contains("codec_name=aac", probe);
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(target)!)); // no render workspace left
        Assert.NotEmpty(reports);
        Assert.True(reports.Select(r => r.Done).SequenceEqual(reports.Select(r => r.Done).Order()));
        Assert.Equal(reports[^1].Total - 1, reports[^1].Done); // the last step is the final file
    }

    [Fact]
    public async Task Export_WithBitrateTarget_OverwritesAnExistingFile()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var target = Path.Combine(_tempDir, "Film.mp4");
        File.WriteAllText(target, "alt");

        await ConcertExporter.ExportMp4Async(project, _tempDir, new ExportSettings
        {
            Width = 320, Height = 180, VideoBitrateKbps = 800, Speed = ExportSpeed.Fast, OutputPath = target,
        });

        Assert.Contains("codec_name=h264", Probe(target));
    }

    [Fact]
    public async Task Export_Cancelled_StopsAndLeavesNoFiles()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var target = Path.Combine(_tempDir, "Abbruch", "Film.mp4");
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(r => { if (r.Done >= 1) cts.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConcertExporter.ExportMp4Async(
            project, _tempDir, new ExportSettings { Width = 320, Height = 180, OutputPath = target }, progress, cts.Token));

        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(target)!));
        Assert.Null(project.FinalExport);
    }

    [Fact]
    public async Task Export_WithGraphicsCard_WhenOneIsAvailable()
    {
        var hardware = await ExportEncoders.DetectHardwareAsync();
        if (hardware.Count == 0) return; // nothing to check on a computer without a supported graphics card
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, new ExportSettings
        {
            Width = 640, Height = 360, Codec = ExportCodec.Hevc, Hardware = hardware[0],
        });

        Assert.Equal($"hevc_{hardware[0]}", info.Encoder);
        Assert.Contains("codec_name=hevc", Probe(info.Path));
    }

    [Theory]
    [InlineData(1920, 1081)]
    [InlineData(32, 32)]
    public async Task Export_WithUnsupportedSize_IsRejectedBeforeRendering(int width, int height)
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        await Assert.ThrowsAsync<ArgumentException>(() => ConcertExporter.ExportMp4Async(
            project, _tempDir, new ExportSettings { Width = width, Height = height }));
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "Exporte")));
    }

    [Fact]
    public void EncoderArguments_FollowCodecQualityAndBitrate()
    {
        var x265 = string.Join(' ', new ExportSettings { Codec = ExportCodec.Hevc, Quality = ExportQuality.VeryHigh, Speed = ExportSpeed.Best }.VideoEncoderArguments());
        Assert.Contains("-c:v libx265 -preset slow -crf 20", x265);
        var nvenc = string.Join(' ', new ExportSettings { Hardware = HardwareEncoder.Nvidia, VideoBitrateKbps = 10000 }.VideoEncoderArguments());
        Assert.Contains("-c:v h264_nvenc -preset p5", nvenc);
        Assert.Contains("-b:v 10000k -maxrate 15000k", nvenc);
        Assert.DoesNotContain("-cq", nvenc);
        // A bitrate target gives a size estimate of bitrate × duration.
        var size = new ExportSettings { VideoBitrateKbps = 8000, AudioBitrateKbps = 192 }.EstimateBytes(60, 25);
        Assert.Equal((8000 + 192) * 1000L / 8 * 60, size);
    }

    [Fact]
    public void OriginalSize_FollowsTheSharpestSource()
    {
        Assert.Equal((3840, 2160), ExportSettings.OriginalSize([(1920, 1080), (3840, 2160), (1080, 1920)]));
        Assert.Equal((1920, 1080), ExportSettings.OriginalSize([(1440, 1080)]));
        Assert.Equal((1920, 1080), ExportSettings.OriginalSize([(1080, 1920)])); // a portrait phone alone
        Assert.Equal((1280, 720), ExportSettings.OriginalSize([(1281, 721)]));
        Assert.Null(ExportSettings.OriginalSize([]));
    }

    [Fact]
    public async Task Titles_ChangeTheDigest_KeepOldDigests_UndoAndBurnIntoTheExport()
    {
        var project = Project(masterAudioEnd: 150);
        var before = project.Draft!.Digest;
        ConcertDraftEngine.SetTitles(project, []);
        Assert.Equal(before, project.Draft.Digest); // no titles: same digest as before ticket 23
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var snapshot = ConcertDraftEngine.CaptureSnapshot(project.Draft);

        // A white box over the middle of the frame from 1 s to 5 s.
        ConcertDraftEngine.SetTitles(project, [new TitleSpan
        {
            Text = "████", StartFrame = 25, EndFrame = 125,
            Style = new TitleStyle { Size = 300, Color = "#FFFFFF", Outline = 0, Shadow = 0, FadeInMs = 0, FadeOutMs = 0 },
        }]);
        Assert.NotEqual(before, project.Draft.Digest);
        Assert.Null(project.ExportApproval);
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.SetTitles(project, [new TitleSpan { Text = "zu lang", StartFrame = 100, EndFrame = 200 }]));

        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, ExportSettings.Legacy(320, 180));
        Assert.True(CenterLuma(info.Path, 3.0) > 200, "Der Titel muss in der Bildmitte zu sehen sein.");
        Assert.True(CenterLuma(info.Path, 0.5) < 130, "Vor dem Titel bleibt das graue Bild.");

        ConcertDraftEngine.RestoreSnapshot(project, snapshot);
        Assert.Null(project.Draft.Titles);
        Assert.Equal(before, project.Draft.Digest);
    }

    [Fact]
    public async Task AnimatedTitle_MovesInTheExport()
    {
        var project = Project(masterAudioEnd: 150);
        var title = new TitleSpan
        {
            Text = "████", StartFrame = 0, EndFrame = 150,
            Style = new TitleStyle { Size = 160, Color = "#FFFFFF", Outline = 0, Shadow = 0, FadeInMs = 0, FadeOutMs = 0 },
            Keyframes =
            [
                new TitleKeyframe { OffsetMs = 1000, X = 0.2, Easing = TitleKeyframe.Linear },
                new TitleKeyframe { OffsetMs = 5000, X = 0.8, Easing = TitleKeyframe.Linear },
            ],
        };
        ConcertDraftEngine.SetTitles(project, [title]);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, ExportSettings.Legacy(320, 180));

        Assert.True(Luma(info.Path, 0.5, 64, 90) > 200, "Am Anfang steht der Block links.");
        Assert.True(Luma(info.Path, 0.5, 256, 90) < 130);
        Assert.True(Luma(info.Path, 5.5, 256, 90) > 200, "Am Ende steht er rechts.");
        Assert.True(Luma(info.Path, 5.5, 64, 90) < 130);
    }

    private static TitleCard WhiteCard(string audio) => new()
    {
        Text = "", Background = TitleCard.BackgroundColor, Color = "#FFFFFF", DurationMs = 2000, FadeMs = 400, Audio = audio,
    };

    [Fact]
    public async Task CardOverTheFilm_KeepsTheLength_BlendsIntoTheFilm_AndBecomesTheCover()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.SetCards(project, WhiteCard(TitleCard.AudioOver), null);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, ExportSettings.Legacy(320, 180));

        Assert.Equal(6.0, Duration(info.Path), 1);
        Assert.True(Luma(info.Path, 0.5, 20, 20) > 240, "Die Karte deckt den Filmanfang.");
        Assert.True(Luma(info.Path, 3.0, 20, 20) < 130, "Danach läuft der Film.");
        var streams = Probe(info.Path);
        Assert.Contains("codec_name=mjpeg", streams); // the cover
        Assert.Contains("codec_name=aac", streams);
    }

    [Fact]
    public async Task CardsThatStandAlone_MakeTheFilmLonger_WithSilence()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.SetCards(project, WhiteCard(TitleCard.AudioSilence), WhiteCard(TitleCard.AudioSilence));
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, ExportSettings.Legacy(320, 180));

        Assert.Equal(10.0, Duration(info.Path), 1);
        Assert.True(Luma(info.Path, 1.0, 20, 20) > 240, "Titelkarte vor dem Film.");
        Assert.True(Luma(info.Path, 0.05, 20, 20) < 100, "Sie kommt aus dem Schwarz.");
        Assert.True(Luma(info.Path, 5.0, 20, 20) < 130, "Dann der Film.");
        Assert.True(Luma(info.Path, 9.0, 20, 20) > 240, "Abspann nach dem Film.");
        Assert.Equal(Duration(info.Path, "a:0"), Duration(info.Path, "v:0"), 1);
    }

    [Fact]
    public void Cards_ChangeTheDigest_UndoAndRejectInvalidValues()
    {
        var project = Project(masterAudioEnd: 150);
        var before = project.Draft!.Digest;
        ConcertDraftEngine.SetCards(project, null, null);
        Assert.Equal(before, project.Draft.Digest); // no cards: same digest as before ticket 25
        var snapshot = ConcertDraftEngine.CaptureSnapshot(project.Draft);

        ConcertDraftEngine.SetCards(project, TitleCard.Create(intro: true), null);
        Assert.NotEqual(before, project.Draft.Digest);
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.SetCards(project, new TitleCard { DurationMs = 2000, FadeMs = 1500 }, null));
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.SetCards(project, new TitleCard { DurationMs = 5000 }, new TitleCard { DurationMs = 5000 }));
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.SetCards(project, new TitleCard { Background = TitleCard.BackgroundImage }, null));
        Assert.NotNull(project.Draft.Intro); // a rejected change keeps the card

        ConcertDraftEngine.RestoreSnapshot(project, snapshot);
        Assert.Null(project.Draft.Intro);
        Assert.Equal(before, project.Draft.Digest);
    }

    [Fact]
    public async Task CardPreview_ShowsTheCardOverTheFilmAndIsCached()
    {
        var project = Project(masterAudioEnd: 150);
        var card = WhiteCard(TitleCard.AudioOver);
        ConcertDraftEngine.SetCards(project, card, null);
        var dir = Path.Combine(_tempDir, "preview");

        var path = await CardPreviewRenderer.RenderAsync(project, card, intro: true, dir, CancellationToken.None);

        Assert.Equal(2.0, Duration(path), 1);
        Assert.True(Luma(path, 0.5, 20, 20) > 240);
        Assert.True(Luma(path, 1.95, 20, 20) < 200, "Am Ende blendet die Karte in den Film.");
        Assert.Equal(path, await CardPreviewRenderer.RenderAsync(project, card, intro: true, dir, CancellationToken.None));
        Assert.Single(Directory.GetFiles(dir)); // no leftovers
        Assert.NotEqual(path, CardPreviewRenderer.FileFor(project, new TitleCard { Text = "anders", Background = TitleCard.BackgroundColor, Color = "#FFFFFF", DurationMs = 2000, FadeMs = 400 }, true, dir));
    }

    private static TransitionSpec Spec(string kind, int ms = 1000, string direction = "left") => new() { Kind = kind, DurationMs = ms, Direction = direction };

    [Fact]
    public void TransitionPlan_FindsCameraChangesAndCuts_ShortensAndDropsStaleExceptions()
    {
        var project = Project(masterAudioEnd: 150);
        Assert.Equal([0, 50, 100, 150], project.Draft!.Video.Select(c => c.StartFrame).Append(150)); // Bühne, Seite, Bühne
        ConcertDraftEngine.ApplyCut(project, 110, 130, "break");
        var boundaries = TransitionPlanner.Boundaries(project.Draft);
        Assert.Equal([(BoundaryKind.CameraChange, 50), (BoundaryKind.CameraChange, 100), (BoundaryKind.Cut, 110)],
            boundaries.Select(b => (b.Kind, b.Frame)));

        var before = project.Draft.Digest;
        ConcertDraftEngine.SetTransitions(project, new TransitionSettings
        {
            CameraRule = Spec(TransitionSpec.Crossfade, 1000),
            CutRule = Spec(TransitionSpec.Black, 3000),
            Overrides = [new TransitionOverride(100, Spec(TransitionSpec.None)), new TransitionOverride(77, Spec(TransitionSpec.Wipe))],
        });
        Assert.NotEqual(before, project.Draft.Digest);
        Assert.Equal([100], project.Draft.Transitions!.Overrides.Select(o => o.Frame)); // 77 is no cut point

        var plan = TransitionPlanner.Plan(project);
        // 50: 1 s crossfade = 12 frames each side. 100: exception "hard". 110: 3 s wanted, but the clip 100–110 has 10 frames.
        Assert.Equal([(50, 12, "crossfade"), (110, 5, "black")], plan.Select(t => (t.Boundary.Frame, t.Half, t.Spec.Kind)));
        var pieces = TransitionPlanner.VideoPieces(project.Draft, plan);
        Assert.Equal(project.Draft.Video.Sum(c => c.EndFrame - c.StartFrame), pieces.Sum(p => p.Frames));
        var audio = TransitionPlanner.AudioPieces(project.Draft, plan);
        Assert.Equal(pieces.Sum(p => p.Frames), audio.Sum(p => p.Frames));
        Assert.Single(audio.OfType<TransitionPlanner.TransitionPiece>()); // only the cut blends the sound

        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.SetTransitions(project, new TransitionSettings { CameraRule = Spec(TransitionSpec.Crossfade, 9000) }));
        ConcertDraftEngine.SetTransitions(project, new TransitionSettings { CameraRule = Spec(TransitionSpec.None) });
        Assert.Null(project.Draft.Transitions); // nothing left: hard cuts, digest as without transitions
    }

    [Fact]
    public void TransitionPlan_ShortensWhereACameraHasNoMorePicture()
    {
        var project = Project(masterAudioEnd: 150);
        // The second camera's file ends at 4.2 s (frame 105): at frame 100 its picture can only run 5 frames past the cut.
        project.Synchronization!.Recordings[Rec2][0].Duration = 4.2; // picture up to frame 105
        ConcertDraftEngine.SetTransitions(project, new TransitionSettings { CameraRule = Spec(TransitionSpec.Crossfade, 1000) });
        var plan = TransitionPlanner.Plan(project);
        Assert.Equal([(50, 12), (100, 5)], plan.Select(t => (t.Boundary.Frame, t.Half)));
    }

    [Theory]
    [InlineData(TransitionSpec.Crossfade, 40, 90)]  // half way: between dark and gray
    [InlineData(TransitionSpec.Black, 0, 30)]      // half way: black
    [InlineData(TransitionSpec.White, 170, 256)]   // half way: white
    public async Task CameraChangeTransition_BlendsThePictureAndKeepsTheLength(string kind, int low, int high)
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.SetTransitions(project, new TransitionSettings { CameraRule = Spec(kind, 1000) });
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, ExportSettings.Legacy(320, 180));

        Assert.Equal(6.0, Duration(info.Path), 1);
        Assert.Equal(Duration(info.Path, "a:0"), Duration(info.Path, "v:0"), 1);
        Assert.InRange(CenterLuma(info.Path, 1.0), 90, 120);   // Bühne before
        Assert.InRange(CenterLuma(info.Path, 2.0), low, high); // the transition at 2 s
        Assert.InRange(CenterLuma(info.Path, 3.0), 15, 45);   // Seite after
    }

    [Fact]
    public async Task CutTransition_WipeAndSlide_RenderWithSoundAndKeepTheLength()
    {
        var project = Project(masterAudioEnd: 150);
        ConcertDraftEngine.ApplyCut(project, 60, 80, "break");
        ConcertDraftEngine.SetTransitions(project, new TransitionSettings
        {
            CameraRule = Spec(TransitionSpec.Slide, 600, "up"),
            CutRule = Spec(TransitionSpec.Wipe, 600, "right"),
        });
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, ExportSettings.Legacy(320, 180));

        Assert.Equal(5.2, Duration(info.Path), 1);
        Assert.Equal(Duration(info.Path, "a:0"), Duration(info.Path, "v:0"), 1);

        var preview = Path.Combine(_tempDir, "uebergang.mp4");
        var cut = TransitionPlanner.Boundaries(project.Draft!).First(b => b.Kind == BoundaryKind.Cut);
        await ConcertExporter.RenderTransitionPreviewAsync(project, cut, preview, CancellationToken.None);
        Assert.InRange(Duration(preview), 3.5, 4.5);
    }

    private static double Duration(string path, string? stream = null)
    {
        var psi = new ProcessStartInfo("ffprobe") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        var args = stream is null
            ? new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path }
            : ["-v", "error", "-select_streams", stream, "-show_entries", "stream=duration", "-of", "csv=p=0", path];
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int CenterLuma(string path, double seconds) => Luma(path, seconds, 160, 90);

    private static int Luma(string path, double seconds, int x, int y)
    {
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error", "-ss", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", path,
                     "-frames:v", "1", "-vf", $"crop=2:2:{x - 1}:{y - 1},format=gray", "-f", "rawvideo", "-" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        using var ms = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(ms);
        p.WaitForExit();
        return ms.ToArray().Max();
    }

    private static string Probe(string path)
    {
        var psi = new ProcessStartInfo("ffprobe") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error", "-show_entries", "stream=codec_name,codec_tag_string,width,height", "-of", "default=nw=1", path })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return text;
    }

    /// <summary>Reports synchronously, unlike Progress&lt;T&gt;, so the test sees every step in order.</summary>
    private sealed class SyncProgress(Action<ExportProgress> onReport) : IProgress<ExportProgress>
    {
        public SyncProgress(List<ExportProgress> sink) : this(sink.Add) { }
        public void Report(ExportProgress value) => onReport(value);
    }

    // Two synthetic 6 s cameras; the master audio covers frames 0..masterAudioEnd,
    // so a value below 150 leaves an audio source gap at the end of the concert.
    private ProjectDocument Project(int masterAudioEnd)
    {
        var cam1 = Path.Combine(_tempDir, "Bühne.mov");
        var cam2 = Path.Combine(_tempDir, "Seite.mov");
        if (!File.Exists(cam1))
            WriteCameras(); // the validator checks the identity of every source file
        var doc = new ProjectDocument
        {
            Id = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            Name = "Freigabe-Test",
            Master = Rec1,
            Revision = 1,
            Recordings =
            [
                new RecordingEntry { Id = Rec1, Name = "Bühne", Sources = [cam1] },
                new RecordingEntry { Id = Rec2, Name = "Seite", Sources = [cam2] },
            ],
            Synchronization = new SyncReport
            {
                Fps = 25,
                StartFrame = 0,
                EndFrame = 150,
                DurationFrames = 150,
                Master = Rec1,
                MasterTimelineComplete = true,
                Recordings = new Dictionary<string, List<SyncSourceReport>>
                {
                    [Rec1] = [Source(cam1, "reference")],
                    [Rec2] = [Source(cam2, "aligned")],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment
                        {
                            StartFrame = 0, EndFrame = masterAudioEnd, Recording = Rec1, SourceIndex = 0, StreamIndex = 1, Kind = "reference",
                        }
                    ],
                },
            },
        };
        var direction = new DirectionSpec { ShotFrames = 50, Preferred = [Rec1, Rec2] };
        doc.Draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(doc.Synchronization),
            Direction = direction,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 150, Kind = "protected" }],
            Cuts = [],
            Video = ConcertDraftEngine.PlanVideo(doc, direction),
        };
        // Any edit finalizes the draft: audio, warnings and digest are rebuilt.
        ConcertDraftEngine.SetBrightness(doc, []);
        return doc;
    }

    private static SyncSourceReport Source(string path, string status) => new()
    {
        SourceIndex = 0, Path = path, Status = status,
        Identity = SourceIdentity.TryRead(path),
        Duration = 6.0, OffsetSeconds = 0.0, Rate = 1.0,
        Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 150 },
        Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 150 },
    };

    private void WriteCameras()
    {
        foreach (var name in new[] { "Bühne.mov", "Seite.mov" })
        {
            var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[]
            {
                "-v", "error",
                // The second camera is darker, so a blend between them can be measured.
                "-f", "lavfi", "-i", name == "Seite.mov" ? "color=c=#202020:s=64x48:r=25" : "color=c=#646464:s=64x48:r=25",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                "-t", "6", "-c:v", "mpeg4", "-c:a", "pcm_s16le", Path.Combine(_tempDir, name),
            }) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi)!;
            var err = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Assert.True(proc.ExitCode == 0, err);
        }
    }
}
