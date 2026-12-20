using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>Ticket 32: free sound tracks (music, commentary) over the master sound.</summary>
public sealed class AudioTrackTests : IDisposable
{
    private const string Rec1 = "11111111111111111111111111111111";
    private readonly string _tempDir;

    public AudioTrackTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-audiotrack-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static AudioTrack Track(int startFrame, double seconds, string name = "Musik") => new()
    {
        Name = name, Path = TestSources.Placeholder($"{name}.wav"), StreamIndex = 0, DurationSeconds = seconds, StartFrame = startFrame,
    };

    [Fact]
    public void Place_StaysWithItsMoment_AndRunsThroughCuts()
    {
        var project = Project();
        ConcertDraftEngine.ApplyCut(project, 25, 50, "applause");
        ConcertDraftEngine.SetAudioTracks(project, [Track(75, 1.0), Track(30, 2.0, "Kommentar")]);

        var placed = AudioTrackPlanner.Place(project.Draft!, 25);

        // Frame 75 lands at 2 s of the film (one second was cut before it); a start inside the cut begins where the film goes on.
        Assert.Equal(2.0, placed[0].Start, 6);
        Assert.Equal(3.0, placed[0].End, 6);
        Assert.Null(placed[0].FadeStart);
        Assert.Equal(1.0, placed[1].Start, 6);
        Assert.Equal(3.0, placed[1].End, 6);
    }

    [Fact]
    public void Place_FadesOutAtTheFilmEnd_AndCountsAStandAloneTitleCard()
    {
        var project = Project();
        var card = new TitleCard { Text = "Konzert", DurationMs = 2000, FadeMs = 0, Audio = TitleCard.AudioSilence };
        ConcertDraftEngine.SetCards(project, card, null);
        ConcertDraftEngine.SetAudioTracks(project, [Track(100, 60.0)]);

        var p = Assert.Single(AudioTrackPlanner.Place(project.Draft!, 25));

        // 2 s card, then frame 100 at 4 s of the film: 6 s; the film ends at 2 + 6 = 8 s and the track fades over its last 2 s.
        Assert.Equal(6.0, p.Start, 6);
        Assert.Equal(8.0, p.End, 6);
        Assert.Equal(6.0, p.FadeStart!.Value, 6);
        Assert.Equal((100, 150), AudioTrackPlanner.ConcertSpan(project.Draft!, p, 25));
    }

    [Fact]
    public void Place_LeavesOutMutedTracks()
    {
        var project = Project();
        var muted = Track(0, 2.0);
        muted.Muted = true;
        ConcertDraftEngine.SetAudioTracks(project, [muted]);

        Assert.Empty(AudioTrackPlanner.Place(project.Draft!, 25));
    }

    [Fact]
    public void SetAudioTracks_AllowsTwo_WithdrawsTheApproval_AndUndoRestores()
    {
        var project = Project();
        var before = ConcertDraftEngine.CaptureSnapshot(project.Draft!);
        var digest = project.Draft!.Digest;
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ConcertDraftEngine.SetAudioTracks(project, [Track(0, 1), Track(0, 1, "B"), Track(0, 1, "C")]));
        Assert.Contains("Höchstens 2", ex.Message);
        Assert.Null(project.Draft.AudioTracks);
        Assert.NotNull(project.ExportApproval); // a rejected change changes nothing

        ConcertDraftEngine.SetAudioTracks(project, [Track(0, 1), Track(10, 1, "B")]);
        Assert.Null(project.ExportApproval);
        Assert.NotEqual(digest, project.Draft.Digest);

