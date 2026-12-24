using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;
using FamilyVideoStudio.Desktop.Playback;

namespace FamilyVideoStudio.Desktop;

public partial class MainWindow : Window
{
    private ProjectStore _store;
    private ProjectDocument? _project;
    private readonly LibMpvPlayer _mpv = new();
    private readonly LibMpvPlayer _leftMpv = new();
    private readonly LibMpvPlayer _rightMpv = new();
    private readonly AppSettingsStore _settingsStore = new();
    private AppSettings _settings = new();
    private readonly bool _hasProjectsDirCliOverride;
    private IOllamaClient _aiClient = new OllamaClient();
    private List<string> _availableModels = [];
    private Dictionary<string, IReadOnlyList<string>> _modelCapabilities = new(StringComparer.OrdinalIgnoreCase);
    private bool _aiOnline;
    private MpvEdlPlan? _activeEdl;
    private readonly EditHistory<DraftSnapshot> _history = new();
    private readonly Dictionary<string, int> _liveBrightness = new(StringComparer.Ordinal);
    private MediaSignalAnalysis? _cachedAnalysis;
    private AiSceneCatalog? _cachedCatalog;
    private IReadOnlyDictionary<int, string> _aiReasons = new Dictionary<int, string>();
    private CancellationTokenSource? _analysisCts;
    private (string Path, double Seek, int Brightness)? _pendingLeftPreview;
    private (string Path, double Seek, int Brightness)? _pendingRightPreview;

    private bool _skipCuts = true;
    private bool _originalBrightness;
    private string? _edlDir;
    private int _edlGeneration;
    private bool _busy;
    private string? _activeEdlDigest; // draft digest the loaded EDL was built from

    public MainWindow() : this(null) { }

    public MainWindow(string? projectsDirectory)
    {
        InitializeComponent();
        _settings = _settingsStore.Load();
        _hasProjectsDirCliOverride = !string.IsNullOrWhiteSpace(projectsDirectory);
        var effectiveProjectsDir = _hasProjectsDirCliOverride
            ? projectsDirectory
            : (!string.IsNullOrWhiteSpace(_settings.ProjectsDirectory) ? _settings.ProjectsDirectory : null);
        _store = new ProjectStore(effectiveProjectsDir);
        _aiClient = _settings.CreateAiClient();
        _edlDir = Path.Combine(Path.GetTempPath(), "FamilyVideoStudio", "edl");
        Directory.CreateDirectory(_edlDir);

        VideoHost.HwndReady += OnVideoHostHwndReady;
        LeftPreviewHost.HwndReady += OnLeftPreviewHwndReady;
        RightPreviewHost.HwndReady += OnRightPreviewHwndReady;
        _mpv.PositionChanged += OnMpvPositionChanged;
        _mpv.PauseChanged += OnMpvPauseChanged;
        _mpv.PlaybackError += message => Dispatcher.UIThread.Post(() => Announce($"Wiedergabe: {message}", isError: true));

        Timeline.SeekRequested += OnTimelineSeekRequested;
        Timeline.TrimEdgeRequested += OnTimelineTrimEdgeRequested;
        Timeline.RestoreCutRequested += OnTimelineRestoreCutRequested;
        Timeline.SwitchRecordingRequested += OnTimelineSwitchRecordingRequested;
        Timeline.RollingEditPreview += OnTimelineRollingEditPreview;
        Timeline.RollingEditCommitted += OnTimelineRollingEditCommitted;
        Timeline.RollingEditEnded += OnTimelineRollingEditEnded;
        Timeline.CutEdgeMoved += OnTimelineCutEdgeMoved;
        Timeline.SelectionChanged += (_, _) => UpdateCutButtons();

        KeyDown += OnWindowKeyDown;
        Closed += (_, _) =>
        {
            if (_projectSettingsSaveTimer.IsEnabled)
            {
                _projectSettingsSaveTimer.Stop();
                PersistProjectEditSettings();
            }
            _analysisCts?.Cancel();
            _leftMpv.Dispose();
            _rightMpv.Dispose();
            _mpv.Dispose();
        };

        _projectSettingsSaveTimer.Tick += (_, _) =>
        {
            _projectSettingsSaveTimer.Stop();
            PersistProjectEditSettings();
        };
        TargetMinutesBox.TextChanged += (_, _) => ScheduleProjectSettingsSave();
        DirectorPromptBox.TextChanged += (_, _) => ScheduleProjectSettingsSave();
        CutKindBox.SelectionChanged += (_, _) => PersistProjectEditSettings();

        InitializeTitles();
        InitializeCameraSwitching();
        InitializeScenes();
        InitializeMulticamLayout();
        // Narrow windows (ticket 28): the subtitle gives its room to the header buttons.
        SizeChanged += (_, e) => SubtitleText.IsVisible = e.NewSize.Width >= 1500;
        FillPromptTemplates();
        InitializeTimeline();
        InitializeRedesign();
        InitializePresets();
        RefreshProjectList();
        if (!string.IsNullOrWhiteSpace(_settings.LastProjectId)
            && _store.ListProjects().Any(p => p.Id == _settings.LastProjectId))
        {
            OpenProject(_settings.LastProjectId);
        }
        _ = RefreshAiModelsAsync();
    }

    private void OnLeftPreviewHwndReady(nint hwnd)
    {
        if (_leftMpv.Initialize(hwnd, out _, muteAudio: true) && _pendingLeftPreview is { } p)
        {
            _leftMpv.SetBrightnessPercent(p.Brightness, MpvEdlBuilder.BuildBrightnessGlslShader);
            _leftMpv.PreviewSourceAt(p.Path, p.Seek);
        }
    }

    private void OnRightPreviewHwndReady(nint hwnd)
    {
        if (_rightMpv.Initialize(hwnd, out _, muteAudio: true) && _pendingRightPreview is { } p)
        {
            _rightMpv.SetBrightnessPercent(p.Brightness, MpvEdlBuilder.BuildBrightnessGlslShader);
            _rightMpv.PreviewSourceAt(p.Path, p.Seek);
        }
    }

