using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class CutInspectorTests
{
    private sealed class FakeAiClient(Func<string, string, string> responder) : IOllamaClient
    {
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["fake-model"]);

        public Task<string> ChatJsonAsync(
            string model,
            string systemPrompt,
            string userPrompt,
            IReadOnlyList<byte[]>? jpegImages = null,
            CancellationToken ct = default) =>
            Task.FromResult(responder(systemPrompt, userPrompt));

        public Task PullModelAsync(string model, IProgress<OllamaPullProgress>? progress = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static ProjectDocument CreateVacationProject(int durationFrames = 600)
    {
        const string recId = "cam_1";
        var clipPath = TestSources.Placeholder("Urlaub_Berg.mp4");
        var project = new ProjectDocument
        {
            Id = "11112222333344445555666677778888",
            Name = "Urlaub Berg",
            Profile = "urlaub",
            Master = recId,
            Recordings = [new RecordingEntry { Id = recId, Name = "Handy", Sources = [clipPath] }],
            Synchronization = new SyncReport
            {
                Master = recId,
                Fps = 25,
                StartFrame = 0,
                EndFrame = durationFrames,
                DurationFrames = durationFrames,
                MasterTimelineComplete = true,
                Recordings =
                {
                    [recId] =
                    [
                        new SyncSourceReport
                        {
                            SourceIndex = 0,
                            Path = clipPath,
                            Identity = SourceIdentity.TryRead(clipPath),
                            Status = "reference",
                            Duration = durationFrames / 25.0,
                            OffsetSeconds = 0,
                            Rate = 1,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = durationFrames },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = durationFrames },
                        },
                    ],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment
                        {
                            StartFrame = 0,
                            EndFrame = durationFrames,
                            Recording = recId,
                            SourceIndex = 0,
                            StreamIndex = 1,
                            Kind = "reference",
                        },
                    ],
                },
            },
        };
        var dir = new DirectionSpec { ShotFrames = 100, Preferred = [recId] };
        project.Draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization),
            Direction = dir,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = durationFrames, Kind = "protected" }],
            Cuts = [],
            Video = ConcertDraftEngine.PlanVideo(project, dir),
            Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization),
        };
        project.Draft.Digest = ConcertDraftEngine.ComputeDraftDigest(project.Draft);
        return project;
    }

    [Fact]
    public async Task AiDirectorEngine_RecordsEvaluationsForKeptAiRejectedAndBudgetCutSegments()
    {
        var project = CreateVacationProject(durationFrames: 900); // 36 s
        var analysis = new MediaSignalAnalysis(
            SyncDigest: project.Draft!.SyncDigest,
            Fps: 25,
            StartFrame: 0,
            EndFrame: 900,
            AudioBins: [],
            VideoByRecording: new Dictionary<string, IReadOnlyList<VideoSample>>());
        var catalog = new AiSceneCatalog
        {
            SyncDigest = project.Draft.SyncDigest,
            Model = "fake-model",
            Scenes =
            [
                new AiSceneEntry { StartFrame = 0, EndFrame = 300, Activity = "Bergpanorama mit Familie", Highlight = 0.9, AudioType = "speech" },
                new AiSceneEntry { StartFrame = 300, EndFrame = 600, Activity = "Landschaft ruhig", Highlight = 0.7, AudioType = "quiet" },
                new AiSceneEntry { StartFrame = 600, EndFrame = 900, Activity = "Boden beim Gehen", Highlight = 0.2, AudioType = "quiet" },
            ],
        };

        var fake = new FakeAiClient((_, _) =>
            """
            {
              "decisions": [
                {"id": 0, "keep": true, "score": 0.95, "camera": "V1", "reason": "Familie vor Bergen"},
                {"id": 1, "keep": true, "score": 0.60, "camera": "V1", "reason": "Schönes Panorama"},
                {"id": 2, "keep": false, "score": 0.15, "camera": "V1", "reason": "Verwackelt ohne Motiv"}
              ]
            }
            """);

        var preset = EditPreset.BuiltIn.First(p => p.Strategy == CutStrategy.CondenseHighlights);
        var result = await AiDirectorEngine.ApplyAsync(
            project, preset, analysis, catalog, "Mehr wir in den Bergen", fake, "fake-model",
            targetDurationSeconds: 6.0);

        Assert.NotNull(project.DirectorEvaluations);
        Assert.Contains(project.DirectorEvaluations, e => e.Outcome == "kept" && e.Kept);
        Assert.Contains(project.DirectorEvaluations, e => e.Outcome == "budget_cut" && !e.Kept);
        Assert.Contains(project.DirectorEvaluations, e => e.Outcome == "ai_rejected" && !e.Kept && e.Reason.Contains("Verwackelt"));
        Assert.True(result.KeptFrames < result.TotalFrames);
    }

    [Fact]
    public void CutInspectorService_BuildRangeItems_UsesEvaluationsAndFallsBackCleanly()
    {
        var project = CreateVacationProject(durationFrames: 500);
        ConcertDraftEngine.ApplyCut(project, 100, 400, "break");

        // Fallback without evaluations or catalog uses uncut video.
        var fallback = CutInspectorService.BuildRangeItems(project, 100, 400);
        Assert.Single(fallback);
        Assert.False(fallback[0].IsCurrentlyKept);
        Assert.Equal("removed", fallback[0].StatusKind);

        // With saved director evaluations, returns exact reasons & outcomes.
        project.DirectorEvaluations =
        [
            new DirectorSegmentEvaluation
            {
                StartFrame = 100, EndFrame = 250, Kept = false, Outcome = "budget_cut",
                AiScore = 0.62, Highlight = 0.70, FaceScore = 0.55,
                Activity = "Gipfelkreuz", Reason = "Wegen Zielzeit gekürzt",
            },
            new DirectorSegmentEvaluation
            {
                StartFrame = 250, EndFrame = 400, Kept = false, Outcome = "ai_rejected",
                AiScore = 0.20, Highlight = 0.25, FaceScore = 0.0,
                Activity = "Schuhsohle", Reason = "Bodenaufnahme",
            },
        ];

        var items = CutInspectorService.BuildRangeItems(project, 100, 400);
        Assert.Equal(2, items.Count);
        Assert.Equal("budget_cut", items[0].StatusKind);
        Assert.Equal("Zielzeit-Kürzung", items[0].StatusLabel);
        Assert.Equal("Wegen Zielzeit gekürzt", items[0].Reason);
        Assert.Equal("ai_rejected", items[1].StatusKind);
        Assert.Equal("KI aussortiert", items[1].StatusLabel);
    }

    [Fact]
    public async Task CutInspectorService_AskAiAboutRangeAsync_ParsesExplanationAndFiltersInvalidIndices()
    {
        var project = CreateVacationProject(durationFrames: 500);
        ConcertDraftEngine.ApplyCut(project, 100, 400, "break");
        var items = CutInspectorService.BuildRangeItems(project, 100, 400);

        var fake = new FakeAiClient((_, prompt) =>
        {
            Assert.Contains("Welche Clips", prompt);
            return """
                {
                  "explanation": "Dieser Abschnitt wurde wegen der Zielzeit gekürzt.",
                  "suggestions": [
                    {"index": 0, "reason": "Schöne Aussicht"},
                    {"index": 99, "reason": "Ungültig"},
                    {"index": 0, "reason": "Duplikat"}
                  ]
                }
                """;
        });

        var answer = await CutInspectorService.AskAiAboutRangeAsync(
            project, 100, 400, items, "Welche Clips lohnen sich?", fake, "fake-model");

        Assert.Contains("Zielzeit", answer.Explanation);
        Assert.Single(answer.Suggestions);
        Assert.Equal(0, answer.Suggestions[0].Index);
        Assert.Equal("Schöne Aussicht", answer.Suggestions[0].Reason);
    }

    [Fact]
    public void ConcertDraftEngine_RestoreCuts_RestoresMultipleSubSpansAtomically()
    {
        var project = CreateVacationProject(durationFrames: 500);
        ConcertDraftEngine.ApplyCut(project, 100, 400, "break");

        ConcertDraftEngine.RestoreCuts(project, [(120, 180), (300, 350)]);
        ConcertDraftValidator.Validate(project);

        Assert.Contains(project.Draft!.Video, v => v.StartFrame == 120 && v.EndFrame == 180);
        Assert.Contains(project.Draft.Video, v => v.StartFrame == 300 && v.EndFrame == 350);
        Assert.Contains(project.Draft.Audio, a => a.StartFrame == 120 && a.EndFrame == 180);
        Assert.Contains(project.Draft.Audio, a => a.StartFrame == 300 && a.EndFrame == 350);
        Assert.Equal(3, project.Draft.Cuts.Count); // [100..120), [180..300), [350..400)
    }
}
