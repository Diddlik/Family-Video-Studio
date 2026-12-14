using System.Diagnostics;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class ConcertDraftValidatorTests
{
    private const string Rec1 = "11111111111111111111111111111111";
    private const string Rec2 = "22222222222222222222222222222222";

    // Two cameras, 150 frames (6 s) each, fully synchronized; digests are consistent.
    private static ProjectDocument ValidProject(string? cam1 = null, string? cam2 = null)
    {
        cam1 ??= TestSources.Placeholder("Validator-Bühne.mov");
        cam2 ??= TestSources.Placeholder("Validator-Seite.mov");
        var doc = new ProjectDocument
        {
            Id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            Name = "Konzert",
            Master = Rec1,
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
        var direction = new DirectionSpec { ShotFrames = 50, Preferred = [Rec1, Rec2] };
        doc.Draft = new DraftDocument
        {
            Direction = direction,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 150, Kind = "protected" }],
            Video = ConcertDraftEngine.PlanVideo(doc, direction),
            Audio = ConcertDraftEngine.BuildMasterAudio(doc.Synchronization),
        };
        Reseal(doc);
        return doc;
    }

    private static SyncSourceReport Source(string path, string status) => new()
    {
        SourceIndex = 0, Path = path, Status = status, Duration = 6.0, OffsetSeconds = 0.0, Rate = 1.0,
        Identity = SourceIdentity.TryRead(path),
        Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 150 },
        Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 150 },
    };

    // Re-establishes both digests after a test changes the sync report or the draft on purpose.
    private static void Reseal(ProjectDocument project)
    {
        project.Draft!.SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization!);
        project.Draft.Digest = ConcertDraftEngine.ComputeDraftDigest(project.Draft);
    }

    private static ConcertDraftValidationException Rejects(ProjectDocument project) =>
        Assert.Throws<ConcertDraftValidationException>(() => ConcertDraftValidator.Validate(project));

    [Fact]
    public void ValidDraft_Passes()
    {
        ConcertDraftValidator.Validate(ValidProject());
    }

    [Fact]
    public void TamperedDraftWithoutNewDigest_IsRejected()
    {
        var project = ValidProject();
        project.Draft!.Video[0].Recording = Rec2;

        var error = Rejects(project);
        Assert.Contains("Projektfassung", error.Message);
    }

    [Fact]
    public void StaleSyncDigest_IsRejected()
    {
        var project = ValidProject();
        project.Synchronization!.Recordings[Rec2][0].OffsetSeconds = 0.5;

        var error = Rejects(project);
        Assert.Contains("Projektfassung", error.Message);
    }

    [Fact]
    public void CutThroughMusic_IsRejectedWithTimePosition()
    {
        var project = ValidProject();
        var draft = project.Draft!;
        draft.Sections =
        [
            new SectionSpan { StartFrame = 0, EndFrame = 50, Kind = "protected" },
            new SectionSpan { StartFrame = 50, EndFrame = 100, Kind = "music" },
            new SectionSpan { StartFrame = 100, EndFrame = 150, Kind = "protected" },
        ];
        draft.Cuts = [new FrameSpan { StartFrame = 50, EndFrame = 100 }];
        draft.Video = ConcertDraftEngine.Inside(draft.Video, [(0, 50), (100, 150)]);
        draft.Audio = ConcertDraftEngine.Inside(draft.Audio, [(0, 50), (100, 150)]);
        Reseal(project);

        var error = Rejects(project);
        Assert.Equal(50, error.Frame);
        Assert.Contains("gekürzt", error.Message);
        Assert.Contains("Zeitstelle: 0:02,00", error.Message);
    }

    [Fact]
    public void SectionsWithGap_AreRejected()
    {
        var project = ValidProject();
        project.Draft!.Sections =
        [
            new SectionSpan { StartFrame = 0, EndFrame = 40, Kind = "protected" },
            new SectionSpan { StartFrame = 60, EndFrame = 150, Kind = "protected" },
        ];
        Reseal(project);

        Assert.Equal(60, Rejects(project).Frame);
    }

    [Fact]
    public void ClipFromUnsafeCamera_IsRejected()
    {
        var project = ValidProject();
        project.Synchronization!.Recordings[Rec2][0].Status = "uncertain";
        project.Draft!.Video =
        [
            new MediaSpan { StartFrame = 0, EndFrame = 100, Recording = Rec1, SourceIndex = 0, StreamIndex = 0 },
            new MediaSpan { StartFrame = 100, EndFrame = 150, Recording = Rec2, SourceIndex = 0, StreamIndex = 0 },
        ];
        Reseal(project);

        var error = Rejects(project);
        Assert.Equal(100, error.Frame);
        Assert.Contains("sicher synchronisiert", error.Message);
    }

    [Fact]
    public void ClipOutsideCameraCoverage_IsRejected()
    {
        var project = ValidProject();
        var side = project.Synchronization!.Recordings[Rec2][0];
        side.OffsetSeconds = 2.0;
        side.Duration = 4.0;
        side.Video!.StartFrame = 50;
        side.Audio!.StartFrame = 50;
        project.Draft!.Video =
        [
            new MediaSpan { StartFrame = 0, EndFrame = 150, Recording = Rec2, SourceIndex = 0, StreamIndex = 0 },
        ];
        Reseal(project);

        var error = Rejects(project);
        Assert.Equal(0, error.Frame);
        Assert.Contains("sicher synchronisiert", error.Message);
    }

    [Theory]
    [InlineData("33333333333333333333333333333333", 0, 0)]
    [InlineData(Rec2, 1, 0)]
    [InlineData(Rec2, 0, 1)]
    public void ClipWithWrongMediaReference_IsRejected(string recording, int sourceIndex, int streamIndex)
    {
        var project = ValidProject();
        project.Draft!.Video =
        [
            new MediaSpan { StartFrame = 0, EndFrame = 75, Recording = Rec1, SourceIndex = 0, StreamIndex = 0 },
            new MediaSpan { StartFrame = 75, EndFrame = 150, Recording = recording, SourceIndex = sourceIndex, StreamIndex = streamIndex },
        ];
        Reseal(project);

        Assert.Equal(75, Rejects(project).Frame);
    }

    [Fact]
    public void MarkedVideoGapWhileCameraIsAvailable_IsRejected()
    {
        var project = ValidProject();
        project.Draft!.Video =
        [
            new MediaSpan { StartFrame = 0, EndFrame = 100, Recording = Rec1, SourceIndex = 0, StreamIndex = 0 },
            new MediaSpan { StartFrame = 100, EndFrame = 150 },
        ];
        project.Draft.Warnings = [new WarningSpan { Kind = "video", StartFrame = 100, EndFrame = 150 }];
        Reseal(project);

        var error = Rejects(project);
        Assert.Equal(100, error.Frame);
        Assert.Contains("Bildlücke", error.Message);
    }

    [Fact]
    public void VideoMissingATimeRange_IsRejected()
    {
        var project = ValidProject();
        project.Draft!.Video =
        [
            new MediaSpan { StartFrame = 0, EndFrame = 100, Recording = Rec1, SourceIndex = 0, StreamIndex = 0 },
        ];
        Reseal(project);

        Assert.Equal(100, Rejects(project).Frame);
    }

    [Fact]
    public void ExtraVideoClips_AreRejected()
    {
        var project = ValidProject();
        project.Draft!.Video.Add(new MediaSpan { StartFrame = 100, EndFrame = 150, Recording = Rec1, SourceIndex = 0, StreamIndex = 0 });
        Reseal(project);

        Assert.Equal(100, Rejects(project).Frame);
    }

    [Fact]
    public void AudioFollowingTheVideoCut_IsRejected()
    {
        var project = ValidProject();
        project.Draft!.Audio =
        [
            new MediaSpan { StartFrame = 0, EndFrame = 50, Recording = Rec1, SourceIndex = 0, StreamIndex = 1 },
            new MediaSpan { StartFrame = 50, EndFrame = 100, Recording = Rec2, SourceIndex = 0, StreamIndex = 1 },
            new MediaSpan { StartFrame = 100, EndFrame = 150, Recording = Rec1, SourceIndex = 0, StreamIndex = 1 },
        ];
        Reseal(project);

        var error = Rejects(project);
        Assert.Equal(50, error.Frame);
        Assert.Contains("Master-Ton", error.Message);
    }

    [Fact]
    public void AudioWithMissingRange_IsRejected()
    {
        var project = ValidProject();
        project.Draft!.Audio = [new MediaSpan { StartFrame = 0, EndFrame = 120, Recording = Rec1, SourceIndex = 0, StreamIndex = 1 }];
        Reseal(project);

        var error = Rejects(project);
        Assert.Equal(120, error.Frame);
        Assert.Contains("Master-Ton", error.Message);
    }

    [Fact]
    public void MasterAudioFromAnotherRecording_IsRejected()
    {
        var project = ValidProject();
        var segment = project.Synchronization!.MasterAudio.Segments[0];
        segment.Recording = Rec2;
        project.Draft!.Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization);
        Reseal(project);

        var error = Rejects(project);
        Assert.Equal(0, error.Frame);
        Assert.Contains("Master-Ton", error.Message);
    }

    [Fact]
    public void ReplacementAudioWithoutApprovedGap_IsRejected()
    {
        var project = ValidProject();
        var segments = project.Synchronization!.MasterAudio.Segments;
        segments[0].EndFrame = 100;
        segments.Add(new MasterAudioSegment { StartFrame = 100, EndFrame = 150, Recording = Rec2, SourceIndex = 0, StreamIndex = 1, Kind = "replacement" });
        project.Draft!.Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization);
        Reseal(project);

        Assert.Equal(100, Rejects(project).Frame);
    }

    [Theory]
    [InlineData(Rec1, 101)]
    [InlineData(Rec1, -51)]
    [InlineData(Rec1, 0)]
    [InlineData("33333333333333333333333333333333", 10)]
    public void InvalidBrightness_IsRejected(string recording, int level)
    {
        var project = ValidProject();
        project.Draft!.Brightness = new Dictionary<string, int> { [recording] = level };
        Reseal(project);

        Assert.Contains("Helligkeit", Rejects(project).Message);
    }

    [Fact]
    public void ValidBrightness_Passes()
    {
        var project = ValidProject();
        project.Draft!.Brightness = new Dictionary<string, int> { [Rec1] = 100, [Rec2] = -50 };
        Reseal(project);

        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public void WarningsNotMatchingGaps_AreRejected()
    {
        var project = ValidProject();
        project.Draft!.Warnings = [new WarningSpan { Kind = "audio", StartFrame = 10, EndFrame = 20 }];
        Reseal(project);

        Assert.Contains("Tonlücken", Rejects(project).Message);
    }

    [Fact]
    public void SourceFileChangedAfterSync_IsRejected()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"fvs-validator-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var cam1 = Path.Combine(dir, "Bühne.mov");
            var cam2 = Path.Combine(dir, "Seite.mov");
            File.WriteAllBytes(cam1, new byte[100]);
            File.WriteAllBytes(cam2, new byte[100]);
            var project = ValidProject(cam1, cam2);
            foreach (var source in project.Synchronization!.Recordings.Values.SelectMany(list => list))
                source.Identity = SourceIdentity.TryRead(source.Path);
            Reseal(project);
            ConcertDraftValidator.Validate(project);

            File.WriteAllBytes(cam2, new byte[200]);
            var error = Rejects(project);
            Assert.Contains("Synchronisiere erneut", error.Message);
            Assert.Contains(cam2, error.Message);

            File.Delete(cam2);
            Assert.Contains("Synchronisiere erneut", Rejects(project).Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- Integration: synchronization, preview, export, AI direction and smart cut ----

    [Fact]
    public async Task FreshlySynchronizedProject_PassesAfterSaveAndReload()
    {
        var dir = NewTempDir();
        try
        {
            var wav = Path.Combine(dir, "konzert.wav");
            WriteModulatedWav(wav, seconds: 8, sampleRate: 8000, seed: 7);
            var cam1 = Path.Combine(dir, "Fuji.mov");
            var cam2 = Path.Combine(dir, "Handy.mov");
            RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-i", wav, "-t", "8", "-c:v", "mpeg4", "-c:a", "pcm_s16le", cam1]);
            RunFfmpeg(["-f", "lavfi", "-i", "color=blue:s=64x48:r=25", "-ss", "2.3", "-i", wav, "-t", "5", "-c:v", "mpeg4", "-c:a", "pcm_s16le", cam2]);

            var project = await AudioSyncEngine.CreateAndSynchronizeAsync("Konzert", "konzert", [("Fuji", [cam1]), ("Handy", [cam2])]);
            Assert.All(project.Synchronization!.Recordings.Values.SelectMany(list => list), s => Assert.NotNull(s.Identity));
            ConcertDraftValidator.Validate(project);

            var store = new ProjectStore(Path.Combine(dir, "Projekte"));
            store.SaveAtomic(project);
            ConcertDraftValidator.Validate(store.Read(project.Id));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void Preview_RefusesManipulatedDraft()
    {
        var project = ValidProject();
        project.Draft!.Audio = [new MediaSpan { StartFrame = 0, EndFrame = 150, Recording = Rec2, SourceIndex = 0, StreamIndex = 1 }];
        Reseal(project);

        Assert.Throws<ConcertDraftValidationException>(() => MpvEdlBuilder.Build(project, skipCuts: true));
    }

    [Fact]
    public async Task Export_RefusesApprovedDraftThatNoLongerMatchesSyncBeforeRendering()
    {
        var dir = NewTempDir();
        try
        {
            var project = ValidProject();
            ConcertDraftEngine.MarkPreviewChecked(project);
            ConcertDraftEngine.ApproveExport(project, incomplete: false);
            // The approved draft no longer matches the synchronization: the side camera became unsafe.
            project.Synchronization!.Recordings[Rec2][0].Status = "uncertain";

            await Assert.ThrowsAsync<ConcertDraftValidationException>(() => ConcertExporter.ExportMp4Async(project, dir));
            Assert.False(Directory.Exists(Path.Combine(dir, "Exporte")));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void Approval_RefusesManipulatedDraft()
    {
        var project = ValidProject();
        project.Draft!.Video[0].Recording = "33333333333333333333333333333333";
        Reseal(project);

        Assert.Throws<ConcertDraftValidationException>(() => ConcertDraftEngine.ApproveExport(project, incomplete: false));
        Assert.Null(project.ExportApproval);
    }

    [Fact]
    public void SmartCutUsingCameraThatBecameUnsafe_IsRejectedAndNotAdopted()
    {
        var dir = NewTempDir();
        try
        {
            var project = ProjectWithIdentities(dir);
            var before = Fingerprint(project);
            project.ExportApproval = new ExportApproval { Digest = project.Draft!.Digest };
            File.WriteAllBytes(project.Recordings[1].Sources[0], new byte[300]);

            var error = Assert.Throws<ConcertDraftValidationException>(() =>
                SmartCutEngine.Apply(project, EditPreset.ById("concert-dynamic"), Analysis(project)));

            Assert.Contains("Synchronisiere erneut", error.Message);
            Assert.Equal(before, Fingerprint(project));
            Assert.NotNull(project.ExportApproval);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task AiDirectionUsingCameraThatBecameUnsafe_IsRejectedAndNotAdopted()
    {
        var dir = NewTempDir();
        try
        {
            var project = ProjectWithIdentities(dir);
            var before = Fingerprint(project);
            File.WriteAllBytes(project.Recordings[1].Sources[0], new byte[300]);
            var ollama = new FakeOllama("{\"decisions\":[{\"id\":0,\"keep\":true,\"camera\":\"V2\",\"reason\":\"Seite\"}]}");

            var error = await Assert.ThrowsAsync<ConcertDraftValidationException>(() => AiDirectorEngine.ApplyAsync(
                project, EditPreset.ById("concert-dynamic"), Analysis(project), null, "Seite zeigen", ollama, "test"));

            Assert.Contains("Synchronisiere erneut", error.Message);
            Assert.Equal(before, Fingerprint(project));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public async Task ValidAiDirection_IsAdoptedAndPassesValidation()
    {
        var dir = NewTempDir();
        try
        {
            var project = ProjectWithIdentities(dir);
            var ollama = new FakeOllama("{\"decisions\":[{\"id\":0,\"keep\":true,\"camera\":\"V2\",\"reason\":\"Seite\"}]}");

            await AiDirectorEngine.ApplyAsync(
                project, EditPreset.ById("concert-dynamic"), Analysis(project), null, "Seite zeigen", ollama, "test");

            Assert.Equal(Rec2, project.Draft!.Video[0].Recording);
            ConcertDraftValidator.Validate(project);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    private static ProjectDocument ProjectWithIdentities(string dir)
    {
        var cam1 = Path.Combine(dir, "Bühne.mov");
        var cam2 = Path.Combine(dir, "Seite.mov");
        File.WriteAllBytes(cam1, new byte[100]);
        File.WriteAllBytes(cam2, new byte[100]);
        var project = ValidProject(cam1, cam2);
        foreach (var source in project.Synchronization!.Recordings.Values.SelectMany(list => list))
            source.Identity = SourceIdentity.TryRead(source.Path);
        Reseal(project);
        return project;
    }

    private static MediaSignalAnalysis Analysis(ProjectDocument project)
    {
        var bins = Enumerable.Range(0, 30).Select(i => new AudioBin(i * 5, (i + 1) * 5, 0.7, i % 10 == 0 ? 0.9 : 0.1, 0.2)).ToList();
        var samples = Enumerable.Range(0, 6).Select(sec => new VideoSample(sec * 25, 0.9, 0.9, 0.9, 0.9)).ToList();
        return new MediaSignalAnalysis(project.Draft!.SyncDigest, 25, 0, 150, bins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { [Rec1] = samples, [Rec2] = samples });
    }

    private static string Fingerprint(ProjectDocument project) => System.Text.Json.JsonSerializer.Serialize(project.Draft);

    private sealed class FakeOllama(string response) : IOllamaClient
    {
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["test"]);

        public Task<string> ChatJsonAsync(string model, string systemPrompt, string userPrompt, IReadOnlyList<byte[]>? jpegImages = null, CancellationToken ct = default) =>
            Task.FromResult(response);

        public Task PullModelAsync(string model, IProgress<OllamaPullProgress>? progress = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"fvs-validator-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void RunFfmpeg(string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, err);
    }

    // Random bursts give the cross-correlation a sharp, unique peak.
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
        using var bw = new BinaryWriter(File.Create(path));
        bw.Write("RIFF"u8);
        bw.Write(36 + pcm.Length);
        bw.Write("WAVEfmt "u8);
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
}
