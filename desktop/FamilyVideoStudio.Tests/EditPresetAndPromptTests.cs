using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class EditPresetAndPromptTests
{
    private sealed class CapturingAiClient(Action<string, string> onCall) : IOllamaClient
    {
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["fake-model"]);

        public Task<string> ChatJsonAsync(
            string model,
            string systemPrompt,
            string userPrompt,
            IReadOnlyList<byte[]>? jpegImages = null,
            CancellationToken ct = default)
        {
            onCall(systemPrompt, userPrompt);
            return Task.FromResult("{\"decisions\":[{\"id\":0,\"keep\":true,\"score\":0.85,\"camera\":\"V1\",\"reason\":\"Test\"}]}");
        }

        public Task PullModelAsync(string model, IProgress<OllamaPullProgress>? progress = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static ProjectDocument CreateProject(int recordingCount)
    {
        var recordings = new List<RecordingEntry>();
        var recReports = new Dictionary<string, List<SyncSourceReport>>();
        var clipPath = TestSources.Placeholder("PresetTest.mp4");
        var id = SourceIdentity.TryRead(clipPath);
        const int fps = 25;
        const int totalFrames = 250;

        for (var i = 0; i < recordingCount; i++)
        {
            var recId = $"cam_{i + 1}";
            recordings.Add(new RecordingEntry { Id = recId, Name = $"Kamera {i + 1}", Sources = [clipPath] });
            recReports[recId] =
            [
                new SyncSourceReport
                {
                    SourceIndex = 0,
                    Path = clipPath,
                    Identity = id,
                    Status = i == 0 ? "reference" : "aligned",
                    Duration = totalFrames / (double)fps,
                    OffsetSeconds = 0,
                    Rate = 1,
                    Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = totalFrames },
                    Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = totalFrames },
                },
            ];
        }

        var masterId = recordings[0].Id;
        var project = new ProjectDocument
        {
            Id = "22223333444455556666777788889999",
            Name = "Preset Test",
            Profile = recordingCount == 1 ? "urlaub" : "konzert",
            Master = masterId,
            Recordings = recordings,
            Synchronization = new SyncReport
            {
                Master = masterId,
                Fps = fps,
                StartFrame = 0,
                EndFrame = totalFrames,
                DurationFrames = totalFrames,
                MasterTimelineComplete = true,
                Recordings = recReports,
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment
                        {
                            StartFrame = 0,
                            EndFrame = totalFrames,
                            Recording = masterId,
                            SourceIndex = 0,
                            StreamIndex = 1,
                            Kind = "reference",
                        },
                    ],
                },
            },
        };
        var dir = new DirectionSpec { ShotFrames = 100, Preferred = [masterId] };
        project.Draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization),
            Direction = dir,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = totalFrames, Kind = "protected" }],
            Cuts = [],
            Video = ConcertDraftEngine.PlanVideo(project, dir),
            Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization),
        };
        project.Draft.Digest = ConcertDraftEngine.ComputeDraftDigest(project.Draft);
        return project;
    }

    [Fact]
    public void EditPreset_BuiltIn_CoversOccasionsWithTailoredGermanPrompts()
    {
        var ids = EditPreset.BuiltIn.Select(p => p.Id).ToHashSet();
        Assert.Contains("concert-calm", ids);
        Assert.Contains("concert-dynamic", ids);
        Assert.Contains("stage-performance", ids);
        Assert.Contains("vacation-highlights", ids);
        Assert.Contains("hike-mountains", ids);
        Assert.Contains("beach-sea", ids);
        Assert.Contains("city-trip", ids);
        Assert.Contains("family-event", ids);

        Assert.All(EditPreset.BuiltIn, p => Assert.False(string.IsNullOrWhiteSpace(p.DefaultPrompt)));

        foreach (var sceneryId in new[] { "vacation-highlights", "hike-mountains", "beach-sea", "city-trip" })
        {
            var preset = EditPreset.ById(sceneryId);
            Assert.Contains("face=0", preset.DefaultPrompt, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(CutStrategy.CondenseHighlights, preset.Strategy);
        }
    }

    [Fact]
    public async Task AiDirectorEngine_SingleCameraSystemPrompt_DoesNotPenalizeMissingFaces()
    {
        var project = CreateProject(recordingCount: 1);
        var analysis = new MediaSignalAnalysis(project.Draft!.SyncDigest, 25, 0, 250, [], new Dictionary<string, IReadOnlyList<VideoSample>>());
        string? seenSystem = null;
        var client = new CapturingAiClient((sys, _) => seenSystem = sys);

        var preset = EditPreset.ById("hike-mountains");
        await AiDirectorEngine.ApplyAsync(project, preset, analysis, null, preset.DefaultPrompt, client, "fake-model", targetDurationSeconds: 10);

        Assert.NotNull(seenSystem);
        Assert.DoesNotContain("nie auf eine Kamera ohne Gesicht", seenSystem);
        Assert.Contains("face=0", seenSystem);
        Assert.Contains("nicht automatisch abgewertet", seenSystem);
    }

    [Fact]
    public async Task AiDirectorEngine_MultiCameraSystemPrompt_IncludesMulticamFaceGuidance()
    {
        var project = CreateProject(recordingCount: 2);
        var analysis = new MediaSignalAnalysis(project.Draft!.SyncDigest, 25, 0, 250, [], new Dictionary<string, IReadOnlyList<VideoSample>>());
        string? seenSystem = null;
        var client = new CapturingAiClient((sys, _) => seenSystem = sys);

        var preset = EditPreset.ById("stage-performance");
        await AiDirectorEngine.ApplyAsync(project, preset, analysis, null, preset.DefaultPrompt, client, "fake-model");

        Assert.NotNull(seenSystem);
        Assert.Contains("mehreren Kameras", seenSystem);
        Assert.Contains("face=0", seenSystem);
    }
}
