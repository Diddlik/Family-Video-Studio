using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>Transitions (ticket 26): the project rule, exceptions from the timeline menu and "Übergang ansehen".</summary>
public partial class MainWindow
{
    private static readonly int[] TransitionDurations = [250, 500, 1000, 1500, 2000];

    private static string Seconds(int ms) => $"{ms / 1000.0:0.##} s";

    // ---- Project rule ----

    private async void OnTransitionsClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is not { } draft || _busy) return;
        CommitPendingTitleEdit();
        _mpv.Pause();
        var current = draft.Transitions?.Clone() ?? new TransitionSettings();
        var (cameraRow, readCamera) = RuleRow("Bei Kamerawechseln (nur Bild)", current.CameraRule);
        var (cutRow, readCut) = RuleRow("Bei Kürzungen (Bild und Ton)", current.CutRule);
        var exceptions = current.Overrides.Count;
        var clear = new CheckBox { Content = $"{exceptions} Ausnahme(n) an einzelnen Schnittstellen entfernen", IsVisible = exceptions > 0 };
        var dialog = new Window
        {
            Title = "Übergänge",
            Width = 640,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var ok = new Button { Content = "Übernehmen", Classes = { "accent" } };
        var cancel = new Button { Content = "Abbrechen" };
        var accepted = false;
        ok.Click += (_, _) => { accepted = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = "Die Regel gilt für alle Schnittstellen des Films, auch nach Smart- oder KI-Schnitt. Einzelne Stellen änderst du " +
                           "mit Rechtsklick auf die Zeitleiste. Der Live-Monitor schneidet hart; „Übergang ansehen“ im Rechtsklick-Menü " +
                           "und der Export zeigen die Übergänge.",
                    TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#98A1A3")),
                },
                cameraRow,
                cutRow,
                clear,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
        await dialog.ShowDialog(this);
        if (!accepted) return;
        current.CameraRule = readCamera();
        current.CutRule = readCut();
        if (clear.IsChecked == true) current.Overrides.Clear();
        ExecuteDraftEdit(() => ConcertDraftEngine.SetTransitions(_project!, current), "Übergänge übernommen. Zu sehen im Export und mit „Übergang ansehen“.");
    }

    /// <summary>One rule: kind, direction (wipe, slide) and length.</summary>
    private static (Control Row, Func<TransitionSpec?> Read) RuleRow(string label, TransitionSpec? spec)
    {
        var kinds = TransitionSpec.Kinds;
        var kind = new ComboBox { ItemsSource = kinds.Select(TransitionSpec.KindLabel).ToList(), SelectedIndex = Array.IndexOf(kinds, spec?.Kind ?? TransitionSpec.None), MinWidth = 150 };
        var direction = new ComboBox
        {
            ItemsSource = TransitionSpec.Directions.Select(TransitionSpec.DirectionLabel).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(TransitionSpec.Directions, spec?.Direction ?? "left")),
            MinWidth = 120,
        };
        var duration = new NumericUpDown
        {
            Minimum = TransitionPlanner.MinDurationMs / 1000m, Maximum = TransitionPlanner.MaxDurationMs / 1000m, Increment = 0.1m,
            FormatString = "0.0#", Value = (spec?.DurationMs ?? 500) / 1000m, Width = 120,
        };
        void Update()
        {
            var k = kinds[Math.Max(0, kind.SelectedIndex)];
            direction.IsEnabled = k is TransitionSpec.Wipe or TransitionSpec.Slide;
            duration.IsEnabled = k != TransitionSpec.None;
        }
        kind.SelectionChanged += (_, _) => Update();
        Update();
        var row = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = label, FontWeight = FontWeight.SemiBold },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { kind, direction, new TextBlock { Text = "Dauer s", VerticalAlignment = VerticalAlignment.Center }, duration },
                },
            },
        };
        return (row, () =>
        {
            var k = kinds[Math.Max(0, kind.SelectedIndex)];
            return k == TransitionSpec.None ? null : new TransitionSpec
            {
                Kind = k,
                Direction = TransitionSpec.Directions[Math.Max(0, direction.SelectedIndex)],
                DurationMs = (int)Math.Round((duration.Value ?? 0.5m) * 1000),
            };
        });
    }

    // ---- Exceptions from the timeline menu ----

    /// <summary>The cut point next to <paramref name="frame"/> (inside a removed part: that cut), within five seconds.</summary>
    private FilmBoundary? BoundaryNear(int frame)
    {
        if (_project?.Draft is not { } draft || _project.Synchronization is not { } sync) return null;
        static int Distance(FilmBoundary b, int f) => b.Kind == BoundaryKind.Cut && f >= b.Frame && f <= b.NextFrame
            ? 0
            : Math.Min(Math.Abs(f - b.Frame), Math.Abs(f - b.NextFrame));
        var best = TransitionPlanner.Boundaries(draft).OrderBy(b => Distance(b, frame)).FirstOrDefault();
        return best is not null && Distance(best, frame) <= 5 * sync.Fps ? best : null;
    }

    private List<Control> TransitionMenuItems(int frame)
    {
        var items = new List<Control>();
        if (_project?.Draft is not { } draft || _project.Synchronization is not { } sync) return items;
        var boundary = BoundaryNear(frame);
        var selected = Timeline.Selection is { } sel
            ? TransitionPlanner.Boundaries(draft).Where(b => b.Frame >= sel.Start && b.Frame <= sel.End).ToList()
            : [];
        if (boundary is null && selected.Count == 0) return items;
        items.Add(new Separator());

        if (boundary is not null)
        {
            var (spec, exception) = TransitionPlanner.SpecFor(draft.Transitions, boundary);
            var planned = TransitionPlanner.Plan(_project).FirstOrDefault(t => t.Boundary.Frame == boundary.Frame);
            var now = spec is null || spec.IsNone ? "harter Schnitt" : $"{spec.Label} {Seconds(spec.DurationMs)}";
            if (spec is { IsNone: false } && planned is null) now += ", hier nicht möglich (zu wenig Bild)";
            else if (planned is not null && planned.Frames * 1000 / sync.Fps < spec!.DurationMs - 40) now += $", gekürzt auf {Seconds(planned.Frames * 1000 / sync.Fps)}";
            items.Add(new MenuItem
            {
                Header = $"Übergang bei {TimelineControl.FormatTime(boundary.Frame, sync.Fps)} " +
                         $"({(boundary.Kind == BoundaryKind.Cut ? "Kürzung" : "Kamerawechsel")}): {now}{(exception ? " · Ausnahme" : " · Projektregel")}",
                IsEnabled = false,
            });
            var here = new MenuItem { Header = "Übergang hier" };
            here.ItemsSource = KindItems(s => SetExceptions([boundary], s), spec, includeRule: exception);
            items.Add(here);
            var duration = new MenuItem { Header = "Dauer hier", IsEnabled = spec is { IsNone: false } };
            duration.ItemsSource = TransitionDurations.Select(ms =>
            {
                var item = new MenuItem { Header = Seconds(ms) + (spec?.DurationMs == ms ? "  ✓" : "") };
                item.Click += (_, _) => SetExceptions([boundary], spec! with { DurationMs = ms });
                return item;
            }).ToList();
            items.Add(duration);
            var view = new MenuItem { Header = "Übergang ansehen …", IsEnabled = planned is not null };
            view.Click += async (_, _) => await ViewTransitionAsync(boundary);
            items.Add(view);
        }
        if (selected.Count > 0)
        {
            var batch = new MenuItem { Header = $"Auf Auswahl anwenden ({selected.Count} Schnittstelle{(selected.Count == 1 ? "" : "n")})" };
            batch.ItemsSource = KindItems(s => SetExceptions(selected, s), null, includeRule: true);
            items.Add(batch);
        }
        return items;
    }

    /// <summary>Menu entries for the kinds; null means "use the project rule" (the exception is removed).</summary>
    private static List<Control> KindItems(Action<TransitionSpec?> apply, TransitionSpec? current, bool includeRule)
    {
        var duration = current is { IsNone: false } ? current.DurationMs : 500;
        var items = new List<Control>();
        if (includeRule)
        {
            var rule = new MenuItem { Header = "Projektregel verwenden" };
            rule.Click += (_, _) => apply(null);
            items.Add(rule);
            items.Add(new Separator());
        }
        foreach (var kind in TransitionSpec.Kinds)
        {
            var item = new MenuItem { Header = TransitionSpec.KindLabel(kind) + (current?.Kind == kind && kind is not (TransitionSpec.Wipe or TransitionSpec.Slide) ? "  ✓" : "") };
            if (kind is TransitionSpec.Wipe or TransitionSpec.Slide)
            {
                item.ItemsSource = TransitionSpec.Directions.Select(dir =>
                {
                    var d = new MenuItem { Header = TransitionSpec.DirectionLabel(dir) + (current?.Kind == kind && current.Direction == dir ? "  ✓" : "") };
                    d.Click += (_, _) => apply(new TransitionSpec { Kind = kind, Direction = dir, DurationMs = duration });
                    return d;
                }).ToList();
            }
            else
            {
                item.Click += (_, _) => apply(new TransitionSpec { Kind = kind, DurationMs = duration });
            }
            items.Add(item);
        }
        return items;
    }

    /// <summary>Sets (or with null removes) the exception at each cut point.</summary>
    private void SetExceptions(IReadOnlyList<FilmBoundary> boundaries, TransitionSpec? spec)
    {
        if (_project?.Draft is not { } draft) return;
        var settings = draft.Transitions?.Clone() ?? new TransitionSettings();
        var frames = boundaries.Select(b => b.Frame).ToHashSet();
        settings.Overrides.RemoveAll(o => frames.Contains(o.Frame));
        if (spec is not null)
            settings.Overrides.AddRange(frames.Select(f => new TransitionOverride(f, spec)));
        var what = spec is null ? "Projektregel" : spec.IsNone ? "harter Schnitt" : $"{spec.Label} {Seconds(spec.DurationMs)}";
        ExecuteDraftEdit(() => ConcertDraftEngine.SetTransitions(_project!, settings),
            boundaries.Count == 1 ? $"Übergang: {what}." : $"Übergang für {boundaries.Count} Schnittstellen: {what}.");
    }

    /// <summary>Renders four seconds around the cut point with ffmpeg and opens them in the system's video player.</summary>
    private async Task ViewTransitionAsync(FilmBoundary boundary)
    {
        if (_project is not { } project) return;
        var dir = Path.Combine(Path.GetTempPath(), "FamilyVideoStudio", "uebergang");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.EnumerateFiles(dir, "*.mp4"))
            try { File.Delete(old); } catch { }
        var path = Path.Combine(dir, $"Übergang-{DateTime.Now:HHmmss}.mp4");
        Announce("Übergang wird gerechnet …");
        try
        {
            await Task.Run(() => ConcertExporter.RenderTransitionPreviewAsync(project, boundary, path, CancellationToken.None));
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Announce("Übergang wird im Videoplayer gezeigt (2 s davor bis 2 s danach).");
        }
        catch (Exception ex)
        {
            Announce($"Übergang konnte nicht gerechnet werden: {ex.Message}", isError: true);
        }
    }
}
