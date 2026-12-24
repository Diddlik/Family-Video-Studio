using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>
/// Ticket 13: zoom buttons, horizontal scroll bar, auto-follow, section legend, master-audio waveform and scene
/// boundaries for the timeline.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<(string Path, int Stream), WaveformPeaks> _waveforms = new();
    private CancellationTokenSource? _waveformCts;
    private bool _syncingScrollBar;

    private void InitializeTimeline()
    {
        Timeline.ViewportChanged += UpdateTimelineScrollBar;
        TimelineHScroll.ValueChanged += (_, e) =>
        {
            if (_syncingScrollBar) return;
            Timeline.SetHorizontalOffset(Timeline.ProjectStartFrame + e.NewValue);
        };
        BuildSectionLegend();
        Closed += (_, _) => _waveformCts?.Cancel();
        UpdateTimelineScrollBar();
    }

    private void UpdateTimelineScrollBar()
    {
        _syncingScrollBar = true;
        try
        {
            var total = Math.Max(1, Timeline.ProjectEndFrame - Timeline.ProjectStartFrame);
            var visible = Math.Min(total, Timeline.VisibleFrames);
            TimelineHScroll.Maximum = Math.Max(0, total - visible);
            TimelineHScroll.ViewportSize = visible;
            TimelineHScroll.LargeChange = visible * 0.9;
            TimelineHScroll.SmallChange = visible * 0.1;
            TimelineHScroll.Value = Math.Clamp(Timeline.VisibleStartFrame - Timeline.ProjectStartFrame, 0, TimelineHScroll.Maximum);
            TimelineHScroll.IsEnabled = TimelineHScroll.Maximum > 0;
        }
        finally
        {
            _syncingScrollBar = false;
        }

        var fps = _project?.Synchronization?.Fps ?? 25;
        ZoomInfoText.Text = Timeline.IsFrameLevel
            ? $"Frame-Ebene · {Math.Round(Timeline.VisibleFrames)} Frames"
            : $"Ansicht {TimeFormat.Short((int)Math.Round(Timeline.VisibleFrames), fps)}";
        ZoomInBtn.IsEnabled = Timeline.Zoom < Timeline.MaxZoom - 1e-6;
        ZoomFramesBtn.IsEnabled = ZoomInBtn.IsEnabled;
        ZoomOutBtn.IsEnabled = Timeline.Zoom > 1 + 1e-6;
        ZoomFitBtn.IsEnabled = ZoomOutBtn.IsEnabled;
    }

    private void OnZoomFitClick(object? sender, RoutedEventArgs e) => Timeline.ZoomToFit();

    private void OnZoomSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (!Timeline.ZoomToSelection())
            Announce("Für „Zoom auf Auswahl“ zuerst einen Bereich auswählen (ziehen oder In/Out).");
    }

    private void OnZoomFramesClick(object? sender, RoutedEventArgs e) => Timeline.ZoomToFrames();

    private void OnZoomStepClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && double.TryParse(tag, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var factor))
            Timeline.Zoom *= factor;
    }

    private void OnFollowPlayheadChanged(object? sender, RoutedEventArgs e)
    {
        Timeline.FollowPlayhead = FollowPlayheadCheck.IsChecked == true;
        PersistProjectEditSettings();
    }

    /// <summary>+ and − zoom around the playhead.</summary>
    private bool HandleTimelineZoomKey(KeyEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0) return false;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                Timeline.Zoom *= 2;
                return true;
            case Key.OemMinus or Key.Subtract:
                Timeline.Zoom /= 2;
                return true;
            default:
                return false;
        }
    }

    private void BuildSectionLegend()
    {
        SectionLegendPanel.Children.Clear();
        SectionLegendPanel.Children.Add(new TextBlock
        {
            Text = "Abschnitte:", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#8B949E")),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
        });
        foreach (var (_, label, color) in TimelineControl.SectionLegend)
        {
            SectionLegendPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Margin = new Thickness(0, 0, 12, 0),
                Children =
                {
                    new Border { Width = 14, Height = 10, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#B8C4D0")), VerticalAlignment = VerticalAlignment.Center },
                },
            });
        }
        SectionLegendPanel.Children.Add(new TextBlock
        {
            Text = "· Rot schraffiert: entfernt (Wiederherstellen per Schaltfläche beim Überfahren oder Rechtsklick)",
            FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#8B949E")), VerticalAlignment = VerticalAlignment.Center,
        });
    }

    /// <summary>The scene track (Ticket 11) is shown under the titles; its boundaries become snap targets on the timeline.</summary>
    private void UpdateTimelineScenes()
    {
        var track = _project is null ? null : SceneTrackEngine.Current(_project);
        Timeline.SetScenes(track?.Scenes);
        var starts = track is not null
            ? track.Scenes.Select(s => s.StartFrame)
            : (_cachedCatalog?.Scenes ?? []).Select(s => s.StartFrame);
        Timeline.SetSceneBoundaries(starts.Order().Skip(1));
    }

    /// <summary>
    /// Computes the waveform peaks of the master audio in the background. Peaks are cached locally per file
    /// (<see cref="WaveformCache.DefaultDirectory"/>); the media files are only read.
    /// </summary>
    private void LoadTimelineWaveforms()
    {
        _waveformCts?.Cancel();
        _waveformCts = null;
        if (_project?.Synchronization is not { } sync || _project.Draft is not { } draft)
        {
            Timeline.SetWaveformSource(null, loading: false);
            return;
        }

        var wanted = new List<(string Path, int Stream)>();
        foreach (var segment in ConcertDraftEngine.BuildMasterAudio(sync))
        {
            if (segment.Recording is null || segment.SourceIndex is not { } source || segment.StreamIndex is not { } stream
                || !sync.Recordings.TryGetValue(segment.Recording, out var sources) || source < 0 || source >= sources.Count)
                continue;
            var key = (sources[source].Path, stream);
            if (_waveforms.ContainsKey(key) || wanted.Contains(key)) continue;
            wanted.Add(key);
        }

        WaveformPeaks? Lookup(MediaSpan segment) =>
            segment.Recording is not null && segment.SourceIndex is { } source && segment.StreamIndex is { } stream
                && sync.Recordings.TryGetValue(segment.Recording, out var sources) && source >= 0 && source < sources.Count
                && _waveforms.TryGetValue((sources[source].Path, stream), out var peaks)
                ? peaks
                : null;

        Timeline.SetWaveformSource(Lookup, loading: wanted.Count > 0);
        if (wanted.Count == 0) return;

        var cts = new CancellationTokenSource();
        _waveformCts = cts;
        _ = Task.Run(async () =>
        {
            foreach (var key in wanted)
            {
                WaveformPeaks? peaks = null;
                try
                {
                    peaks = await WaveformCache.GetOrCreateAsync(WaveformCache.DefaultDirectory, key.Path, key.Stream, cancellationToken: cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                               or System.ComponentModel.Win32Exception)
                {
                    // No waveform for this file (missing ffmpeg, unreadable file); the track keeps its plain bars.
                }
                if (peaks is null) continue;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    _waveforms[key] = peaks;
                    Timeline.InvalidateTracks();
                });
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!cts.IsCancellationRequested) Timeline.SetWaveformSource(Lookup, loading: false);
            });
        }, cts.Token);
    }
}
