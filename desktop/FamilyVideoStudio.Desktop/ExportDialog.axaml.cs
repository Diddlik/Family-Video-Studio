using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

/// <summary>Export settings like in CapCut or Media Encoder: presets plus every field to change by hand.</summary>
public partial class ExportDialog : Window
{
    private sealed record Preset(string Label, ExportSettings? Settings, bool OriginalSize = false);

    private sealed record Resolution(string Label, int Width, int Height)
    {
        public override string ToString() => Label;
    }

    private static readonly Preset Custom = new("Benutzerdefiniert", null);

    private static readonly Preset[] Presets =
    [
        new("Empfohlen · 1080p H.264", new ExportSettings()),
        new("YouTube · 1080p", new ExportSettings { VideoBitrateKbps = 12_000, AudioBitrateKbps = 384 }),
        new("YouTube · 4K", new ExportSettings { Width = 3840, Height = 2160, VideoBitrateKbps = 45_000, AudioBitrateKbps = 384 }),
        new("Klein zum Teilen · 720p", new ExportSettings { Width = 1280, Height = 720, Speed = ExportSpeed.Fast, AudioBitrateKbps = 128 }),
        new("Archiv · Originalauflösung H.265", new ExportSettings
        {
            Codec = ExportCodec.Hevc, Quality = ExportQuality.VeryHigh, Speed = ExportSpeed.Best, AudioBitrateKbps = 320,
        }, OriginalSize: true),
        Custom,
    ];

    private static readonly (int W, int H)[] StandardSizes = [(3840, 2160), (2560, 1440), (1920, 1080), (1280, 720), (854, 480)];

    private readonly ProjectDocument _project;
    private readonly double _seconds;
    private readonly int _fps;
    private (int Width, int Height)? _original;
    private readonly string? _wantedHardware;
    private readonly bool _firstExport;
    private bool _loading;

    public ExportSettings? Result { get; private set; }

    public ExportDialog() : this(new ProjectDocument(), null, "film.mp4") { }

    /// <param name="saved">The settings of the last export of this project, or null for the first one.</param>
    public ExportDialog(ProjectDocument project, ExportSettings? saved, string defaultPath)
    {
        InitializeComponent();
        _project = project;
        _firstExport = saved is null;
        saved ??= ExportSettings.Default;
        _wantedHardware = saved.Hardware;
        _fps = project.Synchronization?.Fps ?? 25;
        _seconds = (project.Draft?.Video.Sum(c => c.EndFrame - c.StartFrame) ?? 0) / (double)Math.Max(1, _fps);

        _loading = true;
        PresetBox.ItemsSource = Presets.Select(p => p.Label).ToList();
        EncoderBox.ItemsSource = new List<string> { "Prozessor (x264 / x265)", "Grafikkarte wird geprüft …" };
        BuildResolutions(saved.Width, saved.Height);
        Apply(saved);
        PathBox.Text = saved.OutputPath is { } last && Directory.Exists(Path.GetDirectoryName(last))
            ? UniquePath(Path.Combine(Path.GetDirectoryName(last)!, Path.GetFileName(defaultPath)))
            : UniquePath(defaultPath);
        PresetBox.SelectedIndex = Array.FindIndex(Presets, p => p.Settings is { } s && Same(s, saved) && !p.OriginalSize) is var i and >= 0
            ? i : Presets.Length - 1;
        _loading = false;
        UpdateSummary();

        foreach (var box in new[] { ResolutionBox, CodecBox, EncoderBox, QualityBox, SpeedBox, AudioBox })
            box.SelectionChanged += (_, _) => OnFieldChanged();
        PathBox.TextChanged += (_, _) => OnFieldChanged();
        BitrateBox.ValueChanged += (_, _) => OnFieldChanged();
        Opened += async (_, _) =>
        {
            try { await LoadSystemInfoAsync(); }
            catch (Exception ex) { ErrorText.Text = $"Systemprüfung fehlgeschlagen: {ex.Message}"; ErrorText.IsVisible = true; }
        };
    }

