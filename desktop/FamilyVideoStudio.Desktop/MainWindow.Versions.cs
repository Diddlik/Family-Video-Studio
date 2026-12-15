using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>"Speichern unter", project versions and the export progress window.</summary>
public partial class MainWindow
{
    private async void OnSaveAsClick(object? sender, RoutedEventArgs e)
    {
        if (_project is null || _busy) return;
        _mpv.Pause();
        var name = await PromptAsync("Speichern unter",
            "Das Projekt wird als eigenes, unabhängiges Projekt kopiert. Danach arbeitest du in der Kopie weiter, das Original bleibt wie es ist.",
            $"{_project.Name} – Kopie", "Kopie speichern");
        if (name is null) return;
        try
        {
            var copy = _store.SaveAs(_project, name);
            OpenProject(copy.Id);
            Announce($"Als „{copy.Name}“ gespeichert. Du arbeitest jetzt in der Kopie.");
        }
        catch (Exception ex)
        {
            Announce($"Speichern unter fehlgeschlagen: {ex.Message}", isError: true);
        }
    }

    private async void OnVersionsClick(object? sender, RoutedEventArgs e)
    {
        if (_project is null || _busy) return;
        _mpv.Pause();
        var versions = new ProjectVersions(_store);
        int? restore = null;

        var dialog = new Window
        {
            Title = $"Versionen · {_project.Name}",
            Width = 560,
            Height = 480,
            MinWidth = 460,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var list = new ListBox { SelectionMode = SelectionMode.Single };
        var nameBox = new TextBox { Watermark = "Name (optional), z. B. Fassung für Oma" };
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.Parse("#F28B82")), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var restoreBtn = new Button { Content = "Wiederherstellen", IsEnabled = false };
        var deleteBtn = new Button { Content = "Löschen", Classes = { "danger" }, IsEnabled = false };
        var saveBtn = new Button { Content = "Aktuellen Stand als Version speichern", Classes = { "accent" } };
        var closeBtn = new Button { Content = "Schließen" };

        void Fill()
        {
            list.ItemsSource = versions.List(_project!.Id).Reverse().Select(v => new ListBoxItem
            {
                Tag = v.Number,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = v.Label, FontWeight = FontWeight.SemiBold },
                        new TextBlock
                        {
                            Text = $"gespeichert {v.CreatedUtc.ToLocalTime():dd.MM.yyyy HH:mm} · Film {TimelineControl.FormatTime(v.FilmFrames, v.Fps)}",
                            FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#8B949E")),
                        },
                    },
                },
            }).ToList();
        }

        int? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as int?;
        list.SelectionChanged += (_, _) => restoreBtn.IsEnabled = deleteBtn.IsEnabled = Selected() is not null;
        saveBtn.Click += (_, _) =>
        {
            try
            {
                var v = versions.Create(_project!, nameBox.Text);
                nameBox.Text = "";
                Fill();
                Announce($"Version gespeichert: {v.Label}");
            }
            catch (Exception ex) { error.Text = ex.Message; error.IsVisible = true; }
        };
        restoreBtn.Click += async (_, _) =>
        {
            if (Selected() is not int n) return;
            if (!await ConfirmAsync("Version wiederherstellen",
                    $"Der Schnitt wird auf v{n} zurückgesetzt. Der aktuelle Stand wird vorher automatisch als neue Version gespeichert.",
                    [], "Wiederherstellen"))
                return;
            restore = n;
            dialog.Close();
        };
        deleteBtn.Click += async (_, _) =>
        {
            if (Selected() is not int n) return;
            if (!await ConfirmAsync("Version löschen", $"Version v{n} wird endgültig gelöscht.", [], "Löschen")) return;
            try { versions.Delete(_project!.Id, n); Fill(); }
            catch (Exception ex) { error.Text = ex.Message; error.IsVisible = true; }
        };
        closeBtn.Click += (_, _) => dialog.Close();

        var bottom = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children = { nameBox, Placed(saveBtn, column: 1) },
                },
                error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { deleteBtn, restoreBtn, closeBtn },
                },
            },
        };
        var top = new TextBlock
        {
            Text = "Eine Version hält den ganzen Projektstand fest: Synchronisation, Schnitt, Helligkeit. Ohne Namen heißt sie nach Datum und Uhrzeit.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")),
            Margin = new Thickness(0, 0, 0, 10),
        };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(18), Children = { top, bottom, list } };
        Fill();
        await dialog.ShowDialog(this);

        if (restore is not int number || _project is null) return;
        try
        {
            var restored = versions.Restore(_project, number);
            _store.SaveAtomic(restored);
            OpenProject(restored.Id);
            Announce($"v{number} wiederhergestellt. Der vorige Stand liegt als neueste Version bereit.");
        }
        catch (Exception ex)
        {
            Announce($"Wiederherstellen fehlgeschlagen: {ex.Message}", isError: true);
        }
    }

    private static Control Placed(Control control, int column)
    {
        Grid.SetColumn(control, column);
        control.Margin = new Thickness(8, 0, 0, 0);
        return control;
    }

    private async Task<string?> PromptAsync(string title, string message, string initial, string confirmText)
    {
        string? result = null;
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var box = new TextBox { Text = initial };
        var ok = new Button { Content = confirmText, Classes = { "accent" }, IsDefault = true };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            result = box.Text.Trim();
            dialog.Close();
        };
        var cancel = new Button { Content = "Abbrechen", IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                box,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, ok } },
            },
        };
        dialog.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await dialog.ShowDialog(this);
        return result;
    }

    /// <summary>
    /// A modal window over the whole program while exporting: it shows the progress and keeps every other
    /// control locked, so nothing can change the cut that is being rendered. Closing it cancels the export.
    /// </summary>
    private sealed class ExportProgressWindow : Window
    {
        private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Height = 22, ShowProgressText = true, Foreground = new SolidColorBrush(Color.Parse("#2EA08A")) };
        private readonly TextBlock _step = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#9EE0D2")) };
        private readonly TextBlock _time = new() { Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")) };
        private readonly Button _cancel = new() { Content = "Export abbrechen", Classes = { "danger" }, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly DateTime _started = DateTime.Now;
        private bool _finished;

        public CancellationTokenSource Cancellation { get; } = new();

        public ExportProgressWindow(ExportSettings settings)
        {
            Title = "Export läuft";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _step.Text = "Export startet …";
            _cancel.Click += (_, _) => RequestCancel();
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = $"Film wird exportiert · {settings.Width} × {settings.Height} · {settings.EncoderName}", FontSize = 15, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = Path.GetFileName(settings.OutputPath) ?? "", Foreground = new SolidColorBrush(Color.Parse("#8B949E")), TextTrimming = TextTrimming.CharacterEllipsis },
                    _bar, _step, _time, _cancel,
                },
            };
            Closing += (_, e) =>
            {
                if (_finished) return;
                e.Cancel = true; // the window goes away when the export has really stopped
                RequestCancel();
            };
        }

        public void Report(ExportProgress p)
        {
            _bar.Value = p.Percent;
            _step.Text = p.Text;
            var elapsed = DateTime.Now - _started;
            var left = p.Done > 0 ? TimeSpan.FromSeconds(elapsed.TotalSeconds * (p.Total - p.Done) / p.Done) : (TimeSpan?)null;
            _time.Text = $"Läuft seit {(int)elapsed.TotalMinutes} min {elapsed.Seconds:00} s" +
                         (left is { } l ? $" · noch ca. {(int)l.TotalMinutes} min {l.Seconds:00} s" : "");
        }

        private void RequestCancel()
        {
            Cancellation.Cancel();
            _cancel.IsEnabled = false;
            _step.Text = "Wird abgebrochen …";
        }

        public void Finish()
        {
            _finished = true;
            Close();
        }
    }
}
