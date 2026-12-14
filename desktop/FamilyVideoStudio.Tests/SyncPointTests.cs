using System.Diagnostics;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class SyncPointTests : IDisposable
{
    private readonly string _tempDir;

    public SyncPointTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-sync-test-{Guid.NewGuid():N}");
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
    public async Task ManualSyncPoint_OnePointSetsOffset_TwoPointsAlsoSetDrift()
    {
        var (project, _, side, sidePath) = await TwoCameraProjectAsync();

        AudioSyncEngine.SetSyncPoint(project, side.Id, sidePath, sourceSeconds: 1.0, projectSeconds: 3.0);
        await AudioSyncEngine.SynchronizeProjectAsync(project);

        var one = project.Synchronization!.Recordings[side.Id][0];
        Assert.Equal("manual", one.Status);
        Assert.Equal(2.0, one.OffsetSeconds, 6);
        Assert.Equal(1.0, one.Rate, 9);
        Assert.Equal(50, one.Video!.StartFrame);
        Assert.Equal(175, one.Video.EndFrame); // 2 s + 5 s = 7 s

        AudioSyncEngine.SetSyncPoint(project, side.Id, sidePath, sourceSeconds: 4.0, projectSeconds: 6.06);
        await AudioSyncEngine.SynchronizeProjectAsync(project);

        var two = project.Synchronization!.Recordings[side.Id][0];
        Assert.Equal("manual", two.Status);
        Assert.Equal(1.02, two.Rate, 6);           // (6.06 - 3.0) / (4.0 - 1.0)
        Assert.Equal(1.98, two.OffsetSeconds, 6);  // 3.0 - 1.02 * 1.0
        Assert.Equal(2, two.Anchors!.Count);
        Assert.Equal(177, two.Video!.EndFrame);    // 1.98 s + 5 s * 1.02 = 7.08 s
    }

    [Fact]
    public async Task MasterAudioGap_OffersReplacement_WhichOnlyCountsAfterConfirmation()
    {
        var (project, side, _) = await GapProjectAsync();
        var report = project.Synchronization!;

        var gap = Assert.Single(report.MasterAudio.Gaps);
        Assert.Equal((150, 250), (gap.StartFrame, gap.EndFrame));
        Assert.Null(gap.ApprovedCandidate);
        var candidate = Assert.Single(gap.Candidates);
        Assert.Equal(side.Id, candidate.Recording);
        Assert.Equal("replacement", candidate.Kind);
        Assert.Equal((150, 250), (candidate.StartFrame, candidate.EndFrame));

        // Without confirmation the master audio keeps the hole and warns about it.
        Assert.Contains(project.Draft!.Audio, a => a.Recording is null && a.StartFrame == 150 && a.EndFrame == 250);
        Assert.Contains(project.Draft.Warnings, w => w.Kind == "audio");

        Assert.Throws<InvalidOperationException>(() => AudioSyncEngine.ConfirmReplacement(project, "unbekannt", candidate.Id!));
        Assert.Throws<InvalidOperationException>(() => AudioSyncEngine.ConfirmReplacement(project, gap.Id, "unbekannt"));

        var digestBefore = project.Draft.Digest;
        project.ExportApproval = new ExportApproval { Digest = digestBefore };
        AudioSyncEngine.ConfirmReplacement(project, gap.Id, candidate.Id!);

        Assert.Equal(candidate.Id, project.Synchronization!.MasterAudio.Gaps[0].ApprovedCandidate);
        Assert.Contains(project.Synchronization.MasterAudio.Segments, s => s.Gap == gap.Id && s.Recording == side.Id);
        Assert.Contains(project.Draft.Audio, a => a.Recording == side.Id && a.StartFrame == 150 && a.EndFrame == 250);
        Assert.DoesNotContain(project.Draft.Warnings, w => w.Kind == "audio");
        Assert.NotEqual(digestBefore, project.Draft.Digest);
        Assert.Null(project.ExportApproval);
        ConcertDraftValidator.Validate(project); // the confirmed replacement is trusted master audio
    }

    [Fact]
    public async Task ConfirmedReplacement_SurvivesUnchangedResync_ButChangedSyncNeedsNewConfirmation()
    {
        var (project, side, sidePath) = await GapProjectAsync();
        var gap = project.Synchronization!.MasterAudio.Gaps[0];
        AudioSyncEngine.ConfirmReplacement(project, gap.Id, gap.Candidates[0].Id!);

        await AudioSyncEngine.SynchronizeProjectAsync(project);
        Assert.NotNull(project.Synchronization!.MasterAudio.Gaps[0].ApprovedCandidate);
        Assert.Contains(project.Draft!.Audio, a => a.Recording == side.Id);

        // Moving the side camera by 0.4 s changes the replacement's timing.
        AudioSyncEngine.SetSyncPoint(project, side.Id, sidePath, sourceSeconds: 0.0, projectSeconds: 4.6);
        await AudioSyncEngine.SynchronizeProjectAsync(project);

        // The camera now ends at 9.6 s: the gap splits into a replaceable part and an uncovered rest.
        var gaps = project.Synchronization!.MasterAudio.Gaps;
        Assert.Equal([(150, 240), (240, 250)], gaps.Select(g => (g.StartFrame, g.EndFrame)));
        Assert.All(gaps, g => Assert.Null(g.ApprovedCandidate));
        Assert.Single(gaps[0].Candidates);
        Assert.Empty(gaps[1].Candidates);
        Assert.DoesNotContain(project.Synchronization.MasterAudio.Segments, s => s.Kind == "replacement");
        Assert.DoesNotContain(project.Draft!.Audio, a => a.Recording == side.Id);
    }

    [Fact]
    public async Task PreferredSourceAndAudioStream_AreSelectable()
    {
        var (project, stage, side, sidePath) = await TwoCameraProjectAsync();
        var stagePath = stage.Sources[0];
        var twoStreams = Path.Combine(_tempDir, "Zwei Spuren.mov");
        RunFfmpeg(["-i", stagePath, "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=8000:duration=10",
            "-map", "0:v", "-map", "0:a", "-map", "1:a", "-c:v", "copy", "-c:a", "pcm_s16le", twoStreams]);
        stage.Sources[0] = twoStreams;

        AudioSyncEngine.SetAudioStream(project, stage.Id, twoStreams, 2);
        AudioSyncEngine.SetSyncPoint(project, side.Id, sidePath, 1.0, 3.0);
        await AudioSyncEngine.SynchronizeProjectAsync(project);
        var reference = project.Synchronization!.Recordings[stage.Id][0];
        Assert.Equal([1, 2], reference.AudioStreams!);
        Assert.Equal(2, reference.Audio!.StreamIndex);
        Assert.Equal(2, project.Synchronization.MasterAudio.Segments.Single().StreamIndex);

        AudioSyncEngine.SetAudioStream(project, stage.Id, twoStreams, 7);
        await AudioSyncEngine.SynchronizeProjectAsync(project);
        reference = project.Synchronization!.Recordings[stage.Id][0];
        Assert.Null(reference.Audio);
        Assert.Equal("Die gewählte Tonspur 7 ist nicht verfügbar.", reference.AudioError);
        Assert.Single(project.Synchronization.MasterAudio.Gaps);

        // A new preferred source becomes the time base. As in the predecessor the sync settings stay;
        // only the points of the new time base itself are ignored.
        AudioSyncEngine.SetMaster(project, side.Id);
        Assert.Single(project.SyncSettings!.Single(s => s.Recording == side.Id).Anchors);
        Assert.Throws<InvalidOperationException>(() => AudioSyncEngine.SetSyncPoint(project, side.Id, sidePath, 1.0, 1.0));
        await AudioSyncEngine.SynchronizeProjectAsync(project);
        Assert.Equal(side.Id, project.Synchronization!.Master);
        Assert.Equal(stage.Id, project.Synchronization.SuggestedMaster);
        Assert.Equal("reference", project.Synchronization.Recordings[side.Id][0].Status);

        // Back to the stage camera: the kept point places the side camera again.
        AudioSyncEngine.SetMaster(project, stage.Id);
        await AudioSyncEngine.SynchronizeProjectAsync(project);
        Assert.Equal("manual", project.Synchronization!.Recordings[side.Id][0].Status);
        Assert.Equal(2.0, project.Synchronization.Recordings[side.Id][0].OffsetSeconds, 6);
    }

    [Fact]
    public void PythonProject_WithGapsCandidatesAndSettings_OpensAndConfirms()
    {
        const string json = """
        {
          "schema_version": 1, "id": "abababababababababababababababab", "name": "Altprojekt",
          "profile": "konzert", "master": "r1", "revision": 3,
          "recordings": [
            {"id": "r1", "name": "Bühne", "sources": ["C:/a.mov"]},
            {"id": "r2", "name": "Seite", "sources": ["C:/b.mov"]}
          ],
          "sync_settings": [
            {"recording": "r2", "path": "C:/b.mov", "anchors": [{"source_seconds": 1.5, "project_seconds": 4.0}], "audio_stream": 2}
          ],
          "synchronization": {
            "fps": 25, "start_frame": 0, "end_frame": 250, "duration_frames": 250,
            "master": "r1", "suggested_master": "r1", "master_timeline_complete": true,
            "recordings": {
              "r1": [{"source_index": 0, "path": "C:/a.mov", "status": "reference", "duration": 6.0,
                      "offset_seconds": 0.0, "rate": 1.0,
                      "identity": {"device": 1, "inode": 2, "size": 3, "modified_ns": 4, "changed_ns": 5},
                      "video": {"stream_index": 0, "start_frame": 0, "end_frame": 150},
                      "audio": {"stream_index": 1, "start_frame": 0, "end_frame": 150}}],
              "r2": [{"source_index": 0, "path": "C:/b.mov", "status": "uncertain", "duration": 5.0,
                      "offset_seconds": 0.0, "rate": 1.0, "video": null, "audio": null,
                      "reason": "Zu wenige eindeutige Tonanker in der bevorzugten Aufnahme."}]
            },
            "master_audio": {
              "segments": [{"recording": "r1", "source_index": 0, "stream_index": 1,
                            "start_frame": 0, "end_frame": 150, "kind": "reference"}],
              "gaps": [{"id": "9f1c", "start_frame": 150, "end_frame": 250, "approved_candidate": null,
                        "candidates": [{"recording": "r2", "source_index": 0, "stream_index": 2,
                                        "start_frame": 150, "end_frame": 250, "id": "c7a2", "kind": "replacement"}]}]
            }
          }
        }
        """;
        var dir = Path.Combine(_tempDir, "Projekte");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "abababababababababababababababab.json"), json);
        var store = new ProjectStore(dir);

        var project = store.Read("abababababababababababababababab");
        var setting = Assert.Single(project.SyncSettings!);
        Assert.Equal(2, setting.AudioStream);
        Assert.Equal(4.0, Assert.Single(setting.Anchors).ProjectSeconds);
        var gap = Assert.Single(project.Synchronization!.MasterAudio.Gaps);
        Assert.Equal("c7a2", Assert.Single(gap.Candidates).Id);

        AudioSyncEngine.ConfirmReplacement(project, "9f1c", "c7a2");
        store.SaveAtomic(project);

        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "abababababababababababababababab.json")));
        var root = saved.RootElement;
        var audio = root.GetProperty("synchronization").GetProperty("master_audio");
        Assert.Equal("c7a2", audio.GetProperty("gaps")[0].GetProperty("approved_candidate").GetString());
        var replacement = audio.GetProperty("segments")[1];
        Assert.Equal("9f1c", replacement.GetProperty("gap").GetString());
        Assert.Equal("replacement", replacement.GetProperty("kind").GetString());
        Assert.False(audio.GetProperty("segments")[0].TryGetProperty("gap", out _));
        Assert.Equal(System.Text.Json.JsonValueKind.Number, root.GetProperty("sync_settings")[0].GetProperty("audio_stream").ValueKind);
    }

    [Fact]
    public void UncertainSources_AreDescribedWithTheirReason()
    {
        var report = new SyncReport
        {
            Recordings = new Dictionary<string, List<SyncSourceReport>>
            {
                ["r1"] = [new SyncSourceReport { Path = @"C:\Clips\Bühne.mov", Status = "reference" }],
                ["r2"] =
                [
                    new SyncSourceReport { Path = @"C:\Clips\Seite 1.mov", Status = "aligned" },
                    new SyncSourceReport { Path = @"C:\Clips\Seite 2.mov", Status = "uncertain", Reason = "Keine eindeutige gemeinsame Tonstelle gefunden." },
                ],
            },
        };

        Assert.Null(AudioSyncEngine.DescribeUncertainSources(report, "r1"));
        Assert.Equal("Unsicher zugeordnet:\nSeite 2.mov: Keine eindeutige gemeinsame Tonstelle gefunden.",
            AudioSyncEngine.DescribeUncertainSources(report, "r2"));
    }

    private async Task<(ProjectDocument Project, RecordingEntry Side, string SidePath)> GapProjectAsync()
    {
        var wav = Path.Combine(_tempDir, "konzert.wav");
        WriteModulatedWav(wav, seconds: 10, sampleRate: 8000, seed: 11);
        var stage1 = Path.Combine(_tempDir, "Bühne 1.mov");
        var stage2 = Path.Combine(_tempDir, "Bühne 2.mov");
        var side = Path.Combine(_tempDir, "Seite.mov");
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-i", wav,
            "-t", "6", "-c:v", "mpeg4", "-c:a", "pcm_s16le", stage1]);
        // The second stage file has no sound: the preferred audio source has a gap from 6 s to 10 s.
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-t", "4", "-c:v", "mpeg4", stage2]);
        RunFfmpeg(["-f", "lavfi", "-i", "color=blue:s=64x48:r=25", "-ss", "5", "-i", wav,
            "-t", "5", "-c:v", "mpeg4", "-c:a", "pcm_s16le", side]);

        var project = await AudioSyncEngine.CreateAndSynchronizeAsync(
            "Lücken-Test", "konzert", [("Bühne", [stage1, stage2]), ("Seite", [side])]);
        var sideRec = project.Recordings[1];
        AudioSyncEngine.SetSyncPoint(project, sideRec.Id, side, sourceSeconds: 0.0, projectSeconds: 5.0);
        await AudioSyncEngine.SynchronizeProjectAsync(project);
        return (project, sideRec, side);
    }

    private async Task<(ProjectDocument Project, RecordingEntry Stage, RecordingEntry Side, string SidePath)> TwoCameraProjectAsync()
    {
        var wav = Path.Combine(_tempDir, "konzert.wav");
        WriteModulatedWav(wav, seconds: 10, sampleRate: 8000, seed: 7);
        var stage = Path.Combine(_tempDir, "Bühne.mov");
        var side = Path.Combine(_tempDir, "Seite.mov");
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-i", wav,
            "-t", "10", "-c:v", "mpeg4", "-c:a", "pcm_s16le", stage]);
        // Video only: the side camera can only be placed by manual sync points.
        RunFfmpeg(["-f", "lavfi", "-i", "color=blue:s=64x48:r=25", "-t", "5", "-c:v", "mpeg4", side]);

        var project = await AudioSyncEngine.CreateAndSynchronizeAsync(
            "Sync-Test", "konzert", [("Bühne", [stage]), ("Seite", [side])]);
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
        psi.ArgumentList.Add("-y");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, err);
    }
}