    /// <summary>Probes the sources for "Original" and tries the graphics card encoders; both take a moment.</summary>
    private async Task LoadSystemInfoAsync()
    {
        var hardwareTask = ExportEncoders.DetectHardwareAsync();
        var sizes = new List<(int, int)>();
        foreach (var path in _project.Synchronization?.Recordings.Values.SelectMany(s => s).Select(s => s.Path).Distinct() ?? [])
        {
            var probe = await MediaProbe.ProbeAsync(path);
            if (probe.VideoWidth is int w && probe.VideoHeight is int h) sizes.Add((w, h));
        }
        _original = ExportSettings.OriginalSize(sizes);

        var hardware = await hardwareTask;
        var current = Read();
        _loading = true;
        EncoderBox.ItemsSource = new[] { "Prozessor (x264 / x265) · beste Qualität je Megabyte" }
            .Concat(hardware.Select(h => $"Grafikkarte · {HardwareEncoder.DisplayName(h)} · deutlich schneller"))
            .ToList();
        EncoderBox.Tag = hardware;
        var preset = Presets[Math.Max(0, PresetBox.SelectedIndex)];
        if (preset.OriginalSize && _original is { } o)
            current = current with { Width = o.Width, Height = o.Height };
        BuildResolutions(current.Width, current.Height);
        // The first export of a project uses the graphics card when there is one: a concert takes minutes instead of an hour.
        SelectEncoder(_firstExport ? hardware.FirstOrDefault() : _wantedHardware);
        _loading = false;
        UpdateSummary();
    }

    private void BuildResolutions(int width, int height)
    {
        var list = new List<Resolution>();
        if (_original is { } o)
            list.Add(new Resolution($"Original · {o.Width} × {o.Height}", o.Width, o.Height));
        foreach (var (w, h) in StandardSizes)
            list.Add(new Resolution($"{h}p · {w} × {h}", w, h));
        if (!list.Any(r => r.Width == width && r.Height == height))
            list.Add(new Resolution($"{width} × {height}", width, height));
        ResolutionBox.ItemsSource = list;
        ResolutionBox.SelectedItem = list.First(r => r.Width == width && r.Height == height);
    }

