using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>
/// Ticket 12: camera switching on the timeline. Keys 1–9 (swap when paused, live cut while playing), C/S splits at
/// the playhead, a context menu on the tracks and a multicam strip with small pictures of all cameras at the playhead.
/// </summary>
public partial class MainWindow
{
    private const int MulticamThumbWidth = 192;
    private const int MulticamCacheLimit = 240;
    private static readonly TimeSpan MulticamPlaybackInterval = TimeSpan.FromMilliseconds(500);

    private readonly DispatcherTimer _multicamTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly Dictionary<(string Recording, int Source, int Frame, int Brightness), Bitmap> _multicamCache = new();
    private readonly List<(string RecordingId, Button Button, Image Image, TextBlock Note)> _multicamTiles = [];
    private CancellationTokenSource? _multicamCts;
    private Task? _multicamTask;
    private DateTime _multicamLastStart = DateTime.MinValue;
    private int _multicamFrame = -1;
    private string? _multicamStateKey;

    private void InitializeCameraSwitching()
    {
        Timeline.ClipContextRequested += OnTimelineClipContextRequested;
        _multicamTimer.Tick += (_, _) => OnMulticamTick();
        _multicamTimer.Start();
        Closed += (_, _) =>
        {
            _multicamTimer.Stop();
            _multicamCts?.Cancel();
        };
    }

    /// <summary>The range a swap applies to: the selection, if there is one, otherwise the shot under <paramref name="frame"/>.</summary>
    private (int Start, int End)? SwapRange(int frame) =>
        Timeline.Selection ?? (_project is null ? null : ConcertDraftEngine.ShotAt(_project, frame));

    private string RecordingName(string recordingId) =>
        _project?.Recordings.FirstOrDefault(r => r.Id == recordingId)?.Name ?? "Kamera";

    /// <summary>Why the camera cannot take over the swap range at <paramref name="frame"/>; null when it can.</summary>
    private string? SwapProblem(string recordingId, int frame)
    {
        if (_project?.Draft is null || _project.Synchronization is null) return "Kein Schnittentwurf.";
        var live = !_mpv.IsPaused;
        var range = live
            ? ConcertDraftEngine.ShotAt(_project, frame) is { } shot ? (frame, shot.End) : ((int, int)?)null
            : SwapRange(frame);
        if (range is not { } r) return "An dieser Stelle gibt es keinen aktiven Clip.";
        try
        {
            return ConcertDraftEngine.DescribeCoverageProblem(_project, r.Item1, r.Item2, recordingId);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Swaps to <paramref name="recordingId"/>: while playing as a live cut at the current frame, otherwise for the swap range.</summary>
    private void SwapCamera(string recordingId, int frame)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        var name = RecordingName(recordingId);
        if (!_mpv.IsPaused)
        {
            ExecuteDraftEdit(
                () => ConcertDraftEngine.SwitchCameraFrom(_project!, frame, recordingId),
                $"Live-Umschnitt auf „{name}“ bei {TimelineControl.FormatTime(frame, _project.Synchronization.Fps)}.",
                focusFrame: frame);
            return;
        }
        if (SwapRange(frame) is not { } range)
        {
            Announce("An dieser Stelle gibt es keinen aktiven Clip.", isError: true);
            return;
        }
        ExecuteDraftEdit(
            () => ConcertDraftEngine.ReplaceRange(_project!, range.Start, range.End, recordingId),
            Timeline.Selection.HasValue ? $"Auswahl zeigt jetzt „{name}“." : $"Perspektive auf „{name}“ gewechselt.",
            focusFrame: frame);
    }

    private void SplitAtPlayhead()
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        var frame = Timeline.PlayheadFrame;
        ExecuteDraftEdit(
            () => ConcertDraftEngine.SplitClipAt(_project!, frame),
            $"Clip bei {TimelineControl.FormatTime(frame, _project.Synchronization.Fps)} geteilt.",
            focusFrame: frame);
    }

    private void OnSplitAtPlayheadClick(object? sender, RoutedEventArgs e) => SplitAtPlayhead();

