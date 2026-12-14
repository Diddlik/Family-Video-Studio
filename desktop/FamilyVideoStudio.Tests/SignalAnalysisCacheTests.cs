using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

/// <summary>The signal analysis survives an app restart, so a cut does not re-read all media.</summary>
public sealed class SignalAnalysisCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"fvs-analysis-cache-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static MediaSignalAnalysis Sample(string digest) => new(
        digest, 25, 0, 250,
        [new AudioBin(0, 5, 0.4, 0.1, 0.7)],
        new Dictionary<string, IReadOnlyList<VideoSample>>
        {
            ["rec"] = [new VideoSample(12, 0.5, 0.6, 0.7, 0.8, 0.2)],
        });

    [Fact]
    public void SavedAnalysis_IsLoadedAgainForTheSameSynchronization()
    {
        MediaSignalAnalyzer.SaveCached(_dir, "p1", Sample("digest-a"));

        var loaded = MediaSignalAnalyzer.TryLoadCached(_dir, "p1", "digest-a");

        Assert.NotNull(loaded);
        Assert.Equal(250, loaded.EndFrame);
        Assert.Equal(0.7, Assert.Single(loaded.AudioBins).SpeechActivity);
        Assert.Equal(0.2, Assert.Single(loaded.VideoByRecording["rec"]).SceneDelta);
    }

    [Fact]
    public void SavedAnalysis_IsIgnoredAfterResynchronization()
    {
        MediaSignalAnalyzer.SaveCached(_dir, "p1", Sample("digest-a"));

        Assert.Null(MediaSignalAnalyzer.TryLoadCached(_dir, "p1", "digest-b"));
    }

    [Fact]
    public void BrokenOrMissingCache_IsIgnored()
    {
        Assert.Null(MediaSignalAnalyzer.TryLoadCached(_dir, "p1", "digest-a"));
        Directory.CreateDirectory(_dir);
        File.WriteAllText(MediaSignalAnalyzer.CachePath(_dir, "p1"), "{ kaputt");
        Assert.Null(MediaSignalAnalyzer.TryLoadCached(_dir, "p1", "digest-a"));
    }
}
