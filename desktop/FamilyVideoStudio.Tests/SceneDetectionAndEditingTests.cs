using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class SceneDetectionAndEditingTests
{
    private static ProjectDocument CreateVacationProject(int durationFrames = 600, string profile = "urlaub")
    {
        const string recId = "cam_1";
        var clipPath = TestSources.Placeholder("SceneUpgrade.mp4");
        var project = new ProjectDocument
        {
            Id = "33334444555566667777888899990000",
            Name = "Planai Test",
            Profile = profile,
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
    public void MediaSignalAnalyzer_ComputeSceneDelta_IsInvariantToGlobalBrightnessShift()
    {
        var baseFrame = new byte[128 * 72];
        var brighterFrame = new byte[128 * 72];
        var differentScene = new byte[128 * 72];

        for (var y = 0; y < 72; y++)
        {
            for (var x = 0; x < 128; x++)
            {
                var idx = y * 128 + x;
                var val = (byte)(y < 36 ? 60 : 120);
                baseFrame[idx] = val;
                brighterFrame[idx] = (byte)Math.Min(255, val + 50);
                differentScene[idx] = (byte)(x < 64 ? 20 : 210);
            }
        }

        var brightnessShiftDelta = MediaSignalAnalyzer.ComputeSceneDelta(baseFrame, brighterFrame);
        var sceneChangeDelta = MediaSignalAnalyzer.ComputeSceneDelta(baseFrame, differentScene);

        Assert.True(brightnessShiftDelta < 0.15, $"Expected low delta for brightness shift, got {brightnessShiftDelta:0.000}");
        Assert.True(sceneChangeDelta > 0.35, $"Expected high delta for scene change, got {sceneChangeDelta:0.000}");
    }

    [Fact]
    public void SceneDetector_VacationProfile_UsesAmbientNotMusicAndDetectsPanDrift()
    {
        var project = CreateVacationProject(durationFrames: 500, profile: "urlaub"); // 20 s
        var bins = new List<AudioBin>();
        for (var f = 0; f < 500; f += 5)
        {
            // Simulate wind noise / loud outdoor ambient toggling between quiet and loud (no speech).
            var loud = (f / 100) % 2 == 0;
            bins.Add(new AudioBin(f, f + 5, loud ? 0.65 : 0.04, 0.05, 0.05));
        }
        var samples = new List<VideoSample>();
        for (var s = 0; s < 20; s++)
        {
            // Slow pan drift: 0.20 per second -> accumulates >= 1.15 after ~6 seconds!
            samples.Add(new VideoSample(s * 25, 0.8, 0.8, 0.8, 0.8, SceneDelta: 0.22));
        }

        var analysis = new MediaSignalAnalysis(
            project.Draft!.SyncDigest, 25, 0, 500, bins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { ["cam_1"] = samples });

        var scenes = SceneDetector.DetectScenes(project, analysis);
        Assert.DoesNotContain(scenes, sc => sc.AudioType is "music" or "applause");
        Assert.DoesNotContain(scenes, sc => sc.BoundaryReason.StartsWith("Audio-Wechsel", StringComparison.Ordinal));
        Assert.Contains(scenes, sc => sc.BoundaryReason == "Kameraschwenk / Motivwechsel");
    }

    [Fact]
    public void ConcertDraftEngine_MoveCutEdge_ExtendsTrimsAndSupportsUnlockMusic()
    {
        var project = CreateVacationProject(durationFrames: 500);
        // Mark [50..250) as music, then test allowUnlockMusic: true for vacation cuts.
        ConcertDraftEngine.LabelSection(project, 50, 250, "music");
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.ApplyCut(project, 100, 200, "break"));

        ConcertDraftEngine.ApplyCut(project, 100, 200, "break", allowUnlockMusic: true);
        Assert.Single(project.Draft!.Cuts);
        Assert.Equal((100, 200), (project.Draft.Cuts[0].StartFrame, project.Draft.Cuts[0].EndFrame));

        // Expand start outward to 80 (cuts more).
        ConcertDraftEngine.MoveCutEdge(project, 0, isStartEdge: true, newFrame: 80, allowUnlockMusic: true);
        Assert.Equal((80, 200), (project.Draft.Cuts[0].StartFrame, project.Draft.Cuts[0].EndFrame));

        // Shrink end inward to 160 (restores [160..200)).
        ConcertDraftEngine.MoveCutEdge(project, 0, isStartEdge: false, newFrame: 160, allowUnlockMusic: true);
        Assert.Equal((80, 160), (project.Draft.Cuts[0].StartFrame, project.Draft.Cuts[0].EndFrame));

        // Drag start edge all the way to end edge -> removes the cut completely!
        ConcertDraftEngine.MoveCutEdge(project, 0, isStartEdge: true, newFrame: 160, allowUnlockMusic: true);
        Assert.Empty(project.Draft.Cuts);
        ConcertDraftValidator.Validate(project);
    }

    [Fact]
    public void TitleRenderer_BuildOriginalStatusAssEvents_EmitsKeptAndCutBadges()
    {
        var project = CreateVacationProject(durationFrames: 250); // 10 s
        ConcertDraftEngine.ApplyCut(project, 50, 150, "break"); // [0..50) kept, [50..150) cut, [150..250) kept

        var events = TitleRenderer.BuildOriginalStatusAssEvents(project.Draft!, project.Synchronization!);
        Assert.Contains("✓ IM ENDCLIP", events);
        Assert.Contains("✕ WEGGESCHNITTEN", events);
        Assert.Contains("0:00:00.00,0:00:02.00", events);
        Assert.Contains("0:00:02.00,0:00:06.00", events);
        Assert.Contains("0:00:06.00,0:00:10.00", events);
    }
}