    private string? ActiveAiModel
    {
        get
        {
            if (_availableModels.Count == 0)
                return null;
            if (!string.IsNullOrWhiteSpace(_settings.SelectedModel))
            {
                var match = _availableModels.FirstOrDefault(m =>
                    string.Equals(m, _settings.SelectedModel, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                    return match;
            }
            return _availableModels[0];
        }
    }

    private async Task RefreshAiModelsAsync()
    {
        try
        {
            var models = await _aiClient.ListModelsAsync();
            var caps = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in models)
                caps[model] = await _aiClient.GetCapabilitiesAsync(model);

            _availableModels = models.ToList();
            _modelCapabilities = caps;
            _aiOnline = _availableModels.Count > 0;
        }
        catch
        {
            _availableModels = [];
            _modelCapabilities = new(StringComparer.OrdinalIgnoreCase);
            _aiOnline = false;
        }
        UpdateAiCatalogStatus();
        UpdateCutButtons();
    }

    private void UpdateAiCatalogStatus()
    {
        AiSettingsQuickBtn.Classes.Set("accent", !_aiOnline);
        if (!_aiOnline)
        {
            if (_settings.AiProvider == AiProviderKind.OpenAiCompatible)
            {
                AiCatalogStatusText.Text = $"KI-Server ({_settings.OpenAiUrl}) nicht erreichbar · Klicke ⚙.";
            }
            else
            {
                AiCatalogStatusText.Text = "Ollama nicht aktiv · Klicke ⚙ für KI-Einstellungen.";
            }
            return;
        }

        var model = ActiveAiModel;
        if (_cachedCatalog is not null)
        {
            AiCatalogStatusText.Text = $"{model} · Szenenkatalog bereit ({_cachedCatalog.Scenes.Count} Szenen).";
        }
        else
        {
            AiCatalogStatusText.Text = $"{model} bereit · Szenenkatalog wird bei KI-Schnitt erstellt.";
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e) => await OpenSettingsDialogAsync();

    private async Task<bool> OpenSettingsDialogAsync()
    {
        var dialog = new SettingsDialog(_settings, _store.DirectoryPath);
        await dialog.ShowDialog(this);
        if (dialog.Result is { } updated)
        {
            var previousDir = _store.DirectoryPath;
            _settings = updated;
            _settingsStore.Save(_settings);
            _aiClient = _settings.CreateAiClient();

            var targetDir = !string.IsNullOrWhiteSpace(_settings.ProjectsDirectory)
                ? _settings.ProjectsDirectory
                : ProjectStore.DefaultProjectsDirectory();
            if (!string.Equals(Path.GetFullPath(targetDir), Path.GetFullPath(previousDir), StringComparison.OrdinalIgnoreCase))
            {
                SwitchProjectsDirectory(targetDir, persist: false);
            }

            await RefreshAiModelsAsync();
            if (_aiOnline && ActiveAiModel is { } model)
            {
                Announce($"Einstellungen gespeichert · {_settings.ProviderDisplayName}: {model}");
                return true;
            }
            Announce($"Einstellungen gespeichert · {_settings.ProviderDisplayName} ({_settings.EffectiveAiUrl}) derzeit ohne Modell.");
            return false;
        }
        return _aiOnline && !string.IsNullOrWhiteSpace(ActiveAiModel);
    }

    private bool _applyingPromptTemplate;
    private bool _loadingProjectSettings;
    private readonly DispatcherTimer _projectSettingsSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };

    private static string ProfileForPreset(string presetId) => presetId switch
    {
        "concert-calm" or "concert-dynamic" or "stage-performance" => "konzert",
        "family-event" => "familie",
        _ => "urlaub",
    };

    private void ScheduleProjectSettingsSave()
    {
        if (_loadingProjectSettings || _project is null) return;
        _projectSettingsSaveTimer.Stop();
        _projectSettingsSaveTimer.Start();
    }

    private void PersistProjectEditSettings()
    {
        if (_loadingProjectSettings || _project is null) return;
        try
        {
            var presetId = SelectedPreset.Id;
            _project.Profile = ProfileForPreset(presetId);
            _project.EditSettings = new ProjectEditSettings
            {
                PresetId = presetId,
                TargetMinutes = TargetMinutesBox.Text?.Trim(),
                Prompt = DirectorPromptBox.Text,
                CutKind = SelectedCutKind,
                SkipCuts = _skipCuts,
                FollowPlayhead = FollowPlayheadCheck.IsChecked == true,
            };
            _store.SaveAtomic(_project);
        }
        catch
        {
            // Avoid interrupting editing if disk write transiently fails.
        }
    }

    private void InitializePresets()
    {
        PresetBox.Items.Clear();
        foreach (var preset in EditPreset.BuiltIn)
            PresetBox.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = preset.Id });
        SelectPresetById("concert-dynamic");
        UpdatePresetUi(applyDefaultPrompt: true);
    }

    private void SelectPresetById(string presetId)
    {
        var item = PresetBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == presetId);
        if (item is not null)
            PresetBox.SelectedItem = item;
        else if (PresetBox.Items.Count > 0)
            PresetBox.SelectedIndex = 0;
    }

    private EditPreset SelectedPreset
    {
        get
        {
            var id = (PresetBox.SelectedItem as ComboBoxItem)?.Tag as string ?? EditPreset.BuiltIn[0].Id;
            return EditPreset.ById(id);
        }
    }

    private void OnPresetSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdatePresetUi(applyDefaultPrompt: !_applyingPromptTemplate && !_loadingProjectSettings);
        PersistProjectEditSettings();
    }

    private void UpdatePresetUi(bool applyDefaultPrompt = false)
    {
        if (PresetBox.SelectedItem is null) return;
        var preset = SelectedPreset;
        PresetDescriptionText.Text = preset.Description;
        TargetDurationRow.IsVisible = preset.Strategy == CutStrategy.CondenseHighlights;
        if (applyDefaultPrompt)
            DirectorPromptBox.Text = preset.DefaultPrompt;
    }

    private void OnVideoHostHwndReady(nint hwnd)
    {
        if (!_mpv.Initialize(hwnd, out var error))
        {
            Dispatcher.UIThread.Post(() =>
            {
                MpvMissingBanner.IsVisible = true;
                MpvMissingText.Text = error ?? "libmpv-2.dll konnte nicht geladen werden.";
                Announce("libmpv-2.dll fehlt – Schnitt- und Exportfunktionen sind bereit, für GPU-Wiedergabe libmpv-2.dll bereitstellen.", isError: true);
            });
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            MpvMissingBanner.IsVisible = false;
            if (_project?.Draft is not null)
                ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: false);
        });
    }

    private void RefreshProjectList()
    {
        ProjectListPanel.Children.Clear();
        var projects = _store.ListProjects();
        if (projects.Count == 0)
        {
            ProjectListPanel.Children.Add(new TextBlock
            {
                Text = $"Keine Projekte in:\n{_store.DirectoryPath}",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#98A1A3")),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var entry in projects)
        {
            var isCurrent = _project?.Id == entry.Id;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 8),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = entry.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock
                        {
                            Text = entry.HasDraft ? $"{entry.RecordingCount} Aufnahmen · Entwurf bereit" : $"{entry.RecordingCount} Aufnahmen · noch kein Entwurf",
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Color.Parse(entry.HasDraft ? "#5FD6BC" : "#98A1A3")),
                        },
                    },
                },
            };
            if (isCurrent) btn.Classes.Add("active-toggle");
            btn.Click += (_, _) => OpenProject(entry.Id);
            ProjectListPanel.Children.Add(btn);
        }
    }

    private void OpenProject(string projectId)
    {
        try
        {
            if (_projectSettingsSaveTimer.IsEnabled)
            {
                _projectSettingsSaveTimer.Stop();
                PersistProjectEditSettings();
            }
            _mpv.Pause();
            _project = _store.Read(projectId);
            if (!string.Equals(_settings.LastProjectId, projectId, StringComparison.Ordinal))
            {
                _settings.LastProjectId = projectId;
                _settingsStore.Save(_settings);
            }
            _history.Clear();
            _liveBrightness.Clear();
            _cachedAnalysis = null;
            _cachedCatalog = AiSceneCatalogBuilder.TryLoadCached(_store.DirectoryPath, _project);
            LoadScenesForOpenProject();
            _aiReasons = _project.DirectorEvaluations is { Count: > 0 } evals
                ? evals.Where(e => e.Kept && !string.IsNullOrWhiteSpace(e.Reason))
                    .GroupBy(e => e.StartFrame)
                    .ToDictionary(g => g.Key, g => g.First().Reason)
                : new Dictionary<int, string>();

            _loadingProjectSettings = true;
            _applyingPromptTemplate = true;
            try
            {
                var saved = _project.EditSettings;
                var lastRun = _project.DirectorHistory?.FirstOrDefault();
                var presetId = saved?.PresetId is { Length: > 0 } sp && EditPreset.BuiltIn.Any(p => p.Id == sp)
                    ? sp
                    : (lastRun?.Preset is { Length: > 0 } lp && EditPreset.BuiltIn.Any(p => p.Id == lp)
                        ? lp
                        : (_project.Profile switch
                        {
                            "urlaub" => "vacation-highlights",
                            "familie" => "family-event",
                            _ => "concert-dynamic",
                        }));
                SelectPresetById(presetId);
                UpdatePresetUi(applyDefaultPrompt: false);

                TargetMinutesBox.Text = saved?.TargetMinutes is not null
                    ? saved.TargetMinutes
                    : (lastRun?.TargetMinutes is { } m ? m.ToString("0.##", CultureInfo.CurrentCulture) : "");

                DirectorPromptBox.Text = saved?.Prompt is not null
                    ? saved.Prompt
                    : (!string.IsNullOrWhiteSpace(lastRun?.Prompt) ? lastRun!.Prompt : SelectedPreset.DefaultPrompt);

                var cutKind = saved?.CutKind ?? "break";
                var cutItem = CutKindBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == cutKind);
                if (cutItem is not null) CutKindBox.SelectedItem = cutItem;

                _skipCuts = saved?.SkipCuts ?? true;
                UpdateModeButtons();

                var follow = saved?.FollowPlayhead ?? true;
                FollowPlayheadCheck.IsChecked = follow;
                Timeline.FollowPlayhead = follow;
            }
            finally
            {
                _applyingPromptTemplate = false;
                _loadingProjectSettings = false;
            }

            UpdateAiCatalogStatus();
            if (_project.Draft is { } draft)
            {
                foreach (var (rec, level) in draft.Brightness)
                    _liveBrightness[rec] = level;
            }
            Timeline.SetSelection(null, null);
            Timeline.SelectTitle(null);
            _titleCommitTimer.Stop();
            ShowTitlePanel(null);
            Timeline.SetProject(_project);
            Timeline.ZoomToFit();
            LoadTimelineWaveforms();
            RefreshProjectList();
            RebuildBrightnessPanel();
            RebuildMulticamPanel();
            EndSyncComparison();
            RebuildSyncPanel();
            UpdateProjectHeader();
            UpdateCutButtons();

            if (_project.Draft is null || _project.Synchronization is null)
            {
                _activeEdl = null;
                MonitorHudText.Text = "Projekt hat noch keinen Schnittentwurf.";
                Announce("Dieses Projekt hat noch keinen Schnittentwurf. Synchronisiere und erstelle zuerst einen Entwurf.");
                return;
            }

            var inFrame = ConcertDraftEngine.LeadingCutEnd(_project.Draft, _project.Synchronization);
            Timeline.PlayheadFrame = Math.Min(_project.Synchronization.EndFrame - 1, inFrame);
            if (ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: false))
                Announce($"Projekt „{_project.Name}“ geöffnet. Leertaste startet GPU-Wiedergabe.");
        }
        catch (Exception ex)
        {
            Announce($"Projekt konnte nicht geöffnet werden: {ex.Message}", isError: true);
        }
    }

    /// <summary>Loads the current draft into the monitor. Returns false when the validator blocks the preview.</summary>
    private bool ReloadPlayback(int keepFrame, bool autoPlay)
    {
        if (_project?.Draft is null || _project.Synchronization is null)
            return false;

        string? blackPath = null;
        string? silencePath = null;
        var (introCard, outroCard) = CardPreviews();
        var hasGaps = _project.Draft.Warnings.Count > 0
            || _project.Draft.Video.Any(c => c.Recording is null)
            || _project.Draft.Audio.Any(c => c.Recording is null)
            || (!_skipCuts && (ConcertDraftEngine.UncutVideo(_project).Any(c => c.Recording is null)
                || ConcertDraftEngine.BuildMasterAudio(_project.Synchronization).Any(c => c.Recording is null)))
            || introCard?.Alone == true || outroCard?.Alone == true // cards alone play silence
            || (_skipCuts && _project.Draft.AudioTracks is { Count: > 0 }); // free tracks start after silence
        if (hasGaps)
        {
            var placeholderDir = Path.Combine(Path.GetTempPath(), "FamilyVideoStudio", "placeholders");
            (blackPath, silencePath) = MpvEdlBuilder.EnsureGapPlaceholders(placeholderDir, _project.Synchronization.Fps);
        }

        try
        {
            _activeEdl = MpvEdlBuilder.Build(_project, _skipCuts, blackPath, silencePath, introCard, outroCard);
            _activeEdlDigest = _project.Draft.Digest;
        }
        catch (ConcertDraftValidationException ex)
        {
            _activeEdl = null;
            _activeEdlDigest = null;
            _mpv.Pause();
            MonitorHudText.Text = "Vorschau gesperrt: Schnittentwurf ungültig.";
            ShowPreviewBlocked(ex.Message);
            Announce($"Vorschau gesperrt, der Schnittentwurf ist ungültig: {ex.Message}", isError: true);
            return false;
        }
        ShowPreviewBlocked(null);
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var modeTag = _skipCuts ? "cut" : "original";
        var slot = (++_edlGeneration) & 1;
        var videoPath = Path.Combine(_edlDir!, $"{_project.Id}_video_{modeTag}_{slot}.edl");
        var audioPath = Path.Combine(_edlDir!, $"{_project.Id}_audio_{modeTag}_{slot}.edl");
        File.WriteAllText(videoPath, _activeEdl.VideoEdl, utf8NoBom);

        var hasAudioEntries = _activeEdl.AudioEdl.Contains('%');
        if (hasAudioEntries)
            File.WriteAllText(audioPath, _activeEdl.AudioEdl, utf8NoBom);

        var trackPaths = new List<string>();
        for (var i = 0; i < _activeEdl.TrackEdls.Count; i++)
        {
            var path = Path.Combine(_edlDir!, $"{_project.Id}_track{i + 1}.edl");
            File.WriteAllText(path, _activeEdl.TrackEdls[i], utf8NoBom);
            trackPaths.Add(path);
        }

        var seekSec = MpvEdlBuilder.MapOriginalFrameToOutputTime(_activeEdl.Segments, keepFrame, _project.Synchronization.Fps);
        if (_mpv.IsInitialized)
        {
            _mpv.LoadEdl(videoPath, hasAudioEntries ? audioPath : null, seekSeconds: seekSec, autoPlay: autoPlay, subtitlePath: WriteTitleSubtitles(),
                trackEdlPaths: trackPaths);
        }
        UpdateMonitorHud(keepFrame);
        ApplyLiveBrightnessForFrame(keepFrame);
        return true;
    }

    /// <summary>
    /// The libmpv monitor is a native child window that covers Avalonia overlays (airspace).
    /// While the preview is blocked it is hidden, so the reason and the way out stay visible.
    /// </summary>
    private void ShowPreviewBlocked(string? reason)
    {
        var blocked = reason is not null;
        PreviewBlockedBanner.IsVisible = blocked;
        PreviewBlockedText.Text = reason ?? "";
        VideoHost.IsVisible = !blocked;
    }

    private async void OnPreviewBlockedResyncClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            await ResynchronizeAsync("Projekt neu synchronisiert. Die Vorschau ist wieder verfügbar.");
        }
        catch (Exception ex)
        {
            Announce($"Neu synchronisieren fehlgeschlagen: {ex.Message}", isError: true);
        }
    }

    private void RebuildBrightnessPanel()
    {
        BrightnessPanel.Children.Clear();
        if (_project?.Draft is null)
        {
            ResetAllBrightnessBtn.IsEnabled = false;
            return;
        }

        foreach (var rec in _project.Recordings)
        {
            var currentVal = _liveBrightness.GetValueOrDefault(rec.Id, 0);
            var valueText = new TextBlock
            {
                Text = FormatBrightness(currentVal),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#5FD6BC")),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var slider = new Slider
            {
                Minimum = ConcertDraftEngine.BrightnessMin,
                Maximum = ConcertDraftEngine.BrightnessMax,
                Value = currentVal,
                TickFrequency = 5,
                IsSnapToTickEnabled = false,
            };

            var resetBtn = new Button
            {
                Content = "0 %",
                Padding = new Thickness(7, 2),
                FontSize = 11,
                IsEnabled = currentVal != 0,
            };

            slider.PropertyChanged += (_, args) =>
            {
                if (args.Property != Slider.ValueProperty) return;
                var rounded = (int)Math.Round(slider.Value);
                if (rounded == 0) _liveBrightness.Remove(rec.Id);
                else _liveBrightness[rec.Id] = rounded;
                valueText.Text = FormatBrightness(rounded);
                resetBtn.IsEnabled = rounded != 0;
                ResetAllBrightnessBtn.IsEnabled = _liveBrightness.Count > 0;
                ApplyLiveBrightnessForFrame(Timeline.PlayheadFrame);
                UpdateMonitorHud(Timeline.PlayheadFrame);
            };

            slider.PointerReleased += (_, _) => PersistBrightness();
            slider.LostFocus += (_, _) => PersistBrightness();

            resetBtn.Click += (_, _) =>
            {
                slider.Value = 0;
                PersistBrightness();
            };

            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            header.Children.Add(new TextBlock { Text = rec.Name, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(valueText, 1);
            valueText.Margin = new Thickness(0, 0, 8, 0);
            header.Children.Add(valueText);
            Grid.SetColumn(resetBtn, 2);
            header.Children.Add(resetBtn);

            BrightnessPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#22262A")),
                BorderBrush = new SolidColorBrush(Color.Parse("#2A2F34")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                Child = new StackPanel { Spacing = 4, Children = { header, slider } },
            });
        }
        ResetAllBrightnessBtn.IsEnabled = _liveBrightness.Count > 0;
    }

    private void PersistBrightness()
    {
        if (_project?.Draft is null) return;
        var normalized = ConcertDraftEngine.NormalizeBrightness(_liveBrightness, _project);
        var same = normalized.Count == _project.Draft.Brightness.Count
            && normalized.All(kv => _project.Draft.Brightness.TryGetValue(kv.Key, out var v) && v == kv.Value);
        if (same) return;

        try
        {
            ConcertDraftEngine.SetBrightness(_project, normalized);
            _store.SaveAtomic(_project);
            Announce("Helligkeit gespeichert (wirkt live und im Finalexport).");
        }
        catch (Exception ex)
        {
            Announce(ex.Message, isError: true);
        }
    }

    private string? RecordingAtFrame(int frame)
    {
        if (_project?.Draft is null) return null;
        if (_skipCuts)
            return _project.Draft.Video.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame)?.Recording;
        return _activeEdl?.Segments.FirstOrDefault(s => frame >= s.OriginalStartFrame && frame < s.OriginalEndFrame)?.RecordingId
            ?? _project.Draft.Video.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame)?.Recording;
    }

    private void ApplyLiveBrightnessForFrame(int frame)
    {
        if (_project?.Draft is null) return;
        var recordingId = RecordingAtFrame(frame);
        var level = (!_originalBrightness && recordingId is not null)
            ? _liveBrightness.GetValueOrDefault(recordingId, 0)
            : 0;
        _mpv.SetBrightnessPercent(level, MpvEdlBuilder.BuildBrightnessGlslShader);
    }

    private void UpdateProjectHeader()
    {
        if (_project is null)
        {
            ProjectTitleBadge.Text = "Kein Projekt geöffnet";
            DurationBadge.Text = "Filmdauer —";
            CutLengthBadge.IsVisible = false;
            return;
        }
        ProjectTitleBadge.Text = _project.Name;
        if (_project.Draft is { } draft && _project.Synchronization is { } sync)
        {
            // Length of the exported film, including title cards that stand alone.
            var kept = (int)Math.Round(CardTiming.Of(draft, sync.Fps).TotalSeconds * sync.Fps);
            var total = sync.EndFrame - sync.StartFrame;
            CutLengthText.Text = $"Film {TimelineControl.FormatTime(kept, sync.Fps)}";
            ToolTip.SetTip(CutLengthBadge, $"Länge des fertigen Films inklusive Titelkarten. Original: {TimelineControl.FormatTime(total, sync.Fps)}");
            CutLengthBadge.IsVisible = true;
            DurationBadge.Text = _skipCuts
                ? $"Film {TimelineControl.FormatTime(kept, sync.Fps)} / {TimelineControl.FormatTime(total, sync.Fps)}"
                : $"Original {TimelineControl.FormatTime(total, sync.Fps)} (Schnitt {TimelineControl.FormatTime(kept, sync.Fps)})";
        }
        else
        {
            DurationBadge.Text = "Kein Schnittentwurf";
            CutLengthBadge.IsVisible = false;
        }
    }

    private bool IsConcertProject =>
        !string.Equals(_project?.Profile, "urlaub", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(_project?.Profile, "familie", StringComparison.OrdinalIgnoreCase);

    private void RemoveRange(int start, int end, string successMessage)
    {
        if (_project?.Draft is null) return;
        ExecuteDraftEdit(
            () => ConcertDraftEngine.ApplyCut(_project!, start, end, SelectedCutKind, allowUnlockMusic: !IsConcertProject),
            successMessage,
            focusFrame: end);
    }

    private void OnTimelineCutEdgeMoved(int cutIndex, bool isStartEdge, int newFrame)
    {
        ExecuteDraftEdit(
            () => ConcertDraftEngine.MoveCutEdge(_project!, cutIndex, isStartEdge, newFrame, SelectedCutKind, allowUnlockMusic: !IsConcertProject),
            "Schnittkante verschoben.",
            focusFrame: newFrame);
    }

    private void UpdateMonitorHud(int frame)
    {
        if (_project?.Draft is null || _project.Synchronization is null)
        {
            MonitorHudText.Text = "Bereit";
            OriginalOverlayPanel.IsVisible = false;
            return;
        }
        var sync = _project.Synchronization;
        var clip = _project.Draft.Video.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame);
        var recordingId = RecordingAtFrame(frame);
        var camName = recordingId is not null
            ? (_project.Recordings.FirstOrDefault(r => r.Id == recordingId)?.Name ?? "Aufnahme")
            : "Entfernt / Lücke";
        var level = recordingId is not null ? _liveBrightness.GetValueOrDefault(recordingId, 0) : 0;
        var bright = _originalBrightness ? " · Helligkeit: Vorher" : (level != 0 ? $" · Helligkeit {FormatBrightness(level)}" : "");
        var inCut = _project.Draft.Cuts.Any(c => frame >= c.StartFrame && frame < c.EndFrame);
        var mode = _skipCuts ? "Gekürzt" : "Original";
        var reasonNote = clip is not null && _aiReasons.TryGetValue(clip.StartFrame, out var r) && !string.IsNullOrWhiteSpace(r)
            ? $" · KI: {r}" : "";
        MonitorHudText.Text = $"{camName} · {TimelineControl.FormatTime(frame, sync.Fps)} · {mode}{bright}{reasonNote}";

        OriginalOverlayPanel.IsVisible = !_skipCuts;
        if (!_skipCuts)
        {
            if (inCut)
            {
                OriginalStatusPill.Background = new SolidColorBrush(Color.Parse("#33291A"));
                OriginalStatusPill.BorderBrush = new SolidColorBrush(Color.Parse("#FFC266"));
                OriginalStatusText.Text = "Nicht im Film";
                OriginalQuickToggleBtn.Content = "Aufnehmen";
                OriginalInspectBtn.IsVisible = true;
            }
            else
            {
                OriginalStatusPill.Background = new SolidColorBrush(Color.Parse("#1F5A4E"));
                OriginalStatusPill.BorderBrush = new SolidColorBrush(Color.Parse("#1F5A4E"));
                OriginalStatusText.Text = "Im Film";
                OriginalQuickToggleBtn.Content = "Entfernen";
                OriginalInspectBtn.IsVisible = false;
            }
            OriginalQuickToggleBtn.IsEnabled = !_busy;
            OriginalInspectBtn.IsEnabled = !_busy;
        }
    }

    private void OnOriginalQuickToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        var frame = Timeline.PlayheadFrame;
        if (_project.Draft.Cuts.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame) is { } cut)
        {
            OnTimelineRestoreCutRequested(cut.StartFrame, cut.EndFrame);
        }
        else if (ConcertDraftEngine.ShotAt(_project, frame) is { } shot)
        {
            RemoveRange(shot.Start, shot.End, "Clip aus dem Schnitt entfernt.");
        }
    }

    private async void OnOriginalInspectCutClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        var frame = Timeline.PlayheadFrame;
        if (_project.Draft.Cuts.FirstOrDefault(c => frame >= c.StartFrame && frame < c.EndFrame) is { } cut)
            await OpenCutInspectorAsync(cut.StartFrame, cut.EndFrame);
    }

    private void UpdateCutButtons()
    {
        var hasDraft = _project?.Draft is not null && _project.Synchronization is not null;
        var hasSel = Timeline.Selection.HasValue;

        PlayPauseBtn.IsEnabled = hasDraft && !_busy;
        JumpStartBtn.IsEnabled = hasDraft && !_busy;
        Back5Btn.IsEnabled = hasDraft && !_busy;
        Back1Btn.IsEnabled = hasDraft && !_busy;
        BackFrameBtn.IsEnabled = hasDraft && !_busy;
        FwdFrameBtn.IsEnabled = hasDraft && !_busy;
        Fwd1Btn.IsEnabled = hasDraft && !_busy;
        Fwd5Btn.IsEnabled = hasDraft && !_busy;
        CheckCutBtn.IsEnabled = hasDraft && !_busy && (_project?.Draft?.Cuts.Count ?? 0) > 0;

        TrimStartHereBtn.IsEnabled = hasDraft && !_busy;
        TrimEndHereBtn.IsEnabled = hasDraft && !_busy;
        SetInBtn.IsEnabled = hasDraft && !_busy;
        SetOutBtn.IsEnabled = hasDraft && !_busy;
        CutSelectionBtn.IsEnabled = hasDraft && hasSel && !_busy;
        ClearSelectionBtn.IsEnabled = hasDraft && hasSel && !_busy;
        InspectRangeBtn.IsEnabled = hasDraft && !_busy && (hasSel || (_project?.Draft?.Cuts.Count ?? 0) > 0);
        ProtectMusicBtn.IsEnabled = hasDraft && hasSel && !_busy;
        SplitBtn.IsEnabled = hasDraft && !_busy;
        UndoBtn.IsEnabled = hasDraft && _history.UndoCount > 0 && !_busy;
        UndoBtn.Content = _history.UndoCount > 0 ? $"↩ Rückgängig ({_history.UndoCount})" : "↩ Rückgängig";
        RedoBtn.IsEnabled = hasDraft && _history.RedoCount > 0 && !_busy;
        RedoBtn.Content = _history.RedoCount > 0 ? $"↪ Wiederholen ({_history.RedoCount})" : "↪ Wiederholen";
        ZoomSelectionBtn.IsEnabled = hasDraft && hasSel;
        ApplySmartCutBtn.IsEnabled = hasDraft && !_busy;
        RebuildCatalogBtn.IsEnabled = hasDraft && _aiOnline && !_busy;
        UpdateSyncPanelLock();
        UpdateApprovalUi(hasDraft);
    }

    private void UpdateApprovalUi(bool hasDraft)
    {
        var approved = hasDraft && ConcertDraftEngine.IsExportApproved(_project!);
        var hasGaps = hasDraft && _project!.Draft!.Warnings.Count > 0;
        ApproveBtn.Content = hasGaps ? "Unvollständig freigeben" : "Fassung freigeben";
        ApproveBtn.IsEnabled = hasDraft && !approved && !_busy;
        ExportBtn.IsEnabled = approved && !_busy;
        SaveAsBtn.IsEnabled = _project is not null && !_busy;
        VersionsBtn.IsEnabled = _project is not null && !_busy;
        IntroCardBtn.IsEnabled = hasDraft && !_busy;
        OutroCardBtn.IsEnabled = hasDraft && !_busy;
        TransitionsBtn.IsEnabled = hasDraft && !_busy;
        AudioTracksBtn.IsEnabled = hasDraft && !_busy;

        if (!hasDraft)
        {
            ApprovalBadge.Text = "Freigabe —";
            ApprovalBadge.Foreground = new SolidColorBrush(Color.Parse("#98A1A3"));
            return;
        }
        var lastExport = _project!.FinalExport is { } fe && fe.Digest == _project.Draft!.Digest ? fe : null;
        ApprovalBadge.Text = (approved, lastExport) switch
        {
            (true, not null) => $"Exportiert: {Path.GetFileName(lastExport.Path)}",
            (true, null) => _project.ExportApproval!.Mode == ApprovalMode.Incomplete ? "Unvollständig freigegeben" : "Freigegeben",
            _ when !ConcertDraftEngine.IsPreviewChecked(_project) => "Nicht freigegeben · Vorschau abspielen",
            _ => "Nicht freigegeben",
        };
        ApprovalBadge.Foreground = new SolidColorBrush(Color.Parse(approved ? "#5FD6BC" : "#FFC266"));
    }

    private async void OnApproveClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        var incomplete = _project.Draft.Warnings.Count > 0;
        if (incomplete)
        {
            var gaps = ConcertDraftEngine.DescribeSourceGaps(_project);
            var confirmed = await ConfirmAsync(
                "Als unvollständig freigeben",
                "Diese Schnittfassung hat Quelllücken. Im Export bleiben diese Stellen schwarz oder still. Zeiten im Original:",
                gaps,
                "Als unvollständig freigeben");
            if (!confirmed || _project?.Draft is null) return;
        }
        try
        {
            ConcertDraftEngine.ApproveExport(_project, incomplete);
            _store.SaveAtomic(_project);
            Announce(incomplete
                ? "Geprüfte Fassung als unvollständig freigegeben. Finalexport ist jetzt möglich."
                : "Geprüfte Fassung freigegeben. Finalexport ist jetzt möglich.");
        }
        catch (Exception ex)
        {
            Announce($"Freigabe fehlgeschlagen: {ex.Message}", isError: true);
        }
        UpdateCutButtons();
    }

    private async Task<bool> ConfirmAsync(string title, string message, IReadOnlyList<string> items, string confirmText)
    {
        var confirmed = false;
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(12, 0, 0, 0) };
        foreach (var item in items)
            list.Children.Add(new TextBlock { Text = $"• {item}" });
        var confirmBtn = new Button { Content = confirmText, Classes = { "accent" } };
        confirmBtn.Click += (_, _) => { confirmed = true; dialog.Close(); };
        var cancelBtn = new Button { Content = "Abbrechen" };
        cancelBtn.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new ScrollViewer { MaxHeight = 240, Content = list },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelBtn, confirmBtn },
                },
            },
        };
        await dialog.ShowDialog(this);
        return confirmed;
    }

    private void ExecuteDraftEdit(Action editAction, string successMessage, int? focusFrame = null)
    {
        if (_project?.Draft is null || _project.Synchronization is null) return;
        var snapshot = ConcertDraftEngine.CaptureSnapshot(_project.Draft);
        var wasPlaying = !_mpv.IsPaused;
        _mpv.Pause();
        try
        {
            editAction();
            _store.SaveAtomic(_project);
            _history.Record(snapshot);
            Timeline.SetProject(_project);
            UpdateProjectHeader();
            UpdateCutButtons();
            var target = focusFrame ?? Timeline.PlayheadFrame;
            ReloadPlayback(keepFrame: target, autoPlay: wasPlaying);
            Announce(successMessage);
        }
        catch (Exception ex)
        {
            // Roll back in-memory state if validation failed.
            ConcertDraftEngine.RestoreSnapshot(_project, snapshot);
            Announce(ex.Message, isError: true);
        }
    }

    private string SelectedCutKind =>
        (CutKindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "break";

    private void OnMpvPositionChanged(double outputSec)
    {
        if (_activeEdl is null || _project?.Synchronization is null) return;
        var (origFrame, _) = MpvEdlBuilder.MapOutputTimeToOriginal(_activeEdl.Segments, outputSec, _project.Synchronization.Fps);
        ApplyLiveBrightnessForFrame(origFrame);
        Dispatcher.UIThread.Post(() =>
        {
            Timeline.PlayheadFrame = origFrame;
            UpdateMonitorHud(origFrame);
        });
    }

    private void OnMpvPauseChanged(bool paused)
    {
        Dispatcher.UIThread.Post(() =>
        {
            PlayPauseBtn.Content = paused ? "▶ Abspielen" : "⏸ Pause";
            if (!paused)
                MarkPreviewIfCurrent();
        });
    }

    /// <summary>
    /// US 28: playing the EDL of the current draft counts as its checked preview. With cuts only the shortened
    /// version (the one that will be exported) counts.
    /// </summary>
    private void MarkPreviewIfCurrent()
    {
        if (_project?.Draft is not { } draft || _activeEdl is null || _activeEdlDigest != draft.Digest
            || ConcertDraftEngine.IsPreviewChecked(_project) || (!_skipCuts && draft.Cuts.Count > 0))
            return;
        try
        {
            ConcertDraftEngine.MarkPreviewChecked(_project);
            _store.SaveAtomic(_project);
            UpdateCutButtons();
        }
        catch (Exception ex)
        {
            Announce($"Vorschau konnte nicht als geprüft vermerkt werden: {ex.Message}", isError: true);
        }
    }

    private void OnTimelineSeekRequested(int frame)
    {
        if (_activeEdl is null || _project?.Synchronization is null) return;
        var sec = MpvEdlBuilder.MapOriginalFrameToOutputTime(_activeEdl.Segments, frame, _project.Synchronization.Fps);
        _mpv.SeekAbsolute(sec);
        ApplyLiveBrightnessForFrame(frame);
        UpdateMonitorHud(frame);
    }

    private void OnTimelineTrimEdgeRequested(string edge, int frame)
    {
        ExecuteDraftEdit(
            () => ConcertDraftEngine.TrimEdge(_project!, edge, frame, SelectedCutKind),
            edge == "start" ? "Anfang angepasst." : "Ende angepasst.",
            focusFrame: frame);
    }

    private void OnTimelineRestoreCutRequested(int start, int end)
    {
        ExecuteDraftEdit(
            () => ConcertDraftEngine.RestoreCut(_project!, start, end),
            "Entfernten Bereich wiederhergestellt.",
            focusFrame: start);
    }

    private async void OnInspectRangeClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        int start, end;
        if (Timeline.Selection is { } sel)
        {
            (start, end) = (sel.Start, sel.End);
        }
        else if (_project.Draft.Cuts.FirstOrDefault(c => Timeline.PlayheadFrame >= c.StartFrame && Timeline.PlayheadFrame < c.EndFrame) is { } currentCut)
        {
            (start, end) = (currentCut.StartFrame, currentCut.EndFrame);
        }
        else if (_project.Draft.Cuts.Count > 0)
        {
            var playhead = Timeline.PlayheadFrame;
            var bestCut = _project.Draft.Cuts
                .OrderBy(c => Math.Min(Math.Abs(c.StartFrame - playhead), Math.Abs(c.EndFrame - playhead)))
                .First();
            (start, end) = (bestCut.StartFrame, bestCut.EndFrame);
        }
        else
        {
            Announce("Markiere zuerst einen Bereich oder erstelle eine Kürzung.");
            return;
        }
        await OpenCutInspectorAsync(start, end);
    }

    private async Task OpenCutInspectorAsync(int startFrame, int endFrame)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        _mpv.Pause();
        if (_cachedCatalog is null || _cachedCatalog.SyncDigest != _project.Draft.SyncDigest)
            _cachedCatalog = AiSceneCatalogBuilder.TryLoadCached(_store.DirectoryPath, _project);
        if (_cachedAnalysis is null || _cachedAnalysis.SyncDigest != _project.Draft.SyncDigest)
            _cachedAnalysis = MediaSignalAnalyzer.TryLoadCached(_store.DirectoryPath, _project.Id, _project.Draft.SyncDigest);

        var dialog = new CutInspectorDialog(
            _project,
            startFrame,
            endFrame,
            _cachedCatalog,
            _cachedAnalysis,
            _aiClient,
            ActiveAiModel,
            _aiOnline,
            restoreClips: spans =>
            {
                if (spans.Count == 0) return;
                ExecuteDraftEdit(
                    () => ConcertDraftEngine.RestoreCuts(_project!, spans),
                    spans.Count == 1 ? "Clip in die Zeitleiste übernommen." : $"{spans.Count} Clips in die Zeitleiste übernommen.",
                    focusFrame: spans.Min(s => s.Start));
            },
            previewFrame: frame =>
            {
                Timeline.PlayheadFrame = frame;
                var inCut = _project.Draft.Cuts.Any(c => frame >= c.StartFrame && frame < c.EndFrame);
                if (_skipCuts && inCut)
                {
                    _skipCuts = false;
                    UpdateModeButtons();
                    ReloadPlayback(keepFrame: frame, autoPlay: false);
                }
                else
                {
                    OnTimelineSeekRequested(frame);
                }
            });
        await dialog.ShowDialog(this);
    }

    private void OnTimelineSwitchRecordingRequested(int frame, string recordingId)
    {
        var name = _project?.Recordings.FirstOrDefault(r => r.Id == recordingId)?.Name ?? "Kamera";
        ExecuteDraftEdit(
            () => ConcertDraftEngine.ReplaceClipAtFrame(_project!, frame, recordingId),
            $"Perspektive auf „{name}“ gewechselt.",
            focusFrame: frame);
    }

    private void OnTimelineRollingEditPreview(MediaSpan leftClip, MediaSpan rightClip, int boundaryFrame)
    {
        if (_project?.Synchronization is null) return;
        _mpv.Pause();
        VideoHost.IsVisible = false;
        DualPreviewGrid.IsVisible = true;

        var report = _project.Synchronization;
        var fps = report.Fps;
        var leftName = leftClip.Recording is not null
            ? (_project.Recordings.FirstOrDefault(r => r.Id == leftClip.Recording)?.Name ?? "Kamera")
            : "Bildlücke";
        var rightName = rightClip.Recording is not null
            ? (_project.Recordings.FirstOrDefault(r => r.Id == rightClip.Recording)?.Name ?? "Kamera")
            : "Bildlücke";
        var timeStr = TimelineControl.FormatTime(boundaryFrame, fps);
        LeftPreviewBadge.Text = $"DAVOR · {leftName} · {timeStr}";
        RightPreviewBadge.Text = $"DANACH · {rightName} · {timeStr}";
        MonitorHudText.Text = $"Übergang verschieben · {leftName} → {rightName} · {timeStr}";

        var leftBright = (!_originalBrightness && leftClip.Recording is not null)
            ? _liveBrightness.GetValueOrDefault(leftClip.Recording, 0) : 0;
        var rightBright = (!_originalBrightness && rightClip.Recording is not null)
            ? _liveBrightness.GetValueOrDefault(rightClip.Recording, 0) : 0;

        if (ResolveClipSourceAndSeek(report, leftClip, Math.Max(leftClip.StartFrame, boundaryFrame - 1)) is { } leftTarget)
        {
            _pendingLeftPreview = (leftTarget.Path, leftTarget.Seek, leftBright);
            if (_leftMpv.IsInitialized)
            {
                _leftMpv.SetBrightnessPercent(leftBright, MpvEdlBuilder.BuildBrightnessGlslShader);
                _leftMpv.PreviewSourceAt(leftTarget.Path, leftTarget.Seek);
            }
        }

        if (ResolveClipSourceAndSeek(report, rightClip, boundaryFrame) is { } rightTarget)
        {
            _pendingRightPreview = (rightTarget.Path, rightTarget.Seek, rightBright);
            if (_rightMpv.IsInitialized)
            {
                _rightMpv.SetBrightnessPercent(rightBright, MpvEdlBuilder.BuildBrightnessGlslShader);
                _rightMpv.PreviewSourceAt(rightTarget.Path, rightTarget.Seek);
            }
        }
    }

    private static (string Path, double Seek)? ResolveClipSourceAndSeek(SyncReport report, MediaSpan clip, int frame)
    {
        if (clip.Recording is null || clip.SourceIndex is null) return null;
        if (!report.Recordings.TryGetValue(clip.Recording, out var sources) || clip.SourceIndex.Value >= sources.Count)
            return null;
        var src = sources[clip.SourceIndex.Value];
        var rate = src.Rate > 0 ? src.Rate : 1.0;
        var seek = Math.Clamp((frame / (double)report.Fps - src.OffsetSeconds) / rate,
            0.0, Math.Max(0.0, src.Duration - 1.0 / report.Fps));
        return (src.Path, seek);
    }

    private void OnTimelineRollingEditEnded()
    {
        DualPreviewGrid.IsVisible = false;
        VideoHost.IsVisible = true;
    }

    private void OnTimelineRollingEditCommitted(int leftClipIndex, int newBoundaryFrame)
    {
        ExecuteDraftEdit(
            () => ConcertDraftEngine.MoveCutBoundary(_project!, leftClipIndex, newBoundaryFrame),
            "Übergang verschoben.",
            focusFrame: newBoundaryFrame);
    }

    private void OnPlayPauseClick(object? sender, RoutedEventArgs e)
    {
        if (!_mpv.IsInitialized)
        {
            Announce("libmpv-2.dll fehlt – keine Videowiedergabe verfügbar.", isError: true);
            return;
        }
        _mpv.TogglePause();
    }

    private void OnJumpStartClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null) return;
        var target = _skipCuts
            ? ConcertDraftEngine.LeadingCutEnd(_project.Draft, _project.Synchronization)
            : _project.Synchronization.StartFrame;
        Timeline.PlayheadFrame = target;
        OnTimelineSeekRequested(target);
    }

    private void OnStepClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Synchronization is null || sender is not Button btn) return;
        if (!int.TryParse(btn.Tag?.ToString(), out var seconds)) return;
        var sync = _project.Synchronization;
        var next = Math.Clamp(Timeline.PlayheadFrame + seconds * sync.Fps, sync.StartFrame, sync.EndFrame - 1);
        Timeline.PlayheadFrame = next;
        OnTimelineSeekRequested(next);
    }

    private void OnFrameStepClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out var dir)) return;
        _mpv.FrameStep(dir);
    }

    private void OnCheckCutClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _project.Draft.Cuts.Count == 0) return;
        var sync = _project.Synchronization;
        var playhead = Timeline.PlayheadFrame;
        var nearest = _project.Draft.Cuts
            .OrderBy(c => Math.Abs((c.StartFrame > sync.StartFrame ? c.StartFrame : c.EndFrame) - playhead))
            .First();
        var anchor = nearest.StartFrame > sync.StartFrame ? nearest.StartFrame : nearest.EndFrame;
        var preRoll = Math.Max(sync.StartFrame, anchor - 2 * sync.Fps);
        if (!_skipCuts)
        {
            _skipCuts = true;
            UpdateModeButtons();
            ReloadPlayback(keepFrame: preRoll, autoPlay: true);
        }
        else
        {
            Timeline.PlayheadFrame = preRoll;
            OnTimelineSeekRequested(preRoll);
            _mpv.Play();
        }
        Announce("Schnittprüfung gestartet (2 s Vorlauf über die Schnittkante).");
    }

    private void OnModeCutClick(object? sender, RoutedEventArgs e)
    {
        if (_skipCuts) return;
        _skipCuts = true;
        UpdateModeButtons();
        PersistProjectEditSettings();
        ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: !_mpv.IsPaused);
        Announce("Ansicht: Gekürzt (Schnittfassung).");
    }

    private void OnModeUncutClick(object? sender, RoutedEventArgs e)
    {
        if (!_skipCuts) return;
        _skipCuts = false;
        UpdateModeButtons();
        PersistProjectEditSettings();
        ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: !_mpv.IsPaused);
        Announce("Ansicht: Original (alle entfernten Bereiche werden mit abgespielt).");
    }

    private void UpdateModeButtons()
    {
        ModeCutBtn.Classes.Set("active-toggle", _skipCuts);
        ModeUncutBtn.Classes.Set("active-toggle", !_skipCuts);
        Timeline.ShowOriginal = !_skipCuts;
        Timeline.FilmView = _skipCuts;
        SectionLegendPanel.IsVisible = !_skipCuts;
        UpdateProjectHeader();
    }

    private void OnBrightAfterClick(object? sender, RoutedEventArgs e)
    {
        _originalBrightness = false;
        BrightAfterBtn.Classes.Set("active-toggle", true);
        BrightBeforeBtn.Classes.Set("active-toggle", false);
        ApplyLiveBrightnessForFrame(Timeline.PlayheadFrame);
        UpdateMonitorHud(Timeline.PlayheadFrame);
    }

    private void OnBrightBeforeClick(object? sender, RoutedEventArgs e)
    {
        _originalBrightness = true;
        BrightAfterBtn.Classes.Set("active-toggle", false);
        BrightBeforeBtn.Classes.Set("active-toggle", true);
        ApplyLiveBrightnessForFrame(Timeline.PlayheadFrame);
        UpdateMonitorHud(Timeline.PlayheadFrame);
    }

    private void OnTrimStartHereClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null) return;
        var target = Timeline.PlayheadFrame;
        var currentIn = ConcertDraftEngine.LeadingCutEnd(_project.Draft, _project.Synchronization);
        if (target <= currentIn)
        {
            Announce("Setze den Abspielkopf hinter den aktuellen Anfang.");
            return;
        }
        OnTimelineTrimEdgeRequested("start", target);
    }

    private void OnTrimEndHereClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null) return;
        var target = Timeline.PlayheadFrame;
        var currentOut = ConcertDraftEngine.TrailingCutStart(_project.Draft, _project.Synchronization);
        if (target >= currentOut)
        {
            Announce("Setze den Abspielkopf vor das aktuelle Ende.");
            return;
        }
        OnTimelineTrimEdgeRequested("end", target);
    }

    private void OnSetInClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Synchronization is null) return;
        var sync = _project.Synchronization;
        var start = Timeline.PlayheadFrame;
        var end = Timeline.Selection is { } sel && sel.End > start
            ? sel.End
            : Math.Min(sync.EndFrame, start + sync.Fps);
        if (start < end) Timeline.SetSelection(start, end);
    }

    private void OnSetOutClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Synchronization is null) return;
        var sync = _project.Synchronization;
        var end = Math.Min(sync.EndFrame, Timeline.PlayheadFrame + 1);
        var start = Timeline.Selection is { } sel && sel.Start < end
            ? sel.Start
            : Math.Max(sync.StartFrame, end - sync.Fps);
        if (start < end) Timeline.SetSelection(start, end);
    }

    private void OnCutSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (Timeline.Selection is not { } sel) return;
        Timeline.SetSelection(null, null);
        RemoveRange(sel.Start, sel.End, "Ausgewählter Bereich entfernt.");
    }

    private void OnClearSelectionClick(object? sender, RoutedEventArgs e) => Timeline.SetSelection(null, null);

    private void OnProtectMusicClick(object? sender, RoutedEventArgs e)
    {
        if (Timeline.Selection is not { } sel) return;
        ExecuteDraftEdit(
            () => ConcertDraftEngine.LabelSection(_project!, sel.Start, sel.End, "music"),
            "Bereich als geschützte Musik markiert.");
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e) => StepHistory(redo: false);

    private void OnRedoClick(object? sender, RoutedEventArgs e) => StepHistory(redo: true);

    /// <summary>Undo or redo one draft edit. The current state goes onto the opposite stack (Ticket 13).</summary>
    private void StepHistory(bool redo)
    {
        if (_project?.Draft is null || _busy) return;
        CommitPendingTitleEdit(); // a title change still waiting for its pause in typing is undone as one step
        var current = ConcertDraftEngine.CaptureSnapshot(_project.Draft);
        DraftSnapshot target;
        if (!(redo ? _history.TryRedo(current, out target) : _history.TryUndo(current, out target))) return;
        _mpv.Pause();
        try
        {
            ConcertDraftEngine.RestoreSnapshot(_project, target);
            _store.SaveAtomic(_project);
            Timeline.SetProject(_project);
            UpdateProjectHeader();
            UpdateCutButtons();
            ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: false);
            if (_project.Draft.Titles?.Any(t => t.Id == Timeline.SelectedTitleId) != true) Timeline.SelectTitle(null);
            ShowTitlePanel(Timeline.SelectedTitleId);
            Announce(redo ? "Änderung wiederhergestellt." : "Letzte Änderung rückgängig gemacht.");
        }
        catch (Exception ex)
        {
            ConcertDraftEngine.RestoreSnapshot(_project, current);
            if (redo) _history.CancelRedo(target);
            else _history.CancelUndo(target);
            UpdateCutButtons();
            Announce(ex.Message, isError: true);
        }
    }

    private void OnResetAllBrightnessClick(object? sender, RoutedEventArgs e)
    {
        _liveBrightness.Clear();
        RebuildBrightnessPanel();
        PersistBrightness();
        ApplyLiveBrightnessForFrame(Timeline.PlayheadFrame);
        UpdateMonitorHud(Timeline.PlayheadFrame);
    }

    private async void OnNewProjectClick(object? sender, RoutedEventArgs e)
    {
        _mpv.Pause();
        var dialog = new NewProjectDialog(_store);
        await dialog.ShowDialog(this);
        if (dialog.CreatedProject is { } created)
        {
            RefreshProjectList();
            OpenProject(created.Id);
            // Automatically pick a matching Smart-Cut preset for vacation/family projects.
            if (created.Profile == "urlaub") SelectPresetById("vacation-highlights");
            else if (created.Profile == "familie") SelectPresetById("family-event");
            PersistProjectEditSettings();
            Announce($"Neues Projekt „{created.Name}“ angelegt und synchronisiert.");
        }
    }

    private void OnCancelAnalysisClick(object? sender, RoutedEventArgs e)
    {
        _analysisCts?.Cancel();
    }

    private async void OnPickFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Projektordner wählen",
            AllowMultiple = false,
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        SwitchProjectsDirectory(path, persist: !_hasProjectsDirCliOverride);
    }

    private void SwitchProjectsDirectory(string path, bool persist)
    {
        _store = new ProjectStore(path);
        if (persist)
        {
            _settings.ProjectsDirectory = path;
            _settingsStore.Save(_settings);
        }
        _project = null;
        Timeline.SetProject(null);
        RefreshProjectList();
        RebuildBrightnessPanel();
        RebuildMulticamPanel();
        UpdateProjectHeader();
        UpdateCutButtons();
        Announce($"Projektordner gewechselt: {path}");
    }

    private void OnRefreshProjectsClick(object? sender, RoutedEventArgs e)
    {
        RefreshProjectList();
        Announce("Projektliste aktualisiert.");
    }

    private async void OnRebuildCatalogClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;
        if (string.IsNullOrWhiteSpace(ActiveAiModel))
        {
            Announce("Wähle zuerst in den Einstellungen (⚙) ein lokales Vision-Modell aus.", isError: true);
            return;
        }
        await RunAnalysisAndCutAsync(forceRebuildCatalog: true, runDirectorOnly: false);
    }

    private async void OnApplySmartCutClick(object? sender, RoutedEventArgs e)
    {
        await RunAnalysisAndCutAsync(forceRebuildCatalog: false, runDirectorOnly: true);
    }

    /// <summary>Thinking models (e.g. qwen3-vl) return nothing for the long direction prompt; use an installed model without thinking.</summary>
    private async Task<string> PickDirectorModelAsync(string selected, CancellationToken ct)
    {
        var (installed, caps) = await InstalledModelCapabilitiesAsync(ct);
        return OllamaClient.PickDirectorModel(selected, installed, caps);
    }

    /// <summary>Thinking models overflow their context with several images; the scene analysis uses a vision model without thinking.</summary>
    private async Task<string> PickVisionModelAsync(string selected, CancellationToken ct)
    {
        var (installed, caps) = await InstalledModelCapabilitiesAsync(ct);
        return OllamaClient.PickVisionModel(selected, installed, caps);
    }

    private async Task<(List<string> Installed, Dictionary<string, IReadOnlyList<string>> Caps)> InstalledModelCapabilitiesAsync(CancellationToken ct)
    {
        var installed = _availableModels.ToList();
        var caps = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var model in installed)
        {
            caps[model] = _modelCapabilities.TryGetValue(model, out var cached)
                ? cached
                : await _aiClient.GetCapabilitiesAsync(model, ct);
        }
        return (installed, caps);
    }

    private async Task RunAnalysisAndCutAsync(bool forceRebuildCatalog, bool runDirectorOnly)
    {
        if (_project?.Draft is null || _project.Synchronization is null || _busy) return;

        var preset = SelectedPreset;
        var userPrompt = DirectorPromptBox.Text?.Trim() ?? "";
        var selectedModel = ActiveAiModel;
        var isCustomPrompt = !string.IsNullOrWhiteSpace(userPrompt)
            && !string.Equals(userPrompt, preset.DefaultPrompt.Trim(), StringComparison.Ordinal);
        var wantsAi = forceRebuildCatalog
            || (_aiOnline && (!string.IsNullOrWhiteSpace(userPrompt) || _cachedCatalog is not null))
            || isCustomPrompt;

        if (wantsAi && (!_aiOnline || string.IsNullOrWhiteSpace(selectedModel)))
        {
            var ready = await OpenSettingsDialogAsync();
            selectedModel = ActiveAiModel;
            if (!ready || string.IsNullOrWhiteSpace(selectedModel))
            {
                Announce("KI-Einrichtung nicht abgeschlossen. Lasse das Prompt-Feld leer für den schnellen Standard-Smart-Schnitt.", isError: true);
                return;
            }
        }

        double? targetSeconds = null;
        if (preset.Strategy == CutStrategy.CondenseHighlights && !string.IsNullOrWhiteSpace(TargetMinutesBox.Text))
        {
            var raw = TargetMinutesBox.Text.Trim().Replace(',', '.');
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var mins) || mins <= 0)
            {
                Announce("Gib eine gültige Zielzeit in Minuten ein (z. B. 15 oder 2,5).", isError: true);
                return;
            }
            targetSeconds = mins * 60.0;
        }

        _busy = true;
        _mpv.Pause();
        UpdateCutButtons();
        _analysisCts?.Dispose();
        _analysisCts = new CancellationTokenSource();
        var snapshot = ConcertDraftEngine.CaptureSnapshot(_project.Draft);
        try
        {
            var progress = new Progress<AnalysisProgress>(p =>
            {
                var text = p.FormatText();
                AnalysisProgressPanel.IsVisible = true;
                AnalysisProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                AnalysisProgressText.Text = text;
                Announce($"Analyse: {text}");
            });

            if (_cachedAnalysis is null || _cachedAnalysis.SyncDigest != _project.Draft.SyncDigest)
            {
                _cachedAnalysis = MediaSignalAnalyzer.TryLoadCached(_store.DirectoryPath, _project.Id, _project.Draft.SyncDigest);
            }
            if (_cachedAnalysis is null)
            {
                AnalysisProgressPanel.IsVisible = true;
                AnalysisProgressBar.Value = 0;
                AnalysisProgressText.Text = "Starte Signal-Analyse (nur beim ersten Mal, danach gespeichert) …";
                _cachedAnalysis = await MediaSignalAnalyzer.AnalyzeAsync(_project, progress, _analysisCts.Token);
                MediaSignalAnalyzer.SaveCached(_store.DirectoryPath, _project.Id, _cachedAnalysis);
            }
            EnsureSceneTrack(); // the scene track appears after the first analysis (Ticket 11)

            if (wantsAi && selectedModel is not null)
            {
                if (forceRebuildCatalog || _cachedCatalog is null || _cachedCatalog.SyncDigest != _project.Draft.SyncDigest)
                {
                    var selectedCaps = await _aiClient.GetCapabilitiesAsync(selectedModel, _analysisCts.Token);
                    var isVision = selectedCaps.Contains("vision", StringComparer.OrdinalIgnoreCase)
                        || OllamaClient.IsLikelyVisionModel(selectedModel);
                    if (isVision || forceRebuildCatalog)
                    {
                        AnalysisProgressPanel.IsVisible = true;
                        AnalysisProgressBar.Value = 0;
                        var visionModel = await PickVisionModelAsync(selectedModel, _analysisCts.Token);
                        AnalysisProgressText.Text = visionModel == selectedModel
                            ? $"Starte Vision-Szenenanalyse ({visionModel}) …"
                            : $"Starte Vision-Szenenanalyse ({visionModel}; {selectedModel} denkt bei Bildern zu lange) …";
                        _cachedCatalog = await AiSceneCatalogBuilder.BuildAsync(
                            _project, _cachedAnalysis, _aiClient, visionModel, progress, _analysisCts.Token);
                        AiSceneCatalogBuilder.SaveCached(_store.DirectoryPath, _project.Id, _cachedCatalog);
                        UpdateAiCatalogStatus();
                        UpdateTimelineScenes();
                    }
                }

                if (!runDirectorOnly)
                {
                    Announce($"KI-Szenenkatalog gespeichert ({_cachedCatalog?.Scenes.Count ?? 0} Szenen). Du kannst jetzt beliebige Regie-Prompts testen!");
                    return;
                }

                var directorModel = await PickDirectorModelAsync(selectedModel, _analysisCts.Token);
                AnalysisProgressPanel.IsVisible = true;
                AnalysisProgressBar.Value = 25;
                AnalysisProgressText.Text = directorModel == selectedModel
                    ? $"KI-Regie denkt nach ({directorModel}) …"
                    : $"KI-Regie denkt nach ({directorModel}; {selectedModel} denkt zu lange für die Regie) …";
                var aiResult = await AiDirectorEngine.ApplyAsync(
                    _project, preset, _cachedAnalysis, _cachedCatalog, userPrompt,
                    _aiClient, directorModel, targetSeconds, progress, _analysisCts.Token);
                _aiReasons = aiResult.ReasonsByStartFrame;
                DirectorHistory.Record(_project, userPrompt, preset, targetSeconds, aiResult); // Ticket 14
                _store.SaveAtomic(_project);
                _history.Record(snapshot);

                Timeline.SetSelection(null, null);
                Timeline.SetProject(_project);
                var inFrame = ConcertDraftEngine.LeadingCutEnd(_project.Draft, _project.Synchronization);
                Timeline.PlayheadFrame = Math.Min(_project.Synchronization.EndFrame - 1, inFrame);
                UpdateProjectHeader();
                ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: false);
                Announce($"{aiResult.Summary} (Strg+Z zum Rückgängigmachen)");
            }
            else
            {
                Announce($"Berechne Schnittabfolge ({preset.Name}) …");
                var result = SmartCutEngine.Apply(_project, preset, _cachedAnalysis, targetSeconds);
                _aiReasons = new Dictionary<int, string>();
                _store.SaveAtomic(_project);
                _history.Record(snapshot);

                Timeline.SetSelection(null, null);
                Timeline.SetProject(_project);
                var inFrame = ConcertDraftEngine.LeadingCutEnd(_project.Draft, _project.Synchronization);
                Timeline.PlayheadFrame = Math.Min(_project.Synchronization.EndFrame - 1, inFrame);
                UpdateProjectHeader();
                ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: false);
                Announce($"{result.Summary} (Strg+Z zum Rückgängigmachen)");
            }
        }
        catch (OperationCanceledException)
        {
            ConcertDraftEngine.RestoreSnapshot(_project, snapshot);
            Announce("Analyse abgebrochen.");
        }
        catch (ConcertDraftValidationException ex)
        {
            // The engines adopt a proposal only after validation, so the current draft is untouched.
            var source = wantsAi ? "KI-Vorschlag" : "Smart-Schnitt-Vorschlag";
            Announce($"{source} abgelehnt und nicht übernommen: {ex.Message}", isError: true);
        }
        catch (Exception ex)
        {
            ConcertDraftEngine.RestoreSnapshot(_project, snapshot);
            Announce($"Smart- / KI-Schnitt fehlgeschlagen: {ex.Message}", isError: true);
        }
        finally
        {
            AnalysisProgressPanel.IsVisible = false;
            _analysisCts?.Dispose();
            _analysisCts = null;
            _busy = false;
            UpdateCutButtons();
        }
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (_project?.Draft is null || _busy) return;
        _mpv.Pause();
        var dialog = new ExportDialog(_project, _project.ExportSettings, DefaultExportPath(_project));
        await dialog.ShowDialog(this);
        if (dialog.Result is not { } settings || _project?.Draft is null || _busy) return;

        _busy = true;
        UpdateCutButtons();
        _project.ExportSettings = settings;
        var started = DateTime.Now;
        var window = new ExportProgressWindow(settings);
        var shown = window.ShowDialog(this); // modal: the whole program is locked until the export ends
        Announce($"Export {settings.Width}×{settings.Height} ({settings.EncoderName}) wird aus den Originalen gerendert …");
        try
        {
            var progress = new Progress<ExportProgress>(window.Report);
            var info = await ConcertExporter.ExportMp4Async(_project, _store.DirectoryPath, settings, progress, window.Cancellation.Token);
            _store.SaveAtomic(_project);
            var took = DateTime.Now - started;
            Announce($"Export fertig nach {(int)took.TotalMinutes} min {took.Seconds:00} s: {info.Path}");
        }
        catch (OperationCanceledException)
        {
            _store.SaveAtomic(_project);
            Announce("Export abgebrochen. Es wurde keine Datei geschrieben.");
        }
        catch (Exception ex)
        {
            Announce($"Export fehlgeschlagen: {ex.Message}", isError: true);
        }
        finally
        {
            window.Finish();
            await shown;
            _busy = false;
            UpdateCutButtons();
        }
    }

    /// <summary>The user's Videos folder and the project name; the export dialog makes the name unique.</summary>
    private static string DefaultExportPath(ProjectDocument project)
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrEmpty(videos)) videos = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var name = string.Concat(project.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return Path.Combine(videos, (name.Length == 0 ? "Film" : name) + ".mp4");
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox or ComboBox) return;
        if (_project?.Draft is null || _project.Synchronization is null) return;

        if (HandleCameraKey(e))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space)
        {
            OnPlayPauseClick(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            if ((e.KeyModifiers & KeyModifiers.Alt) != 0) _mpv.FrameStep(-1);
            else StepSeconds((e.KeyModifiers & KeyModifiers.Shift) != 0 ? -5 : -1);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            if ((e.KeyModifiers & KeyModifiers.Alt) != 0) _mpv.FrameStep(1);
            else StepSeconds((e.KeyModifiers & KeyModifiers.Shift) != 0 ? 5 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.I)
        {
            OnSetInClick(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.O)
        {
            OnSetOutClick(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Timeline.SelectedTitleId is { } titleId)
        {
            DeleteTitle(titleId);
            e.Handled = true;
        }
        else if ((e.Key == Key.Delete || e.Key == Key.Back) && Timeline.Selection.HasValue)
        {
            OnCutSelectionClick(this, e);
            e.Handled = true;
        }
        else if ((e.KeyModifiers & KeyModifiers.Control) != 0
                 && (e.Key == Key.Y || (e.Key == Key.Z && (e.KeyModifiers & KeyModifiers.Shift) != 0)))
        {
            StepHistory(redo: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && (e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            StepHistory(redo: false);
            e.Handled = true;
        }
        else if (HandleTimelineZoomKey(e))
        {
            e.Handled = true;
        }
    }

    private void StepSeconds(int delta)
    {
        var sync = _project!.Synchronization!;
        var next = Math.Clamp(Timeline.PlayheadFrame + delta * sync.Fps, sync.StartFrame, sync.EndFrame - 1);
        Timeline.PlayheadFrame = next;
        OnTimelineSeekRequested(next);
    }

    private static string FormatBrightness(int value) =>
        value == 0 ? "0 %" : (value > 0 ? $"+{value} %" : $"−{Math.Abs(value)} %");

    private void Announce(string message, bool isError = false)
    {
        StatusText.Text = message;
        StatusText.Foreground = new SolidColorBrush(Color.Parse(isError ? "#F28B82" : "#98A1A3"));
    }
}
