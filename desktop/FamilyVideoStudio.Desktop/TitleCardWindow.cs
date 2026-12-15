using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

/// <summary>
/// Title card or closing card (ticket 25): text, background, Ken Burns, length and sound, with a picture of the result.
/// The picture is rendered by the same ffmpeg/libass path as the export.
/// </summary>
public sealed class TitleCardWindow : Window
{
    /// <summary>The camera picture the film shows at the playhead, for a still background.</summary>
    public sealed record StillSource(int Frame, string? Recording, int? Source, int? Stream, string TimeText);

    private readonly ProjectDocument _project;
    private readonly bool _intro;
    private readonly Func<StillSource?> _stillAtPlayhead;
    private TitleCard _card;

    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64 };
    private readonly ComboBox _preset = new() { PlaceholderText = "Stil wählen …", MinWidth = 140 };
    private readonly ComboBox _font = new() { MinWidth = 180 };
    private readonly NumericUpDown _size = new() { Minimum = 8, Maximum = 400, Increment = 2, FormatString = "0", Width = 110 };
    private readonly TextBox _textColor = new() { Width = 90 };
    private readonly CheckBox _bold = new() { Content = "Fett" };
    private readonly CheckBox _italic = new() { Content = "Kursiv" };
    private readonly Slider _x = new() { Minimum = 0, Maximum = 100, Width = 150 };
    private readonly Slider _y = new() { Minimum = 0, Maximum = 100, Width = 150 };

    private readonly ComboBox _background = new() { ItemsSource = new[] { "Farbe", "Farbverlauf", "Eigenes Bild", "Standbild aus dem Video" }, MinWidth = 200 };
    private readonly TextBox _color1 = new() { Width = 90 };
    private readonly TextBox _color2 = new() { Width = 90 };
    private readonly TextBox _image = new() { IsReadOnly = true, Width = 300 };
    private readonly TextBlock _stillText = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")) };
    private readonly CheckBox _kenBurns = new() { Content = "Langsame Bewegung über das Bild (Ken Burns)" };
    private readonly Slider _zoomFrom = new() { Minimum = 100, Maximum = 300, Width = 110 };
    private readonly Slider _zoomTo = new() { Minimum = 100, Maximum = 300, Width = 110 };
    private readonly Slider _xFrom = new() { Minimum = 0, Maximum = 100, Width = 90 };
    private readonly Slider _xTo = new() { Minimum = 0, Maximum = 100, Width = 90 };
    private readonly Slider _yFrom = new() { Minimum = 0, Maximum = 100, Width = 90 };
    private readonly Slider _yTo = new() { Minimum = 0, Maximum = 100, Width = 90 };
    private readonly ComboBox _easing = new() { ItemsSource = new[] { "Weich", "Linear" } };

    private readonly NumericUpDown _duration = new() { Minimum = 1, Maximum = 30, Increment = 0.5m, FormatString = "0.0", Width = 110 };
    private readonly NumericUpDown _fade = new() { Minimum = 0, Maximum = 15, Increment = 0.1m, FormatString = "0.0", Width = 110 };
    private readonly ComboBox _audio = new() { MinWidth = 320 };

    private readonly Image _picture = new() { Width = 480, Height = 270, Stretch = Stretch.Uniform };
    private readonly TextBlock _pictureState = new() { Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")), FontSize = 11 };
    private readonly TextBlock _error = new() { Foreground = new SolidColorBrush(Color.Parse("#F87171")), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _colorRow, _color2Part, _imageRow, _stillRow, _kenBurnsPanel;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private CancellationTokenSource? _render;
    private bool _loading;

    /// <summary>The accepted card; null with <see cref="Accepted"/> means the card was removed.</summary>
    public TitleCard? Result { get; private set; }
    public bool Accepted { get; private set; }

    public TitleCardWindow(ProjectDocument project, bool intro, TitleCard? card, Func<StillSource?> stillAtPlayhead)
    {
        _project = project;
        _intro = intro;
        _stillAtPlayhead = stillAtPlayhead;
        _card = card?.Clone() ?? TitleCard.Create(intro);
        Title = intro ? "Titelkarte am Filmanfang" : "Abspann am Filmende";
        Width = 1040;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _preset.ItemsSource = TitleStyle.Presets.Select(p => p.Name).ToList();
        _font.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Append(_card.Style.Font).Distinct().Order().ToList();
        _audio.ItemsSource = new[]
        {
            intro ? "Über dem Filmanfang: Konzertton läuft, Film bleibt gleich lang" : "Über dem Filmende: Konzertton läuft, Film bleibt gleich lang",
            intro ? "Eigene Karte vor dem Film, mit Stille (Film wird länger)" : "Eigene Karte nach dem Film, mit Stille (Film wird länger)",
        };

        var pickImage = new Button { Content = "Bild wählen …" };
        pickImage.Click += async (_, _) => await PickImageAsync();
        var takeStill = new Button { Content = "Bild am Abspielkopf übernehmen" };
        takeStill.Click += (_, _) => TakeStill();
        _colorRow = Row(Label("Farbe"), _color1, _color2Part = Row(Label("bis"), _color2));
        _imageRow = Row(Label("Bild"), _image, pickImage);
        _stillRow = Row(takeStill, _stillText);
        _kenBurnsPanel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Row(Label("Anfang", 50), Label("Zoom"), _zoomFrom, Label("Waagerecht"), _xFrom, Label("Senkrecht"), _yFrom),
                Row(Label("Ende", 50), Label("Zoom"), _zoomTo, Label("Waagerecht"), _xTo, Label("Senkrecht"), _yTo),
                Row(Label("Verlauf", 50), _easing),
            },
        };

        var remove = new Button { Content = intro ? "Titelkarte entfernen" : "Abspann entfernen", IsVisible = card is not null };
        remove.Click += (_, _) => { Accepted = true; Result = null; Close(); };
        var cancel = new Button { Content = "Abbrechen" };
        cancel.Click += (_, _) => Close();
        var ok = new Button { Content = "Übernehmen", Classes = { "accent" } };
        ok.Click += (_, _) =>
        {
            Read();
            if (Problem() is { } problem) { _error.Text = problem; return; }
            Accepted = true;
            Result = _card;
            Close();
        };

        var form = new StackPanel
        {
            Spacing = 8,
            Width = 500,
            Children =
            {
                Heading("TEXT"),
                _text,
                Row(_preset, _font),
                Row(Label("Größe"), _size, Label("Farbe"), _textColor, _bold, _italic),
                Row(Label("Waagerecht"), _x, Label("Senkrecht"), _y),
                Heading("HINTERGRUND"),
                _background,
                _colorRow, _imageRow, _stillRow,
                _kenBurns,
                _kenBurnsPanel,
                Heading("LÄNGE UND TON"),
                Row(Label("Dauer s"), _duration, Label("Blende s"), _fade),
                _audio,
            },
        };
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 24,
                    Children =
                    {
                        form,
                        new StackPanel
                        {
                            Spacing = 6,
                            Children =
                            {
                                Heading("VORSCHAU"),
                                new Border { Background = Brushes.Black, Child = _picture, BorderBrush = new SolidColorBrush(Color.Parse("#2B3543")), BorderThickness = new Thickness(1) },
                                _pictureState,
                                new TextBlock
                                {
                                    Text = "Die Karte erscheint auch im Live-Monitor und wird als Vorschaubild in die MP4 eingebettet. " +
                                           "Ein Ausschnitt des Bildes mit Bewegung und Blenden zeigt der Live-Monitor nach „Übernehmen“.",
                                    TextWrapping = TextWrapping.Wrap, Width = 480, FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")),
                                },
                            },
                        },
                    },
                },
                _error,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { remove, cancel, ok } },
            },
        };

        Load();
        foreach (var t in new[] { _text, _textColor, _color1, _color2 }) t.TextChanged += (_, _) => Changed();
        foreach (var s in new[] { _x, _y, _zoomFrom, _zoomTo, _xFrom, _xTo, _yFrom, _yTo }) s.ValueChanged += (_, _) => Changed();
        foreach (var n in new[] { _size, _duration, _fade }) n.ValueChanged += (_, _) => Changed();
        foreach (var c in new[] { _font, _background, _easing, _audio }) c.SelectionChanged += (_, _) => Changed();
        foreach (var c in new[] { _bold, _italic, _kenBurns }) c.IsCheckedChanged += (_, _) => Changed();
        _preset.SelectionChanged += (_, _) =>
        {
            if (_loading || _preset.SelectedIndex < 0) return;
            Read();
            _card.Style = TitleStyle.Presets[_preset.SelectedIndex].Style;
            Load();
            Changed();
        };
        _refresh.Tick += async (_, _) => { _refresh.Stop(); await RenderPictureAsync(); };
        Opened += async (_, _) => await RenderPictureAsync();
        Closed += (_, _) => { _render?.Cancel(); _refresh.Stop(); };
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#C084FC")), Margin = new Thickness(0, 6, 0, 0),
    };

    private static TextBlock Label(string text, double width = double.NaN) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Width = width };

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(children);
        return row;
    }

    private void Load()
    {
        _loading = true;
        var s = _card.Style;
        _text.Text = _card.Text;
        _preset.SelectedIndex = -1;
        _font.SelectedItem = s.Font;
        _size.Value = s.Size;
        _textColor.Text = s.Color;
        _bold.IsChecked = s.Bold;
        _italic.IsChecked = s.Italic;
        _x.Value = s.X * 100;
        _y.Value = s.Y * 100;
        _background.SelectedIndex = _card.Background switch
        {
            TitleCard.BackgroundColor => 0, TitleCard.BackgroundImage => 2, TitleCard.BackgroundStill => 3, _ => 1,
        };
        _color1.Text = _card.Color;
        _color2.Text = _card.Color2;
        _image.Text = _card.ImagePath ?? "";
        _stillText.Text = _card.StillFrame is { } f && _project.Synchronization is { } sync
            ? $"Standbild bei {Controls.TimelineControl.FormatTime(f, sync.Fps)}"
            : "Noch kein Standbild gewählt.";
        var kb = _card.KenBurns;
        _kenBurns.IsChecked = kb is not null;
        kb ??= new KenBurns();
        _zoomFrom.Value = kb.From.Zoom * 100;
        _zoomTo.Value = kb.To.Zoom * 100;
        _xFrom.Value = kb.From.X * 100;
        _xTo.Value = kb.To.X * 100;
        _yFrom.Value = kb.From.Y * 100;
        _yTo.Value = kb.To.Y * 100;
        _easing.SelectedIndex = kb.Easing == TitleKeyframe.Linear ? 1 : 0;
        _duration.Value = _card.DurationMs / 1000m;
        _fade.Value = _card.FadeMs / 1000m;
        _audio.SelectedIndex = _card.Audio == TitleCard.AudioSilence ? 1 : 0;
        _loading = false;
        UpdateVisibility();
    }

    private void Read()
    {
        static string Hex(string? text, string fallback)
        {
            var t = (text ?? "").Trim();
            if (!t.StartsWith('#')) t = "#" + t;
            return t.Length == 7 && int.TryParse(t[1..], System.Globalization.NumberStyles.HexNumber, null, out _) ? t.ToUpperInvariant() : fallback;
        }
        _card.Text = _text.Text ?? "";
        _card.Style = _card.Style with
        {
            Font = _font.SelectedItem as string ?? _card.Style.Font,
            Size = (int)(_size.Value ?? _card.Style.Size),
            Color = Hex(_textColor.Text, _card.Style.Color),
            Bold = _bold.IsChecked == true,
            Italic = _italic.IsChecked == true,
            X = Math.Round(_x.Value / 100, 3),
            Y = Math.Round(_y.Value / 100, 3),
        };
        _card.Background = _background.SelectedIndex switch
        {
            0 => TitleCard.BackgroundColor, 2 => TitleCard.BackgroundImage, 3 => TitleCard.BackgroundStill, _ => TitleCard.BackgroundGradient,
        };
        _card.Color = Hex(_color1.Text, _card.Color);
        _card.Color2 = Hex(_color2.Text, _card.Color2);
        _card.KenBurns = _kenBurns.IsChecked == true && _card.HasPicture
            ? new KenBurns
            {
                From = new KenBurnsView(Math.Round(_zoomFrom.Value / 100, 3), Math.Round(_xFrom.Value / 100, 3), Math.Round(_yFrom.Value / 100, 3)),
                To = new KenBurnsView(Math.Round(_zoomTo.Value / 100, 3), Math.Round(_xTo.Value / 100, 3), Math.Round(_yTo.Value / 100, 3)),
                Easing = _easing.SelectedIndex == 1 ? TitleKeyframe.Linear : TitleKeyframe.Smooth,
            }
            : null;
        _card.DurationMs = (int)((_duration.Value ?? 4) * 1000);
        _card.FadeMs = (int)Math.Min((_fade.Value ?? 0) * 1000, _card.DurationMs / 2);
        _card.Audio = _audio.SelectedIndex == 1 ? TitleCard.AudioSilence : TitleCard.AudioOver;
    }

    private string? Problem() => _card.Background switch
    {
        TitleCard.BackgroundImage when string.IsNullOrWhiteSpace(_card.ImagePath) || !File.Exists(_card.ImagePath) => "Wähle ein Bild für den Hintergrund.",
        TitleCard.BackgroundStill when _card.StillFrame is null => "Setze den Abspielkopf auf ein schönes Bild und übernimm es als Standbild.",
        _ => null,
    };

    private void UpdateVisibility()
    {
        var index = _background.SelectedIndex;
        _colorRow.IsVisible = index is 0 or 1;
        _color2Part.IsVisible = index == 1;
        _imageRow.IsVisible = index == 2;
        _stillRow.IsVisible = index == 3;
        _kenBurns.IsVisible = index is 2 or 3;
        _kenBurnsPanel.IsVisible = index is 2 or 3 && _kenBurns.IsChecked == true;
    }

    private void Changed()
    {
        if (_loading) return;
        _error.Text = "";
        UpdateVisibility();
        _refresh.Stop();
        _refresh.Start();
    }

    private async Task PickImageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Bild für die Karte",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Bilder") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.webp", "*.tif", "*.tiff"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        _card.ImagePath = path;
        _image.Text = path;
        Changed();
    }

    private void TakeStill()
    {
        if (_stillAtPlayhead() is not { } still) return;
        _card.StillFrame = still.Frame;
        _card.StillRecording = still.Recording;
        _card.StillSource = still.Source;
        _card.StillStream = still.Stream;
        _stillText.Text = $"Standbild bei {still.TimeText}";
        Changed();
    }

    /// <summary>Renders the card at its fullest moment with ffmpeg, as the export will.</summary>
    private async Task RenderPictureAsync()
    {
        Read();
        if (Problem() is { } problem) { _pictureState.Text = problem; return; }
        _render?.Cancel();
        var cts = _render = new CancellationTokenSource();
        var dir = Path.Combine(Path.GetTempPath(), "FamilyVideoStudio", "card-preview", Guid.NewGuid().ToString("N"));
        _pictureState.Text = "Vorschau wird gerechnet …";
        try
        {
            Directory.CreateDirectory(dir);
            var card = _card.Clone();
            var layer = Path.Combine(dir, "card.mkv");
            var jpg = Path.Combine(dir, "card.jpg");
            await Task.Run(async () =>
            {
                await TitleCardRenderer.RenderLayerAsync(_project, card, _intro, 480, 270, layer, cts.Token);
                await TitleCardRenderer.RenderCoverAsync(layer, card, 480, 270, jpg, cts.Token);
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            await using (var stream = File.OpenRead(jpg))
                _picture.Source = new Bitmap(stream);
            _pictureState.Text = "So sieht die Karte aus, wenn der Text ganz eingeblendet ist.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) _pictureState.Text = $"Vorschau nicht möglich: {ex.Message}";
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