    /// <summary>Handles 1–9 and C/S. Returns true when the key was used.</summary>
    private bool HandleCameraKey(KeyEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return false;
        if (e.Key is Key.C or Key.S)
        {
            SplitAtPlayhead();
            return true;
        }
        var digit = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
            _ => -1,
        };
        if (digit < 0 || _project is null) return false;
        if (digit >= _project.Recordings.Count)
        {
            Announce($"Es gibt keine Kamera V{digit + 1}.", isError: true);
            return true;
        }
        SwapCamera(_project.Recordings[digit].Id, Timeline.PlayheadFrame);
        return true;
    }

    private void OnTimelineClipContextRequested(int frame)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        var inSelection = Timeline.Selection is { } sel && frame >= sel.Start && frame < sel.End;
        var range = inSelection ? Timeline.Selection : ConcertDraftEngine.ShotAt(_project, frame);

        var items = new List<Control>
        {
            new MenuItem
            {
                Header = range is { } r
                    ? $"Kamera für {TimeFormat.SecondsSpan(r.Start, r.End, _project.Synchronization.Fps)} ({(inSelection ? "Auswahl" : "Clip")})"
                    : "Hier ist kein Bild (gekürzt)",
                IsEnabled = false,
            },
        };
        for (var i = 0; i < _project.Recordings.Count; i++)
        {
            var rec = _project.Recordings[i];
            string? problem;
            try
            {
                problem = range is { } rr ? ConcertDraftEngine.DescribeCoverageProblem(_project, rr.Start, rr.End, rec.Id) : "Kein Bild.";
            }
            catch (Exception ex)
            {
                problem = ex.Message;
            }
            var item = new MenuItem
            {
                Header = i < 9 ? $"V{i + 1} · {rec.Name}   ({i + 1})" : $"V{i + 1} · {rec.Name}",
                IsEnabled = problem is null && range is not null,
            };
            if (problem is not null)
                ToolTip.SetTip(item, problem);
            var recordingId = rec.Id;
            item.Click += (_, _) =>
            {
                if (range is not { } target) return;
                var name = RecordingName(recordingId);
                ExecuteDraftEdit(
                    () => ConcertDraftEngine.ReplaceRange(_project!, target.Start, target.End, recordingId),
                    $"Perspektive auf „{name}“ gewechselt.",
                    focusFrame: target.Start);
            };
            items.Add(item);
        }
        items.Add(new Separator());
        if (_project.Draft.Cuts.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame) is { } cut)
        {
            var inspect = new MenuItem
            {
                Header = "Warum entfernt? Clips daraus wählen …",
            };
            inspect.Click += (_, _) => _ = OpenCutInspectorAsync(cut.StartFrame, cut.EndFrame);
            items.Add(inspect);

            // Ticket 13: removed ranges come back only on purpose, from here or the button inside the range.
            var restore = new MenuItem
            {
                Header = $"Entfernten Bereich wiederherstellen ({TimeFormat.SecondsSpan(cut.StartFrame, cut.EndFrame, _project.Synchronization.Fps)})",
            };
            restore.Click += (_, _) => OnTimelineRestoreCutRequested(cut.StartFrame, cut.EndFrame);
            items.Add(restore);
        }
        if (ConcertDraftEngine.ShotAt(_project, frame) is { } activeShot)
        {
            var removeClip = new MenuItem
            {
                Header = $"Diesen Clip entfernen ({TimeFormat.SecondsSpan(activeShot.Start, activeShot.End, _project.Synchronization.Fps)})",
            };
            removeClip.Click += (_, _) => RemoveRange(activeShot.Start, activeShot.End, "Clip aus dem Schnitt entfernt.");
            items.Add(removeClip);
        }
        if (Timeline.Selection is { } selectedRange)
        {
            var removeSel = new MenuItem
            {
                Header = $"Ausgewählten Bereich entfernen ({TimeFormat.SecondsSpan(selectedRange.Start, selectedRange.End, _project.Synchronization.Fps)})",
            };
            removeSel.Click += (_, _) => OnCutSelectionClick(this, new RoutedEventArgs());
            items.Add(removeSel);

            var inspectSel = new MenuItem
            {
                Header = $"Ausgewählten Bereich prüfen ({TimeFormat.SecondsSpan(selectedRange.Start, selectedRange.End, _project.Synchronization.Fps)}) …",
            };
            inspectSel.Click += (_, _) => _ = OpenCutInspectorAsync(selectedRange.Start, selectedRange.End);
            items.Add(inspectSel);
        }
        var split = new MenuItem { Header = "Hier teilen", IsEnabled = range is not null };
        split.Click += (_, _) => ExecuteDraftEdit(
            () => ConcertDraftEngine.SplitClipAt(_project!, frame),
            $"Clip bei {TimelineControl.FormatTime(frame, _project.Synchronization.Fps)} geteilt.",
            focusFrame: frame);
        items.Add(split);
        items.AddRange(TransitionMenuItems(frame));

        var menu = new ContextMenu { ItemsSource = items };
        Timeline.ContextMenu = menu;
        menu.Open(Timeline);
    }

    // ---- Multicam strip ----

    /// <summary>Below this height of the center area the multicam strip drops its pictures, so the monitor keeps its room (ticket 28).</summary>
    private const double MulticamCompactBelow = 560;
    private bool _multicamCompact;

    private void InitializeMulticamLayout() =>
        CenterGrid.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Height < MulticamCompactBelow;
            if (compact == _multicamCompact) return;
            _multicamCompact = compact;
            foreach (var tile in _multicamTiles)
                ((Control)tile.Image.Parent!).IsVisible = !compact;
        };

    private void RebuildMulticamPanel()
    {
        _multicamCts?.Cancel();
        _multicamTiles.Clear();
        MulticamPanel.Children.Clear();
        _multicamFrame = -1;
        _multicamStateKey = null;
        foreach (var bitmap in _multicamCache.Values) bitmap.Dispose();
        _multicamCache.Clear();
        if (_project is null)
        {
            MulticamBorder.IsVisible = false;
            return;
        }
        MulticamBorder.IsVisible = _project.Recordings.Count > 1; // one camera: nothing to switch
        for (var i = 0; i < _project.Recordings.Count; i++)
        {
            var rec = _project.Recordings[i];
            var image = new Image { Width = 160, Height = 90, Stretch = Stretch.Uniform };
            var note = new TextBlock { FontSize = 10.5, Foreground = new SolidColorBrush(Color.Parse("#98A1A3")), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 };
            var label = new TextBlock
            {
                Text = i < 9 ? $"{i + 1} · {rec.Name}" : rec.Name,
                FontSize = 11.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160,
            };
            var button = new Button
            {
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 8, 0),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children = { new Border { Background = new SolidColorBrush(Color.Parse("#000000")), Child = image }, label, note },
                },
            };
            var recordingId = rec.Id;
            button.Click += (_, _) => SwapCamera(recordingId, Timeline.PlayheadFrame);
            ((Control)image.Parent!).IsVisible = !_multicamCompact;
            _multicamTiles.Add((rec.Id, button, image, note));
            MulticamPanel.Children.Add(button);
        }
    }

    private void OnMulticamTick()
    {
        if (_project?.Draft is null || _project.Synchronization is null || _multicamTiles.Count == 0) return;
        var frame = Timeline.PlayheadFrame;
        var playing = !_mpv.IsPaused;
        var sel = Timeline.Selection;
        var stateKey = $"{_project.Draft.Digest}|{sel?.Start}-{sel?.End}|{playing}|{_busy}|{_originalBrightness}|{string.Join(",", _liveBrightness.Select(kv => $"{kv.Key}={kv.Value}"))}";
        if (frame == _multicamFrame && stateKey == _multicamStateKey) return;

        if (playing)
        {
            // At most every 0.5 s and never two grabs at once, so the playback is not slowed down.
            if (DateTime.UtcNow - _multicamLastStart < MulticamPlaybackInterval) return;
            if (_multicamTask is { IsCompleted: false }) return;
        }
        _multicamFrame = frame;
        _multicamStateKey = stateKey;
        _multicamLastStart = DateTime.UtcNow;
        UpdateMulticamAvailability(frame);

        _multicamCts?.Cancel();
        var cts = new CancellationTokenSource();
        _multicamCts = cts;
        _multicamTask = RefreshMulticamPicturesAsync(frame, cts.Token);
    }

    private void UpdateMulticamAvailability(int frame)
    {
        var current = _project!.Draft!.Video.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame)?.Recording;
        foreach (var (recordingId, button, _, note) in _multicamTiles)
        {
            var problem = SwapProblem(recordingId, frame);
            var active = recordingId == current;
            button.IsEnabled = problem is null && !_busy;
            button.Opacity = problem is null ? 1.0 : 0.45;
            button.BorderBrush = new SolidColorBrush(Color.Parse(active ? "#FFC266" : "#2A2F34"));
            button.BorderThickness = new Thickness(active ? 2 : 1);
            note.Text = active ? "aktiv" : problem is null ? "Klick tauscht" : "nicht verfügbar";
            ToolTip.SetTip(button, problem);
        }
    }

    private async Task RefreshMulticamPicturesAsync(int frame, CancellationToken token)
    {
        var project = _project;
        if (project is null) return;
        var jobs = _multicamTiles.Select(tile =>
        {
            var source = ConcertDraftEngine.VideoSourceAt(project, tile.RecordingId, frame);
            var brightness = _originalBrightness ? 0 : _liveBrightness.GetValueOrDefault(tile.RecordingId, 0);
            return (tile.Image, tile.RecordingId, Source: source, Brightness: brightness);
        }).ToList();

        try
        {
            await Task.WhenAll(jobs.Select(async job =>
            {
                if (job.Source?.Video is null)
                {
                    job.Image.Source = null;
                    return;
                }
                var key = (job.RecordingId, job.Source.SourceIndex, frame, job.Brightness);
                if (!_multicamCache.TryGetValue(key, out var bitmap))
                {
                    var bytes = await Task.Run(() => FrameGrabber.GrabRecordingFrameJpegAsync(
                        project, job.RecordingId, job.Source.SourceIndex, job.Source.Video.StreamIndex, frame,
                        job.Brightness, MulticamThumbWidth, token), token);
                    if (bytes is null || token.IsCancellationRequested) return;
                    bitmap = await Task.Run(() => new Bitmap(new MemoryStream(bytes)), token);
                    if (_multicamCache.Count >= MulticamCacheLimit)
                    {
                        // Simple bound: drop the whole cache rather than tracking usage. Shown bitmaps stay alive.
                        _multicamCache.Clear();
                    }
                    _multicamCache[key] = bitmap;
                }
                if (!token.IsCancellationRequested)
                    job.Image.Source = bitmap;
            }));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Announce($"Multicam-Bilder konnten nicht geladen werden: {ex.Message}", isError: true);
        }
    }
}
