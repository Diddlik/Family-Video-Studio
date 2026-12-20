using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>Free sound tracks (ticket 32): music or commentary over the master sound.</summary>
public partial class MainWindow
{
    private async void OnAudioTracksClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is not { } draft || _project.Synchronization is not { } sync || _busy) return;
        CommitPendingTitleEdit();
        _mpv.Pause();
        var fps = sync.Fps;
        var tracks = draft.AudioTracks?.Select(t => t.Clone()).ToList() ?? [];
        var dialog = new Window
        {
            Title = "Tonspuren",
            Width = 720,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var rows = new StackPanel { Spacing = 8 };
        var add = new Button { Content = "Tonspur hinzufügen …" };
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.Parse("#E57373")), TextWrapping = TextWrapping.Wrap, IsVisible = false };

        void Rebuild()
        {
            rows.Children.Clear();
            if (tracks.Count == 0)
                rows.Children.Add(new TextBlock { Text = "Noch keine Tonspur.", Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")) });
            for (var i = 0; i < tracks.Count; i++)
                rows.Children.Add(TrackRow(tracks[i], i));
            add.IsEnabled = tracks.Count < AudioTrackPlanner.MaxTracks;
        }

        Control TrackRow(AudioTrack track, int index)
        {
            var name = new TextBox { Text = track.Name, Width = 200 };
            name.TextChanged += (_, _) => track.Name = name.Text ?? "";
            var start = new NumericUpDown
            {
                Minimum = sync.StartFrame / (decimal)fps, Maximum = (sync.EndFrame - 1) / (decimal)fps, Increment = 0.1m,
                FormatString = "0.0", Value = track.StartFrame / (decimal)fps, Width = 130,
            };
            start.ValueChanged += (_, _) => track.StartFrame = (int)Math.Round((start.Value ?? 0) * fps);
            var here = new Button { Content = "Abspielposition" };
            ToolTip.SetTip(here, "Die Spur beginnt an der Stelle des Abspielkopfs.");
            here.Click += (_, _) => start.Value = Math.Clamp(Timeline.PlayheadFrame, sync.StartFrame, sync.EndFrame - 1) / (decimal)fps;
            var mute = new CheckBox { Content = "Stumm", IsChecked = track.Muted };
            mute.IsCheckedChanged += (_, _) => track.Muted = mute.IsChecked == true;
            var remove = new Button { Content = "Entfernen" };
            remove.Click += (_, _) => { tracks.RemoveAt(index); Rebuild(); };
            return new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"M{index + 1} · {Path.GetFileName(track.Path)} · {TimeFormat.Short((int)Math.Round(track.DurationSeconds * fps), fps)}",
                        FontWeight = FontWeight.SemiBold,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 8,
                        Children =
                        {
                            name,
                            new TextBlock { Text = "Beginn (s im Konzert)", VerticalAlignment = VerticalAlignment.Center },
                            start, here, mute, remove,
                        },
                    },
                },
            };
        }

        add.Click += async (_, _) =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Tondatei wählen",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Ton & Video") { Patterns = ["*.wav", "*.mp3", "*.m4a", "*.aac", "*.flac", "*.ogg", "*.mp4", "*.mov", "*.mkv"] },
                    FilePickerFileTypes.All,
                ],
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            try
            {
                var frame = Math.Clamp(Timeline.PlayheadFrame, sync.StartFrame, sync.EndFrame - 1);
                tracks.Add(await AudioTrackPlanner.FromFileAsync(path, frame));
                error.IsVisible = false;
                Rebuild();
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        };

        var ok = new Button { Content = "Übernehmen", Classes = { "accent" } };
        var cancel = new Button { Content = "Abbrechen" };
        var accepted = false;
        ok.Click += (_, _) => { accepted = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        Rebuild();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = $"Musik oder Kommentar, höchstens {AudioTrackPlanner.MaxTracks} Spuren. Sie klingen in ihrer Originallautstärke zusätzlich " +
                           "zum Master-Ton. Eine Spur beginnt an einer Stelle im Konzert und läuft durch Kürzungen hindurch; ist der Film vorher " +
                           "zu Ende, wird sie ausgeblendet. Zu hören in der Vorschau mit Kürzungen und im Export.\n" +
                           "Synchronen Ton (Rekorder, Mikrofon) legst du als eigene Aufnahme an; er wird automatisch ausgerichtet und kann Master-Ton sein.",
                    TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")),
                },
                rows,
                add,
                error,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
        await dialog.ShowDialog(this);
        if (!accepted) return;
        foreach (var t in tracks.Where(t => string.IsNullOrWhiteSpace(t.Name)))
            t.Name = Path.GetFileNameWithoutExtension(t.Path);
        ExecuteDraftEdit(() => ConcertDraftEngine.SetAudioTracks(_project!, tracks),
            tracks.Count == 0 ? "Keine zusätzliche Tonspur mehr." : $"{tracks.Count} Tonspur(en) übernommen. Zu hören in der Vorschau mit Kürzungen und im Export.");
    }
}
