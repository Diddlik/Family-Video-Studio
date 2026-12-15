using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public class SceneTrackTests
{
    private const int Fps = 25;

    /// <summary>
    /// A synthetic concert: music 0–40 s, applause 40–46 s, speech 46–70 s, quiet 70–76 s, music 76–120 s,
    /// and a picture change at 100 s inside the last piece. Bins of 0.2 s as the analyzer makes them, with some noise.
    /// </summary>
    internal static (ProjectDocument Project, MediaSignalAnalysis Analysis) Concert()
    {
        var rng = new Random(7);
        var parts = new (double From, double To, double Energy, double Onset, double Speech)[]
        {
            (0, 40, 0.50, 0.35, 0.10), (40, 46, 0.85, 0.05, 0.10), (46, 70, 0.22, 0.10, 0.65),
            (70, 76, 0.02, 0.01, 0.02), (76, 120, 0.55, 0.30, 0.08),
        };
        var bins = new List<AudioBin>();
        for (var f = 0; f < 120 * Fps; f += 5)
        {
            var t = f / (double)Fps;
            var p = parts.First(p => t >= p.From && t < p.To);
            double N(double v) => Math.Clamp(v + (rng.NextDouble() - 0.5) * 0.08, 0, 1);
            bins.Add(new AudioBin(f, f + 5, N(p.Energy), N(p.Onset), N(p.Speech)));
        }
        var samples = new List<VideoSample>();
        for (var f = 0; f < 120 * Fps; f += Fps)
            samples.Add(new VideoSample(f, 0.7, 0.8, 0.6, 0.7, SceneDelta: f == 100 * Fps ? 0.8 : 0.05, FaceScore: f is >= 46 * Fps and < 70 * Fps ? 0.8 : 0.1));
        var analysis = new MediaSignalAnalysis("sync", Fps, 0, 120 * Fps, bins,
            new Dictionary<string, IReadOnlyList<VideoSample>> { ["cam"] = samples });
        var project = new ProjectDocument
        {
            Recordings = [new RecordingEntry { Id = "cam", Name = "Kamera" }],
            Synchronization = new SyncReport { Fps = Fps, StartFrame = 0, EndFrame = 120 * Fps, Master = "cam" },
            Draft = new DraftDocument { SyncDigest = "sync" },
        };
        return (project, analysis);
    }

    [Fact]
    public void Detection_FindsSoundAndPictureBoundariesWithinHalfASecond_WithoutOllama()
    {
        var (project, analysis) = Concert();

        var track = SceneTrackEngine.Build(project, analysis);

        var bounds = track.Scenes.Skip(1).Select(s => s.StartFrame / (double)Fps).ToList();
        foreach (var expected in new[] { 40.0, 46.0, 70.0, 76.0, 100.0 })
            Assert.Contains(bounds, b => Math.Abs(b - expected) <= 0.5);
        Assert.Equal(5, bounds.Count);
        Assert.Equal(["music", "applause", "speech", "quiet", "music", "music"], track.Scenes.Select(s => s.Kind));
        Assert.Equal("sync", track.SyncDigest);
    }

    [Fact]
    public void Editing_MovesRelabelsSplitsAndRemovesBoundaries()
    {
        var track = new SceneTrack
        {
            SyncDigest = "sync",
            Scenes =
            [
                new SceneSpan { StartFrame = 0, EndFrame = 250, Kind = SceneSpan.Music },
                new SceneSpan { StartFrame = 250, EndFrame = 300, Kind = SceneSpan.Applause },
                new SceneSpan { StartFrame = 300, EndFrame = 1000, Kind = SceneSpan.Speech },
            ],
        };

        SceneTrackEngine.MoveBoundary(track, 2, 290, Fps);
        Assert.Equal((290, 290), (track.Scenes[1].EndFrame, track.Scenes[2].StartFrame));
        SceneTrackEngine.MoveBoundary(track, 2, 255, Fps); // applause keeps at least 1 s
        Assert.Equal(275, track.Scenes[2].StartFrame);
        Assert.Equal("von Hand", track.Scenes[2].Reason);

        SceneTrackEngine.Relabel(track, 1, SceneSpan.Music);
        SceneTrackEngine.SplitAt(track, 600, Fps);
        Assert.Equal([0, 250, 275, 600], track.Scenes.Select(s => s.StartFrame));
        SceneTrackEngine.RemoveBoundary(track, 1); // the former applause joins the first piece
        Assert.Equal([(0, 275, "music"), (275, 600, "speech"), (600, 1000, "speech")], track.Scenes.Select(s => (s.StartFrame, s.EndFrame, s.Kind)));
        Assert.True(track.Edited);
        Assert.Throws<InvalidOperationException>(() => SceneTrackEngine.SplitAt(track, 610, Fps));
    }

    [Fact]
    public void MusicUnits_JoinNeighbouringMusic_ButNotEndlessRuns()
    {
        SceneSpan S(int a, int b, string kind) => new() { StartFrame = a, EndFrame = b, Kind = kind };
        var units = SceneTrackEngine.MusicUnits([S(0, 100, "music"), S(100, 200, "music"), S(200, 300, "speech"), S(300, 400, "music")], Fps);
        Assert.Equal([(0, 200), (300, 400)], units);

        var endless = SceneTrackEngine.MusicUnits([S(0, 7 * 60 * Fps, "music")], Fps);
        Assert.Empty(endless); // seven minutes of "music" is not one piece (holiday wind) – cut on scene boundaries instead
    }

    [Fact]
    public void Track_BelongsToItsSynchronisation_AndSurvivesSaving()
    {
        var (project, analysis) = Concert();
        project.Scenes = SceneTrackEngine.Build(project, analysis);
        var json = System.Text.Json.JsonSerializer.Serialize(project);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<ProjectDocument>(json)!;

        Assert.Equal(project.Scenes.Scenes.Count, SceneTrackEngine.Current(loaded)!.Scenes.Count);
        loaded.Draft!.SyncDigest = "neu synchronisiert";
        Assert.Null(SceneTrackEngine.Current(loaded));
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<ProjectDocument>("{}")!.Scenes); // older projects
    }
}
