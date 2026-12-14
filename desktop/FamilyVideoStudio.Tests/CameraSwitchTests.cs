using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>Ticket 12: swapping the camera on the timeline (range, playhead clip, split, live cut).</summary>
public sealed class CameraSwitchTests
{
    private const string Stage = "11111111111111111111111111111111";   // one file, 0–150
    private const string Side = "22222222222222222222222222222222";    // two files, 0–80 and 80–150
    private const string Hall = "33333333333333333333333333333333";    // two files, 0–60 and 90–150 (gap 60–90)
    private const string Gallery = "44444444444444444444444444444444"; // one file, 0–150, uncertain sync

    // 150 frames (6 s at 25 fps). The draft starts as one clip of the stage camera over the whole concert.
    private static ProjectDocument Project()
    {
        var stage = TestSources.Placeholder("Switch-Bühne.mov");
        var side = new[] { TestSources.Placeholder("Switch-Seite-1.mp4"), TestSources.Placeholder("Switch-Seite-2.mp4") };
        var hall = new[] { TestSources.Placeholder("Switch-Saal-1.mov"), TestSources.Placeholder("Switch-Saal-2.mov") };
        var gallery = TestSources.Placeholder("Switch-Empore.mov");
        var project = new ProjectDocument
        {
            Id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            Name = "Konzert",
            Master = Stage,
            Recordings =
            [
                new RecordingEntry { Id = Stage, Name = "Bühne", Sources = [stage] },
                new RecordingEntry { Id = Side, Name = "Seite", Sources = [.. side] },
                new RecordingEntry { Id = Hall, Name = "Saal", Sources = [.. hall] },
                new RecordingEntry { Id = Gallery, Name = "Empore", Sources = [gallery] },
            ],
            Synchronization = new SyncReport
            {
                Fps = 25,
                StartFrame = 0,
                EndFrame = 150,
                DurationFrames = 150,
                Master = Stage,
                MasterTimelineComplete = true,
                Recordings = new Dictionary<string, List<SyncSourceReport>>
                {
                    [Stage] = [Source(stage, 0, "reference", 0, 150)],
                    [Side] = [Source(side[0], 0, "aligned", 0, 80), Source(side[1], 1, "aligned", 80, 150)],
                    [Hall] = [Source(hall[0], 0, "aligned", 0, 60), Source(hall[1], 1, "aligned", 90, 150)],
                    [Gallery] = [Source(gallery, 0, "uncertain", 0, 150)],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment { StartFrame = 0, EndFrame = 150, Recording = Stage, SourceIndex = 0, StreamIndex = 1, Kind = "reference" },
                    ],
                },
            },
        };
        var direction = new DirectionSpec { ShotFrames = 150, Restricted = true, Preferred = [Stage] };
        project.Draft = new DraftDocument
        {
            Direction = direction,
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization),
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 150, Kind = "protected" }],
            Video = ConcertDraftEngine.PlanVideo(project, direction),
        };
        ConcertDraftEngine.FinalizeDraft(project, project.Draft, project.Synchronization);
        ConcertDraftValidator.Validate(project);
        return project;
    }

    private static SyncSourceReport Source(string path, int index, string status, int start, int end) => new()
    {
        SourceIndex = index, Path = path, Status = status, Duration = (end - start) / 25.0,
        OffsetSeconds = start / 25.0, Rate = 1.0, Identity = SourceIdentity.TryRead(path),
        Video = new TrackCoverage { StreamIndex = 0, StartFrame = start, EndFrame = end },
        Audio = new TrackCoverage { StreamIndex = 1, StartFrame = start, EndFrame = end },
    };

    private static List<(int Start, int End, string? Recording, int? Source)> Shots(ProjectDocument project) =>
        project.Draft!.Video.Select(c => (c.StartFrame, c.EndFrame, c.Recording, c.SourceIndex)).ToList();

    private static List<(int Start, int End, string? Recording, int? Source, int? Stream)> Audio(ProjectDocument project) =>
        project.Draft!.Audio.Select(c => (c.StartFrame, c.EndFrame, c.Recording, c.SourceIndex, c.StreamIndex)).ToList();

    [Fact]
    public void ReplaceRange_SwapsOnlyTheSelection_AndKeepsMasterAudio()
    {
        var project = Project();
        var audio = Audio(project);

        ConcertDraftEngine.ReplaceRange(project, 25, 50, Side);

        Assert.Equal(
            [(0, 25, Stage, 0), (25, 50, Side, 0), (50, 150, Stage, 0)],
            Shots(project));
        Assert.Equal(audio, Audio(project));
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public void SplitAtPlayhead_ThenSwapClipUnderPlayhead_ChangesOnlyTheSecondHalf()
    {
        var project = Project();

        ConcertDraftEngine.SplitClipAt(project, 100);
        Assert.Equal([(0, 100, Stage, 0), (100, 150, Stage, 0)], Shots(project));
        ConcertDraftValidator.Validate(project);

        ConcertDraftEngine.ReplaceClipAtFrame(project, 120, Hall);
        Assert.Equal([(0, 100, Stage, 0), (100, 150, Hall, 1)], Shots(project));
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public void Swap_AcrossFileBoundary_SpreadsOverSourceFiles_AndSwapsBackAsOneShot()
    {
        var project = Project();
        var audio = Audio(project);

        ConcertDraftEngine.ReplaceClipAtFrame(project, 10, Side);
        Assert.Equal([(0, 80, Side, 0), (80, 150, Side, 1)], Shots(project));
        ConcertDraftValidator.Validate(project);

        // Both files of the side camera form one shot, so the playhead in the first file swaps all of it.
        ConcertDraftEngine.ReplaceClipAtFrame(project, 10, Stage);
        Assert.Equal([(0, 150, Stage, 0)], Shots(project));
        Assert.Equal(audio, Audio(project));
    }

    [Fact]
    public void Swap_OverCoverageGap_IsRejectedWithTimeSpan_AndChangesNothing()
    {
        var project = Project();
        var digest = project.Draft!.Digest;

        var error = Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.ReplaceRange(project, 30, 120, Hall));

        Assert.Contains("„Saal“", error.Message);
        Assert.Contains("2,40–3,60 s", error.Message);
        Assert.Equal(digest, project.Draft.Digest);
        Assert.Equal([(0, 150, Stage, 0)], Shots(project));
    }

    [Fact]
    public void Swap_ToUncertainSync_IsRejectedWithTimeSpan()
    {
        var project = Project();

        var error = Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.ReplaceRange(project, 0, 50, Gallery));

        Assert.Contains("unsicher", error.Message);
        Assert.Contains("0,00–2,00 s", error.Message);
        Assert.Null(ConcertDraftEngine.DescribeCoverageProblem(project, 0, 50, Hall));
        Assert.NotNull(ConcertDraftEngine.DescribeCoverageProblem(project, 0, 50, Gallery));
    }

    [Fact]
    public void VideoSourceAt_FindsTheSafeFileOfACameraAtAFrame()
    {
        var project = Project();

        Assert.Equal(1, ConcertDraftEngine.VideoSourceAt(project, Side, 100)?.SourceIndex);
        Assert.Equal(0, ConcertDraftEngine.VideoSourceAt(project, Side, 79)?.SourceIndex);
        Assert.Null(ConcertDraftEngine.VideoSourceAt(project, Hall, 70));
        Assert.Null(ConcertDraftEngine.VideoSourceAt(project, Gallery, 10));
    }

    [Fact]
    public void LiveCut_SwitchesFromTheFrameToTheEndOfTheShot()
    {
        var project = Project();
        var audio = Audio(project);

        ConcertDraftEngine.SwitchCameraFrom(project, 40, Side);
        ConcertDraftEngine.SwitchCameraFrom(project, 100, Hall);

        Assert.Equal([(0, 40, Stage, 0), (40, 80, Side, 0), (80, 100, Side, 1), (100, 150, Hall, 1)], Shots(project));
        Assert.Equal(audio, Audio(project));
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public void SwapOnlyTouchesKeptPicture_WhenSelectionSpansACut()
    {
        var project = Project();
        project.Draft!.Sections =
        [
            new SectionSpan { StartFrame = 0, EndFrame = 50, Kind = "protected" },
            new SectionSpan { StartFrame = 50, EndFrame = 100, Kind = "applause" },
            new SectionSpan { StartFrame = 100, EndFrame = 150, Kind = "protected" },
        ];
        ConcertDraftEngine.ApplyCut(project, 60, 95, "applause");

        // The hall camera has no picture in 60–90, but that part is cut away.
        ConcertDraftEngine.ReplaceRange(project, 40, 120, Hall);

        Assert.Equal([(0, 40, Stage, 0), (40, 60, Hall, 0), (95, 120, Hall, 1), (120, 150, Stage, 0)], Shots(project));
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public void EverySwapStep_CanBeUndoneWithASnapshot()
    {
        var project = Project();
        var start = (Digest: project.Draft!.Digest, Shots: Shots(project));

        var beforeSplit = ConcertDraftEngine.CaptureSnapshot(project.Draft);
        ConcertDraftEngine.SplitClipAt(project, 75);
        var afterSplit = (Digest: project.Draft.Digest, Shots: Shots(project));
        var beforeSwap = ConcertDraftEngine.CaptureSnapshot(project.Draft);
        ConcertDraftEngine.ReplaceClipAtFrame(project, 80, Side);

        ConcertDraftEngine.RestoreSnapshot(project, beforeSwap);
        Assert.Equal(afterSplit.Digest, project.Draft.Digest);
        Assert.Equal(afterSplit.Shots, Shots(project));
        ConcertDraftEngine.RestoreSnapshot(project, beforeSplit);
        Assert.Equal(start.Digest, project.Draft.Digest);
        Assert.Equal(start.Shots, Shots(project));
        ConcertDraftValidator.Validate(project);
    }
}
