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

    // ---- Validator: sources without a file identity ----

    [Fact]
    public void SourceWithoutIdentity_IsRejectedWithRequestToSynchronizeAgain()
    {
        var project = Project();
        project.Synchronization!.Recordings[Rec2][0].Identity = null;
        Reseal(project);

        var ex = Assert.Throws<ConcertDraftValidationException>(() => ConcertDraftValidator.Validate(project));

        Assert.Equal(ConcertDraftValidator.LegacyProjectMessage, ex.Message);
    }

    [Fact]
    public void PythonProjectWithNullIdentity_GetsTheSameMessage()
    {
        var cam1 = TestSources.Placeholder("Review-Bühne.mov").Replace("\\", "/");
        var json = $$$"""
        {
          "schema_version": 1, "id": "dddddddddddddddddddddddddddddddd", "name": "Alt", "profile": "konzert",
          "master": "r1", "revision": 1,
          "recordings": [{"id": "r1", "name": "Bühne", "sources": ["{{{cam1}}}"]}],
          "synchronization": {
            "fps": 25, "start_frame": 0, "end_frame": 150, "duration_frames": 150, "master": "r1",
            "suggested_master": "r1", "master_timeline_complete": true,
            "recordings": {"r1": [{"source_index": 0, "path": "{{{cam1}}}", "status": "reference", "duration": 6.0,
              "offset_seconds": 0.0, "rate": 1.0, "identity": null,
              "video": {"stream_index": 0, "start_frame": 0, "end_frame": 150},
              "audio": {"stream_index": 1, "start_frame": 0, "end_frame": 150}}]},
            "master_audio": {"segments": [{"recording": "r1", "source_index": 0, "stream_index": 1,
              "start_frame": 0, "end_frame": 150, "kind": "reference"}], "gaps": []}
          }
        }
        """;
        var dir = Path.Combine(_tempDir, "Projekte");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "dddddddddddddddddddddddddddddddd.json"), json);
        var project = new ProjectStore(dir).Read("dddddddddddddddddddddddddddddddd");
        var direction = new DirectionSpec { ShotFrames = 50, Preferred = ["r1"] };
        project.Draft = new DraftDocument
        {
            Direction = direction,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 150, Kind = "protected" }],
            Video = ConcertDraftEngine.PlanVideo(project, direction),
            Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization!),
        };
        Reseal(project);

        var ex = Assert.Throws<ConcertDraftValidationException>(() => ConcertDraftValidator.Validate(project));

        Assert.Equal(ConcertDraftValidator.LegacyProjectMessage, ex.Message);
    }

    // ---- Export: approval and validator are checked again after rendering ----

    [Fact]
    public async Task Export_WhenAnOriginalChangesDuringRendering_DeletesTheResultAndRejects()
    {
        var (cam1, cam2) = WriteCameras();
        var project = Project(cam1, cam2);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var ex = await Assert.ThrowsAsync<ConcertDraftValidationException>(() => ConcertExporter.ExportMp4Async(
            project, _tempDir, ExportSettings.Legacy(320, 180), progress: null,
            afterRender: _ => File.AppendAllTextAsync(cam2, "geändert"),
            cancellationToken: default));

        Assert.Contains("Synchronisiere erneut", ex.Message);
        Assert.Null(project.FinalExport);
        Assert.Empty(Directory.GetFiles(Path.Combine(_tempDir, "Exporte"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Export_WhenTheApprovalIsWithdrawnDuringRendering_Rejects()
    {
        var (cam1, cam2) = WriteCameras();
        var project = Project(cam1, cam2);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ConcertExporter.ExportMp4Async(
            project, _tempDir, ExportSettings.Legacy(320, 180), progress: null,
            afterRender: _ => { project.ExportApproval = null; return Task.CompletedTask; },
            cancellationToken: default));

        Assert.Contains("frei", ex.Message);
        Assert.Null(project.FinalExport);
        Assert.Empty(Directory.GetFiles(Path.Combine(_tempDir, "Exporte"), "*", SearchOption.AllDirectories));
    }

    // ---- Replacement audio from automatically aligned sources only between the first and last audio anchor ----

    [Fact]
    public async Task AlignedSource_OffersReplacementOnlyBetweenItsAudioAnchors()
    {
        var wav = Path.Combine(_tempDir, "konzert.wav");
        WriteModulatedWav(wav, seconds: 40, sampleRate: 8000, seed: 23);
        var stage = Enumerable.Range(1, 4).Select(i => Path.Combine(_tempDir, $"Bühne {i}.mov")).ToArray();
        var side = Path.Combine(_tempDir, "Seite.mov");
        // The preferred audio source has sound from 0 s to 20 s and from 24 s to 34 s; the second and fourth
        // stage files have no sound, so there are gaps from 20 s to 24 s and from 34 s to 40 s.
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-i", wav, "-t", "20", "-c:v", "mpeg4", "-c:a", "pcm_s16le", stage[0]]);
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-t", "4", "-c:v", "mpeg4", stage[1]]);
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-ss", "24", "-i", wav, "-t", "10", "-c:v", "mpeg4", "-c:a", "pcm_s16le", stage[2]]);
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-t", "6", "-c:v", "mpeg4", stage[3]]);
        RunFfmpeg(["-f", "lavfi", "-i", "color=blue:s=64x48:r=25", "-i", wav, "-t", "40", "-c:v", "mpeg4", "-c:a", "pcm_s16le", side]);
        var project = await AudioSyncEngine.CreateAndSynchronizeAsync("Anker", "konzert", [("Bühne", [.. stage]), ("Seite", [side])]);
        AudioSyncEngine.SetMaster(project, project.Recordings[0].Id);
        await AudioSyncEngine.SynchronizeProjectAsync(project);

        var report = project.Synchronization!;
        var sideSource = report.Recordings[project.Recordings[1].Id][0];
        Assert.Equal(SyncStatus.Aligned, sideSource.Status);
        var anchors = sideSource.Anchors!;
        Assert.True(anchors.Count >= 2);
        // Only 3 s anchors that lie within the stage sound match; the last one ends before 34 s,
        // while the side camera's sound runs until 40 s.
        Assert.InRange(anchors[^1].ProjectSeconds, 25.5, 32.5);
        var lastAnchorFrame = (int)Math.Floor(anchors[^1].ProjectSeconds * 25 + 1e-5);

        Assert.Equal(1000, report.MasterAudio.Gaps[^1].EndFrame);
        Assert.Empty(report.MasterAudio.Gaps[^1].Candidates);
        var candidates = report.MasterAudio.Gaps.SelectMany(g => g.Candidates).ToList();
        Assert.NotEmpty(candidates);
        Assert.All(candidates, c => Assert.True(c.EndFrame <= lastAnchorFrame, $"Ersatz endet bei {c.EndFrame} nach dem letzten Anker {lastAnchorFrame}."));
    }

    // ---- Re-synchronization keeps the draft where it is still valid ----

    [Fact]
    public async Task Resync_KeepsSectionsCutsDirectionAndBrightness_ClipsThemToTheNewTimeline_AndReportsTheRest()
    {
        var (project, stage, side, sidePath) = await TwoCameraProjectAsync();
        // The side camera from 8 s to 13 s extends the concert to 325 frames.
        AudioSyncEngine.SetSyncPoint(project, side.Id, sidePath, sourceSeconds: 0.0, projectSeconds: 8.0);
        await AudioSyncEngine.SynchronizeProjectAsync(project);
        Assert.Equal(325, project.Synchronization!.EndFrame);
        ConcertDraftEngine.LabelSection(project, 0, 25, "announcement");
        ConcertDraftEngine.LabelSection(project, 260, 325, "applause");
        ConcertDraftEngine.ApplyCut(project, 0, 25, "announcement");
        ConcertDraftEngine.ApplyCut(project, 275, 325, "applause");
        project.Draft!.Direction = new DirectionSpec { Prompt = "Seite bevorzugen", Preferred = [side.Id], ShotFrames = 50 };
        ConcertDraftEngine.SetBrightness(project, new Dictionary<string, int> { [stage.Id] = 20, [side.Id] = -10 });

        // Without the point the side camera is uncertain again: the concert ends at 10 s (250 frames).
        AudioSyncEngine.ClearSyncPoints(project, side.Id, sidePath);
        var result = await AudioSyncEngine.SynchronizeProjectAsync(project);

        var draft = project.Draft!;
        Assert.Equal(250, project.Synchronization!.EndFrame);
        Assert.Equal([(0, 25, "announcement"), (25, 250, "protected")], draft.Sections.Select(x => (x.StartFrame, x.EndFrame, x.Kind)));
        Assert.Equal([(0, 25)], draft.Cuts.Select(c => (c.StartFrame, c.EndFrame)));
        Assert.Equal("Seite bevorzugen", draft.Direction.Prompt);
        Assert.Equal([side.Id], draft.Direction.Preferred);
        Assert.Equal(50, draft.Direction.ShotFrames);
        Assert.Equal(new Dictionary<string, int> { [stage.Id] = 20, [side.Id] = -10 }, draft.Brightness);
        Assert.True(result.DraftChanged);
        Assert.Contains(result.Discarded, d => d.Contains("Applaus"));
        Assert.Contains(result.Discarded, d => d.Contains("Kürzung"));
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public async Task Resync_WithoutChanges_KeepsDraftPreviewAndApproval()
    {
        var (project, _, side, sidePath) = await TwoCameraProjectAsync();
        AudioSyncEngine.SetSyncPoint(project, side.Id, sidePath, sourceSeconds: 0.0, projectSeconds: 2.0);
        await AudioSyncEngine.SynchronizeProjectAsync(project);
        ConcertDraftEngine.LabelSection(project, 200, 250, "applause");
        ConcertDraftEngine.ApplyCut(project, 225, 250, "applause");
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: project.Draft!.Warnings.Count > 0);
        var digest = project.Draft.Digest;

        var result = await AudioSyncEngine.SynchronizeProjectAsync(project);

        Assert.False(result.DraftChanged);
        Assert.Empty(result.Discarded);
        Assert.Equal(digest, project.Draft!.Digest);
        Assert.True(ConcertDraftEngine.IsPreviewChecked(project));
        Assert.True(ConcertDraftEngine.IsExportApproved(project));
    }

    [Fact]
    public async Task Resync_WithInvalidStoredBrightness_DropsItAndReportsIt()
    {
        var (project, stage, _, _) = await TwoCameraProjectAsync();
        var before = project.Synchronization;
        project.Draft!.Brightness[stage.Id] = 500; // e.g. a hand-edited project file

        var result = await AudioSyncEngine.SynchronizeProjectAsync(project);

        Assert.NotSame(before, project.Synchronization);
        Assert.Empty(project.Draft!.Brightness);
        Assert.Contains(result.Discarded, d => d.Contains("Helligkeit"));
        ConcertDraftValidator.Validate(project);
    }

    // ---- US 9: uncertain placements are marked at their time position ----

    [Fact]
    public void UncertainSpans_UseTheVideoSpanOtherwiseTheEstimate_ClippedToTheTimeline()
    {
        var report = new SyncReport
        {
            Fps = 25, StartFrame = 0, EndFrame = 250,
            Recordings = new Dictionary<string, List<SyncSourceReport>>
            {
                ["r2"] =
                [
                    new SyncSourceReport { SourceIndex = 0, Path = "a.mov", Status = SyncStatus.Aligned, Duration = 4,
                        Video = new TrackCoverage { StartFrame = 0, EndFrame = 100 } },
                    new SyncSourceReport { SourceIndex = 1, Path = "b.mov", Status = SyncStatus.Uncertain, Duration = 4,
                        Video = new TrackCoverage { StartFrame = 100, EndFrame = 140 } },
                    new SyncSourceReport { SourceIndex = 2, Path = "c.mov", Status = SyncStatus.Uncertain, Duration = 4, OffsetSeconds = 8.0 },
                    new SyncSourceReport { SourceIndex = 3, Path = "d.mov", Status = SyncStatus.Uncertain, Reason = "Datei fehlt." },
                ],
            },
        };

        var spans = AudioSyncEngine.UncertainSpans(report, "r2");

        Assert.Equal([(100, 140), (200, 250)], spans.Select(s => (s.StartFrame, s.EndFrame)));
        Assert.Empty(AudioSyncEngine.UncertainSpans(report, "r1"));
    }

    // ---- Models ----

    [Fact]
    public void MasterAudioSegmentClone_KeepsUnknownFields()
    {
        var segment = System.Text.Json.JsonSerializer.Deserialize<MasterAudioSegment>(
            """{"start_frame": 1, "end_frame": 2, "kind": "replacement", "note": "aus Python"}""")!;

        var clone = segment.Clone();

        Assert.Equal("aus Python", clone.Extra!["note"].GetString());
        Assert.NotSame(segment.Extra, clone.Extra);
    }

    [Fact]
    public void SyncReport_FindsTheReportOfASourceFile()
    {
        var project = Project();

        Assert.Equal(SyncStatus.Aligned, project.Synchronization!.FindSource(Rec2, project.Recordings[1].Sources[0])!.Status);
        Assert.Null(project.Synchronization.FindSource(Rec2, "C:/fehlt.mov"));
        Assert.Null(project.Synchronization.FindSource("unbekannt", project.Recordings[1].Sources[0]));
    }

    // ---- helpers ----

    private async Task<(ProjectDocument Project, RecordingEntry Stage, RecordingEntry Side, string SidePath)> TwoCameraProjectAsync()
    {
        var wav = Path.Combine(_tempDir, "konzert.wav");
        WriteModulatedWav(wav, seconds: 10, sampleRate: 8000, seed: 7);
        var stage = Path.Combine(_tempDir, "Bühne.mov");
        var side = Path.Combine(_tempDir, "Seite.mov");
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-i", wav, "-t", "10", "-c:v", "mpeg4", "-c:a", "pcm_s16le", stage]);
        // Video only: the side camera can only be placed by manual sync points.
        RunFfmpeg(["-f", "lavfi", "-i", "color=blue:s=64x48:r=25", "-t", "5", "-c:v", "mpeg4", side]);
        var project = await AudioSyncEngine.CreateAndSynchronizeAsync("Sync-Test", "konzert", [("Bühne", [stage]), ("Seite", [side])]);
        return (project, project.Recordings[0], project.Recordings[1], side);
    }

    private static void WriteModulatedWav(string path, int seconds, int sampleRate, int seed)
    {
        var rng = new Random(seed);
        var totalSamples = seconds * sampleRate;
        var chunkSamples = sampleRate / 25;
        var pcm = new byte[totalSamples * 2];
        for (var c = 0; c < totalSamples / chunkSamples; c++)
        {
            var amp = rng.Next(200, 26000);
            for (var i = 0; i < chunkSamples; i++)
            {
                var val = (short)rng.Next(-amp, amp);
                var idx = (c * chunkSamples + i) * 2;
                pcm[idx] = (byte)(val & 0xFF);
                pcm[idx + 1] = (byte)((val >> 8) & 0xFF);
            }
        }
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8);
        bw.Write(36 + pcm.Length);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(pcm.Length);
        bw.Write(pcm);
    }

    private (string Cam1, string Cam2) WriteCameras()
    {
        var cam1 = Path.Combine(_tempDir, "Bühne.mov");
        var cam2 = Path.Combine(_tempDir, "Seite.mov");
        foreach (var path in new[] { cam1, cam2 })
            RunFfmpeg(["-f", "lavfi", "-i", "color=c=#646464:s=64x48:r=25", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                "-t", "6", "-c:v", "mpeg4", "-c:a", "pcm_s16le", path]);
        return (cam1, cam2);
    }

    private static void Reseal(ProjectDocument project)
    {
        project.Draft!.SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization!);
        project.Draft.Digest = ConcertDraftEngine.ComputeDraftDigest(project.Draft);
    }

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
