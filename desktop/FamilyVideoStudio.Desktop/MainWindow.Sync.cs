using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>Synchronisation panel: preferred audio source, audio stream, manual sync points and audio gaps.</summary>
public partial class MainWindow
{
    private bool _populatingSync;
    private bool _comparingSync;

    private sealed record SourceChoice(string RecordingId, string Path);

    private SourceChoice? SelectedSyncSource => (SyncSourceBox.SelectedItem as ComboBoxItem)?.Tag as SourceChoice;

    private void RebuildSyncPanel()
    {
        _populatingSync = true;
        try
        {
            var previous = SelectedSyncSource;
            MasterBox.Items.Clear();
            SyncSourceBox.Items.Clear();
            GapPanel.Children.Clear();
            UpdateSyncPanelLock();
            if (_project is null)
            {
                RebuildSourceDetails();
                return;
            }

            var sync = _project.Synchronization;
            ComboBoxItem? firstUncertain = null;
            foreach (var rec in _project.Recordings)
            {
                var suggested = rec.Id == sync?.SuggestedMaster ? " (Vorschlag)" : "";
                var item = new ComboBoxItem { Content = rec.Name + suggested, Tag = rec.Id };
                MasterBox.Items.Add(item);
                if (rec.Id == _project.Master) MasterBox.SelectedItem = item;

                foreach (var path in rec.Sources)
                {
                    var uncertain = sync?.FindSource(rec.Id, path)?.Status == SyncStatus.Uncertain;
                    var choice = new ComboBoxItem
                    {
                        Content = $"{(uncertain ? "⚠ " : "")}{rec.Name} · {Path.GetFileName(path)}",
                        Tag = new SourceChoice(rec.Id, path),
                    };
                    SyncSourceBox.Items.Add(choice);
                    if (uncertain) firstUncertain ??= choice;
                    if (previous == choice.Tag as SourceChoice) SyncSourceBox.SelectedItem = choice;
                }
            }
            if (SyncSourceBox.SelectedItem is null)
            {
                // Start with the first uncertain file, it most likely needs a sync point.
                SyncSourceBox.SelectedItem = firstUncertain ?? SyncSourceBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
            }
            RebuildSourceDetails();
            RebuildGapPanel();
        }
        finally
        {
            _populatingSync = false;
        }
    }

    private void RebuildSourceDetails()
    {
        var wasPopulating = _populatingSync;
        _populatingSync = true;
        try
        {
            AudioStreamBox.Items.Clear();
            var choice = SelectedSyncSource;
            var isMaster = choice is not null && choice.RecordingId == _project?.Master;
            SetSyncPointBtn.IsEnabled = choice is not null && !isMaster;
            CompareSyncBtn.IsEnabled = choice is not null && !isMaster && _project?.Synchronization is not null;
            ClearSyncPointsBtn.IsEnabled = choice is not null && !isMaster;
            if (choice is null || _project is null)
            {
                SyncSourceStatusText.Text = "";
                return;
            }

            var report = _project.Synchronization?.FindSource(choice.RecordingId, choice.Path);
            SyncSourceStatusText.Text = DescribeSource(report, isMaster);

            var setting = AudioSyncEngine.SettingFor(_project, choice.RecordingId, choice.Path);
            var auto = new ComboBoxItem { Content = "Automatisch (erster)", Tag = null };
            AudioStreamBox.Items.Add(auto);
            AudioStreamBox.SelectedItem = auto;
            var streams = (report?.AudioStreams ?? []).ToList();
            if (setting?.AudioStream is int chosen && !streams.Contains(chosen)) streams.Add(chosen);
            foreach (var index in streams)
            {
                var item = new ComboBoxItem { Content = $"Stream {index}", Tag = index };
                AudioStreamBox.Items.Add(item);
                if (setting?.AudioStream == index) AudioStreamBox.SelectedItem = item;
            }
        }
        finally
        {
            _populatingSync = wasPopulating;
        }
    }

