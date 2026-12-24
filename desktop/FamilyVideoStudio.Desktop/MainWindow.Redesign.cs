using Avalonia.Interactivity;
using Avalonia.Threading;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>The parts the new layout adds: length of the selection, the clip tab, and the film view of the timeline.</summary>
public partial class MainWindow
{
    private (int Frame, string? Digest) _clipTabState = (-1, null);

    /// <summary>The clip or removed range shown in the clip tab.</summary>
    private (int Start, int End, bool InFilm)? _clipTabRange;

    private void InitializeRedesign()
    {
        UpdateModeButtons();
        Timeline.SelectionChanged += (_, _) => UpdateSelectionText();

        // A selected title opens its tab.
        TitlePanelHost.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && TitlePanelHost.IsVisible)
                InspectorTabs.SelectedItem = TitleTab;
        };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => UpdateClipTab();
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private void UpdateSelectionText()
    {
        if (Timeline.Selection is not { } sel || _project?.Synchronization is not { } sync)
        {
            SelectionText.Text = "";
            return;
        }
        SelectionText.Text = $"Auswahl {TimelineControl.FormatTime(sel.End - sel.Start, sync.Fps)}";
    }

    /// <summary>Shows the clip or the removed range at the playhead. Does nothing while neither moved nor edited.</summary>
    private void UpdateClipTab()
    {
        var frame = Timeline.PlayheadFrame;
        var state = (frame, _project?.Draft?.Digest);
        if (state != _clipTabState)
        {
            _clipTabState = state;
            _clipTabRange = null;
            if (_project?.Draft is { } draft && _project.Synchronization is { } sync)
            {
                var reason = _project.DirectorEvaluations?
                    .FirstOrDefault(x => frame >= x.StartFrame && frame < x.EndFrame)?.Reason;
                if (ConcertDraftEngine.ShotAt(_project, frame) is { } shot)
                {
                    _clipTabRange = (shot.Start, shot.End, true);
                    ClipTitleText.Text = _project.Recordings.FirstOrDefault(r => r.Id == RecordingAtFrame(frame))?.Name ?? "Lücke";
                    ClipReasonText.Text = _aiReasons.GetValueOrDefault(shot.Start) ?? reason ?? "";
                }
                else if (draft.Cuts.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame) is { } cut)
                {
                    _clipTabRange = (cut.StartFrame, cut.EndFrame, false);
                    ClipTitleText.Text = "Nicht im Film";
                    ClipReasonText.Text = string.IsNullOrWhiteSpace(reason) ? "Dieser Bereich wurde entfernt." : reason;
                }
                if (_clipTabRange is { } range)
                {
                    ClipLengthText.Text = TimelineControl.FormatTime(range.End - range.Start, sync.Fps);
                    ClipPositionText.Text = TimelineControl.FormatTime(range.Start - sync.StartFrame, sync.Fps);
                    ClipToggleBtn.Content = range.InFilm ? "Aus dem Film entfernen" : "In den Film aufnehmen";
                }
            }
            if (_clipTabRange is null)
            {
                ClipTitleText.Text = "Kein Clip";
                ClipReasonText.Text = ClipLengthText.Text = ClipPositionText.Text = "";
            }
            ClipReasonText.IsVisible = !string.IsNullOrEmpty(ClipReasonText.Text);
        }
        ClipInspectBtn.IsVisible = _clipTabRange is { InFilm: false };
        ClipInspectBtn.IsEnabled = !_busy;
        ClipToggleBtn.IsEnabled = _clipTabRange is not null && !_busy;
    }

    private void OnClipToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_clipTabRange is not { } range) return;
        if (!range.InFilm)
        {
            OnTimelineRestoreCutRequested(range.Start, range.End);
            return;
        }
        RemoveRange(range.Start, range.End, "Clip aus dem Film entfernt.");
    }
}
