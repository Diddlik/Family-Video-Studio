using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

public partial class CutInspectorDialog : Window
{
    private readonly ProjectDocument? _project;
    private readonly int _rangeStart;
    private readonly int _rangeEnd;
    private readonly AiSceneCatalog? _catalog;
    private readonly MediaSignalAnalysis? _analysis;
    private readonly IOllamaClient? _aiClient;
    private readonly string? _activeModel;
    private readonly bool _aiOnline;
    private readonly Action<IReadOnlyList<(int Start, int End)>>? _restoreClips;
    private readonly Action<int>? _previewFrame;

    private IReadOnlyList<RangeClipItem> _items = [];
    private readonly Dictionary<int, CheckBox> _checkBoxes = new();
    private readonly Dictionary<int, string> _aiSuggestions = new();
    private readonly List<Bitmap> _bitmaps = [];
    private CancellationTokenSource? _thumbCts;
    private CancellationTokenSource? _askCts;
    private bool _closed;

    public CutInspectorDialog()
    {
        InitializeComponent();
    }

    public CutInspectorDialog(
        ProjectDocument project,
        int rangeStart,
        int rangeEnd,
        AiSceneCatalog? catalog,
        MediaSignalAnalysis? analysis,
        IOllamaClient aiClient,
        string? activeModel,
        bool aiOnline,
        Action<IReadOnlyList<(int Start, int End)>> restoreClips,
        Action<int> previewFrame)
    {
        InitializeComponent();
        _project = project;
        _rangeStart = rangeStart;
        _rangeEnd = rangeEnd;
        _catalog = catalog;
        _analysis = analysis;
        _aiClient = aiClient;
        _activeModel = activeModel;
        _aiOnline = aiOnline;
        _restoreClips = restoreClips;
        _previewFrame = previewFrame;

        AskAiBtn.IsEnabled = _aiOnline && !string.IsNullOrWhiteSpace(_activeModel);
        AiModelBadgeText.Text = _aiOnline && !string.IsNullOrWhiteSpace(_activeModel)
            ? $"KI: {_activeModel}"
            : "KI offline (nur gespeicherte Gründe)";

        Closed += (_, _) =>
        {
            _closed = true;
            _thumbCts?.Cancel();
            _thumbCts?.Dispose();
            _askCts?.Cancel();
            _askCts?.Dispose();
            DisposeBitmaps();
        };

        ReloadItems(preserveSuggestions: false);
    }

    private void DisposeBitmaps()
    {
        foreach (var bm in _bitmaps)
        {
            try { bm.Dispose(); } catch { }
        }
        _bitmaps.Clear();
    }

