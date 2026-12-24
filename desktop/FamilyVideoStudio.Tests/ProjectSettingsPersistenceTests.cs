using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class ProjectSettingsPersistenceTests : IDisposable
{
    private readonly string _tempDir;

    public ProjectSettingsPersistenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-proj-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ProjectDocument_EditSettings_RoundTripsWithoutChangingDraftDigestOrApproval()
    {
        var store = new ProjectStore(_tempDir);
        var clipPath = TestSources.Placeholder("SettingsTest.mp4");
        const string recId = "cam_1";
        var project = new ProjectDocument
        {
            Id = "aaaabbbbccccddddeeeeffff00001111",
            Name = "Einstellungen Test",
            Profile = "urlaub",
            Master = recId,
            Recordings = [new RecordingEntry { Id = recId, Name = "Handy", Sources = [clipPath] }],
            Synchronization = new SyncReport
            {
                Master = recId,
                Fps = 25,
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
                            SourceIndex = 0,
                            Path = clipPath,
                            Identity = SourceIdentity.TryRead(clipPath),
                            Status = "reference",
                            Duration = 10.0,
                            OffsetSeconds = 0,
                            Rate = 1,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 250 },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 250 },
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
                            EndFrame = 250,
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
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 250, Kind = "protected" }],
            Cuts = [],
            Video = ConcertDraftEngine.PlanVideo(project, dir),
            Audio = ConcertDraftEngine.BuildMasterAudio(project.Synchronization),
        };
        project.Draft.Digest = ConcertDraftEngine.ComputeDraftDigest(project.Draft);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var approvedDigest = project.Draft.Digest;
        Assert.True(ConcertDraftEngine.IsExportApproved(project));

        project.EditSettings = new ProjectEditSettings
        {
            PresetId = "hike-mountains",
            TargetMinutes = "8",
            Prompt = "Berge und wir",
            CutKind = "announcement",
            SkipCuts = false,
            FollowPlayhead = false,
        };
        store.SaveAtomic(project);

        var reloaded = store.Read(project.Id);
        Assert.NotNull(reloaded.EditSettings);
        Assert.Equal("hike-mountains", reloaded.EditSettings!.PresetId);
        Assert.Equal("8", reloaded.EditSettings.TargetMinutes);
        Assert.Equal("Berge und wir", reloaded.EditSettings.Prompt);
        Assert.Equal("announcement", reloaded.EditSettings.CutKind);
        Assert.False(reloaded.EditSettings.SkipCuts);
        Assert.False(reloaded.EditSettings.FollowPlayhead);
        Assert.Equal(approvedDigest, reloaded.Draft!.Digest);
        Assert.True(ConcertDraftEngine.IsExportApproved(reloaded));
    }

    [Fact]
    public void AppSettingsStore_PersistsLastProjectId()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var store = new AppSettingsStore(path);
        var settings = store.Load();
        settings.LastProjectId = "aaaabbbbccccddddeeeeffff00001111";
        store.Save(settings);

        var reloaded = store.Load();
        Assert.Equal("aaaabbbbccccddddeeeeffff00001111", reloaded.LastProjectId);
    }
}
