using System.Diagnostics;
using System.Text.RegularExpressions;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class VacationLongVideoTests : IDisposable
{
    private const int Fps = 25;
    private readonly string _tempDir;

    public VacationLongVideoTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-vacation-test-{Guid.NewGuid():N}");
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
    public async Task VacationProfile_SortsSourcesByCreationTime_WhileConcertKeepsOrder()
    {
        var later = Path.Combine(_tempDir, "A_later.mp4");
        var earlier = Path.Combine(_tempDir, "Z_earlier.mp4");

        RunFfmpeg([
            "-f", "lavfi", "-i", "color=red:s=64x48:r=25",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "2", "-metadata", "creation_time=2026-07-10T14:00:00Z",
            "-c:v", "mpeg4", "-c:a", "aac", later,
        ]);
        RunFfmpeg([
            "-f", "lavfi", "-i", "color=blue:s=64x48:r=25",
            "-f", "lavfi", "-i", "sine=frequency=660:sample_rate=48000",
            "-t", "2", "-metadata", "creation_time=2026-07-10T09:00:00Z",
            "-c:v", "mpeg4", "-c:a", "aac", earlier,
        ]);

        var probeLater = await MediaProbe.ProbeAsync(later);
        var probeEarlier = await MediaProbe.ProbeAsync(earlier);
        Assert.NotNull(probeLater.RecordedAt);
        Assert.NotNull(probeEarlier.RecordedAt);
        Assert.True(probeEarlier.RecordedAt < probeLater.RecordedAt);

        var vacation = await AudioSyncEngine.CreateAndSynchronizeAsync(
            "Sommerurlaub", "urlaub",
            [("Kamera", [later, earlier])]);
        Assert.Equal([earlier, later], vacation.Recordings[0].Sources);

        var concert = await AudioSyncEngine.CreateAndSynchronizeAsync(
            "Konzert", "konzert",
            [("Kamera", [later, earlier])]);
        Assert.Equal([later, earlier], concert.Recordings[0].Sources);
    }

    [Fact]
    public async Task ShortClipInLongProject_StillProducesVideoSamples()
    {
        var shortClip = Path.Combine(_tempDir, "short_1_5s.mp4");
        RunFfmpeg([
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "1.5", "-c:v", "libx264", "-c:a", "aac", shortClip,
        ]);

        const string recId = "11111111111111111111111111111111";
        const int longEndFrame = 2000 * Fps; // > 30 minutes (triggers 4 s base sample interval)
        var project = new ProjectDocument
        {
            Id = "long-short-clip-test",
            Name = "Langer Urlaub",
            Profile = "urlaub",
            Master = recId,
            Recordings = [new RecordingEntry { Id = recId, Name = "Handy", Sources = [shortClip] }],
            Synchronization = new SyncReport
            {
                Fps = Fps,
                StartFrame = 0,
                EndFrame = longEndFrame,
                DurationFrames = longEndFrame,
                Master = recId,
                MasterTimelineComplete = true,
                Recordings = new Dictionary<string, List<SyncSourceReport>>
                {
                    [recId] =
                    [
                        new SyncSourceReport
                        {
                            SourceIndex = 0,
                            Path = shortClip,
                            Identity = SourceIdentity.TryRead(shortClip),
                            Status = SyncStatus.Reference,
                            Duration = 1.5,
                            OffsetSeconds = 0.0,
                            Rate = 1.0,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 37 },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 37 },
                        },
                    ],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment
                        {
                            StartFrame = 0, EndFrame = 37, Recording = recId, SourceIndex = 0, StreamIndex = 1, Kind = "reference",
                        },
                    ],
                },
            },
        };
        var draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization),
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = longEndFrame, Kind = "protected" }],
            Video = [new MediaSpan { StartFrame = 0, EndFrame = 37, Recording = recId, SourceIndex = 0, StreamIndex = 0 }, new MediaSpan { StartFrame = 37, EndFrame = longEndFrame }],
            Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization),
        };
        draft.Digest = ConcertDraftEngine.ComputeDraftDigest(draft);
        project.Draft = draft;

        var analysis = await MediaSignalAnalyzer.AnalyzeAsync(project);

        var samples = analysis.VideoByRecording[recId];
        Assert.True(samples.Count >= 2, $"Expected at least 2 samples for 1.5s clip, got {samples.Count}");
        Assert.All(samples, s => Assert.InRange(s.Frame, 0, 36));
    }

    [Fact]
    public void SceneDetector_PreservesClipBoundariesWithoutCap_AndMergesInternalFirst()
    {
        const int clipCount = 90;
        const int clipFrames = 10 * Fps; // 10 s per clip -> 15 min total
        const int totalFrames = clipCount * clipFrames;
        const string recId = "rec-clip-test";

        var sources = new List<SyncSourceReport>();
        for (var i = 0; i < clipCount; i++)
        {
            var path = TestSources.Placeholder($"Urlaub-{i:000}.mp4");
            sources.Add(new SyncSourceReport
            {
                SourceIndex = i,
                Path = path,
                Identity = SourceIdentity.TryRead(path),
                Status = SyncStatus.Reference,
                Duration = 10.0,
                OffsetSeconds = i * 10.0,
                Rate = 1.0,
                Video = new TrackCoverage { StreamIndex = 0, StartFrame = i * clipFrames, EndFrame = (i + 1) * clipFrames },
                Audio = new TrackCoverage { StreamIndex = 1, StartFrame = i * clipFrames, EndFrame = (i + 1) * clipFrames },
            });
        }

        // Inject visual scene changes inside every 3rd clip (creates internal non-clip boundaries).
        var videoSamples = new List<VideoSample>();
        for (var i = 0; i < clipCount; i++)
        {
            for (var s = 0; s < 10; s++)
            {
                var f = i * clipFrames + s * Fps;
                var delta = (i % 3 == 0 && s == 5) ? 0.85 : 0.05;
                videoSamples.Add(new VideoSample(f, 0.7, 0.8, 0.8, 0.75, delta));
            }
        }

        var audioBins = Enumerable.Range(0, totalFrames / 5)
            .Select(i => new AudioBin(i * 5, (i + 1) * 5, 0.4, 0.2, 0.1))
            .ToList();

        var project = new ProjectDocument
        {
            Id = "scene-cap-test",
            Name = "Clip-Grenzen",
            Profile = "urlaub",
            Master = recId,
            Recordings = [new RecordingEntry { Id = recId, Name = "Kamera", Sources = sources.Select(s => s.Path).ToList() }],
            Synchronization = new SyncReport
            {
                Fps = Fps,
                StartFrame = 0,
                EndFrame = totalFrames,
                DurationFrames = totalFrames,
                Master = recId,
                MasterTimelineComplete = true,
                Recordings = new Dictionary<string, List<SyncSourceReport>> { [recId] = sources },
            },
            Draft = new DraftDocument { SyncDigest = "sync" },
        };
        var analysis = new MediaSignalAnalysis("sync", Fps, 0, totalFrames, audioBins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { [recId] = videoSamples });

        var uncapped = SceneDetector.DetectScenes(project, analysis);
        var uncappedClipStarts = uncapped.Count(s => s.BoundaryReason == SceneTrackEngine.FileBoundaryReason);
        Assert.Equal(clipCount - 1, uncappedClipStarts);
        Assert.True(uncapped.Count > clipCount);

        var cappedAtClips = SceneDetector.DetectScenes(project, analysis, maxScenes: clipCount);
        Assert.Equal(clipCount, cappedAtClips.Count);
        Assert.Equal(clipCount - 1, cappedAtClips.Count(s => s.BoundaryReason == SceneTrackEngine.FileBoundaryReason));

        var cappedAt40 = SceneDetector.DetectScenes(project, analysis, maxScenes: 40);
        Assert.True(cappedAt40.Count <= 40);
        Assert.Equal(160, AiSceneCatalogBuilder.MaxVisionScenes);
    }

    private static (ProjectDocument Project, MediaSignalAnalysis Analysis) BuildOneHourVacationProject()
    {
        const string recId = "rec-hour";
        const int totalSeconds = 3600;
        const int totalFrames = totalSeconds * Fps; // 90,000 frames
        var path = TestSources.Placeholder("Stundenurlaub.mp4");

        var project = new ProjectDocument
        {
            Id = "one-hour-vacation",
            Name = "Ein-Stunden-Urlaub",
            Profile = "urlaub",
            Master = recId,
            Recordings = [new RecordingEntry { Id = recId, Name = "Handy", Sources = [path] }],
            Synchronization = new SyncReport
            {
                Fps = Fps,
                StartFrame = 0,
                EndFrame = totalFrames,
                DurationFrames = totalFrames,
                Master = recId,
                MasterTimelineComplete = true,
                Recordings = new Dictionary<string, List<SyncSourceReport>>
                {
                    [recId] =
                    [
                        new SyncSourceReport
                        {
                            SourceIndex = 0,
                            Path = path,
                            Identity = SourceIdentity.TryRead(path),
                            Status = SyncStatus.Reference,
                            Duration = totalSeconds,
                            OffsetSeconds = 0.0,
                            Rate = 1.0,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = totalFrames },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = totalFrames },
                        },
                    ],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment
                        {
                            StartFrame = 0, EndFrame = totalFrames, Recording = recId, SourceIndex = 0, StreamIndex = 1, Kind = "reference",
                        },
                    ],
                },
            },
        };

        var draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization),
            Direction = new DirectionSpec { ShotFrames = 150, Preferred = [recId] },
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = totalFrames, Kind = "protected" }],
            Cuts = [],
            Video = ConcertDraftEngine.PlanVideo(project, new DirectionSpec { ShotFrames = 150, Preferred = [recId] }),
            Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization),
        };
        draft.Digest = ConcertDraftEngine.ComputeDraftDigest(draft);
        project.Draft = draft;

        var audioBins = Enumerable.Range(0, totalFrames / 5)
            .Select(i => new AudioBin(i * 5, (i + 1) * 5, 0.35, 0.15, 0.10))
            .ToList();
        var videoSamples = Enumerable.Range(0, totalSeconds / 4)
            .Select(i => new VideoSample(i * 4 * Fps, 0.7, 0.8, 0.8, 0.75))
            .ToList();
        var analysis = new MediaSignalAnalysis(draft.SyncDigest, Fps, 0, totalFrames, audioBins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { [recId] = videoSamples });
        return (project, analysis);
    }

    [Fact]
    public async Task AiDirector_OneHourVacation_OverSelection_TrimsChronologicallyToTargetBudget()
    {
        var (project, analysis) = BuildOneHourVacationProject();
        var scoresById = new Dictionary<int, double>();
        var fake = new FakeOllamaClient((_, prompt) =>
        {
            var ids = Regex.Matches(prompt, @"id=(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
            var items = ids.Select(id =>
            {
                var score = (id % 5 == 0) ? 0.95 : 0.15;
                scoresById[id] = score;
                return $"{{\"id\":{id},\"keep\":true,\"score\":{score.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"camera\":\"V1\",\"reason\":\"Test\"}}";
            });
            return "{\"decisions\":[" + string.Join(",", items) + "]}";
        });

        var result = await AiDirectorEngine.ApplyAsync(
            project,
            EditPreset.ById("vacation-highlights"),
            analysis,
            null,
            "Die schönsten Urlaubsmomente",
            fake,
            "gemma3:12b",
            targetDurationSeconds: 8 * 60);

        var keptSec = result.KeptFrames / (double)Fps;
        Assert.InRange(keptSec, 6.5 * 60, 9.5 * 60);
        // Spans early, middle, and late parts of the hour.
        Assert.Contains(project.Draft!.Video, v => v.StartFrame < 600 * Fps);
        Assert.Contains(project.Draft.Video, v => v.StartFrame >= 1200 * Fps && v.EndFrame <= 2400 * Fps);
        Assert.Contains(project.Draft.Video, v => v.EndFrame > 3000 * Fps);
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public async Task AiDirector_OneHourVacation_UnderSelection_TopsUpWithHighestScores()
    {
        var (project, analysis) = BuildOneHourVacationProject();
        var fake = new FakeOllamaClient((_, prompt) =>
        {
            var ids = Regex.Matches(prompt, @"id=(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
            var items = ids.Select(id =>
            {
                var keep = id < 12; // only ~1 minute explicitly kept
                var score = keep ? 0.98 : ((id % 4 == 0) ? 0.90 : 0.10);
                return $"{{\"id\":{id},\"keep\":{(keep ? "true" : "false")},\"score\":{score.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"camera\":\"V1\",\"reason\":\"Test\"}}";
            });
            return "{\"decisions\":[" + string.Join(",", items) + "]}";
        });

        var result = await AiDirectorEngine.ApplyAsync(
            project,
            EditPreset.ById("vacation-highlights"),
            analysis,
            null,
            "Die schönsten Urlaubsmomente",
            fake,
            "gemma3:12b",
            targetDurationSeconds: 8 * 60);

        var keptSec = result.KeptFrames / (double)Fps;
        Assert.InRange(keptSec, 6.5 * 60, 9.5 * 60);
        // Earliest AI-approved segments are still present.
        Assert.Contains(project.Draft!.Video, v => v.StartFrame == 0);
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public async Task AiDirector_OneHourVacation_ProtectedMusicIsNeverCut()
    {
        var (project, analysis) = BuildOneHourVacationProject();
        const int musicStart = 1800 * Fps;
        const int musicEnd = 1860 * Fps;
        ConcertDraftEngine.LabelSection(project, musicStart, musicEnd, "music");

        var fake = new FakeOllamaClient((_, prompt) =>
        {
            var ids = Regex.Matches(prompt, @"id=(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
            var items = ids.Select(id => $"{{\"id\":{id},\"keep\":false,\"score\":0.10,\"camera\":\"V1\",\"reason\":\"Weg\"}}");
            return "{\"decisions\":[" + string.Join(",", items) + "]}";
        });

        await AiDirectorEngine.ApplyAsync(
            project,
            EditPreset.ById("vacation-highlights"),
            analysis,
            null,
            "Kurz fassen",
            fake,
            "gemma3:12b",
            targetDurationSeconds: 5 * 60);

        Assert.DoesNotContain(project.Draft!.Cuts, c => c.StartFrame < musicEnd && musicStart < c.EndFrame);
        ConcertDraftValidator.Validate(project);
    }

    private sealed class FakeOllamaClient(Func<string, string, string> responder) : IOllamaClient
    {
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["gemma3:12b"]);

        public Task<string> ChatJsonAsync(string model, string systemPrompt, string userPrompt, IReadOnlyList<byte[]>? jpegImages = null, CancellationToken ct = default) =>
            Task.FromResult(responder(systemPrompt, userPrompt));

        public Task PullModelAsync(string model, IProgress<OllamaPullProgress>? progress = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static void RunFfmpeg(string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, err);
    }
}
