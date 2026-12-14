using System.Diagnostics;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>Ticket 19: automatic audio sync with band levels and several anchors, as in the Python predecessor.</summary>
public sealed class AudioSyncQualityTests : IDisposable
{
    private const int SampleRate = 8000;
    private readonly string _tempDir;

    public AudioSyncQualityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-sync-quality-{Guid.NewGuid():N}");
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
    public async Task RepeatedPassageWithTheSameLoudness_IsPlacedByItsFrequencyBands()
    {
        // The same loudness pattern plays twice: first as a low tone (10-25 s), then as a high tone (35-50 s).
        var pattern = LoudnessPattern(seconds: 15, seed: 3);
        var master = Noise(60, amplitude: 300, seed: 1);
        AddTone(master, startSeconds: 10, frequency: 300, pattern);
        AddTone(master, startSeconds: 35, frequency: 1200, pattern);
        // The side camera only recorded the high passage, from 33 s to 52 s, quieter and with its own noise.
        var side = Slice(master, 33, 19);
        Mix(side, gain: 0.7, Noise(19, amplitude: 150, seed: 2));

        var project = await SynchronizeAsync(master, side);

        var source = SideSource(project);
        Assert.True(source.Status == SyncStatus.Aligned, source.Reason);
        Assert.InRange(source.OffsetSeconds, 32.96, 33.04);
        Assert.InRange(source.Rate, 0.999, 1.001);
    }

    [Fact]
    public async Task KnownOffsetAndDrift_AreRecoveredFromAnchorsSpreadOverTheFile()
    {
        var master = Bursts(120, seed: 5);
        // The side camera starts at 15 s and its clock runs 0.1 % slow: 1 s of its file covers 1.001 s of the concert.
        var side = Resample(master, startSeconds: 15, seconds: 90, rate: 1.001);

        var project = await SynchronizeAsync(master, side);

        var source = SideSource(project);
        Assert.True(source.Status == SyncStatus.Aligned, source.Reason);
        Assert.InRange(source.OffsetSeconds, 14.98, 15.02);
        Assert.InRange(source.Rate, 1.0007, 1.0013);
        // The agreeing anchors stay in the report and span most of the file.
        var anchors = source.Anchors!;
        Assert.True(anchors.Count >= 5, $"{anchors.Count} Anker");
        Assert.True(anchors[0].SourceSeconds < 5 && anchors[^1].SourceSeconds > 85);
        Assert.All(anchors, a => Assert.InRange(a.ProjectSeconds - (15 + 1.001 * a.SourceSeconds), -0.04, 0.04));
    }

    [Fact]
    public async Task ShortFileUnderOneMinute_IsAlignedByAgreeingAnchors()
    {
        var master = Bursts(45, seed: 8);
        var side = Slice(master, 7.5, 20);
        Mix(side, gain: 1.3, Noise(20, amplitude: 400, seed: 9));

        var project = await SynchronizeAsync(master, side);

        var source = SideSource(project);
        Assert.True(source.Status == SyncStatus.Aligned, source.Reason);
        Assert.InRange(source.OffsetSeconds, 7.48, 7.52);
        Assert.InRange(source.Rate, 0.999, 1.001);
        Assert.True(source.Anchors!.Count >= 2);
    }

    [Fact]
    public async Task AnchorThatMatchesTheWrongPlace_IsDiscardedAsOutlier()
    {
        var master = Bursts(60, seed: 14);
        var side = Slice(master, 20, 30);
        // The last four seconds of the side camera repeat sound from 5 s in the concert, e.g. a played-back recording.
        Array.Copy(Slice(master, 5, 4), 0, side, 26 * SampleRate, 4 * SampleRate);

        var project = await SynchronizeAsync(master, side);

        var source = SideSource(project);
        Assert.True(source.Status == SyncStatus.Aligned, source.Reason);
        Assert.InRange(source.OffsetSeconds, 19.98, 20.02);
        Assert.InRange(source.Rate, 0.999, 1.001);
        Assert.All(source.Anchors!, a => Assert.True(a.SourceSeconds < 26, $"Ausreißer bei {a.SourceSeconds} s behalten."));
    }

    [Fact]
    public async Task FileWithoutCommonSound_StaysUncertainWithAnUnderstandableReason()
    {
        var master = Bursts(40, seed: 11);
        var side = Bursts(20, seed: 12);

        var project = await SynchronizeAsync(master, side);

        var source = SideSource(project);
        Assert.Equal(SyncStatus.Uncertain, source.Status);
        Assert.Matches(@"nur \d von 9 Tonankern eindeutig", source.Reason);
        Assert.Null(source.Anchors);
    }