    private static string DescribeSource(SyncSourceReport? report, bool isMaster)
    {
        if (report is null) return "Noch nicht synchronisiert.";
        var rate = Math.Abs(report.Rate - 1.0) > 1e-9 ? $", Drift {(report.Rate - 1.0) * 100:+0.000;−0.000} %" : "";
        var text = report.Status switch
        {
            SyncStatus.Reference => isMaster ? "Zeitbasis (bevorzugte Tonquelle)." : "Zeitbasis.",
            SyncStatus.Aligned => $"Automatisch zugeordnet: Versatz {report.OffsetSeconds:0.000} s{rate}.",
            SyncStatus.Manual => $"Manuell ({report.Anchors?.Count ?? 0} Punkt(e)): Versatz {report.OffsetSeconds:0.000} s{rate}.",
            _ => $"Unsicher: {report.Reason ?? "Keine sichere Zuordnung."}",
        };
        return report.AudioError is { } audioError ? $"{text} Ton: {audioError}" : text;
    }

    private void RebuildGapPanel()
    {
        GapPanel.Children.Clear();
        var sync = _project?.Synchronization;
        if (_project is null || sync is null)
            return;
        if (sync.MasterAudio.Gaps.Count == 0)
        {
            GapPanel.Children.Add(new TextBlock { Text = "Keine Lücken.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#7FB89F")) });
            return;
        }

        var names = _project.Recordings.ToDictionary(r => r.Id, r => r.Name, StringComparer.Ordinal);
        foreach (var gap in sync.MasterAudio.Gaps)
        {
            var range = $"{TimelineControl.FormatTime(gap.StartFrame, sync.Fps)} – {TimelineControl.FormatTime(gap.EndFrame, sync.Fps)}";
            var panel = new StackPanel { Spacing = 4 };
            var approved = gap.Candidates.FirstOrDefault(c => c.Id == gap.ApprovedCandidate);
            var state = approved is not null ? "Ersatz bestätigt" : gap.Candidates.Count > 0 ? "Ersatz vorgeschlagen" : "Kein Ersatz verfügbar";
            panel.Children.Add(new TextBlock
            {
                Text = $"{range} · {state}",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.Parse(approved is not null ? "#7FB89F" : "#E0A030")),
            });
            if (gap.Candidates.Count > 0)
            {
                var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 11.5 };
                foreach (var candidate in gap.Candidates)
                {
                    var name = candidate.Recording is not null ? names.GetValueOrDefault(candidate.Recording, "Aufnahme") : "Aufnahme";
                    var file = candidate.Recording is not null && candidate.SourceIndex is int idx
                        && sync.Recordings.GetValueOrDefault(candidate.Recording) is { } sources && idx < sources.Count
                        ? Path.GetFileName(sources[idx].Path) : "";
                    var item = new ComboBoxItem { Content = $"{name} · {file} · Stream {candidate.StreamIndex}", Tag = candidate.Id };
                    box.Items.Add(item);
                    if (candidate.Id == (gap.ApprovedCandidate ?? gap.Candidates[0].Id)) box.SelectedItem = item;
                }
                var confirm = new Button { Content = approved is not null ? "Erneut bestätigen" : "Ersatz bestätigen", Padding = new Avalonia.Thickness(7, 3), FontSize = 11 };
                var gapId = gap.Id;
                confirm.Click += (_, _) =>
                {
                    if ((box.SelectedItem as ComboBoxItem)?.Tag is string candidateId)
                        ConfirmGapReplacement(gapId, candidateId);
                };
                panel.Children.Add(box);
                panel.Children.Add(confirm);
            }
            GapPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#141A22")),
                CornerRadius = new Avalonia.CornerRadius(4),
                Padding = new Avalonia.Thickness(6),
                Child = panel,
            });
        }
    }

    private void ConfirmGapReplacement(string gapId, string candidateId)
    {
        if (!CanChangeSync) return;
        var projectId = _project!.Id;
        try
        {
            AudioSyncEngine.ConfirmReplacement(_project, gapId, candidateId);
            _store.SaveAtomic(_project);
            RefreshAfterSyncChange(draftChanged: true);
            Announce("Ersatzton bestätigt. Der Master-Ton nutzt jetzt diesen Abschnitt.");
        }
        catch (Exception ex)
        {
            OpenProject(projectId);
            Announce(ex.Message, isError: true);
        }
    }

    /// <summary>Sync settings may only change while no analysis, export, AI direction or synchronization runs.</summary>
    private bool CanChangeSync => _project is not null && !_busy;

    private void UpdateSyncPanelLock() => SyncPanel.IsEnabled = CanChangeSync;

    private async void OnMasterSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_populatingSync || !CanChangeSync || (MasterBox.SelectedItem as ComboBoxItem)?.Tag is not string id || id == _project!.Master)
            return;
        try
        {
            AudioSyncEngine.SetMaster(_project, id);
        }
        catch (Exception ex)
        {
            Announce(ex.Message, isError: true);
            RebuildSyncPanel();
            return;
        }
        await ResynchronizeAsync("Bevorzugte Tonquelle geändert und neu synchronisiert.");
    }

    private void OnSyncSourceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_populatingSync) return;
        RebuildSourceDetails();
        if (_comparingSync) UpdateSyncComparison();
    }

    private async void OnAudioStreamSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_populatingSync || !CanChangeSync || SelectedSyncSource is not { } choice) return;
        var stream = (AudioStreamBox.SelectedItem as ComboBoxItem)?.Tag as int?;
        try
        {
            AudioSyncEngine.SetAudioStream(_project!, choice.RecordingId, choice.Path, stream);
        }
        catch (Exception ex)
        {
            Announce(ex.Message, isError: true);
            return;
        }
        await ResynchronizeAsync("Tonstream gewählt und neu synchronisiert.");
    }

    private async void OnSetSyncPointClick(object? sender, RoutedEventArgs e)
    {
        if (!CanChangeSync || SelectedSyncSource is not { } choice) return;
        if (!TryReadSourceTime(out var sourceSeconds))
        {
            Announce("Gib die Zeit in der Quelldatei in Sekunden ein (z. B. 12,48).", isError: true);
            return;
        }
        var fps = _project!.Synchronization?.Fps ?? ConcertDraftValidator.Fps;
        var projectSeconds = Timeline.PlayheadFrame / (double)fps;
        try
        {
            AudioSyncEngine.SetSyncPoint(_project, choice.RecordingId, choice.Path, sourceSeconds, projectSeconds);
        }
        catch (Exception ex)
        {
            Announce(ex.Message, isError: true);
            return;
        }
        EndSyncComparison();
        await ResynchronizeAsync($"Synchronpunkt gesetzt: {sourceSeconds:0.000} s in der Quelldatei = {TimelineControl.FormatTime(Timeline.PlayheadFrame, fps)} im Projekt.");
    }

    private async void OnClearSyncPointsClick(object? sender, RoutedEventArgs e)
    {
        if (!CanChangeSync || SelectedSyncSource is not { } choice) return;
        try
        {
            AudioSyncEngine.ClearSyncPoints(_project!, choice.RecordingId, choice.Path);
        }
        catch (Exception ex)
        {
            Announce(ex.Message, isError: true);
            return;
        }
        EndSyncComparison();
        await ResynchronizeAsync("Manuelle Synchronpunkte gelöscht und neu synchronisiert.");
    }

    private void OnCompareSyncClick(object? sender, RoutedEventArgs e)
    {
        if (_comparingSync)
        {
            EndSyncComparison();
            return;
        }
        if (!TryReadSourceTime(out _))
            SourceTimeBox.Text = "0";
        _comparingSync = true;
        CompareSyncBtn.Content = "Vergleich beenden";
        SourceNudgePanel.IsVisible = true;
        UpdateSyncComparison();
    }

    private void OnSourceNudgeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var step = double.Parse(tag, CultureInfo.InvariantCulture);
        TryReadSourceTime(out var current);
        SourceTimeBox.Text = Math.Max(0, current + step).ToString("0.000", CultureInfo.CurrentCulture);
        if (_comparingSync) UpdateSyncComparison();
    }

    /// <summary>Left: the time base at the playhead. Right: the chosen source file at the entered source time.</summary>
    private void UpdateSyncComparison()
    {
        var sync = _project?.Synchronization;
        if (_project is null || sync is null || SelectedSyncSource is not { } choice) return;
        _mpv.Pause();
        VideoHost.IsVisible = false;
        DualPreviewGrid.IsVisible = true;

        var frame = Timeline.PlayheadFrame;
        var masterName = _project.Recordings.FirstOrDefault(r => r.Id == sync.Master)?.Name ?? "Zeitbasis";
        var targetName = _project.Recordings.FirstOrDefault(r => r.Id == choice.RecordingId)?.Name ?? "Kamera";
        TryReadSourceTime(out var sourceSeconds);
        LeftPreviewBadge.Text = $"ZEITBASIS · {masterName} · {TimelineControl.FormatTime(frame, sync.Fps)}";
        RightPreviewBadge.Text = $"AUSRICHTEN · {targetName} · {sourceSeconds:0.000} s";
        MonitorHudText.Text = "Quellzeit mit ±1 Fr / ±1 s angleichen, dann „Punkt am Abspielkopf“.";

        var reference = sync.Recordings.GetValueOrDefault(sync.Master ?? "")?
            .FirstOrDefault(s => s.Video is { } v && v.StartFrame <= frame && frame < v.EndFrame);
        if (reference is not null)
        {
            var clip = new MediaSpan { Recording = sync.Master, SourceIndex = reference.SourceIndex, StartFrame = frame, EndFrame = frame + 1 };
            if (ResolveClipSourceAndSeek(sync, clip, frame) is { } left)
            {
                _pendingLeftPreview = (left.Path, left.Seek, 0);
                if (_leftMpv.IsInitialized) _leftMpv.PreviewSourceAt(left.Path, left.Seek);
            }
        }
        _pendingRightPreview = (choice.Path, sourceSeconds, 0);
        if (_rightMpv.IsInitialized) _rightMpv.PreviewSourceAt(choice.Path, sourceSeconds);
    }

    private void EndSyncComparison()
    {
        if (!_comparingSync) return;
        _comparingSync = false;
        CompareSyncBtn.Content = "Im Monitor ausrichten";
        SourceNudgePanel.IsVisible = false;
        DualPreviewGrid.IsVisible = false;
        VideoHost.IsVisible = true;
    }

    private bool TryReadSourceTime(out double seconds)
    {
        var raw = (SourceTimeBox.Text ?? "").Trim().Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) && seconds >= 0;
    }

    private async Task ResynchronizeAsync(string successMessage)
    {
        if (!CanChangeSync) return;
        var projectId = _project!.Id;
        _busy = true;
        _mpv.Pause();
        UpdateCutButtons();
        _analysisCts?.Dispose();
        _analysisCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<AnalysisProgress>(p =>
            {
                AnalysisProgressPanel.IsVisible = true;
                AnalysisProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                AnalysisProgressText.Text = p.FormatText();
            });
            var result = await AudioSyncEngine.SynchronizeProjectAsync(_project, progress, _analysisCts.Token);
            _store.SaveAtomic(_project);
            _busy = false;
            RefreshAfterSyncChange(result.DraftChanged);
            if (result.Discarded.Count == 0)
                Announce(successMessage);
            else
                Announce($"{successMessage} Nicht übernommen: {string.Join(" ", result.Discarded)}", isError: true);
        }
        catch (Exception ex)
        {
            // Discard the unsaved setting change together with the failed run.
            _busy = false;
            OpenProject(projectId);
            Announce(ex is OperationCanceledException ? "Synchronisation abgebrochen." : $"Synchronisation fehlgeschlagen: {ex.Message}",
                isError: ex is not OperationCanceledException);
        }
        finally
        {
            AnalysisProgressPanel.IsVisible = false;
            _analysisCts?.Dispose();
            _analysisCts = null;
            _busy = false;
            UpdateCutButtons();
            RebuildSyncPanel();
        }
    }

    private void RefreshAfterSyncChange(bool draftChanged)
    {
        if (_project is null) return;
        // Earlier draft snapshots fit only while the draft is unchanged.
        if (draftChanged)
            _history.Clear();
        _liveBrightness.Clear();
        if (_project.Draft is { } draft)
            foreach (var (rec, level) in draft.Brightness)
                _liveBrightness[rec] = level;
        Timeline.SetProject(_project);
        LoadTimelineWaveforms();
        RebuildBrightnessPanel();
        RebuildMulticamPanel();
        UpdateProjectHeader();
        UpdateCutButtons();
        RebuildSyncPanel();
        if (_project.Draft is not null && _project.Synchronization is { } sync)
        {
            Timeline.PlayheadFrame = Math.Clamp(Timeline.PlayheadFrame, sync.StartFrame, sync.EndFrame - 1);
            ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: false);
        }
    }
}
