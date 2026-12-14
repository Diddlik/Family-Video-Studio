using System.Diagnostics;
using Avalonia;
using Avalonia.Media.Imaging;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

// Ticket 13: measures the real Skia drawing cost of the timeline for a synthetic one-hour concert.
// Run: dotnet run -c Release --project desktop/tools/TimelineBench
AppBuilder.Configure<Application>().UseWin32().UseSkia().WithInterFont().SetupWithoutStarting();

const int ViewWidth = 1400;
const int ViewHeight = 260;
var project = SyntheticProject.Build(minutes: 60, shotSeconds: 7, cameras: 3);
Console.WriteLine($"Synthetisches Projekt: {project.Draft!.Video.Count} Clips, {project.Draft.Cuts.Count} entfernte Bereiche, "
    + $"{project.Draft.Sections.Count} Abschnitte, {project.Synchronization!.EndFrame} Frames.");

var timeline = new TimelineControl();
timeline.SetProject(project);
// Synthetic master-audio peaks for the whole hour, so the waveform is part of the measurement.
var random = new Random(13);
var pcm = new short[60 * 60 * 2_000];
for (var i = 0; i < pcm.Length; i++) pcm[i] = (short)random.Next(-20_000, 20_000);
var peaks = WaveformPeaks.FromSamples(pcm, 2_000);
timeline.SetWaveformSource(_ => peaks, loading: false);
using var bitmap = new RenderTargetBitmap(new PixelSize(ViewWidth, ViewHeight));

foreach (var zoom in new[] { 1.0, 8.0, 64.0, 2000.0 })
{
    timeline.Measure(new Size(ViewWidth, ViewHeight));
    timeline.Arrange(new Rect(0, 0, ViewWidth, ViewHeight));
    timeline.Zoom = zoom;
    timeline.ScrollToFrame(project.Synchronization.EndFrame / 2);
    var effective = timeline.Zoom;

    var full = Measure(() =>
    {
        timeline.InvalidateTracks();
        bitmap.Render(timeline);
    });
    var frame = project.Synchronization.EndFrame / 2;
    var playhead = Measure(() =>
    {
        frame++;
        timeline.PlayheadFrame = frame;
        bitmap.Render(timeline.PlayheadLayer);
    });
    var (visible, total) = timeline.CountVisibleClips();
    Console.WriteLine($"Zoom {effective,7:0.##}x  sichtbare Clips {visible,4}/{total}  "
        + $"Volles Zeichnen: Mittel {full.Mean:0.000} ms, p95 {full.P95:0.000} ms  |  "
        + $"Nur Abspielkopf: Mittel {playhead.Mean:0.000} ms, p95 {playhead.P95:0.000} ms");
}

static (double Mean, double P95) Measure(Action action)
{
    for (var i = 0; i < 20; i++) action();
    var samples = new double[200];
    for (var i = 0; i < samples.Length; i++)
    {
        var sw = Stopwatch.StartNew();
        action();
        samples[i] = sw.Elapsed.TotalMilliseconds;
    }
    Array.Sort(samples);
    return (samples.Average(), samples[(int)(samples.Length * 0.95)]);
}

internal static class SyntheticProject
{
    public static ProjectDocument Build(int minutes, int shotSeconds, int cameras)
    {
        const int fps = 25;
        var end = minutes * 60 * fps;
        var ids = Enumerable.Range(0, cameras).Select(i => new string((char)('a' + i), 32)).ToList();
        var sync = new SyncReport
        {
            Fps = fps, StartFrame = 0, EndFrame = end, DurationFrames = end, Master = ids[0], MasterTimelineComplete = true,
        };
        foreach (var (id, i) in ids.Select((id, i) => (id, i)))
        {
            sync.Recordings[id] =
            [
                new SyncSourceReport
                {
                    SourceIndex = 0, Path = $"C:/nicht-vorhanden/kamera-{i + 1}.mp4", Status = i == 0 ? "reference" : "aligned",
                    Duration = end / (double)fps, Rate = 1.0,
                    Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = end },
                    Audio = new TrackCoverage { StreamIndex = 1, StartFrame = 0, EndFrame = end },
                },
            ];
        }
        sync.MasterAudio.Segments.Add(new MasterAudioSegment
            { StartFrame = 0, EndFrame = end, Recording = ids[0], SourceIndex = 0, StreamIndex = 1, Kind = "reference" });

        var shot = shotSeconds * fps;
        var video = new List<MediaSpan>();
        for (int s = 0, n = 0; s < end; s += shot, n++)
            video.Add(new MediaSpan { StartFrame = s, EndFrame = Math.Min(end, s + shot), Recording = ids[n % cameras], SourceIndex = 0, StreamIndex = 0 });

        var kinds = new[] { "music", "announcement", "applause", "break" };
        var sections = new List<SectionSpan>();
        var sectionLength = 30 * fps;
        for (int s = 0, n = 0; s < end; s += sectionLength, n++)
            sections.Add(new SectionSpan { StartFrame = s, EndFrame = Math.Min(end, s + sectionLength), Kind = kinds[n % kinds.Length] });

        var cuts = new List<FrameSpan>();
        for (var s = 90 * fps; s + 10 * fps < end; s += 120 * fps)
            cuts.Add(new FrameSpan { StartFrame = s, EndFrame = s + 10 * fps });

        return new ProjectDocument
        {
            Id = new string('f', 32),
            Name = "Messprojekt",
            Master = ids[0],
            Recordings = ids.Select((id, i) => new RecordingEntry { Id = id, Name = $"Kamera {i + 1}" }).ToList(),
            Synchronization = sync,
            Draft = new DraftDocument
            {
                Video = video,
                Audio = [new MediaSpan { StartFrame = 0, EndFrame = end, Recording = ids[0], SourceIndex = 0, StreamIndex = 1 }],
                Sections = sections,
                Cuts = cuts,
            },
        };
    }
}
