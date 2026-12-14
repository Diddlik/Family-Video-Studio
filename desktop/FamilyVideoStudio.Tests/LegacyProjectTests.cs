using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>
/// Projects created by the former Python studio. The fixture <c>Fixtures/python-konzertprojekt.json</c> was written by
/// the real Python code (project created, synchronized, draft "Bevorzuge Kamera 2 und wechsle alle 2 Sekunden.").
/// Its media paths start with the placeholder <c>{MEDIA}</c>; the tests regenerate comparable media there.
/// </summary>
public sealed class LegacyProjectTests : IDisposable
{
    private const string ProjectId = "a1530067b8bf48a6bde0c9baa81106c4";
    private const string LegacyMessage = "Projekt aus älterer Version: bitte neu synchronisieren.";
    private readonly string _tempDir;
    private readonly string _mediaDir;
    private readonly string _projectsDir;

    public LegacyProjectTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fvs-legacy-test-{Guid.NewGuid():N}");
        _mediaDir = Path.Combine(_tempDir, "Medien");
        _projectsDir = Path.Combine(_tempDir, "Projekte");
        Directory.CreateDirectory(_mediaDir);
        Directory.CreateDirectory(_projectsDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PythonProject_OpensInTheDesktopApp()
    {
        var store = InstallFixture();

        var project = store.Read(ProjectId);

        Assert.Equal("Konzert", project.Name);
        Assert.Equal(["Kamera 1", "Kamera 2"], project.Recordings.Select(r => r.Name));
        Assert.Equal(Path.Combine(_mediaDir, "Seite.mov"), project.Recordings[1].Sources[0]);
        Assert.Equal(225, project.Synchronization!.DurationFrames);
        Assert.Equal("aligned", project.Synchronization.Recordings[project.Recordings[1].Id][0].Status);
        Assert.Equal([0, 50, 100, 150, 175], project.Draft!.Video.Select(c => c.StartFrame));
        Assert.Single(store.ListProjects());
    }

    [Fact]
    public void SavingAPythonProject_KeepsEveryField()
    {
        var store = InstallFixture();
        var path = Path.Combine(_projectsDir, $"{ProjectId}.json");
        var original = JsonNode.Parse(File.ReadAllText(path))!;

        store.SaveAtomic(store.Read(ProjectId));

        var saved = JsonNode.Parse(File.ReadAllText(path))!;
        var identity = saved["synchronization"]!["recordings"]!.AsObject().First().Value![0]!["identity"]!.AsObject();
        Assert.Equal(["changed_ns", "device", "inode", "modified_ns", "size"], identity.Select(p => p.Key).Order());
        Assert.Equal(4, (int)saved["revision"]!);
        original["revision"] = 4;
        AssertJsonEqual(original, saved, "$");
    }

    [Fact]
    public async Task PythonProject_ValidatorPreviewAndExport_AskForResynchronization()
    {
        var store = InstallFixture();
        WriteMedia();
        var project = store.Read(ProjectId);

        Assert.Equal(LegacyMessage, Assert.Throws<ConcertDraftValidationException>(
            () => ConcertDraftValidator.Validate(project)).Message);
        Assert.Equal(LegacyMessage, Assert.Throws<ConcertDraftValidationException>(
            () => MpvEdlBuilder.Build(project, skipCuts: true)).Message);
        Assert.Equal(LegacyMessage, Assert.Throws<ConcertDraftValidationException>(
            () => ConcertDraftEngine.ApproveExport(project, incomplete: false)).Message);
        var export = await Assert.ThrowsAsync<ConcertDraftValidationException>(
            () => ConcertExporter.ExportMp4Async(project, _projectsDir, width: 320, height: 180));
        Assert.Equal(LegacyMessage, export.Message);
    }

    [Fact]
    public async Task PythonProject_AfterResynchronization_IsFullyUsable()
    {
        var store = InstallFixture();
        WriteMedia();
        var project = store.Read(ProjectId);

        await AudioSyncEngine.SynchronizeProjectAsync(project);
        store.SaveAtomic(project);
        project = store.Read(ProjectId);

        ConcertDraftValidator.Validate(project);
        Assert.NotEmpty(MpvEdlBuilder.Build(project, skipCuts: true).Segments);
        ConcertDraftEngine.MarkPreviewChecked(project);
        ConcertDraftEngine.ApproveExport(project, incomplete: false);
        var info = await ConcertExporter.ExportMp4Async(project, _projectsDir, width: 320, height: 180);
        Assert.True(File.Exists(info.Path));
    }

    [Fact]
    public async Task PythonProject_Resynchronization_KeepsValidSectionsAndCuts()
    {
        var store = InstallFixture();
        WriteMedia();
        var project = store.Read(ProjectId);
        // Edits of the Python studio: applause at the start, a break at the end, both trimmed.
        project.Draft!.Sections =
        [
            new SectionSpan { StartFrame = 0, EndFrame = 50, Kind = "applause" },
            new SectionSpan { StartFrame = 50, EndFrame = 200, Kind = "music" },
            new SectionSpan { StartFrame = 200, EndFrame = 225, Kind = "break" },
        ];
        project.Draft.Cuts = [new FrameSpan { StartFrame = 0, EndFrame = 50 }, new FrameSpan { StartFrame = 200, EndFrame = 225 }];

        var result = await AudioSyncEngine.SynchronizeProjectAsync(project);

        Assert.Equal(225, project.Synchronization!.EndFrame);
        Assert.Equal([(0, 50, "applause"), (50, 200, "music"), (200, 225, "break")],
            project.Draft!.Sections.Select(s => (s.StartFrame, s.EndFrame, s.Kind)));
        Assert.Equal([(0, 50), (200, 225)], project.Draft.Cuts.Select(c => (c.StartFrame, c.EndFrame)));
        Assert.Equal("Bevorzuge Kamera 2 und wechsle alle 2 Sekunden.", project.Draft.Direction.Prompt);
        Assert.True(result.DraftChanged);
        ConcertDraftValidator.Validate(project);
    }

    private ProjectStore InstallFixture()
    {
        var fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "python-konzertprojekt.json"));
        var mediaJson = JsonSerializer.Serialize(_mediaDir)[1..^1];
        File.WriteAllText(Path.Combine(_projectsDir, $"{ProjectId}.json"), fixture.Replace("{MEDIA}", mediaJson));
        return new ProjectStore(_projectsDir);
    }

    /// <summary>Same layout as the Python fixture: 9 s stage camera, side camera from 2 s to 7 s, shared concert sound.</summary>
    private void WriteMedia()
    {
        var wav = Path.Combine(_tempDir, "konzert.wav");
        WriteModulatedWav(wav, seconds: 9, sampleRate: 8000, seed: 41);
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-i", wav,
            "-t", "9", "-c:v", "mpeg4", "-c:a", "pcm_s16le", Path.Combine(_mediaDir, "Bühne.mov")]);
        RunFfmpeg(["-f", "lavfi", "-i", "color=red:s=64x48:r=25", "-ss", "2", "-i", wav,
            "-t", "5", "-c:v", "mpeg4", "-c:a", "pcm_s16le", Path.Combine(_mediaDir, "Seite.mov")]);
    }

    private static void AssertJsonEqual(JsonNode? expected, JsonNode? actual, string path)
    {
        switch (expected)
        {
            case null:
                Assert.True(actual is null, $"{path}: erwartet null, gefunden {actual?.ToJsonString()}");
                break;
            case JsonObject obj:
                var actualObj = Assert.IsType<JsonObject>(actual);
                Assert.Equal(obj.Select(p => p.Key).Order(), actualObj.Select(p => p.Key).Order());
                foreach (var (key, value) in obj)
                    AssertJsonEqual(value, actualObj[key], $"{path}.{key}");
                break;
            case JsonArray array:
                var actualArray = Assert.IsType<JsonArray>(actual);
                Assert.True(array.Count == actualArray.Count, $"{path}: Länge {array.Count} statt {actualArray.Count}");
                for (var i = 0; i < array.Count; i++)
                    AssertJsonEqual(array[i], actualArray[i], $"{path}[{i}]");
                break;
            default:
                var kind = expected.GetValueKind();
                Assert.True(actual is not null && kind == actual.GetValueKind(), $"{path}: Typ geändert");
                if (kind == JsonValueKind.Number)
                    Assert.True(decimal.Parse(expected.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture)
                        == decimal.Parse(actual!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture), $"{path}: Zahl geändert");
                else
                    Assert.Equal(expected.ToJsonString(), actual!.ToJsonString());
                break;
        }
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
