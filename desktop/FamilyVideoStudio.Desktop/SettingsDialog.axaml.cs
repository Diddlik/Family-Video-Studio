using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

public partial class SettingsDialog : Window
{
    private readonly AppSettings _working;
    private AiProviderKind _shownProvider;
    private bool _initializing = true;
    private bool _closed;

    public AppSettings? Result { get; private set; }

    public SettingsDialog() : this(new AppSettings(), ProjectStore.DefaultProjectsDirectory()) { }

    public SettingsDialog(AppSettings currentSettings, string effectiveProjectsDir)
    {
        InitializeComponent();
        _working = currentSettings.Clone();
        _shownProvider = _working.AiProvider;

        ProviderBox.SelectedIndex = _working.AiProvider == AiProviderKind.OpenAiCompatible ? 1 : 0;
        ServerUrlBox.Text = _working.EffectiveAiUrl;
        ApiKeyBox.Text = _working.OpenAiApiKey ?? "";
        ProjectsDirBox.Text = effectiveProjectsDir;
        UpdateProviderUi();

        _initializing = false;

        Opened += async (_, _) => await TestConnectionAndLoadModelsAsync();
        Closed += (_, _) => _closed = true;
    }

    private AiProviderKind SelectedProvider =>
        ProviderBox.SelectedIndex == 1 ? AiProviderKind.OpenAiCompatible : AiProviderKind.Ollama;

    private void PersistCurrentFieldsIntoWorking()
    {
        var url = ServerUrlBox.Text?.Trim() ?? "";
        if (_shownProvider == AiProviderKind.OpenAiCompatible)
            _working.OpenAiUrl = string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:47831" : url;
        else
            _working.OllamaUrl = string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:11434" : url;

        _working.OpenAiApiKey = string.IsNullOrWhiteSpace(ApiKeyBox.Text) ? null : ApiKeyBox.Text.Trim();
        if (ModelBox.SelectedItem is string model && !string.IsNullOrWhiteSpace(model))
            _working.SelectedModel = model;
    }

    private void UpdateProviderUi()
    {
        var isOpenAi = _shownProvider == AiProviderKind.OpenAiCompatible;
        OpenAiPresetsPanel.IsVisible = isOpenAi;
        ApiKeyRow.IsVisible = isOpenAi;
        OpenOllamaSetupBtn.IsVisible = !isOpenAi;
    }

    private async void OnProviderSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _closed) return;
        PersistCurrentFieldsIntoWorking();
        _shownProvider = SelectedProvider;
        _working.AiProvider = _shownProvider;
        ServerUrlBox.Text = _working.EffectiveAiUrl;
        UpdateProviderUi();
        await TestConnectionAndLoadModelsAsync();
    }

    private async void OnPresetStrataClick(object? sender, RoutedEventArgs e)
    {
        ServerUrlBox.Text = "http://127.0.0.1:47831";
        await TestConnectionAndLoadModelsAsync();
    }

    private async void OnPresetLmStudioClick(object? sender, RoutedEventArgs e)
    {
        ServerUrlBox.Text = "http://127.0.0.1:1234";
        await TestConnectionAndLoadModelsAsync();
    }

    private async void OnTestConnectionClick(object? sender, RoutedEventArgs e) =>
        await TestConnectionAndLoadModelsAsync();

    private async Task TestConnectionAndLoadModelsAsync()
    {
        if (_closed) return;
        PersistCurrentFieldsIntoWorking();

        TestConnectionBtn.IsEnabled = false;
        TestStatusText.Text = "Prüfe Verbindung …";
        TestStatusText.Foreground = new SolidColorBrush(Color.Parse("#98A1A3"));

        var previousSelection = ModelBox.SelectedItem as string ?? _working.SelectedModel;
        try
        {
            var client = _working.CreateAiClient();
            var models = await client.ListModelsAsync();
            if (_closed) return;

            var visionCount = 0;
            foreach (var m in models)
            {
                var caps = await client.GetCapabilitiesAsync(m);
                if (caps.Contains("vision", StringComparer.OrdinalIgnoreCase) || OllamaClient.IsLikelyVisionModel(m))
                    visionCount++;
            }
            if (_closed) return;

            ModelBox.Items.Clear();
            foreach (var m in models)
                ModelBox.Items.Add(m);

            if (models.Count > 0)
            {
                var idx = !string.IsNullOrWhiteSpace(previousSelection)
                    ? models.ToList().FindIndex(m => string.Equals(m, previousSelection, StringComparison.OrdinalIgnoreCase))
                    : -1;
                ModelBox.SelectedIndex = idx >= 0 ? idx : 0;
                _working.SelectedModel = ModelBox.SelectedItem as string;

                var visionHint = visionCount > 0 ? $" · {visionCount} Vision" : "";
                TestStatusText.Text = $"Verbunden · {models.Count} {(models.Count == 1 ? "Modell" : "Modelle")} verfügbar{visionHint}";
                TestStatusText.Foreground = new SolidColorBrush(Color.Parse("#5FD6BC"));
            }
            else
            {
                TestStatusText.Text = "Server erreichbar, aber kein Modell geladen.";
                TestStatusText.Foreground = new SolidColorBrush(Color.Parse("#FFC266"));
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            ModelBox.Items.Clear();
            TestStatusText.Text = $"Nicht erreichbar: {ex.Message}";
            TestStatusText.Foreground = new SolidColorBrush(Color.Parse("#F28B82"));
        }
        finally
        {
            if (!_closed)
                TestConnectionBtn.IsEnabled = true;
        }
    }

    private async void OnOpenOllamaSetupClick(object? sender, RoutedEventArgs e)
    {
        PersistCurrentFieldsIntoWorking();
        var ollamaUrl = string.IsNullOrWhiteSpace(_working.OllamaUrl) ? "http://127.0.0.1:11434" : _working.OllamaUrl;
        var dialog = new AiSetupDialog(new OllamaClient(ollamaUrl));
        await dialog.ShowDialog(this);
        if (!string.IsNullOrWhiteSpace(dialog.SelectedModel))
            _working.SelectedModel = dialog.SelectedModel;
        await TestConnectionAndLoadModelsAsync();
    }

    private async void OnPickProjectsDirClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Projektordner wählen",
            AllowMultiple = false,
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        _working.ProjectsDirectory = path;
        ProjectsDirBox.Text = path;
    }

    private void OnResetProjectsDirClick(object? sender, RoutedEventArgs e)
    {
        _working.ProjectsDirectory = null;
        ProjectsDirBox.Text = ProjectStore.DefaultProjectsDirectory();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        PersistCurrentFieldsIntoWorking();
        _working.AiProvider = _shownProvider;
        Result = _working.Clone();
        Close();
    }
}
