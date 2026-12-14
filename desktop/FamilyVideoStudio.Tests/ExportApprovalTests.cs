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
                "-f", "lavfi", "-i", "color=c=#646464:s=64x48:r=25",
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
