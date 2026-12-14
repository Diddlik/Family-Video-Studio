using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

public partial class NewProjectDialog : Window
{
    private sealed class RecordingDraft
    {
        public string Name { get; set; } = "";
        public List<string> Sources { get; } = [];
    }

    private readonly ProjectStore _store;
    private readonly List<RecordingDraft> _recordings = [];
    private CancellationTokenSource? _cts;

    public ProjectDocument? CreatedProject { get; private set; }

    public NewProjectDialog() : this(new ProjectStore()) { }

    public NewProjectDialog(ProjectStore store)
    {
        InitializeComponent();
        _store = store;
        _recordings.Add(new RecordingDraft { Name = "Kamera 1" });
        RebuildRecordingsUi();
    }

    private void RebuildRecordingsUi()
    {
        RecordingsPanel.Children.Clear();
        for (var i = 0; i < _recordings.Count; i++)
        {
            var rec = _recordings[i];
            var idx = i;

            var nameBox = new TextBox { Text = rec.Name, Watermark = "Name der Kamera / Aufnahme", MinWidth = 180 };
            nameBox.TextChanged += (_, _) => rec.Name = nameBox.Text ?? "";

            var pickBtn = new Button { Content = "Dateien wählen …" };
            pickBtn.Click += async (_, _) => await PickFilesForRecordingAsync(rec);

            var removeBtn = new Button { Content = "Entfernen", IsEnabled = _recordings.Count > 1 };
            removeBtn.Click += (_, _) =>
            {
                _recordings.RemoveAt(idx);
                RebuildRecordingsUi();
            };

            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            header.Children.Add(nameBox);
            Grid.SetColumn(pickBtn, 1);
            pickBtn.Margin = new Thickness(8, 0, 6, 0);
            header.Children.Add(pickBtn);
            Grid.SetColumn(removeBtn, 2);
            header.Children.Add(removeBtn);

            var fileStack = new StackPanel { Spacing = 3 };
            if (rec.Sources.Count == 0)
            {
                fileStack.Children.Add(new TextBlock
                {
                    Text = "Noch keine Quelldateien ausgewählt (unterstützt lokale Laufwerke & UNC-Netzwerkpfade).",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.Parse("#7F8C9A")),
                });
            }
            else
            {
                for (var f = 0; f < rec.Sources.Count; f++)
                {
                    var fIdx = f;
                    var path = rec.Sources[f];
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{f + 1}. {Path.GetFileName(path)}  ({Path.GetDirectoryName(path)})",
                        FontSize = 11.5,
                        Foreground = new SolidColorBrush(Color.Parse("#C9D1D9")),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    var delFile = new Button { Content = "×", Padding = new Thickness(6, 1), FontSize = 11 };
                    delFile.Click += (_, _) =>
                    {
                        rec.Sources.RemoveAt(fIdx);
                        RebuildRecordingsUi();
                    };
                    Grid.SetColumn(delFile, 1);
                    row.Children.Add(delFile);
                    fileStack.Children.Add(row);
                }
            }

            RecordingsPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#19202A")),
                BorderBrush = new SolidColorBrush(Color.Parse("#2B3543")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Child = new StackPanel { Spacing = 8, Children = { header, fileStack } },
            });
        }
    }

    private async Task PickFilesForRecordingAsync(RecordingDraft rec)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Quelldateien für {rec.Name} wählen",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Video & Audio")
                {
                    Patterns = ["*.mp4", "*.mov", "*.mpg", "*.mpeg", "*.mkv", "*.avi", "*.mts", "*.m2ts", "*.wav", "*.m4a", "*.mp3"],
                },
                FilePickerFileTypes.All,
            ],
        });

        var added = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .Where(p => !rec.Sources.Contains(p, StringComparer.OrdinalIgnoreCase))
            .OrderBy(p => NaturalKey(Path.GetFileName(p)), StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (added.Count > 0)
        {
            rec.Sources.AddRange(added);
            RebuildRecordingsUi();
        }
    }

    private static string NaturalKey(string text) =>
        Regex.Replace(text, @"\d+", m => m.Value.PadLeft(12, '0'));

    private void OnAddRecordingClick(object? sender, RoutedEventArgs e)
    {
        _recordings.Add(new RecordingDraft { Name = $"Kamera {_recordings.Count + 1}" });
        RebuildRecordingsUi();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close();
    }

    private async void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        ErrorText.IsVisible = false;
        var name = ProjectNameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowError("Bitte gib einen Projektnamen ein.");
            return;
        }
        var validRecordings = _recordings
            .Where(r => r.Sources.Count > 0)
            .Select((r, i) => (string.IsNullOrWhiteSpace(r.Name) ? $"Kamera {i + 1}" : r.Name.Trim(), r.Sources.ToList()))
            .ToList();
        if (validRecordings.Count == 0)
        {
            ShowError("Bitte wähle für mindestens eine Aufnahme Quelldateien aus.");
            return;
        }

        var profile = (ProfileBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "konzert";
        CreateBtn.IsEnabled = false;
        AddRecordingBtn.IsEnabled = false;
        SyncProgressPanel.IsVisible = true;
        _cts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<AnalysisProgress>(p =>
            {
                SyncProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                SyncProgressText.Text = p.FormatText();
            });
            var project = await AudioSyncEngine.CreateAndSynchronizeAsync(name, profile, validRecordings, progress, _cts.Token);
            _store.SaveAtomic(project);
            CreatedProject = project;
            Close();
        }
        catch (OperationCanceledException)
        {
            ShowError("Vorgang abgebrochen.");
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            CreateBtn.IsEnabled = true;
            AddRecordingBtn.IsEnabled = true;
            SyncProgressPanel.IsVisible = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
