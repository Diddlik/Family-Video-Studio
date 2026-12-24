using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class ConcertCoreTests : IDisposable
{
    private readonly string _tempDir;

    public ConcertCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-desktop-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static ProjectDocument SampleProject(string cam1Path, string cam2Path)
    {
        var rec1 = "11111111111111111111111111111111";
        var rec2 = "22222222222222222222222222222222";
        var doc = new ProjectDocument
        {
            Id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            Name = "Konzert in Köln",
            Master = rec1,
            Revision = 1,
            Recordings =
            [
                new RecordingEntry { Id = rec1, Name = "Bühne", Sources = [cam1Path] },
                new RecordingEntry { Id = rec2, Name = "Seite", Sources = [cam2Path] },
            ],
            Synchronization = new SyncReport
            {
                Fps = 25,
                StartFrame = 0,
                EndFrame = 150,
                DurationFrames = 150,
                Master = rec1,
                MasterTimelineComplete = true,
                Recordings = new Dictionary<string, List<SyncSourceReport>>
                {
                    [rec1] =
                    [
                        new SyncSourceReport
                        {
                            SourceIndex = 0, Path = cam1Path, Identity = SourceIdentity.TryRead(cam1Path), Status = "reference",
                            Duration = 6.0, OffsetSeconds = 0.0, Rate = 1.0,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 150 },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 150 },
                        }
                    ],
                    [rec2] =
                    [
                        new SyncSourceReport
                        {
                            SourceIndex = 0, Path = cam2Path, Identity = SourceIdentity.TryRead(cam2Path), Status = "aligned",
                            Duration = 6.0, OffsetSeconds = 0.0, Rate = 1.0,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 150 },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 150 },
                        }
                    ],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment
                        {
                            StartFrame = 0, EndFrame = 150, Recording = rec1, SourceIndex = 0, StreamIndex = 1, Kind = "reference",
                        }
                    ],
                },
            },
        };

        var draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(doc.Synchronization),
            Direction = new DirectionSpec { ShotFrames = 50, Preferred = [rec1, rec2] },
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 150, Kind = "protected" }],
            Cuts = [],
            Video = ConcertDraftEngine.PlanVideo(doc, new DirectionSpec { ShotFrames = 50, Preferred = [rec1, rec2] }),
            Audio = ConcertDraftEngine.BuildMasterAudio(doc.Synchronization),
        };
        draft.Digest = ConcertDraftEngine.ComputeDraftDigest(draft);
        doc.Draft = draft;
        return doc;
    }

    // Tests that extend the sync report afterwards must refresh both digests, as a real re-sync would.
    private static void ResealAfterSyncChange(ProjectDocument project)
    {
        project.Draft!.SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization!);
        project.Draft.Digest = ConcertDraftEngine.ComputeDraftDigest(project.Draft);
    }

    [Fact]
    public void DraftEngine_CutsStartMiddleEnd_ProtectsMusic_AndUndoesCleanly()
    {
        var project = SampleProject(TestSources.Placeholder("Core-Bühne 01.mov"), TestSources.Placeholder("Core-Seite 01.mov"));
        var initialDigest = project.Draft!.Digest;

        // Explicitly marked music is protected against cuts and edge trims.
        ConcertDraftEngine.LabelSection(project, 25, 50, "music");
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.ApplyCut(project, 20, 40, "break"));
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.TrimEdge(project, "start", 35, "break"));

        // Trim start [0, 25), end [125, 150), and cut middle [75, 100).
        ConcertDraftEngine.TrimEdge(project, "start", 25, "break");
        ConcertDraftEngine.TrimEdge(project, "end", 125, "applause");
        var beforeMiddle = ConcertDraftEngine.CaptureSnapshot(project.Draft);
        var beforeMiddleDigest = project.Draft.Digest;

        ConcertDraftEngine.ApplyCut(project, 75, 100, "break");
        Assert.Equal(3, project.Draft.Cuts.Count);
        Assert.Equal(75, project.Draft.Video.Sum(v => v.EndFrame - v.StartFrame));
        Assert.Equal(75, project.Draft.Audio.Sum(a => a.EndFrame - a.StartFrame));
        Assert.NotEqual(initialDigest, project.Draft.Digest);

        // Relax start trim back to frame 10.
        ConcertDraftEngine.TrimEdge(project, "start", 10, "break");
        Assert.Equal(10, project.Draft.Cuts[0].EndFrame);

        // Undo restores exact prior snapshot & digest.
        ConcertDraftEngine.RestoreSnapshot(project, beforeMiddle);
        Assert.Equal(beforeMiddleDigest, project.Draft.Digest);
        Assert.Equal(2, project.Draft.Cuts.Count);
    }

    [Fact]
    public void MpvEdlBuilder_PutsCardPreviewsOverTheFilmOrInFrontOfIt()
    {
        var project = SampleProject(TestSources.Placeholder("Bühne.mov"), TestSources.Placeholder("Seite.mov"));
        ConcertDraftEngine.ApplyCut(project, 50, 100, "break"); // film: 0–50 and 100–150, 4 s

        // Over the film: the first 1.5 s show the card file, the film continues 1.5 s into its first clip.
        var over = MpvEdlBuilder.Build(project, skipCuts: true, intro: new CardPreviewPart("C:/k/intro.mp4", 1.5, Alone: false));
        var lines = over.VideoEdl.Split('\n').Where(l => l.StartsWith('%')).ToList();
        Assert.EndsWith("intro.mp4,0.000000,1.500000", lines[0]);
        Assert.EndsWith(",1.500000,0.500000", lines[1]);
        Assert.Equal(4.0, over.TotalDurationSeconds, 3);
        Assert.Equal(0.0, over.Segments[0].OutputStartSec);

        // Alone with silence: the film moves back by the card, and the sound starts with silence.
        var alone = MpvEdlBuilder.Build(project, skipCuts: true, null, "C:/k/silence.wav",
            intro: new CardPreviewPart("C:/k/intro.mp4", 2, Alone: true), outro: new CardPreviewPart("C:/k/outro.mp4", 3, Alone: true));
        Assert.Equal(9.0, alone.TotalDurationSeconds, 3);
        Assert.Equal(2.0, alone.Segments[0].OutputStartSec, 3);
        Assert.Equal(2.0, MpvEdlBuilder.MapOriginalFrameToOutputTime(alone.Segments, 0, 25), 3);
        Assert.StartsWith("%16%C:/k/silence.wav,0.000000,2.000000", alone.AudioEdl.Split('\n')[2]);
        Assert.EndsWith("outro.mp4,0.000000,3.000000", alone.VideoEdl.TrimEnd('\n').Split('\n')[^1]);
        Assert.EndsWith("silence.wav,0.000000,3.000000", alone.AudioEdl.TrimEnd('\n').Split('\n')[^1]);
    }

    [Fact]
    public void MpvEdlBuilder_EncodesUtf8Paths_AndMapsCutTimelineAccurately()
    {
        // The validator checks the file identity, so the sources must exist: a local path with comma and umlaut.
        var unc1 = TestSources.Placeholder("Bühne, Teil 1.mov");
        var unc2 = TestSources.Placeholder("Seite 01.mov");
        var project = SampleProject(unc1, unc2);
        ConcertDraftEngine.ApplyCut(project, 50, 100, "break");

        var cutEdl = MpvEdlBuilder.Build(project, skipCuts: true);
        Assert.StartsWith("# mpv EDL v0\n!delay_open,media_type=video\n", cutEdl.VideoEdl);
        Assert.StartsWith("# mpv EDL v0\n!delay_open,media_type=audio\n", cutEdl.AudioEdl);
        Assert.DoesNotContain("av://lavfi", cutEdl.VideoEdl);
        Assert.Contains($"%{System.Text.Encoding.UTF8.GetByteCount(unc1)}%{unc1},", cutEdl.VideoEdl);
        Assert.Equal(4.0, cutEdl.TotalDurationSeconds, precision: 3);

        // At output t=1.0s -> original frame 25; at output t=2.0s (past cut [50,100)) -> original frame 100!
        Assert.Equal(25, MpvEdlBuilder.MapOutputTimeToOriginal(cutEdl.Segments, 1.0, 25).OriginalFrame);
        Assert.Equal(100, MpvEdlBuilder.MapOutputTimeToOriginal(cutEdl.Segments, 2.0, 25).OriginalFrame);
        Assert.Equal(2.0, MpvEdlBuilder.MapOriginalFrameToOutputTime(cutEdl.Segments, 100, 25), precision: 3);

        var uncutEdl = MpvEdlBuilder.Build(project, skipCuts: false);
        Assert.Equal(6.0, uncutEdl.TotalDurationSeconds, precision: 3);

        var shader = MpvEdlBuilder.BuildBrightnessGlslShader(50);
        Assert.Contains("1.5000", shader);
    }

    [Fact]
    public void MpvEdlBuilder_OriginalModeIncludesCutRegionsInSequentialVacationProject()
    {
        var clip1 = TestSources.Placeholder("Urlaub1.mp4");
        var clip2 = TestSources.Placeholder("Urlaub2.mp4");
        var id1 = SourceIdentity.TryRead(clip1);
        var id2 = SourceIdentity.TryRead(clip2);
        const string recId = "cam_urlaub";
        const int fps = 25;

        var project = new ProjectDocument
        {
            Id = "urlaub_test",
            Name = "Urlaub Test",
            Profile = "urlaub",
            Master = recId,
            Recordings = [new RecordingEntry { Id = recId, Name = "Handy", Sources = [clip1, clip2] }],
            Synchronization = new SyncReport
            {
                Master = recId,
                Fps = fps,
                StartFrame = 0,
                EndFrame = 250,
                DurationFrames = 250,
                MasterTimelineComplete = true,
                Recordings =
                {
                    [recId] =
                    [
                        new SyncSourceReport
                        {
                            SourceIndex = 0, Path = clip1, Status = "reference", Duration = 4.0, OffsetSeconds = 0.0, Rate = 1.0,
                            Identity = id1,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 100 },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 100 },
                        },
                        new SyncSourceReport
                        {
                            SourceIndex = 1, Path = clip2, Status = "reference", Duration = 6.0, OffsetSeconds = 4.0, Rate = 1.0,
                            Identity = id2,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 100, EndFrame = 250 },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 100, EndFrame = 250 },
                        },
                    ],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments =
                    [
                        new MasterAudioSegment { StartFrame = 0, EndFrame = 100, Recording = recId, SourceIndex = 0, StreamIndex = 1, Kind = "reference" },
                        new MasterAudioSegment { StartFrame = 100, EndFrame = 250, Recording = recId, SourceIndex = 1, StreamIndex = 1, Kind = "reference" },
                    ],
                },
            },
        };
        var direction = new DirectionSpec { ShotFrames = 50, Preferred = [recId] };
        project.Draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(project.Synchronization),
            Direction = direction,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 250, Kind = "protected" }],
            Cuts = [],
            Video = ConcertDraftEngine.PlanVideo(project, direction),
            Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization),
        };
        project.Draft.Digest = ConcertDraftEngine.ComputeDraftDigest(project.Draft);
        ConcertDraftEngine.ApplyCut(project, 60, 140, "break");

        var cutEdl = MpvEdlBuilder.Build(project, skipCuts: true);
        var uncutEdl = MpvEdlBuilder.Build(project, skipCuts: false);

        Assert.True(cutEdl.TotalDurationSeconds < uncutEdl.TotalDurationSeconds);
        Assert.Equal(10.0, uncutEdl.TotalDurationSeconds, precision: 3);

        // Frame 100 lies inside the cut [60, 140). In Original mode it maps to 4.0 s and round-trips to frame 100.
        var uncutTime = MpvEdlBuilder.MapOriginalFrameToOutputTime(uncutEdl.Segments, 100, fps);
        Assert.Equal(4.0, uncutTime, precision: 3);
        Assert.Equal(100, MpvEdlBuilder.MapOutputTimeToOriginal(uncutEdl.Segments, uncutTime, fps).OriginalFrame);
        Assert.Equal(recId, MpvEdlBuilder.MapOutputTimeToOriginal(uncutEdl.Segments, uncutTime, fps).RecordingId);

        // In cut mode frame 100 is skipped to the first kept frame after the cut (140).
        var cutTime = MpvEdlBuilder.MapOriginalFrameToOutputTime(cutEdl.Segments, 100, fps);
        Assert.Equal(140, MpvEdlBuilder.MapOutputTimeToOriginal(cutEdl.Segments, cutTime, fps).OriginalFrame);
    }

    [Fact]
    public void ReplaceClipAtFrame_SwitchesActiveCameraTrackAndPreservesMasterAudio()
    {
        var project = SampleProject(TestSources.Placeholder("Core-Bühne.mov"), TestSources.Placeholder("Core-Seite.mov"));
        var rec1 = project.Recordings[0].Id;
        var rec2 = project.Recordings[1].Id;
        var audioBefore = project.Draft!.Audio.Select(a => (a.StartFrame, a.EndFrame, a.Recording)).ToList();

        Assert.Equal(rec1, project.Draft.Video[0].Recording);
        ConcertDraftEngine.ReplaceClipAtFrame(project, 10, rec2);
        Assert.Equal(rec2, project.Draft.Video[0].Recording);
        Assert.Equal(audioBefore, project.Draft.Audio.Select(a => (a.StartFrame, a.EndFrame, a.Recording)).ToList());
    }

    [Fact]
    public void SmartCutEngine_ConcertPreset_AvoidsLowQualityCameraAndKeepsFullTimeline()
    {
        var project = SampleProject(TestSources.Placeholder("Core-Bühne.mov"), TestSources.Placeholder("Core-Seite.mov"));
        var rec1 = project.Recordings[0].Id;
        var rec2 = project.Recordings[1].Id;
        // Extend sample project to 30s (750 frames)
        project.Synchronization!.EndFrame = 750;
        project.Synchronization.DurationFrames = 750;
        foreach (var list in project.Synchronization.Recordings.Values)
        {
            list[0].Duration = 30.0;
            list[0].Video!.EndFrame = 750;
            list[0].Audio!.EndFrame = 750;
        }
        project.Synchronization.MasterAudio.Segments[0].EndFrame = 750;
        project.Draft!.Sections = [new SectionSpan { StartFrame = 0, EndFrame = 750, Kind = "protected" }];
        project.Draft.Video = ConcertDraftEngine.PlanVideo(project, project.Draft.Direction);
        project.Draft.Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization);
        ResealAfterSyncChange(project);

        var bins = Enumerable.Range(0, 150)
            .Select(i => new AudioBin(i * 5, (i + 1) * 5, 0.7, i % 25 == 0 ? 0.9 : 0.1, 0.2))
            .ToList();
        var cam1Samples = Enumerable.Range(0, 30)
            .Select(sec =>
            {
                var f = sec * 25;
                var bad = f >= 250 && f < 500;
                return new VideoSample(f, bad ? 0.1 : 0.95, bad ? 0.1 : 0.95, bad ? 0.1 : 0.9, bad ? 0.1 : 0.93);
            }).ToList();
        var cam2Samples = Enumerable.Range(0, 30)
            .Select(sec =>
            {
                var f = sec * 25;
                var good = f >= 250 && f < 500;
                return new VideoSample(f, good ? 0.95 : 0.1, good ? 0.95 : 0.1, good ? 0.9 : 0.1, good ? 0.93 : 0.1);
            }).ToList();

        var analysis = new MediaSignalAnalysis(
            project.Draft.SyncDigest, 25, 0, 750, bins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { [rec1] = cam1Samples, [rec2] = cam2Samples });

        var result = SmartCutEngine.Apply(project, EditPreset.ById("concert-dynamic"), analysis);
        Assert.Equal(750, result.KeptFrames);
        Assert.Empty(project.Draft.Cuts);
        Assert.True(result.AvoidedLowQualityShots > 0);
        // Middle window [300..450) must pick rec2 because rec1 is blurry/shaky there.
        var midClip = project.Draft.Video.First(c => c.StartFrame <= 375 && c.EndFrame > 375);
        Assert.Equal(rec2, midClip.Recording);
    }

    /// <summary>The 120 s synthetic concert of <see cref="SceneTrackTests"/> as a valid two-camera project.</summary>
    private static (ProjectDocument Project, MediaSignalAnalysis Analysis) SceneConcert(string name)
    {
        var project = SampleProject(TestSources.Placeholder($"{name}-1.mov"), TestSources.Placeholder($"{name}-2.mov"));
        var (rec1, rec2) = (project.Recordings[0].Id, project.Recordings[1].Id);
        const int total = 3000;
        project.Synchronization!.EndFrame = total;
        project.Synchronization.DurationFrames = total;
        foreach (var list in project.Synchronization.Recordings.Values)
        {
            list[0].Duration = 120.0;
            list[0].Video!.EndFrame = total;
            list[0].Audio!.EndFrame = total;
        }
        project.Synchronization.MasterAudio.Segments[0].EndFrame = total;
        project.Draft!.Sections = [new SectionSpan { StartFrame = 0, EndFrame = total, Kind = "protected" }];
        project.Draft.Video = ConcertDraftEngine.PlanVideo(project, project.Draft.Direction);
        project.Draft.Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization);
        ResealAfterSyncChange(project);

        var (_, synthetic) = SceneTrackTests.Concert();
        // Camera 1 is sharp all the time, camera 2 only sees the speaker's face in the spoken part (46–70 s).
        var cam1 = synthetic.VideoByRecording["cam"].Select(v => v with { FaceScore = 0.05 }).ToList();
        var cam2 = synthetic.VideoByRecording["cam"].Select(v => v.Frame is >= 46 * 25 and < 70 * 25
            ? v with { FaceScore = 0.9 }
            : v with { Sharpness = 0.3, Stability = 0.2, Score = 0.3, FaceScore = 0.0 }).ToList();
        var analysis = synthetic with
        {
            SyncDigest = project.Draft.SyncDigest,
            VideoByRecording = new Dictionary<string, IReadOnlyList<VideoSample>> { [rec1] = cam1, [rec2] = cam2 },
        };
        return (project, analysis);
    }

    [Fact]
    public void SmartCut_FullConcert_ChangesCameraExactlyOnSceneBoundaries()
    {
        var (project, analysis) = SceneConcert("Szenen-voll");
        var speech = SceneTrackEngine.Build(project, analysis).Scenes.Single(s => s.Kind == SceneSpan.Speech);

        SmartCutEngine.Apply(project, EditPreset.ById("concert-dynamic"), analysis);

        var side = project.Recordings[1].Id;
        var poem = project.Draft!.Video.Where(c => c.Recording == side).ToList();
        Assert.Equal(speech.StartFrame, poem.Min(c => c.StartFrame)); // the face camera takes over where speech starts …
        Assert.Equal(speech.EndFrame, poem.Max(c => c.EndFrame));     // … and hands back where it ends
    }

    [Fact]
    public void SmartCut_Condensing_NeverCutsIntoMusic_AndKeepsAdoptedMusic()
    {
        var (project, analysis) = SceneConcert("Szenen-kurz");
        var track = SceneTrackEngine.Build(project, analysis);
        var units = SceneTrackEngine.MusicUnits(track.Scenes, 25);
        Assert.Equal(2, units.Count); // 0–40 s and 76–120 s (the picture change at 100 s lies inside the second piece)

        SmartCutEngine.Apply(project, EditPreset.ById("vacation-highlights"), analysis, targetDurationSeconds: 50);
        foreach (var cut in project.Draft!.Cuts)
            foreach (var (a, b) in units)
            {
                Assert.False(a < cut.StartFrame && cut.StartFrame < b, $"Kürzung beginnt in Musik {a}–{b}");
                Assert.False(a < cut.EndFrame && cut.EndFrame < b, $"Kürzung endet in Musik {a}–{b}");
            }

        // Adopted as sections, the music is protected: it stays even with a short target.
        var (project2, analysis2) = SceneConcert("Szenen-geschuetzt");
        project2.Scenes = SceneTrackEngine.Build(project2, analysis2);
        var music = ConcertDraftEngine.AdoptSceneSections(project2, project2.Scenes.Scenes);
        Assert.InRange(music, 83 * 25, 85 * 25); // 40 s + 44 s
        Assert.Contains(project2.Draft!.Sections, s => s.Kind == "announcement");
        SmartCutEngine.Apply(project2, EditPreset.ById("vacation-highlights"), analysis2, targetDurationSeconds: 20);
        foreach (var (a, b) in SceneTrackEngine.MusicUnits(project2.Scenes.Scenes, 25))
            Assert.DoesNotContain(project2.Draft.Cuts, c => c.StartFrame < b && a < c.EndFrame);
        Assert.NotEmpty(project2.Draft.Cuts); // speech, applause or pause went
    }

    [Fact]
    public void Resync_KeepsCameraSwitches_AndReplansOnlyWherePictureIsGone()
    {
        var project = SampleProject(TestSources.Placeholder("Resync-Bühne.mov"), TestSources.Placeholder("Resync-Seite.mov"));
        var (stage, side) = (project.Recordings[0].Id, project.Recordings[1].Id);
        ConcertDraftEngine.ReplaceRange(project, 0, 150, stage);
        ConcertDraftEngine.ReplaceRange(project, 50, 100, side); // the user's switch
        ConcertDraftEngine.SplitClipAt(project, 25);             // and a split
        var before = project.Draft!.Video.Select(c => (c.StartFrame, c.EndFrame, c.Recording)).ToList();

        // Same picture coverage: nothing changes, splits included.
        var same = System.Text.Json.JsonSerializer.Deserialize<SyncReport>(System.Text.Json.JsonSerializer.Serialize(project.Synchronization))!;
        var (kept, keptLost) = ConcertDraftEngine.CarryOver(project, same, project.Draft);
        Assert.Equal(before, kept.Video.Select(c => (c.StartFrame, c.EndFrame, c.Recording)));
        Assert.Empty(keptLost);

        // The side camera now only has safe picture until frame 80: from there the stage camera takes over, and the user is told.
        var shorter = System.Text.Json.JsonSerializer.Deserialize<SyncReport>(System.Text.Json.JsonSerializer.Serialize(project.Synchronization))!;
        shorter.Recordings[side][0].Video!.EndFrame = 80;
        var (draft, lost) = ConcertDraftEngine.CarryOver(project, shorter, project.Draft);
        Assert.Equal(side, draft.Video.Single(c => c.StartFrame <= 60 && 60 < c.EndFrame).Recording);
        Assert.Equal(stage, draft.Video.Single(c => c.StartFrame <= 90 && 90 < c.EndFrame).Recording);
        Assert.Contains(draft.Video, c => c.EndFrame == 25); // the split stays
        Assert.Contains(lost, m => m.Contains("Seite") && m.Contains("kein sicheres Bild"));
    }

    [Fact]
    public void AdoptSceneSections_KeepsTheUsersOwnMarks()
    {
        var (project, analysis) = SceneConcert("Szenen-eigene");
        ConcertDraftEngine.LabelSection(project, 0, 250, "announcement"); // the user says: the first 10 s are an announcement
        var track = SceneTrackEngine.Build(project, analysis);

        ConcertDraftEngine.AdoptSceneSections(project, track.Scenes);

        Assert.Equal("announcement", project.Draft!.Sections[0].Kind);
        Assert.Equal(250, project.Draft.Sections[0].EndFrame);
        Assert.Equal("music", project.Draft.Sections[1].Kind);
    }

    [Fact]
    public void SmartCutEngine_VacationHighlights_CondensesChronologicallyAndProtectsMusic()
    {
        var project = SampleProject(TestSources.Placeholder("Core-Urlaub1.mov"), TestSources.Placeholder("Core-Urlaub2.mov"));
        var rec1 = project.Recordings[0].Id;
        var rec2 = project.Recordings[1].Id;
        const int totalFrames = 3000; // 120s
        project.Synchronization!.EndFrame = totalFrames;
        project.Synchronization.DurationFrames = totalFrames;
        foreach (var list in project.Synchronization.Recordings.Values)
        {
            list[0].Duration = 120.0;
            list[0].Video!.EndFrame = totalFrames;
            list[0].Audio!.EndFrame = totalFrames;
        }
        project.Synchronization.MasterAudio.Segments[0].EndFrame = totalFrames;
        project.Draft!.Sections = [new SectionSpan { StartFrame = 0, EndFrame = totalFrames, Kind = "protected" }];
        project.Draft.Video = ConcertDraftEngine.PlanVideo(project, project.Draft.Direction);
        project.Draft.Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization);
        ResealAfterSyncChange(project);

        // Explicitly protect [100..250) as music.
        ConcertDraftEngine.LabelSection(project, 100, 250, "music");

        var bins = Enumerable.Range(0, 600)
            .Select(i => new AudioBin(i * 5, (i + 1) * 5, (i % 40 < 10) ? 0.85 : 0.15, i % 40 == 0 ? 0.8 : 0.05, 0.3))
            .ToList();
        var samples = Enumerable.Range(0, 120)
            .Select(sec => new VideoSample(sec * 25, (sec % 20 < 6) ? 0.9 : 0.25, 0.85, 0.85, (sec % 20 < 6) ? 0.88 : 0.35))
            .ToList();

        var analysis = new MediaSignalAnalysis(
            project.Draft.SyncDigest, 25, 0, totalFrames, bins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { [rec1] = samples, [rec2] = samples });

        var result = SmartCutEngine.Apply(project, EditPreset.ById("vacation-highlights"), analysis, targetDurationSeconds: 30.0);

        Assert.True(result.KeptFrames >= 600 && result.KeptFrames <= 1150, $"Unexpected kept frames: {result.KeptFrames}");
        Assert.NotEmpty(project.Draft.Cuts);
        // Protected music [100..250) must NOT overlap any cut!
        Assert.DoesNotContain(project.Draft.Cuts, c => c.StartFrame < 250 && 100 < c.EndFrame);
        // Highlights should span across the video (both early < 1000 and late > 2000).
        Assert.Contains(project.Draft.Video, v => v.StartFrame < 1000);
        Assert.Contains(project.Draft.Video, v => v.EndFrame > 2000);
    }

    [Fact]
    public async Task MediaSignalAnalyzer_ExtractsAudioAndVideoQualityFromRealFiles()
    {
        var cam1 = Path.Combine(_tempDir, "TestChart.mov");
        var cam2 = Path.Combine(_tempDir, "Black.mov");
        RunFfmpeg([
            "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "6", "-c:v", "libx264", "-c:a", "pcm_s16le", cam1
        ]);
        RunFfmpeg([
            "-f", "lavfi", "-i", "color=black:size=320x180:rate=25",
            "-f", "lavfi", "-i", "anullsrc=r=48000:cl=mono",
            "-t", "6", "-c:v", "libx264", "-c:a", "pcm_s16le", cam2
        ]);

        var project = SampleProject(cam1, cam2);
        var analysis = await MediaSignalAnalyzer.AnalyzeAsync(project);

        Assert.NotEmpty(analysis.AudioBins);
        Assert.True(analysis.AudioBins.Max(b => b.Energy) > 0.5);
        var s1 = analysis.VideoByRecording[project.Recordings[0].Id];
        var s2 = analysis.VideoByRecording[project.Recordings[1].Id];
        Assert.NotEmpty(s1);
        Assert.NotEmpty(s2);
        // Textured test chart must score far higher than pure black!
        Assert.True(s1.Average(s => s.Score) > s2.Average(s => s.Score) + 0.3);

        // Verify FrameGrabber extracts valid JPEG frames & progress formatting.
        var jpeg = await FrameGrabber.GrabRecordingFrameJpegAsync(
            project, project.Recordings[0].Id, 0, 0, 25, brightnessPercent: 20, width: 320);
        Assert.NotNull(jpeg);
        Assert.True(jpeg!.Length > 100 && jpeg[0] == 0xFF && jpeg[1] == 0xD8);

        var prog = new AnalysisProgress(2, 3, "Fuji", 34.2, 694, 2040).FormatText();
        Assert.Contains("2/3 Fuji", prog);
        Assert.Contains("34 %", prog);
        Assert.Contains("34:00 min", prog);
    }

    [Fact]
    public void MoveCutBoundary_RollsTransitionCleanlyAndRespectsSourceCoverage()
    {
        var project = SampleProject(TestSources.Placeholder("Core-Bühne.mov"), TestSources.Placeholder("Core-Seite.mov"));
        var rec1 = project.Recordings[0].Id;
        var rec2 = project.Recordings[1].Id;
        // Restrict cam2 coverage to [35..150) so rolling left stops at 35!
        project.Synchronization!.Recordings[rec2][0].Video!.StartFrame = 35;

        // Initial clips: [0..50) rec1, [50..100) rec2, [100..150) rec1.
        var limits = ConcertDraftEngine.GetCutBoundaryLimits(project, 0);
        Assert.NotNull(limits);
        Assert.Equal((35, 99), limits!.Value);

        var audioBefore = project.Draft!.Audio.Select(a => (a.StartFrame, a.EndFrame, a.Recording)).ToList();
        ConcertDraftEngine.MoveCutBoundary(project, 0, 70);
        Assert.Equal(70, project.Draft.Video[0].EndFrame);
        Assert.Equal(70, project.Draft.Video[1].StartFrame);
        Assert.Equal(audioBefore, project.Draft.Audio.Select(a => (a.StartFrame, a.EndFrame, a.Recording)).ToList());

        // Rolling beyond cam2 coverage [35..150) is rejected.
        Assert.Throws<InvalidOperationException>(() => ConcertDraftEngine.MoveCutBoundary(project, 0, 30));
    }

    [Fact]
    public async Task AudioSyncEngine_AlignsOffsetSecondCameraAndHandlesSingleCameraVacation()
    {
        // Generate distinctive modulated audio (varying bursts so cross-correlation has sharp unique peak).
        var wavPath = Path.Combine(_tempDir, "shared_concert.wav");
        WriteModulatedWav(wavPath, seconds: 8, sampleRate: 8000, seed: 42);

        var cam1 = Path.Combine(_tempDir, "Fuji.mov");
        var cam2 = Path.Combine(_tempDir, "Handy.mov");
        RunFfmpeg([
            "-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-i", wavPath,
            "-t", "8", "-c:v", "mpeg4", "-c:a", "pcm_s16le", cam1
        ]);
        RunFfmpeg([
            "-f", "lavfi", "-i", "color=blue:s=64x48:r=25", "-ss", "2.0", "-i", wavPath,
            "-t", "5", "-c:v", "mpeg4", "-c:a", "pcm_s16le", cam2
        ]);

        var multi = await AudioSyncEngine.CreateAndSynchronizeAsync(
            "Test-Konzert", "konzert",
            [("Fuji", [cam1]), ("Handy", [cam2])]);

        Assert.NotNull(multi.Synchronization);
        Assert.NotNull(multi.Draft);
        var handyRec = multi.Recordings.First(r => r.Name == "Handy");
        var handySync = multi.Synchronization!.Recordings[handyRec.Id][0];
        Assert.Equal("aligned", handySync.Status);
        Assert.InRange(handySync.OffsetSeconds, 1.88, 2.12);

        // Single-camera vacation project (2 sequential clips -> concatenated cleanly without cross-correlation).
        var vacation = await AudioSyncEngine.CreateAndSynchronizeAsync(
            "Sommerurlaub", "urlaub",
            [("Kamera", [cam1, cam2])]);
        Assert.NotNull(vacation.Synchronization);
        Assert.Equal(2, vacation.Synchronization!.Recordings[vacation.Recordings[0].Id].Count);
        Assert.Empty(vacation.Draft!.Warnings);
        Assert.True(vacation.Synchronization.DurationFrames >= 320); // ~13s * 25fps
    }

    private static void WriteModulatedWav(string path, int seconds, int sampleRate, int seed)
    {
        var rng = new Random(seed);
        var totalSamples = seconds * sampleRate;
        var chunkSamples = sampleRate / 25; // 40ms bursts
        var pcm = new byte[totalSamples * 2];
        for (var c = 0; c < totalSamples / chunkSamples; c++)
        {
            var amp = rng.Next(200, 26000);
            for (var i = 0; i < chunkSamples; i++)
            {
                short val = (short)rng.Next(-amp, amp);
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
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(pcm.Length);
        bw.Write(pcm);
    }

    [Fact]
    public async Task ProjectStore_And_ConcertExporter_ExportCutsAndBrightnessWithoutTouchingOriginals()
    {
        var cam1 = Path.Combine(_tempDir, "Bühne.mov");
        var cam2 = Path.Combine(_tempDir, "Seite.mov");
        foreach (var target in new[] { cam1, cam2 })
        {
            RunFfmpeg([
                "-f", "lavfi", "-i", "color=c=#646464:s=64x48:r=25",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                "-t", "6", "-c:v", "mpeg4", "-c:a", "pcm_s16le", target
            ]);
        }
        var hash1 = SHA256.HashData(await File.ReadAllBytesAsync(cam1));
        var hash2 = SHA256.HashData(await File.ReadAllBytesAsync(cam2));

        var projectsDir = Path.Combine(_tempDir, "Projekte");
        var store = new ProjectStore(projectsDir);
        var project = SampleProject(cam1, cam2);
        var rec1 = project.Recordings[0].Id;
        var rec2 = project.Recordings[1].Id;

        ConcertDraftEngine.ApplyCut(project, 100, 150, "applause"); // Keep 0..100 (4s: 0..2s cam1, 2..4s cam2)
        ConcertDraftEngine.SetBrightness(project, new Dictionary<string, int> { [rec1] = 50, [rec2] = -50 });
        store.SaveAtomic(project);

        var reopened = store.Read(project.Id);
        Assert.Equal(50, reopened.Draft!.Brightness[rec1]);
        Assert.Equal(-50, reopened.Draft.Brightness[rec2]);

        ConcertDraftEngine.MarkPreviewChecked(reopened);
        ConcertDraftEngine.ApproveExport(reopened, incomplete: false);
        var info = await ConcertExporter.ExportMp4Async(reopened, projectsDir, width: 320, height: 180);
        Assert.True(File.Exists(info.Path));
        Assert.Equal("complete", info.Mode);

        // Verify frame count == 100 and brightness applied (cam1 ~150, cam2 ~50).
        var brightRgb = SampleCenterRgb(info.Path, 0.5);
        var darkRgb = SampleCenterRgb(info.Path, 2.5);
        Assert.All(brightRgb, ch => Assert.InRange(ch, 135, 165));
        Assert.All(darkRgb, ch => Assert.InRange(ch, 35, 65));

        // Originals completely untouched.
        Assert.Equal(hash1, SHA256.HashData(await File.ReadAllBytesAsync(cam1)));
        Assert.Equal(hash2, SHA256.HashData(await File.ReadAllBytesAsync(cam2)));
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

    private static byte[] SampleCenterRgb(string mediaPath, double seconds)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-v", "error", "-ss", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", mediaPath, "-vf", "crop=16:16:(iw-16)/2:(ih-16)/2,scale=1:1", "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "-" })
            psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        using var ms = new MemoryStream();
        proc.StandardOutput.BaseStream.CopyTo(ms);
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
        return ms.ToArray();
    }

    private sealed class FakeOllamaClient(Func<string, string, IReadOnlyList<byte[]>?, string> responder) : IOllamaClient
    {
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["qwen2.5vl:7b"]);

        public Task<string> ChatJsonAsync(string model, string systemPrompt, string userPrompt, IReadOnlyList<byte[]>? jpegImages = null, CancellationToken ct = default) =>
            Task.FromResult(responder(systemPrompt, userPrompt, jpegImages));

        public Task PullModelAsync(string model, IProgress<OllamaPullProgress>? progress = null, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    [Fact]
    public async Task OllamaClient_PullModelAsync_ParsesStreamingProgressAndRecommendedModelsAreVisionCapable()
    {
        Assert.NotEmpty(OllamaSetupService.RecommendedModels);
        Assert.All(OllamaSetupService.RecommendedModels, m =>
        {
            Assert.True(OllamaClient.IsLikelyVisionModel(m.ModelId), $"Not recognized as vision model: {m.ModelId}");
            Assert.False(string.IsNullOrWhiteSpace(m.Description));
        });

        var ndjson =
            "{\"status\":\"pulling manifest\"}\n" +
            "{\"status\":\"pulling layer\",\"completed\":1073741824,\"total\":2147483648}\n" +
            "{\"status\":\"success\"}\n";
        using var handler = new StubHttpHandler(req =>
        {
            Assert.Equal("/api/pull", req.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(ndjson, System.Text.Encoding.UTF8, "application/x-ndjson"),
            };
        });

        var client = new OllamaClient("http://127.0.0.1:11434", handler);
        var updates = new List<OllamaPullProgress>();
        await client.PullModelAsync("qwen2.5vl:7b", new SynchronousProgress<OllamaPullProgress>(updates.Add));

        Assert.Equal(3, updates.Count);
        Assert.Equal(50.0, updates[1].Percent, precision: 1);
        Assert.Contains("50 %", updates[1].FormatText());
        Assert.Contains("GB", updates[1].FormatText());
        Assert.Equal(100.0, updates[2].Percent);
    }

    [Fact]
    public async Task OllamaClient_PullModelAsync_NeverPerformsSynchronousStreamReads()
    {
        var chunks = new[]
        {
            "{\"status\":\"pulling manifest\"}\n",
            "{\"status\":\"pulling layer\",\"completed\":1073741824,\"total\":2147483648}\n",
            "{\"status\":\"success\"}\n",
        };
        using var stream = new AsyncOnlyStream(chunks, stallAtEnd: false);
        using var handler = new StubHttpHandler(req =>
        {
            Assert.Equal("/api/pull", req.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new AsyncOnlyStreamContent(stream),
            };
        });

        var client = new OllamaClient("http://127.0.0.1:11434", handler);
        var updates = new List<OllamaPullProgress>();
        await client.PullModelAsync("qwen2.5vl:7b", new SynchronousProgress<OllamaPullProgress>(updates.Add));

        Assert.Equal(3, updates.Count);
        Assert.Equal(50.0, updates[1].Percent, precision: 1);
        Assert.Equal(100.0, updates[2].Percent);
    }

    [Fact]
    public async Task OllamaClient_PullModelAsync_CancelsPromptlyWhileWaitingForNextChunk()
    {
        using var stream = new AsyncOnlyStream(["{\"status\":\"pulling manifest\"}\n"], stallAtEnd: true);
        using var handler = new StubHttpHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new AsyncOnlyStreamContent(stream),
        });

        var client = new OllamaClient("http://127.0.0.1:11434", handler);
        using var cts = new CancellationTokenSource();
        var progress = new SynchronousProgress<OllamaPullProgress>(_ => cts.CancelAfter(50));

        var pullTask = client.PullModelAsync("qwen2.5vl:7b", progress, cts.Token);
        var completed = await Task.WhenAny(pullTask, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.Same(pullTask, completed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pullTask);
    }

    private sealed class AsyncOnlyStream(IEnumerable<string> chunks, bool stallAtEnd) : Stream
    {
        private readonly Queue<byte[]> _chunks = new(chunks.Select(System.Text.Encoding.UTF8.GetBytes));

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("Synchronous Read blocks caller thread");
        public override int Read(Span<byte> buffer) =>
            throw new InvalidOperationException("Synchronous Read blocks caller thread");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_chunks.Count > 0)
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                var next = _chunks.Dequeue();
                var copyLen = Math.Min(next.Length, buffer.Length);
                next.AsMemory(0, copyLen).CopyTo(buffer);
                if (copyLen < next.Length)
                {
                    var remaining = next[copyLen..];
                    var reordered = new Queue<byte[]>();
                    reordered.Enqueue(remaining);
                    while (_chunks.Count > 0) reordered.Enqueue(_chunks.Dequeue());
                    while (reordered.Count > 0) _chunks.Enqueue(reordered.Dequeue());
                }
                return copyLen;
            }

            if (stallAtEnd)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class AsyncOnlyStreamContent(Stream stream) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult(stream);
        protected override Stream CreateContentReadStream(CancellationToken cancellationToken) => stream;
        protected override Task SerializeToStreamAsync(Stream target, System.Net.TransportContext? context) =>
            stream.CopyToAsync(target);
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    [Fact]
    public void SceneDetector_DetectsAudioTransitions_VisualCuts_ClipBoundaries_AndBestFrame()
    {
        var project = SampleProject(TestSources.Placeholder("Core-Clip1.mov"), TestSources.Placeholder("Core-Clip2.mov"));
        var rec1 = project.Recordings[0].Id;
        const int totalFrames = 500; // 20s
        project.Synchronization!.EndFrame = totalFrames;
        project.Synchronization.DurationFrames = totalFrames;
        // Two sequential source clips on master: [0..250) and [250..500) -> exact clip boundary at frame 250!
        project.Synchronization.Recordings[rec1] =
        [
            new SyncSourceReport
            {
                SourceIndex = 0, Path = TestSources.Placeholder("Core-Clip1.mov"), Status = "reference", Duration = 10, OffsetSeconds = 0, Rate = 1,
                Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 250 },
                Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 250 },
            },
            new SyncSourceReport
            {
                SourceIndex = 1, Path = TestSources.Placeholder("Core-Clip2.mov"), Status = "reference", Duration = 10, OffsetSeconds = 10, Rate = 1,
                Video = new TrackCoverage { StreamIndex = 0, StartFrame = 250, EndFrame = 500 },
                Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 250, EndFrame = 500 },
            },
        ];

        // Audio: [0..150) speech (poem), [150..350) music (piano), [350..500) applause!
        var bins = Enumerable.Range(0, 100).Select(i =>
        {
            var f0 = i * 5;
            if (f0 < 150) return new AudioBin(f0, f0 + 5, Energy: 0.35, Onset: 0.08, SpeechActivity: 0.65);
            if (f0 < 350) return new AudioBin(f0, f0 + 5, Energy: 0.70, Onset: 0.35, SpeechActivity: 0.10);
            return new AudioBin(f0, f0 + 5, Energy: 0.85, Onset: 0.05, SpeechActivity: 0.05);
        }).ToList();

        // Visual: sharp visual scene cut at frame 425 (SceneDelta = 0.75, > 2.5s after applause), plus sharpest frame in [0..150) at frame 100!
        var samples = Enumerable.Range(0, 20).Select(sec =>
        {
            var f = sec * 25;
            var delta = f == 425 ? 0.75 : 0.05;
            var score = f == 100 ? 0.98 : 0.45;
            return new VideoSample(f, score, score, score, score, delta);
        }).ToList();

        var analysis = new MediaSignalAnalysis(
            "sync", 25, 0, totalFrames, bins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { [rec1] = samples });

        var scenes = SceneDetector.DetectScenes(project, analysis);
        Assert.True(scenes.Count >= 5, $"Expected at least 5 scenes, got {scenes.Count}");
        Assert.Contains(scenes, s => s.StartFrame == 250 && s.BoundaryReason == "Clip-Grenze");
        Assert.Contains(scenes, s => Math.Abs(s.StartFrame - 150) <= 25 && s.BoundaryReason.Contains("Audio-Wechsel"));
        Assert.Contains(scenes, s => s.StartFrame == 425 && s.BoundaryReason == "Visueller Szenenwechsel");
        Assert.Equal("speech", scenes[0].AudioType);

        // Best frame in [0..150) must pick frame 100 (score 0.98) instead of midpoint 75!
        Assert.Equal(100, SceneDetector.PickBestFrame(analysis, rec1, 0, 150));

        // Verify ComputeSceneDelta distinguishes identical vs contrasting grayscale frames.
        var dark = new byte[128 * 72];
        var bright = Enumerable.Repeat((byte)220, 128 * 72).ToArray();
        Assert.Equal(0.0, MediaSignalAnalyzer.ComputeSceneDelta(dark, dark), precision: 3);
        Assert.True(MediaSignalAnalyzer.ComputeSceneDelta(dark, bright) > 0.8);
    }

    private async Task<(ProjectDocument Project, MediaSignalAnalysis Signal)> PrepareAiProjectAsync(
        int seconds = 12, string audio = "sine=frequency=440:sample_rate=48000")
    {
        var camSide = Path.Combine(_tempDir, "Fuji_Seite.mov");
        var camFront = Path.Combine(_tempDir, "Handy_Vorne.mov");
        RunFfmpeg([
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25",
            "-f", "lavfi", "-i", audio,
            "-t", seconds.ToString(CultureInfo.InvariantCulture), "-c:v", "libx264", "-c:a", "pcm_s16le", camSide
        ]);
        RunFfmpeg([
            "-f", "lavfi", "-i", "smptebars=size=160x90:rate=25",
            "-f", "lavfi", "-i", audio,
            "-t", seconds.ToString(CultureInfo.InvariantCulture), "-c:v", "libx264", "-c:a", "pcm_s16le", camFront
        ]);

        var project = SampleProject(camSide, camFront);
        project.Recordings[0].Name = "Fuji";
        project.Recordings[1].Name = "Handy";
        project.Synchronization!.EndFrame = seconds * 25;
        project.Synchronization.DurationFrames = seconds * 25;
        foreach (var list in project.Synchronization.Recordings.Values)
        {
            list[0].Duration = seconds;
            list[0].Video!.EndFrame = seconds * 25;
            list[0].Audio!.EndFrame = seconds * 25;
        }
        project.Synchronization.MasterAudio.Segments[0].EndFrame = seconds * 25;
        project.Draft!.Sections = [new SectionSpan { StartFrame = 0, EndFrame = seconds * 25, Kind = "protected" }];
        project.Draft.Video = ConcertDraftEngine.PlanVideo(project, project.Draft.Direction);
        project.Draft.Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization);
        ResealAfterSyncChange(project);

        var signal = await MediaSignalAnalyzer.AnalyzeAsync(project);
        return (project, signal);
    }

    [Fact]
    public async Task AiSceneCatalog_And_AiDirector_FollowPrompt_ProtectMusic_AndCacheCleanly()
    {
        var (project, signal) = await PrepareAiProjectAsync();

        var visionFake = new FakeOllamaClient((_, prompt, images) =>
        {
            Assert.NotNull(images);
            Assert.NotEmpty(images!);
            if (prompt.Contains("Fuji") && prompt.Contains("Standbilder derselben Kamera"))
                return "{\"role\":\"side\",\"description\":\"Seitliche Ansicht auf Klavier und Hände\"}";
            if (prompt.Contains("Handy") && prompt.Contains("Standbilder derselben Kamera"))
                return "{\"role\":\"front\",\"description\":\"Frontalansicht von vorne auf Gesicht und Mikrofon\"}";
            return "{\"activity\":\"Gedicht am Mikrofon\",\"best_camera\":\"V2\",\"avoid_cameras\":[],\"highlight\":0.9,\"notes\":\"V2 zeigt Gesicht\"}";
        });

        var catalog = await AiSceneCatalogBuilder.BuildAsync(project, signal, visionFake, "qwen2.5vl:7b");
        Assert.Equal(2, catalog.Cameras.Count);
        Assert.Equal("side", catalog.Cameras[0].Role);
        Assert.Equal("front", catalog.Cameras[1].Role);
        Assert.NotEmpty(catalog.Scenes);

        AiSceneCatalogBuilder.SaveCached(_tempDir, project.Id, catalog);
        var loaded = AiSceneCatalogBuilder.TryLoadCached(_tempDir, project);
        Assert.NotNull(loaded);
        Assert.Equal(catalog.Scenes.Count, loaded!.Scenes.Count);

        ConcertDraftEngine.LabelSection(project, 0, 150, "music");
        var directorFake = new FakeOllamaClient((_, prompt, _) =>
        {
            Assert.Contains("Gedicht", prompt);
            Assert.Contains("Seitliche Ansicht auf Klavier", prompt);
            return "{\"decisions\":[{\"id\":0,\"keep\":false,\"camera\":\"V2\",\"reason\":\"Gedicht von vorne\"},{\"id\":1,\"keep\":true,\"camera\":\"V99\",\"reason\":\"Fallback-Test\"}]}";
        });

        var aiResult = await AiDirectorEngine.ApplyAsync(
            project,
            EditPreset.ById("vacation-highlights"),
            signal,
            loaded,
            "Wenn ein Gedicht erzählt wird von vorne zeigen, beim Klavier von der Seite.",
            directorFake,
            "qwen2.5vl:7b",
            targetDurationSeconds: 10.0);

        Assert.NotEmpty(project.Draft!.Video);
        Assert.Equal(0, project.Draft.Video[0].StartFrame);
        Assert.Equal(project.Recordings[1].Id, project.Draft.Video[0].Recording);
        Assert.Equal("Gedicht von vorne", aiResult.ReasonsByStartFrame[0]);
        Assert.DoesNotContain(project.Draft.Cuts, c => c.StartFrame < 150 && 0 < c.EndFrame);
    }

    [Fact]
    public async Task AiDirector_ModelWithoutUsableAnswer_ReportsClearErrorInsteadOfJsonParserMessage()
    {
        var (project, signal) = await PrepareAiProjectAsync();
        var videoBefore = project.Draft!.Video.ToList();
        var emptyFake = new FakeOllamaClient((_, _, _) => "");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => AiDirectorEngine.ApplyAsync(
            project, EditPreset.ById("concert-dynamic"), signal, null, "", emptyFake, "qwen3-vl:8b"));

        Assert.Contains("qwen3-vl:8b", ex.Message);
        Assert.Contains("keine verwertbare Antwort", ex.Message);
        Assert.Equal(videoBefore.Count, project.Draft.Video.Count);
    }

    [Fact]
    public async Task AiDirector_AcceptsJsonWrappedInProseOrCodeFence()
    {
        var (project, signal) = await PrepareAiProjectAsync();
        var fenced = new FakeOllamaClient((_, _, _) =>
            "Hier ist der Plan:\n```json\n{\"decisions\":[{\"id\":0,\"keep\":true,\"camera\":\"V2\",\"reason\":\"Gesicht von vorne\"}]}\n```");

        var result = await AiDirectorEngine.ApplyAsync(
            project, EditPreset.ById("concert-dynamic"), signal, null, "", fenced, "qwen3-vl:8b");

        Assert.Equal("Gesicht von vorne", result.ReasonsByStartFrame[0]);
    }

    [Fact]
    public async Task OllamaClient_DisablesThinking_AndFallsBackToJsonInThinkingWhenContentIsEmpty()
    {
        string? sentBody = null;
        var handler = new StubHttpHandler(request =>
        {
            sentBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"thinking\":\"Ich überlege ... {\\\"decisions\\\":[]}\"}}"),
            };
        });
        var client = new OllamaClient("http://ollama.test", handler);

        var json = await client.ChatJsonAsync("qwen3-vl:8b", "sys", "user");

        Assert.Contains("\"think\":false", sentBody);
        Assert.Equal("{\"decisions\":[]}", json);
    }

    private const string PoemBetweenSongs =
        "aevalsrc='if(between(t,10,20),0.07*(sin(2*PI*500*t)+sin(2*PI*1500*t))/2*gt(sin(2*PI*4*t),0.3)*lt(mod(t,2.5),1.8)," +
        "0.25*(sin(2*PI*262*t)+sin(2*PI*330*t)+sin(2*PI*392*t))/3)':s=48000";

    [Fact]
    public async Task SceneDetector_RecognizesQuietPoemBetweenSongsAsSpeech()
    {
        // Song 0–10 s, a poem read 11 dB quieter with syllables and pauses 10–20 s, song 20–30 s.
        var (project, signal) = await PrepareAiProjectAsync(30, PoemBetweenSongs);

        var scenes = SceneDetector.DetectScenes(project, signal);

        var poem = Assert.Single(scenes, s => s.AudioType == "speech");
        Assert.InRange(poem.StartFrame / 25.0, 9.0, 11.0);
        Assert.InRange(poem.EndFrame / 25.0, 19.0, 21.0);
        Assert.All(scenes.Where(s => s.EndFrame <= 9 * 25 || s.StartFrame >= 21 * 25), s => Assert.Equal("music", s.AudioType));
    }

    /// <summary>
    /// Measured face visibility per camera and moment: camera 1 sees the speaker's face in the first half of the
    /// poem, camera 2 in the second half (a moving camera, or the speaker turning). Camera 1 has the better image.
    /// </summary>
    private static MediaSignalAnalysis WithFaceTurningDuringPoem(ProjectDocument project, MediaSignalAnalysis signal)
    {
        var (rec1, rec2) = (project.Recordings[0].Id, project.Recordings[1].Id);
        IReadOnlyList<VideoSample> Faces(string rec) => signal.VideoByRecording[rec].Select(v =>
        {
            var sec = v.Frame / 25.0;
            var face = sec is < 10 or >= 20 ? 0.0 : (rec == rec1) == (sec < 15) ? 0.9 : 0.0;
            return v with { Sharpness = rec == rec1 ? 0.9 : 0.5, Stability = 0.9, Exposure = 0.9, Score = rec == rec1 ? 0.9 : 0.6, FaceScore = face };
        }).ToList();
        return signal with
        {
            VideoByRecording = new Dictionary<string, IReadOnlyList<VideoSample>> { [rec1] = Faces(rec1), [rec2] = Faces(rec2) },
        };
    }

    private static double AverageFace(MediaSignalAnalysis signal, string rec, int start, int end)
    {
        var inRange = signal.VideoByRecording[rec].Where(v => v.Frame >= start && v.Frame < end).ToList();
        return inRange.Count == 0 ? 0 : inRange.Average(v => v.FaceScore);
    }

    private static void AssertPoemFollowsTheFace(ProjectDocument project, MediaSignalAnalysis signal)
    {
        // The part of each shot that lies in the poem (10–20 s), ignoring slivers under one second.
        var poemShots = project.Draft!.Video
            .Where(v => v.Recording is not null)
            .Select(v => (v.Recording, Start: Math.Max(v.StartFrame, 10 * 25), End: Math.Min(v.EndFrame, 20 * 25)))
            .Where(p => p.End - p.Start >= 25)
            .ToList();
        Assert.NotEmpty(poemShots);
        foreach (var shot in poemShots)
        {
            var other = project.Recordings.Select(r => r.Id).Single(id => id != shot.Recording);
            Assert.True(
                AverageFace(signal, shot.Recording!, shot.Start, shot.End) >= AverageFace(signal, other, shot.Start, shot.End),
                $"Schnitt {shot.Start / 25.0:0.0}-{shot.End / 25.0:0.0} s zeigt die Kamera ohne Gesicht.");
        }
        Assert.True(poemShots.Any(v => v.Recording == project.Recordings[1].Id), // the face moved to camera 2
            "Schnitte im Gedicht: " + string.Join(", ", poemShots.Select(v => $"{v.Start / 25.0:0.0}-{v.End / 25.0:0.0} {(v.Recording == project.Recordings[0].Id ? "K1" : "K2")}")));
    }

    [Fact]
    public async Task SmartCut_PoemFollowsTheVisibleFace()
    {
        var (project, raw) = await PrepareAiProjectAsync(30, PoemBetweenSongs);
        var signal = WithFaceTurningDuringPoem(project, raw);

        SmartCutEngine.Apply(project, EditPreset.ById("concert-dynamic"), signal, null);

        AssertPoemFollowsTheFace(project, signal);
    }

    [Fact]
    public async Task AiDirector_PoemFollowsTheVisibleFace_EvenIfTheModelPrefersTheOtherCamera()
    {
        var (project, raw) = await PrepareAiProjectAsync(30, PoemBetweenSongs);
        var signal = WithFaceTurningDuringPoem(project, raw);
        var prompts = new List<string>();
        var director = new FakeOllamaClient((system, prompt, _) =>
        {
            prompts.Add(prompt);
            Assert.Contains("Gesicht", system);
            var ids = System.Text.RegularExpressions.Regex.Matches(prompt, @"id=(\d+)").Select(m => m.Groups[1].Value);
            return "{\"decisions\":[" + string.Join(",", ids.Select(id => $"{{\"id\":{id},\"keep\":true,\"camera\":\"V1\",\"reason\":\"Modell\"}}")) + "]}";
        });

        await AiDirectorEngine.ApplyAsync(project, EditPreset.ById("concert-dynamic"), signal, null, "", director, "text:1b");

        Assert.Matches(@"face=0\.[1-9]", string.Join("\n", prompts)); // the model sees the measured face values
        AssertPoemFollowsTheFace(project, signal);
    }

    [Fact]
    public void SceneCatalog_FromBeforeSpeechDetection_IsNotReused()
    {
        var project = SampleProject(TestSources.Placeholder("Alt-1.mov"), TestSources.Placeholder("Alt-2.mov"));
        var old = new AiSceneCatalog { SyncDigest = project.Draft!.SyncDigest, Model = "alt" };
        AiSceneCatalogBuilder.SaveCached(_tempDir, project.Id, old);
        var json = File.ReadAllText(AiSceneCatalogBuilder.CatalogPath(_tempDir, project.Id));
        File.WriteAllText(AiSceneCatalogBuilder.CatalogPath(_tempDir, project.Id),
            System.Text.RegularExpressions.Regex.Replace(json, "\"format_version\":\\s*\\d+,?", ""));

        Assert.Null(AiSceneCatalogBuilder.TryLoadCached(_tempDir, project));
    }

}