        ConcertDraftEngine.RestoreSnapshot(project, before);
        Assert.Null(project.Draft.AudioTracks);
        Assert.Equal(digest, project.Draft.Digest); // drafts without tracks keep the digest they had before ticket 32
    }

    [Fact]
    public void OlderProjectsWithoutTracks_RoundTripUnchanged()
    {
        var project = Project();
        var json = JsonSerializer.Serialize(project);

        Assert.DoesNotContain("audio_tracks", json);
        var reread = JsonSerializer.Deserialize<ProjectDocument>(json)!;
        Assert.Equal(project.Draft!.Digest, ConcertDraftEngine.ComputeDraftDigest(reread.Draft!));
    }

    [Fact]
    public void Resync_KeepsTracks_AndMovesAStartBeforeTheConcertToItsStart()
    {
        var project = Project();
        ConcertDraftEngine.SetAudioTracks(project, [Track(10, 2.0), Track(140, 2.0, "Spät")]);
        var report = JsonSerializer.Deserialize<SyncReport>(JsonSerializer.Serialize(project.Synchronization))!;
        report.StartFrame = 20;
        report.EndFrame = 130;

        var (draft, discarded) = ConcertDraftEngine.CarryOver(project, report, project.Draft);

        var kept = Assert.Single(draft.AudioTracks!);
        Assert.Equal(20, kept.StartFrame);
        Assert.Contains(discarded, d => d.Contains("Spät"));
    }

    [Fact]
    public void MixGraph_KeepsTheOriginalVolume()
    {
        var project = Project();
        ConcertDraftEngine.SetAudioTracks(project, [Track(50, 60.0)]);

        var graph = AudioTrackPlanner.MixGraph(AudioTrackPlanner.Place(project.Draft!, 25));

        Assert.Contains("adelay=delays=2000:all=1", graph);
        Assert.Contains("afade=t=out:st=3.000:d=3.000", graph);
        Assert.EndsWith("[0:a][t0]amix=inputs=2:duration=first:normalize=0[out]", graph);
    }

    [Fact]
    public async Task Export_MixesTheTrackAtItsPlace_WithoutChangingItsVolume()
    {
        var cam = Path.Combine(_tempDir, "Bühne.mov");
        RunFfmpeg(["-f", "lavfi", "-i", "color=c=#646464:s=64x48:r=25", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
            "-t", "6", "-c:v", "mpeg4", "-c:a", "pcm_s16le", cam]);
        var music = Path.Combine(_tempDir, "Musik.wav");
        RunFfmpeg(["-f", "lavfi", "-i", "sine=frequency=1000:sample_rate=48000", "-ac", "2", "-t", "2", "-c:a", "pcm_s16le", music]);
        var project = Project(cam);
        var track = await AudioTrackPlanner.FromFileAsync(music, startFrame: 50);
        ConcertDraftEngine.SetAudioTracks(project, [track]);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);

        var info = await ConcertExporter.ExportMp4Async(project, _tempDir, ExportSettings.Legacy(320, 180), null, null, default);

        Assert.True(MaxVolume(info.Path, 0.0, 1.8) < -60, "vor der Spur ist es still");
        var original = MaxVolume(music, 0.2, 1.6);
        var during = MaxVolume(info.Path, 2.2, 1.6);
        Assert.InRange(during, original - 1.5, original + 1.5); // as loud as in the file (AAC moves peaks a little), not halved by the mix
        Assert.True(MaxVolume(info.Path, 4.3, 1.5) < -60, "nach der Spur ist es still");
    }

    private double MaxVolume(string path, double from, double seconds)
    {
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-hide_banner", "-ss", from.ToString(CultureInfo.InvariantCulture), "-t", seconds.ToString(CultureInfo.InvariantCulture),
                     "-i", path, "-vn", "-af", "volumedetect", "-f", "null", "-" })
            psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        var m = Regex.Match(err, @"max_volume: (-?[\d.]+|-inf) dB");
        Assert.True(m.Success, err);
        return m.Groups[1].Value == "-inf" ? double.NegativeInfinity : double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static ProjectDocument Project(string? cam = null)
    {
        cam ??= TestSources.Placeholder("Tonspur-Bühne.mov");
        var doc = new ProjectDocument
        {
            Id = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee",
            Name = "Tonspur-Test",
            Master = Rec1,
            Revision = 1,
            Recordings = [new RecordingEntry { Id = Rec1, Name = "Bühne", Sources = [cam] }],
            Synchronization = new SyncReport
            {
                Fps = 25, StartFrame = 0, EndFrame = 150, DurationFrames = 150, Master = Rec1, MasterTimelineComplete = true,
                Recordings = new Dictionary<string, List<SyncSourceReport>>
                {
                    [Rec1] =
                    [
                        new SyncSourceReport
                        {
                            SourceIndex = 0, Path = cam, Status = "reference", Duration = 6.0, OffsetSeconds = 0.0, Rate = 1.0,
                            Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 150 },
                            Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = 150 },
                        },
                    ],
                },
                MasterAudio = new MasterAudioReport
                {
                    Segments = [new MasterAudioSegment { StartFrame = 0, EndFrame = 150, Recording = Rec1, SourceIndex = 0, StreamIndex = 1, Kind = "reference" }],
                },
            },
        };
        TestSources.StampIdentities(doc.Synchronization);
        var direction = new DirectionSpec { ShotFrames = 50, Preferred = [Rec1] };
        doc.Draft = new DraftDocument
        {
            SyncDigest = ConcertDraftEngine.ComputeSyncDigest(doc.Synchronization),
            Direction = direction,
            Sections = [new SectionSpan { StartFrame = 0, EndFrame = 150, Kind = "applause" }],
            Video = ConcertDraftEngine.PlanVideo(doc, direction),
        };
        ConcertDraftEngine.SetBrightness(doc, []);
        return doc;
    }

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