    private void ReloadItems(bool preserveSuggestions)
    {
        if (_project?.Synchronization is not { } sync) return;
        var fps = sync.Fps;

        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        _thumbCts = new CancellationTokenSource();
        var thumbCt = _thumbCts.Token;

        if (!preserveSuggestions)
            _aiSuggestions.Clear();

        _items = CutInspectorService.BuildRangeItems(_project, _rangeStart, _rangeEnd, _catalog, _analysis);
        var keptCount = _items.Count(i => i.IsCurrentlyKept);
        var removedCount = _items.Count - keptCount;

        RangeTitleText.Text = $"Bereich {TimeFormat.Short(_rangeStart, fps)} – {TimeFormat.Short(_rangeEnd, fps)} ({TimeFormat.Short(_rangeEnd - _rangeStart, fps)})";
        RangeSummaryText.Text = $"{_items.Count} Segment(e) · {removedCount} entfernt · {keptCount} im Schnitt";
        RestoreWholeRangeBtn.IsEnabled = removedCount > 0;

        ClipsListPanel.Children.Clear();
        _checkBoxes.Clear();
        DisposeBitmaps();

        if (_items.Count == 0)
        {
            ClipsListPanel.Children.Add(new TextBlock
            {
                Text = "Keine Clips in diesem Bereich gefunden.",
                Foreground = new SolidColorBrush(Color.Parse("#8B949E")),
                Margin = new Thickness(8),
            });
            UpdateRestoreSelectedButton();
            return;
        }

        var thumbTargets = new List<(RangeClipItem Item, Image Image)>();
        foreach (var item in _items)
        {
            var cb = new CheckBox
            {
                IsEnabled = !item.IsCurrentlyKept,
                IsChecked = !item.IsCurrentlyKept && _aiSuggestions.ContainsKey(item.Index),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            cb.IsCheckedChanged += (_, _) => UpdateRestoreSelectedButton();
            _checkBoxes[item.Index] = cb;

            var thumbImage = new Image
            {
                Width = 120,
                Height = 68,
                Stretch = Stretch.UniformToFill,
            };
            var thumbBorder = new Border
            {
                Width = 120,
                Height = 68,
                CornerRadius = new CornerRadius(5),
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.Parse("#0B0F14")),
                BorderBrush = new SolidColorBrush(Color.Parse("#2B3543")),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = thumbImage,
            };
            thumbTargets.Add((item, thumbImage));

            var (pillBg, pillFg) = item.StatusKind switch
            {
                "kept" => ("#1D4D3E", "#9EE0D2"),
                "ai_rejected" => ("#5A2320", "#FFB4AB"),
                "budget_cut" => ("#4F3B12", "#F7D37E"),
                _ => ("#262E3A", "#B8C4D0"),
            };

            var durSec = (item.EndFrame - item.StartFrame) / (double)fps;
            var headerRow = new WrapPanel { Orientation = Orientation.Horizontal };
            headerRow.Children.Add(new TextBlock
            {
                Text = $"{TimeFormat.Short(item.StartFrame, fps)} – {TimeFormat.Short(item.EndFrame, fps)} ({durSec:0.0} s)",
                FontWeight = FontWeight.SemiBold,
                FontSize = 13,
                Margin = new Thickness(0, 0, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
            });
            headerRow.Children.Add(MakePill(item.StatusLabel, pillBg, Color.Parse(pillFg)));
            if (item.Score.HasValue)
                headerRow.Children.Add(MakePill($"Score {item.Score.Value:0.00}", "#232B36", Color.Parse("#B8C4D0")));
            headerRow.Children.Add(MakePill($"HL {item.Highlight:0.00}", "#232B36", Color.Parse("#9AA6B2")));
            if (item.FaceScore > 0.05)
                headerRow.Children.Add(MakePill($"Gesicht {item.FaceScore:0.00}", "#1F3042", Color.Parse("#9ECBFF")));

            var infoStack = new StackPanel { Spacing = 3, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            infoStack.Children.Add(headerRow);
            infoStack.Children.Add(new TextBlock
            {
                Text = $"{item.SourceLabel} · {item.Activity}",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#D0D7DE")),
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrWhiteSpace(item.Reason))
            {
                infoStack.Children.Add(new TextBlock
                {
                    Text = $"Grund: {item.Reason}",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.Parse("#8B949E")),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            if (_aiSuggestions.TryGetValue(item.Index, out var suggestion))
            {
                infoStack.Children.Add(new TextBlock
                {
                    Text = $"★ KI-Empfehlung: {suggestion}",
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#6EE7B7")),
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            var previewBtn = new Button
            {
                Content = "▶ Ansehen",
                Padding = new Thickness(9, 5),
                FontSize = 11.5,
            };
            previewBtn.Click += (_, _) => _previewFrame?.Invoke(item.StartFrame);

            var addBtn = new Button
            {
                Content = item.IsCurrentlyKept ? "✓ Im Schnitt" : "+ In Timeline",
                Padding = new Thickness(9, 5),
                FontSize = 11.5,
                IsEnabled = !item.IsCurrentlyKept,
            };
            if (!item.IsCurrentlyKept)
                addBtn.Classes.Add("accent");
            addBtn.Click += (_, _) =>
            {
                _restoreClips?.Invoke([(item.StartFrame, item.EndFrame)]);
                ReloadItems(preserveSuggestions: true);
            };

            var actions = new StackPanel
            {
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { previewBtn, addBtn },
            };

            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
            rowGrid.Children.Add(cb);
            Grid.SetColumn(thumbBorder, 1);
            rowGrid.Children.Add(thumbBorder);
            Grid.SetColumn(infoStack, 2);
            rowGrid.Children.Add(infoStack);
            Grid.SetColumn(actions, 3);
            rowGrid.Children.Add(actions);

            var borderColor = _aiSuggestions.ContainsKey(item.Index) && !item.IsCurrentlyKept
                ? "#2EA08A"
                : "#27313F";
            ClipsListPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#19202A")),
                BorderBrush = new SolidColorBrush(Color.Parse(borderColor)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8),
                Child = rowGrid,
            });
        }

        UpdateRestoreSelectedButton();
        _ = LoadThumbnailsAsync(thumbTargets, thumbCt);
    }

    private async Task LoadThumbnailsAsync(List<(RangeClipItem Item, Image Image)> targets, CancellationToken ct)
    {
        if (_project is null || targets.Count == 0) return;
        using var gate = new SemaphoreSlim(3, 3);
        var tasks = targets.Select(async target =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (ct.IsCancellationRequested || _closed) return;
                var midFrame = (target.Item.StartFrame + target.Item.EndFrame) / 2;
                var jpeg = await FrameGrabber.GrabRecordingFrameJpegAsync(
                    _project,
                    target.Item.RecordingId,
                    target.Item.SourceIndex,
                    target.Item.StreamIndex,
                    midFrame,
                    width: 240,
                    cancellationToken: ct).ConfigureAwait(false);
                if (jpeg is null || ct.IsCancellationRequested || _closed) return;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_closed || ct.IsCancellationRequested) return;
                    using var ms = new MemoryStream(jpeg);
                    var bm = new Bitmap(ms);
                    _bitmaps.Add(bm);
                    target.Image.Source = bm;
                });
            }
            catch
            {
                // Ignore thumbnail extraction failures; text card stays usable.
            }
            finally
            {
                gate.Release();
            }
        });

        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch { }
    }

    private static Border MakePill(string text, string bgHex, Color fg) => new()
    {
        Background = new SolidColorBrush(Color.Parse(bgHex)),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1),
        Margin = new Thickness(0, 0, 5, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(fg) },
    };

