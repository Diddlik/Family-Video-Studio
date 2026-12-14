using System.Diagnostics;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>Fixes from the code review of the Python migration (tickets 15 to 18).</summary>
public sealed class ReviewFixTests : IDisposable
{
    private const string Rec1 = "11111111111111111111111111111111";
    private const string Rec2 = "22222222222222222222222222222222";
    private readonly string _tempDir;

    public ReviewFixTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-review-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    // ---- US 28: approval needs a checked preview of the current draft ----

    [Fact]
    public void Approval_WithoutCheckedPreview_IsRejected()
    {
        var project = Project();

        var ex = Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.ApproveExport(project, incomplete: false));

        Assert.Equal("Prüfe zuerst die Vorschau der aktuellen Schnittfassung.", ex.Message);
        Assert.Null(project.ExportApproval);
    }

    [Fact]
    public void Approval_AfterPreviewOfCurrentDraft_Succeeds_ButAnEditNeedsANewPreview()
    {
        var project = Project();
        var digest = project.Draft!.Digest;

        ConcertDraftEngine.MarkPreviewChecked(project);

        Assert.Equal(digest, project.Draft.Preview);
        Assert.Equal(digest, project.Draft.Digest); // the preview mark is not part of the digest
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        Assert.True(ConcertDraftEngine.IsExportApproved(project));

        ConcertDraftEngine.ApplyCut(project, 100, 150, "applause");
        Assert.Null(project.Draft.Preview);
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.ApproveExport(project, incomplete: false));
    }

    // ---- helpers ----

    private ProjectDocument Project(string? cam1 = null, string? cam2 = null)
    {
        cam1 ??= TestSources.Placeholder("Review-Bühne.mov");
        cam2 ??= TestSources.Placeholder("Review-Seite.mov");
        var doc = new ProjectDocument
        {
            Id = "cccccccccccccccccccccccccccccccc",
            Name = "Review-Test",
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
                        new MasterAudioSegment { StartFrame = 0, EndFrame = 150, Recording = Rec1, SourceIndex = 0, StreamIndex = 1, Kind = "reference" },
                    ],
                },
            },
        };
        TestSources.StampIdentities(doc.Synchronization);
        var direction = new DirectionSpec { ShotFrames = 50, Preferred = [Rec1, Rec2] };
        doc.Draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(doc.Synchronization),
            Direction = direction,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 150, Kind = "protected" }],
            Video = ConcertDraftEngine.PlanVideo(doc, direction),
        };
        ConcertDraftEngine.SetBrightness(doc, []);
        return doc;
    }

    private static SyncSourceReport Source(string path, string status) => new()
    {
        SourceIndex = 0, Path = path, Status = status, Duration = 6.0, OffsetSeconds = 0.0, Rate = 1.0,
        Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 150 },
        Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 150 },
    };

    private static void RunFfmpeg(string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, err);
    }
}
