using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

public partial class AiSetupDialog : Window
{
    private readonly OllamaClient _ollama;
    private string? _ollamaExe;
    private bool _serverRunning;
    private HashSet<string> _installedModels = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _closed;

    public string? SelectedModel { get; private set; }

    public AiSetupDialog() : this(new OllamaClient()) { }

    public AiSetupDialog(OllamaClient ollama)
    {
        InitializeComponent();
        _ollama = ollama;
        Opened += async (_, _) => await RefreshStateAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _cts?.Cancel();
        };
    }

    private async Task RefreshStateAsync()
    {
        if (_closed) return;
        ErrorText.IsVisible = false;
        _ollamaExe = await Task.Run(OllamaSetupService.FindOllamaExecutable);
        if (_closed) return;
        _installedModels.Clear();
        _serverRunning = false;

        try
        {
            var models = await _ollama.ListModelsAsync();
            if (_closed) return;
            _serverRunning = true;
            foreach (var m in models)
                _installedModels.Add(m);
        }
        catch
        {
            if (_closed) return;
            _serverRunning = false;
        }

        if (_serverRunning)
        {
            OllamaStatusTitle.Text = "✓ Ollama läuft lokal (127.0.0.1:11434)";
            OllamaStatusTitle.Foreground = new SolidColorBrush(Color.Parse("#5FD6BC"));
            OllamaStatusDetail.Text = _installedModels.Count > 0
                ? $"{_installedModels.Count} lokale(s) Modell(e) verfügbar. Wähle unten ein Modell oder lade ein weiteres herunter."
                : "Noch kein Modell installiert. Lade unten mit einem Klick ein empfohlenes Vision-Modell herunter.";
        }
        else if (_ollamaExe is not null)
        {
            OllamaStatusTitle.Text = "● Ollama ist installiert, aber der Dienst läuft noch nicht";
            OllamaStatusTitle.Foreground = new SolidColorBrush(Color.Parse("#FFC266"));
            OllamaStatusDetail.Text = $"Gefunden unter: {_ollamaExe}";
        }
        else
        {
            OllamaStatusTitle.Text = "✗ Ollama ist noch nicht installiert";
            OllamaStatusTitle.Foreground = new SolidColorBrush(Color.Parse("#F28B82"));
            OllamaStatusDetail.Text = "Installiere Ollama direkt per winget oder lade den Windows-Installer von ollama.com.";
        }

        var wingetAvailable = !_serverRunning && _ollamaExe is null
            && await Task.Run(OllamaSetupService.IsWingetAvailable);
        if (_closed) return;

        InstallWingetBtn.IsVisible = wingetAvailable;
        OpenWebsiteBtn.IsVisible = !_serverRunning && _ollamaExe is null;
        StartOllamaBtn.IsVisible = !_serverRunning && _ollamaExe is not null;
        PullCustomBtn.IsEnabled = !_busy && (_serverRunning || _ollamaExe is not null);
        RecheckBtn.IsEnabled = !_busy;

        RebuildModelsList();
    }

    private void RebuildModelsList()
    {
        ModelsListPanel.Children.Clear();
        foreach (var rec in OllamaSetupService.RecommendedModels)
        {
            var installedName = FindMatchingInstalledModel(rec.ModelId);
            var isInstalled = installedName is not null;

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleRow.Children.Add(new TextBlock
            {
                Text = rec.DisplayName,
                FontWeight = FontWeight.SemiBold,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (rec.IsRecommended)
            {
                titleRow.Children.Add(MakePill("Empfohlen", "#1F5A4E", Colors.White));
            }
            if (isInstalled)
            {
                titleRow.Children.Add(MakePill("✓ Installiert", "#1F5A4E", Color.Parse("#5FD6BC")));
            }
            titleRow.Children.Add(MakePill($"{rec.SizeHint} · {rec.VramHint}", "#262B30", Color.Parse("#E8EBEA")));

            var desc = new TextBlock
            {
                Text = rec.Description,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#98A1A3")),
                TextWrapping = TextWrapping.Wrap,
            };

            Button actionBtn;
            if (isInstalled)
            {
                actionBtn = new Button
                {
                    Content = "Auswählen",
                    Padding = new Thickness(12, 6),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsEnabled = !_busy,
                };
                actionBtn.Classes.Add("accent");
                actionBtn.Click += (_, _) =>
                {
                    SelectedModel = installedName;
                    Close();
                };
            }
            else
            {
                actionBtn = new Button
                {
                    Content = "⬇ Herunterladen",
                    Padding = new Thickness(12, 6),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsEnabled = !_busy && (_serverRunning || _ollamaExe is not null),
                };
                if (rec.IsRecommended) actionBtn.Classes.Add("accent");
                actionBtn.Click += async (_, _) => await DownloadModelAsync(rec.ModelId);
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new StackPanel { Spacing = 4, Children = { titleRow, desc } });
            Grid.SetColumn(actionBtn, 1);
            actionBtn.Margin = new Thickness(12, 0, 0, 0);
            grid.Children.Add(actionBtn);

            ModelsListPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#22262A")),
                BorderBrush = new SolidColorBrush(Color.Parse(rec.IsRecommended ? "#5FD6BC" : "#2A2F34")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10),
                Child = grid,
            });
        }
    }

    private string? FindMatchingInstalledModel(string modelId)
    {
        if (_installedModels.Contains(modelId)) return modelId;
        var baseName = modelId.Split(':')[0];
        return _installedModels.FirstOrDefault(m =>
            m.Equals(modelId, StringComparison.OrdinalIgnoreCase)
            || (!modelId.Contains(':') && m.StartsWith(baseName + ":", StringComparison.OrdinalIgnoreCase)));
    }

    private static Border MakePill(string text, string bgHex, Color fg) => new()
    {
        Background = new SolidColorBrush(Color.Parse(bgHex)),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(fg) },
    };

    private async void OnInstallWingetClick(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await RunBusyAsync("Installiere Ollama über winget …", async ct =>
        {
            WorkProgressBar.IsIndeterminate = true;
            var log = new Progress<string>(line =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed) WorkProgressText.Text = line;
                }));
            await OllamaSetupService.InstallViaWingetAsync(log, ct);
            _ollamaExe = OllamaSetupService.FindOllamaExecutable();
            if (_ollamaExe is not null)
            {
                WorkProgressText.Text = "Ollama installiert – starte lokalen Dienst …";
                await OllamaSetupService.StartServerAsync(_ollamaExe, _ollama, ct);
            }
        });
    }

    private void OnOpenWebsiteClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(OllamaSetupService.DownloadWebsiteUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError($"Browser konnte nicht geöffnet werden: {ex.Message}");
        }
    }

    private async void OnStartOllamaClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _ollamaExe is null) return;
        await RunBusyAsync("Starte lokalen Ollama-Dienst …", async ct =>
        {
            WorkProgressBar.IsIndeterminate = true;
            var ok = await OllamaSetupService.StartServerAsync(_ollamaExe, _ollama, ct);
            if (!ok)
                throw new InvalidOperationException("Ollama hat innerhalb von 10 Sekunden nicht auf 127.0.0.1:11434 geantwortet.");
        });
    }

    private async void OnRecheckClick(object? sender, RoutedEventArgs e) => await RefreshStateAsync();

    private async void OnPullCustomClick(object? sender, RoutedEventArgs e)
    {
        var model = CustomModelBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(model))
        {
            ShowError("Gib zuerst einen Ollama-Modellnamen ein (z. B. qwen2.5vl:7b).");
            return;
        }
        await DownloadModelAsync(model);
    }

    private async Task DownloadModelAsync(string modelId)
    {
        if (_busy) return;
        await RunBusyAsync($"Bereite Download von {modelId} vor …", async ct =>
        {
            if (!_serverRunning && _ollamaExe is not null)
            {
                WorkProgressBar.IsIndeterminate = true;
                WorkProgressText.Text = "Starte lokalen Ollama-Dienst …";
                var started = await OllamaSetupService.StartServerAsync(_ollamaExe, _ollama, ct);
                if (!started)
                    throw new InvalidOperationException("Lokaler Ollama-Dienst konnte nicht gestartet werden.");
                _serverRunning = true;
            }

            WorkProgressBar.IsIndeterminate = true;
            WorkProgressBar.Value = 0;
            var progress = new Progress<OllamaPullProgress>(p =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_closed) return;
                    var hasBytes = p.TotalBytes > 0;
                    WorkProgressBar.IsIndeterminate = !hasBytes && p.Percent <= 0;
                    WorkProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                    WorkProgressText.Text = $"{modelId} · {p.FormatText()}";
                });
            });
            await _ollama.PullModelAsync(modelId, progress, ct);
            SelectedModel = modelId;
        });
    }

    private async Task RunBusyAsync(string initialText, Func<CancellationToken, Task> work)
    {
        ErrorText.IsVisible = false;
        _busy = true;
        WorkProgressPanel.IsVisible = true;
        WorkProgressText.Text = initialText;
        InstallWingetBtn.IsEnabled = false;
        StartOllamaBtn.IsEnabled = false;
        PullCustomBtn.IsEnabled = false;
        RecheckBtn.IsEnabled = false;
        RebuildModelsList();

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        try
        {
            await work(_cts.Token);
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
            _busy = false;
            WorkProgressPanel.IsVisible = false;
            WorkProgressBar.IsIndeterminate = false;
            InstallWingetBtn.IsEnabled = true;
            StartOllamaBtn.IsEnabled = true;
            _cts?.Dispose();
            _cts = null;
            if (!_closed)
                await RefreshStateAsync();
        }
    }

    private void OnCancelWorkClick(object? sender, RoutedEventArgs e) => _cts?.Cancel();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.IsVisible = true;
    }
}