    private void UpdateRestoreSelectedButton()
    {
        var count = _checkBoxes.Values.Count(cb => cb.IsEnabled && cb.IsChecked == true);
        RestoreSelectedBtn.Content = $"Ausgewählte in Timeline übernehmen ({count})";
        RestoreSelectedBtn.IsEnabled = count > 0;
    }

    private async void OnAskAiClick(object? sender, RoutedEventArgs e)
    {
        if (_project is null || _aiClient is null || string.IsNullOrWhiteSpace(_activeModel)) return;
        ErrorText.IsVisible = false;
        AskAiBtn.IsEnabled = false;
        AiAnswerBorder.IsVisible = true;
        AiAnswerText.Text = $"Frage {_activeModel} …";

        _askCts?.Cancel();
        _askCts?.Dispose();
        _askCts = new CancellationTokenSource();
        try
        {
            var result = await CutInspectorService.AskAiAboutRangeAsync(
                _project, _rangeStart, _rangeEnd, _items, QuestionBox.Text, _aiClient, _activeModel, _askCts.Token);
            if (_closed) return;

            AiAnswerText.Text = result.Explanation;
            _aiSuggestions.Clear();
            foreach (var sug in result.Suggestions)
                _aiSuggestions[sug.Index] = sug.Reason;

            ReloadItems(preserveSuggestions: true);
        }
        catch (OperationCanceledException)
        {
            if (!_closed) AiAnswerBorder.IsVisible = false;
        }
        catch (Exception ex)
        {
            if (!_closed)
            {
                AiAnswerBorder.IsVisible = false;
                ErrorText.Text = $"KI-Anfrage fehlgeschlagen: {ex.Message}";
                ErrorText.IsVisible = true;
            }
        }
        finally
        {
            if (!_closed)
                AskAiBtn.IsEnabled = _aiOnline && !string.IsNullOrWhiteSpace(_activeModel);
        }
    }

    private void OnSelectAllRemovedClick(object? sender, RoutedEventArgs e)
    {
        foreach (var cb in _checkBoxes.Values)
            if (cb.IsEnabled) cb.IsChecked = true;
        UpdateRestoreSelectedButton();
    }

    private void OnClearSelectionClick(object? sender, RoutedEventArgs e)
    {
        foreach (var cb in _checkBoxes.Values)
            if (cb.IsEnabled) cb.IsChecked = false;
        UpdateRestoreSelectedButton();
    }

    private void OnRestoreWholeRangeClick(object? sender, RoutedEventArgs e)
    {
        _restoreClips?.Invoke([(_rangeStart, _rangeEnd)]);
        ReloadItems(preserveSuggestions: true);
    }

    private void OnRestoreSelectedClick(object? sender, RoutedEventArgs e)
    {
        var spans = _items
            .Where(i => !i.IsCurrentlyKept && _checkBoxes.TryGetValue(i.Index, out var cb) && cb.IsChecked == true)
            .Select(i => (i.StartFrame, i.EndFrame))
            .ToList();
        if (spans.Count == 0) return;
        _restoreClips?.Invoke(spans);
        ReloadItems(preserveSuggestions: true);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