    private void Apply(ExportSettings s)
    {
        if (ResolutionBox.ItemsSource is List<Resolution> list)
        {
            if (!list.Any(r => r.Width == s.Width && r.Height == s.Height)) BuildResolutions(s.Width, s.Height);
            ResolutionBox.SelectedItem = ((List<Resolution>)ResolutionBox.ItemsSource!).First(r => r.Width == s.Width && r.Height == s.Height);
        }
        SelectByTag(CodecBox, s.Codec);
        SelectByTag(QualityBox, s.VideoBitrateKbps is null ? s.Quality : "bitrate");
        if (s.VideoBitrateKbps is int kbps) BitrateBox.Value = kbps / 1000m;
        SelectByTag(SpeedBox, s.Speed);
        SelectByTag(AudioBox, s.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture));
        SelectEncoder(s.Hardware);
    }

    private void SelectEncoder(string? hardware)
    {
        var available = EncoderBox.Tag as IReadOnlyList<string> ?? [];
        var index = hardware is null ? -1 : available.ToList().IndexOf(hardware);
        EncoderBox.SelectedIndex = index + 1;
    }

    private ExportSettings Read()
    {
        var res = ResolutionBox.SelectedItem as Resolution;
        var available = EncoderBox.Tag as IReadOnlyList<string> ?? [];
        var encoderIndex = EncoderBox.SelectedIndex - 1;
        var quality = TagOf(QualityBox) ?? ExportQuality.Recommended;
        return new ExportSettings
        {
            Width = res?.Width ?? 1920,
            Height = res?.Height ?? 1080,
            Codec = TagOf(CodecBox) ?? ExportCodec.H264,
            Hardware = encoderIndex >= 0 && encoderIndex < available.Count ? available[encoderIndex] : null,
            Quality = quality == "bitrate" ? ExportQuality.Recommended : quality,
            VideoBitrateKbps = quality == "bitrate" ? (int)Math.Round((BitrateBox.Value ?? 12m) * 1000m) : null,
            Speed = TagOf(SpeedBox) ?? ExportSpeed.Balanced,
            AudioBitrateKbps = int.TryParse(TagOf(AudioBox), out var a) ? a : 192,
            OutputPath = string.IsNullOrWhiteSpace(PathBox.Text) ? null : PathBox.Text.Trim(),
        };
    }

    private void OnPresetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || PresetBox.SelectedIndex < 0) return;
        var preset = Presets[PresetBox.SelectedIndex];
        if (preset.Settings is not { } s) return;
        var keepHardware = Read().Hardware;
        if (preset.OriginalSize && _original is { } o) s = s with { Width = o.Width, Height = o.Height };
        _loading = true;
        Apply(s with { Hardware = keepHardware });
        _loading = false;
        UpdateSummary();
    }

    private void OnFieldChanged()
    {
        if (_loading) return;
        // A field changed by hand: the preset no longer describes the settings.
        _loading = true;
        var current = Read();
        var match = Array.FindIndex(Presets, p => p.Settings is { } s && Same(
            p.OriginalSize && _original is { } o ? s with { Width = o.Width, Height = o.Height } : s, current));
        PresetBox.SelectedIndex = match >= 0 ? match : Presets.Length - 1;
        _loading = false;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        BitratePanel.IsVisible = TagOf(QualityBox) == "bitrate";
        var s = Read();
        var time = TimeSpan.FromSeconds(_seconds);
        SummaryText.Text =
            $"{s.Width} × {s.Height} · {_fps} fps (wie Projekt) · {(s.Codec == ExportCodec.Hevc ? "H.265" : "H.264")} · " +
            $"Dauer {(int)time.TotalHours}:{time:mm\\:ss} · Größe {(s.VideoBitrateKbps is null ? "ca. " : "")}{FormatBytes(s.EstimateBytes(_seconds, _fps))}";

        var hints = new List<string>();
        if (_original is { } o && s.Height > o.Height)
            hints.Add($"Größer als die beste Aufnahme ({o.Width} × {o.Height}): die Datei wird größer, aber nicht schärfer.");
        if (s.OutputPath is { } p && File.Exists(p))
            hints.Add("Diese Datei gibt es schon, sie wird überschrieben.");
        if (s.Hardware is not null)
            hints.Add("Die Grafikkarte exportiert deutlich schneller, macht die Datei bei gleicher Bildqualität aber etwas größer. Wähle „Prozessor“, wenn dir eine möglichst kleine Datei oder maximale Schärfe wichtiger ist als die Zeit (z. B. zum Verschicken oder Archivieren).");
        HintText.Text = string.Join("\n", hints);
        HintText.IsVisible = hints.Count > 0;
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        var current = PathBox.Text?.Trim();
        var folder = Path.GetDirectoryName(current);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Film speichern unter",
            SuggestedFileName = Path.GetFileName(current),
            SuggestedStartLocation = Directory.Exists(folder) ? await StorageProvider.TryGetFolderFromPathAsync(folder) : null,
            DefaultExtension = "mp4",
            FileTypeChoices = [new FilePickerFileType("MP4-Video") { Patterns = ["*.mp4"] }],
            ShowOverwritePrompt = true,
        });
        if (file?.TryGetLocalPath() is { } path)
            PathBox.Text = path;
    }

    private void OnExportClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var s = Read();
            if (s.OutputPath is null || !Path.IsPathFullyQualified(s.OutputPath))
                throw new ArgumentException("Gib einen vollständigen Speicherort an, z. B. über „Durchsuchen …“.");
            if (!s.OutputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                s = s with { OutputPath = s.OutputPath + ".mp4" };
            s.Validate();
            Result = s;
            Close();
        }
        catch (ArgumentException ex)
        {
            ErrorText.Text = ex.Message;
            ErrorText.IsVisible = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private static bool Same(ExportSettings a, ExportSettings b) =>
        a with { Hardware = null, OutputPath = null } == b with { Hardware = null, OutputPath = null };

    private static string? TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private static void SelectByTag(ComboBox box, string tag)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
            if (item.Tag as string == tag) { box.SelectedItem = item; return; }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        for (var n = 2; ; n++)
        {
            var candidate = Path.Combine(dir, $"{name} ({n}).mp4");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    private static string FormatBytes(long bytes) => bytes >= 1L << 30
        ? $"{bytes / (double)(1L << 30):0.0} GB"
        : $"{bytes / (double)(1L << 20):0} MB";
}