    // ---- helpers ----

    private async Task<ProjectDocument> SynchronizeAsync(double[] master, double[] side)
    {
        var stage = WriteCamera("Bühne.mov", master, "red");
        var sidePath = WriteCamera("Seite.mov", side, "blue");
        // The stage camera is the longest recording and so becomes the time base.
        var project = await AudioSyncEngine.CreateAndSynchronizeAsync("Klang", "konzert", [("Bühne", [stage]), ("Seite", [sidePath])]);
        Assert.Equal(project.Recordings[0].Id, project.Master);
        return project;
    }

    private static SyncSourceReport SideSource(ProjectDocument project) =>
        project.Synchronization!.Recordings[project.Recordings[1].Id][0];

    private string WriteCamera(string name, double[] samples, string color)
    {
        var wav = Path.Combine(_tempDir, Path.ChangeExtension(name, ".wav"));
        WriteWav(wav, samples);
        var target = Path.Combine(_tempDir, name);
        var seconds = (samples.Length / (double)SampleRate).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        RunFfmpeg(["-f", "lavfi", "-i", $"color={color}:s=64x48:r=25", "-i", wav, "-t", seconds,
            "-c:v", "mpeg4", "-c:a", "pcm_s16le", target]);
        return target;
    }

    /// <summary>A loudness value per 100 ms, as a musical phrase would vary it.</summary>
    private static double[] LoudnessPattern(int seconds, int seed)
    {
        var rng = new Random(seed);
        return Enumerable.Range(0, seconds * 10).Select(_ => 1500 + rng.NextDouble() * 18000).ToArray();
    }

    /// <summary>Noise bursts of varying loudness and color every 40 ms, a stand-in for busy concert sound.</summary>
    private static double[] Bursts(double seconds, int seed)
    {
        var rng = new Random(seed);
        var samples = new double[(int)(seconds * SampleRate)];
        var chunk = SampleRate / 25;
        var previous = 0.0;
        for (var start = 0; start < samples.Length; start += chunk)
        {
            var amplitude = rng.Next(200, 20000);
            var smoothing = rng.NextDouble() * 0.9; // low-pass strength: changes the color of the burst
            for (var i = start; i < Math.Min(samples.Length, start + chunk); i++)
                samples[i] = previous = smoothing * previous + (1 - smoothing) * (rng.NextDouble() * 2 - 1) * amplitude;
        }
        return samples;
    }

    /// <summary>Plays the master from <paramref name="startSeconds"/> with a clock that covers <paramref name="rate"/> s per second.</summary>
    private static double[] Resample(double[] master, double startSeconds, double seconds, double rate)
    {
        var samples = new double[(int)(seconds * SampleRate)];
        for (var i = 0; i < samples.Length; i++)
        {
            var position = startSeconds * SampleRate + i * rate;
            var index = (int)position;
            var fraction = position - index;
            samples[i] = master[index] * (1 - fraction) + master[Math.Min(index + 1, master.Length - 1)] * fraction;
        }
        return samples;
    }

    private static double[] Noise(double seconds, double amplitude, int seed)
    {
        var rng = new Random(seed);
        return Enumerable.Range(0, (int)(seconds * SampleRate)).Select(_ => (rng.NextDouble() * 2 - 1) * amplitude).ToArray();
    }

    private static void AddTone(double[] target, double startSeconds, double frequency, double[] pattern)
    {
        var start = (int)(startSeconds * SampleRate);
        var chunk = SampleRate / 10;
        for (var i = 0; i < pattern.Length * chunk && start + i < target.Length; i++)
            target[start + i] += pattern[i / chunk] * Math.Sin(2 * Math.PI * frequency * i / SampleRate);
    }

    private static double[] Slice(double[] samples, double startSeconds, double seconds) =>
        samples.Skip((int)(startSeconds * SampleRate)).Take((int)(seconds * SampleRate)).ToArray();

    private static void Mix(double[] target, double gain, double[] extra)
    {
        for (var i = 0; i < target.Length; i++)
            target[i] = target[i] * gain + (i < extra.Length ? extra[i] : 0);
    }

    private static void WriteWav(string path, double[] samples)
    {
        using var bw = new BinaryWriter(File.Create(path));
        var dataBytes = samples.Length * 2;
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (var sample in samples)
            bw.Write((short)Math.Clamp(Math.Round(sample), short.MinValue, short.MaxValue));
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
}
