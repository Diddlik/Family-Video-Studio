using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>
/// Titles (Ticket 23): the title track on the timeline, the title panel in the sidebar and the live overlay.
/// The overlay is an ASS file that mpv shows over the monitor; the export burns in the same file.
/// </summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _titleCommitTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _titleLoading;
    private string? _panelTitleId; // the title the panel fields belong to

    private TextBox _titleText = null!;
    private ComboBox _titlePreset = null!, _titleFont = null!, _titleAlign = null!;
    private NumericUpDown _titleSize = null!, _titleOutline = null!, _titleShadow = null!, _titleFadeIn = null!, _titleFadeOut = null!;
    private TextBox _titleColor = null!, _titleOutlineColor = null!, _titleBoxColor = null!;
    private CheckBox _titleBold = null!, _titleItalic = null!, _titleBox = null!;
    private Slider _titleX = null!, _titleY = null!, _titleBoxOpacity = null!;
    private TextBlock _titleTiming = null!;
    private Slider _titleScale = null!, _titleOpacity = null!, _titleRotation = null!;
    private WrapPanel _keyframeList = null!;
    private ComboBox _keyframeEasing = null!;
    private TextBlock _keyframeHint = null!;
    private Button _keyframeDelete = null!;
    private readonly DispatcherTimer _titlePlayheadTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private int _titlePanelFrame = int.MinValue;

    private void InitializeTitles()
    {
        Timeline.TitleCreateRequested += CreateTitleAt;
        Timeline.TitleSelected += ShowTitlePanel;
        Timeline.TitleMoved += (id, start, end) => EditTitle(id, t => MoveTitle(t, start, end), "Titel verschoben.");
        // Animated titles: the panel shows the values at the playhead, so it follows the playhead.
        _titlePlayheadTimer.Tick += (_, _) =>
        {
            if (!TitlePanelHost.IsVisible || _titleCommitTimer.IsEnabled || Timeline.PlayheadFrame == _titlePanelFrame) return;
            if (_project?.Draft?.Titles?.FirstOrDefault(t => t.Id == _panelTitleId) is { } title) ShowTitleState(title);
        };
        _titlePlayheadTimer.Start();
        _titleCommitTimer.Tick += (_, _) => { _titleCommitTimer.Stop(); CommitTitlePanel(); };
        BuildTitlePanel();
    }

    /// <summary>Writes the titles of the loaded film as ASS for mpv. Always writes a file, so later changes only need a reload.</summary>
    private string? WriteTitleSubtitles()
    {
        if (_project?.Draft is not { } draft || _project.Synchronization is not { } sync || _activeEdl is null || _edlDir is null)
            return null;
        var segments = _activeEdl.Segments.Select(s => (s.OutputStartSec, s.OriginalStartFrame, s.OriginalEndFrame)).ToList();
        var events = draft.Titles is { Count: > 0 } titles ? TitleRenderer.Events(titles, segments, sync.Fps) : [];
        var ass = TitleRenderer.BuildAss(events) ?? TitleRenderer.BuildAss([new TitleEvent(new TitleSpan { Text = " " }, 0, 0, 0, 0, 0)])!;
        if (!_skipCuts)
            ass += TitleRenderer.BuildOriginalStatusAssEvents(draft, sync);
        var path = Path.Combine(_edlDir, $"{_project.Id}_titles.ass");
        File.WriteAllText(path, ass, new UTF8Encoding(false));
        return path;
    }

    private void CreateTitleAt(int frame)
    {
        if (_project?.Draft is null || _project.Synchronization is not { } sync || _busy) return;
        var length = 3 * sync.Fps;
        var start = Math.Clamp(frame, sync.StartFrame, Math.Max(sync.StartFrame, sync.EndFrame - length));
        var title = new TitleSpan
        {
            Text = "Neuer Titel",
            StartFrame = start,
            EndFrame = Math.Min(sync.EndFrame, start + length),
            Style = TitleStyle.Default,
        };
        if (ApplyTitles([.. _project.Draft.Titles ?? [], title], "Titel angelegt. Text und Stil links im Titel-Panel ändern."))
        {
            Timeline.SelectTitle(title.Id);
            ShowTitlePanel(title.Id);
            _titleText.Focus();
            _titleText.SelectAll();
        }
    }

    private void DeleteTitle(string id)
    {
        if (_project?.Draft?.Titles is not { } titles || _busy) return;
        if (ApplyTitles(titles.Where(t => t.Id != id).ToList(), "Titel gelöscht (Strg+Z holt ihn zurück)."))
        {
            Timeline.SelectTitle(null);
            ShowTitlePanel(null);
        }
    }

    private void EditTitle(string id, Action<TitleSpan> change, string message)
    {
        if (_project?.Draft?.Titles is not { } titles || _busy) return;
        var copy = titles.Select(t => t.Clone()).ToList();
        if (copy.FirstOrDefault(t => t.Id == id) is not { } title) return;
        change(title);
        if (ApplyTitles(copy, message))
            ShowTitlePanel(id);
    }

    /// <summary>
    /// Saves new titles as one undoable step. Titles do not move the picture, so the video stays loaded;
    /// only the overlay file is written again.
    /// </summary>
    private bool ApplyTitles(List<TitleSpan> titles, string message)
    {
        if (_project?.Draft is null) return false;
        var snapshot = ConcertDraftEngine.CaptureSnapshot(_project.Draft);
        try
        {
            ConcertDraftEngine.SetTitles(_project, titles);
            _store.SaveAtomic(_project);
            _history.Record(snapshot);
        }
        catch (Exception ex)
        {
            Announce(ex.Message, isError: true);
            ShowTitlePanel(Timeline.SelectedTitleId);
            return false;
        }
        Timeline.SetProject(_project);
        if (_activeEdl is not null)
        {
            _activeEdlDigest = _project.Draft.Digest; // same picture, new titles: the loaded preview is the current draft
            WriteTitleSubtitles();
            _mpv.ReloadSubtitles();
        }
        UpdateProjectHeader();
        UpdateCutButtons();
        Announce(message);
        return true;
    }

    /// <summary>
    /// Moves or resizes a title. Keyframes keep their moment in the concert: moving the whole title takes them along,
    /// moving only its start keeps them where they are; keyframes that fall outside are dropped.
    /// </summary>
    private void MoveTitle(TitleSpan t, int start, int end)
    {
        var fps = _project?.Synchronization?.Fps ?? 25;
        var length = end - start;
        var resizedAtStart = length != t.EndFrame - t.StartFrame && start != t.StartFrame;
        if (t.Keyframes is { } keys && resizedAtStart)
        {
            var shiftMs = (start - t.StartFrame) * 1000 / fps;
            t.Keyframes = keys.Select(k => k with { OffsetMs = k.OffsetMs - shiftMs }).ToList();
        }
        t.StartFrame = start;
        t.EndFrame = end;
        if (t.Keyframes is { } kept)
        {
            var durationMs = length * 1000 / fps;
            kept.RemoveAll(k => k.OffsetMs < 0 || k.OffsetMs > durationMs);
            if (kept.Count == 0) t.Keyframes = null;
        }
    }

    /// <summary>The playhead as milliseconds into the title, held to the title.</summary>
    private int TitleOffsetMs(TitleSpan t)
    {
        var fps = _project?.Synchronization?.Fps ?? 25;
        var frame = Math.Clamp(Timeline.PlayheadFrame, t.StartFrame, t.EndFrame);
        return (frame - t.StartFrame) * 1000 / fps;
    }

    private void SeekTo(int frame)
    {
        Timeline.PlayheadFrame = frame;
        OnTimelineSeekRequested(frame);
    }

    /// <summary>Fills the animatable fields with the values at the playhead and lists the keyframes.</summary>
    private void ShowTitleState(TitleSpan title)
    {
        if (_project?.Synchronization is not { } sync) return;
        _titlePanelFrame = Timeline.PlayheadFrame;
        var offset = TitleOffsetMs(title);
        var state = title.StateAt(offset);
        var wasLoading = _titleLoading;
        _titleLoading = true;
        _titleX.Value = state.X * 100;
        _titleY.Value = state.Y * 100;
        _titleScale.Value = state.Scale * 100;
        _titleOpacity.Value = state.Opacity * 100;
        _titleRotation.Value = state.Rotation;

        _keyframeList.Children.Clear();
        var atPlayhead = title.Keyframes?.FirstOrDefault(k => k.OffsetMs == offset);
        foreach (var k in title.Keyframes ?? [])
        {
            var frame = title.StartFrame + (int)Math.Round(k.OffsetMs * sync.Fps / 1000.0);
            var button = new Button { Content = $"◆ {k.OffsetMs / 1000.0:0.0} s", Padding = new Thickness(6, 2), FontSize = 11, Margin = new Thickness(0, 0, 4, 4) };
            if (k == atPlayhead) button.Classes.Add("active-toggle");
            button.Click += (_, _) => SeekTo(frame);
            _keyframeList.Children.Add(button);
        }
        _keyframeEasing.IsEnabled = atPlayhead is not null;
        _keyframeEasing.SelectedIndex = atPlayhead?.Easing == TitleKeyframe.Linear ? 1 : 0;
        _keyframeDelete.IsEnabled = atPlayhead is not null;
        _keyframeHint.Text = title.IsAnimated
            ? (Timeline.PlayheadFrame < title.StartFrame || Timeline.PlayheadFrame > title.EndFrame
                ? "Abspielkopf steht außerhalb des Titels. Änderungen setzen einen Keyframe am nächsten Titelrand."
                : "Animiert: Änderungen an Position, Größe, Deckkraft und Drehung setzen einen Keyframe am Abspielkopf.")
            : "Ohne Keyframes steht der Titel still. „◆ Keyframe“ startet eine Animation am Abspielkopf.";
        _titleLoading = wasLoading;
    }

    private void AddKeyframeAtPlayhead()
    {
        if (_panelTitleId is not { } id) return;
        CommitPendingTitleEdit();
        EditTitle(id, t =>
        {
            var offset = TitleOffsetMs(t);
            t.SetStateAt(offset, t.StateAt(offset), addKeyframe: true);
        }, "Keyframe gesetzt. Verschiebe den Abspielkopf und ändere Position, Größe, Deckkraft oder Drehung für den nächsten.");
    }

    private void DeleteKeyframeAtPlayhead()
    {
        if (_panelTitleId is not { } id) return;
        EditTitle(id, t =>
        {
            var offset = TitleOffsetMs(t);
            var s = t.StateAt(offset);
            t.Keyframes?.RemoveAll(k => k.OffsetMs == offset);
            if (t.Keyframes is { Count: 0 })
            {
                // Without keyframes the title stays as it looked at that moment.
                t.Keyframes = null;
                t.Style = t.Style with { X = s.X, Y = s.Y, Scale = s.Scale, Opacity = s.Opacity, Rotation = s.Rotation };
            }
        }, "Keyframe gelöscht.");
    }

    private void ClearKeyframes()
    {
        if (_panelTitleId is not { } id) return;
        EditTitle(id, t =>
        {
            // The title stays as it looks at the playhead.
            var s = t.StateAt(TitleOffsetMs(t));
            t.Keyframes = null;
            t.Style = t.Style with { X = s.X, Y = s.Y, Scale = s.Scale, Opacity = s.Opacity, Rotation = s.Rotation };
        }, "Alle Keyframes entfernt; der Titel steht jetzt still.");
    }

    private void JumpKeyframe(int direction)
    {
        if (_project?.Draft?.Titles?.FirstOrDefault(t => t.Id == _panelTitleId) is not { Keyframes: { } keys } title
            || _project.Synchronization is not { } sync) return;
        var frames = keys.Select(k => title.StartFrame + (int)Math.Round(k.OffsetMs * sync.Fps / 1000.0)).ToList();
        int? target = direction > 0
            ? frames.Where(f => f > Timeline.PlayheadFrame).Cast<int?>().FirstOrDefault()
            : frames.Where(f => f < Timeline.PlayheadFrame).Cast<int?>().LastOrDefault();
        if (target is int frame) SeekTo(frame);
    }

    private async void OnPlaceTitleClick()
    {
        CommitPendingTitleEdit();
        if (_project?.Draft?.Titles?.FirstOrDefault(t => t.Id == _panelTitleId) is not { } title || _project.Synchronization is not { } sync) return;
        _mpv.Pause();
        var inside = Timeline.PlayheadFrame >= title.StartFrame && Timeline.PlayheadFrame <= title.EndFrame;
        var frame = Math.Clamp(Timeline.PlayheadFrame, title.StartFrame, title.EndFrame - 1);
        // The still shows the camera the film shows at that moment (or the original camera inside a cut).
        var clips = _project.Draft.Video.Any(c => c.StartFrame <= frame && frame < c.EndFrame)
            ? _project.Draft.Video
            : ConcertDraftEngine.UncutVideo(_project);
        var clip = clips.FirstOrDefault(c => c.StartFrame <= frame && frame < c.EndFrame);
        Avalonia.Media.Imaging.Bitmap? still = null;
        try
        {
            var jpeg = await FrameGrabber.GrabRecordingFrameJpegAsync(_project, clip?.Recording, clip?.SourceIndex, clip?.StreamIndex, frame,
                clip?.Recording is { } rec ? _project.Draft.Brightness.GetValueOrDefault(rec) : 0, width: 960);
            if (jpeg is not null) still = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(jpeg));
        }
        catch
        {
            // Placing also works on black.
        }
        var window = new PlaceTitleWindow(title, TitleOffsetMs(title), TimelineControl.FormatTime(frame, sync.Fps), still, inside);
        await window.ShowDialog(this);
        if (window.Result is not { } state || _panelTitleId != title.Id) return;
        EditTitle(title.Id, t => t.SetStateAt(TitleOffsetMs(t), state, window.AsKeyframe),
            window.AsKeyframe ? "Keyframe gesetzt." : "Titel platziert.");
    }

    // ---- Title panel ----

    private void ShowTitlePanel(string? id)
    {
        CommitPendingTitleEdit();
        var title = _project?.Draft?.Titles?.FirstOrDefault(t => t.Id == id);
        _panelTitleId = title?.Id;
        TitlePanelHost.IsVisible = title is not null;
        if (title is null || _project?.Synchronization is not { } sync) return;
        _titleLoading = true;
        var s = title.Style;
        _titleText.Text = title.Text;
        _titlePreset.SelectedIndex = -1;
        if (_titleFont.ItemsSource is List<string> fonts && !fonts.Contains(s.Font))
            _titleFont.ItemsSource = fonts.Append(s.Font).Order().ToList();
        _titleFont.SelectedItem = s.Font;
        _titleSize.Value = s.Size;
        _titleColor.Text = s.Color;
        _titleBold.IsChecked = s.Bold;
        _titleItalic.IsChecked = s.Italic;
        _titleOutline.Value = (decimal)s.Outline;
        _titleOutlineColor.Text = s.OutlineColor;
        _titleShadow.Value = (decimal)s.Shadow;
        _titleBox.IsChecked = s.Box;
        _titleBoxColor.Text = s.BoxColor;
        _titleBoxOpacity.Value = s.BoxOpacity * 100;
        _titleAlign.SelectedIndex = s.Align switch { "left" => 0, "right" => 2, _ => 1 };
        _titleFadeIn.Value = s.FadeInMs / 1000m;
        _titleFadeOut.Value = s.FadeOutMs / 1000m;
        _titleTiming.Text = $"{TimelineControl.FormatTime(title.StartFrame, sync.Fps)} – {TimelineControl.FormatTime(title.EndFrame, sync.Fps)} " +
                            $"({(title.EndFrame - title.StartFrame) / (double)sync.Fps:0.0} s, Konzertzeit)";
        ShowTitleState(title);
        _titleLoading = false;
    }

    private void OnTitleFieldChanged()
    {
        if (_titleLoading) return;
        _titleCommitTimer.Stop();
        _titleCommitTimer.Start();
    }

    private void CommitPendingTitleEdit()
    {
        if (!_titleCommitTimer.IsEnabled) return;
        _titleCommitTimer.Stop();
        CommitTitlePanel();
    }

    private void CommitTitlePanel()
    {
        // The panel's own title, not the timeline selection: a click on another title commits this one first.
        if (_panelTitleId is not { } id || _project?.Draft?.Titles?.FirstOrDefault(t => t.Id == id) is not { } current) return;
        static string Hex(string? text, string fallback)
        {
            var t = (text ?? "").Trim();
            if (!t.StartsWith('#')) t = "#" + t;
            return t.Length == 7 && int.TryParse(t[1..], System.Globalization.NumberStyles.HexNumber, null, out _) ? t.ToUpperInvariant() : fallback;
        }
        var style = current.Style with
        {
            Font = _titleFont.SelectedItem as string ?? current.Style.Font,
            Size = (int)(_titleSize.Value ?? current.Style.Size),
            Color = Hex(_titleColor.Text, current.Style.Color),
            Bold = _titleBold.IsChecked == true,
            Italic = _titleItalic.IsChecked == true,
            Outline = (double)(_titleOutline.Value ?? 0),
            OutlineColor = Hex(_titleOutlineColor.Text, current.Style.OutlineColor),
            Shadow = (double)(_titleShadow.Value ?? 0),
            Box = _titleBox.IsChecked == true,
            BoxColor = Hex(_titleBoxColor.Text, current.Style.BoxColor),
            BoxOpacity = _titleBoxOpacity.Value / 100,
            Align = _titleAlign.SelectedIndex switch { 0 => "left", 2 => "right", _ => "center" },
            FadeInMs = (int)((_titleFadeIn.Value ?? 0) * 1000),
            FadeOutMs = (int)((_titleFadeOut.Value ?? 0) * 1000),
        };
        var text = string.IsNullOrWhiteSpace(_titleText.Text) ? current.Text : _titleText.Text!;
        var offset = TitleOffsetMs(current);
        var shown = current.StateAt(offset);
        var state = new TitleState(
            Math.Round(_titleX.Value / 100, 4), Math.Round(_titleY.Value / 100, 4), Math.Round(_titleScale.Value / 100, 3),
            Math.Round(_titleOpacity.Value / 100, 3), Math.Round(_titleRotation.Value, 1));
        static bool Near(double a, double b) => Math.Abs(a - b) < 0.0006;
        var stateChanged = !(Near(state.X, shown.X) && Near(state.Y, shown.Y) && Near(state.Scale, shown.Scale)
                             && Near(state.Opacity, shown.Opacity) && Math.Abs(state.Rotation - shown.Rotation) < 0.06);
        if (style == current.Style && text == current.Text && !stateChanged) return;
        EditTitle(id, t =>
        {
            t.Text = text;
            t.Style = style;
            if (stateChanged) t.SetStateAt(offset, state, addKeyframe: t.IsAnimated);
        }, stateChanged && current.IsAnimated ? "Keyframe am Abspielkopf gesetzt." : "Titel geändert.");
    }

    private void ApplyTitlePreset(int index)
    {
        if (_titleLoading || index < 0 || _panelTitleId is not { } id) return;
        var preset = TitleStyle.Presets[index].Style;
        _titleCommitTimer.Stop();
        EditTitle(id, t => t.Style = preset, $"Stil „{TitleStyle.Presets[index].Name}“ übernommen.");
    }

    private void BuildTitlePanel()
    {
        TextBlock Label(string text) => new() { Text = text, FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#E8EBEA")), VerticalAlignment = VerticalAlignment.Center };
        NumericUpDown Number(decimal min, decimal max, decimal step, string format) => new()
        {
            Minimum = min, Maximum = max, Increment = step, FormatString = format, MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Slider Percent() => new() { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 5 };
        Grid Row(string label, Control control)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("92,*") };
            grid.Children.Add(Label(label));
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            return grid;
        }
        TextBox HexBox() => new() { Width = 86, Watermark = "#RRGGBB" };

        _titleText = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 54, Watermark = "Dein Text (Enter für eine neue Zeile)" };
        _titlePreset = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Stilvorlage wählen …", ItemsSource = TitleStyle.Presets.Select(p => p.Name).ToList() };
        _titleFont = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 320,
            ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order().ToList(),
        };
        _titleSize = Number(8, 400, 2, "0");
        _titleColor = HexBox();
        _titleBold = new CheckBox { Content = "Fett" };
        _titleItalic = new CheckBox { Content = "Kursiv" };
        _titleOutline = Number(0, 60, 1, "0.#");
        _titleOutlineColor = HexBox();
        _titleShadow = Number(0, 40, 1, "0.#");
        _titleBox = new CheckBox { Content = "Kasten hinter dem Text" };
        _titleBoxColor = HexBox();
        _titleBoxOpacity = Percent();
        _titleAlign = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "Links", "Mitte", "Rechts" } };
        _titleX = new Slider { Minimum = -50, Maximum = 150, SmallChange = 1, LargeChange = 5 };
        _titleY = new Slider { Minimum = -50, Maximum = 150, SmallChange = 1, LargeChange = 5 };
        _titleScale = new Slider { Minimum = 5, Maximum = 400, SmallChange = 1, LargeChange = 10 };
        _titleOpacity = Percent();
        _titleRotation = new Slider { Minimum = -180, Maximum = 180, SmallChange = 1, LargeChange = 15 };
        _keyframeList = new WrapPanel();
        _keyframeEasing = new ComboBox { ItemsSource = new[] { "Weich", "Linear" }, SelectedIndex = 0, FontSize = 11, MinWidth = 86 };
        _keyframeHint = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#98A1A3")), TextWrapping = TextWrapping.Wrap };
        _titleFadeIn = Number(0, 10, 0.1m, "0.0 s");
        _titleFadeOut = Number(0, 10, 0.1m, "0.0 s");
        _titleTiming = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#98A1A3")), TextWrapping = TextWrapping.Wrap };

        _titleText.TextChanged += (_, _) => OnTitleFieldChanged();
        _titleText.LostFocus += (_, _) => CommitPendingTitleEdit();
        _titlePreset.SelectionChanged += (_, _) => ApplyTitlePreset(_titlePreset.SelectedIndex);
        foreach (var box in new[] { _titleFont, _titleAlign })
            box.SelectionChanged += (_, _) => OnTitleFieldChanged();
        foreach (var n in new[] { _titleSize, _titleOutline, _titleShadow, _titleFadeIn, _titleFadeOut })
            n.ValueChanged += (_, _) => OnTitleFieldChanged();
        foreach (var t in new[] { _titleColor, _titleOutlineColor, _titleBoxColor })
            t.TextChanged += (_, _) => OnTitleFieldChanged();
        foreach (var c in new[] { _titleBold, _titleItalic, _titleBox })
            c.IsCheckedChanged += (_, _) => OnTitleFieldChanged();
        foreach (var s in new[] { _titleX, _titleY, _titleBoxOpacity, _titleScale, _titleOpacity, _titleRotation })
            s.ValueChanged += (_, _) => OnTitleFieldChanged();
        _keyframeEasing.SelectionChanged += (_, _) =>
        {
            if (_titleLoading || _panelTitleId is not { } kid) return;
            var easing = _keyframeEasing.SelectedIndex == 1 ? TitleKeyframe.Linear : TitleKeyframe.Smooth;
            EditTitle(kid, t =>
            {
                var offset = TitleOffsetMs(t);
                var i = t.Keyframes?.FindIndex(k => k.OffsetMs == offset) ?? -1;
                if (i >= 0) t.Keyframes![i] = t.Keyframes[i] with { Easing = easing };
            }, "Kurve des Keyframes geändert.");
        };
        Button Small(string content, Action action, string? tip = null)
        {
            var b = new Button { Content = content, Padding = new Thickness(7, 3), FontSize = 11 };
            b.Click += (_, _) => action();
            if (tip is not null) ToolTip.SetTip(b, tip);
            return b;
        }
        var place = Small("✥ Platzieren …", OnPlaceTitleClick, "Auf einem Standbild ziehen, skalieren und drehen");
        place.Classes.Add("accent");
        _keyframeDelete = Small("Keyframe löschen", DeleteKeyframeAtPlayhead);
        var keyframeTools = new WrapPanel
        {
            Children =
            {
                Small("◆ Keyframe", AddKeyframeAtPlayhead, "Keyframe am Abspielkopf mit den aktuellen Werten"),
                Small("◀", () => JumpKeyframe(-1), "Zum vorigen Keyframe"),
                Small("▶", () => JumpKeyframe(1), "Zum nächsten Keyframe"),
                _keyframeEasing,
                _keyframeDelete,
                Small("Alle entfernen", ClearKeyframes),
            },
        };
        foreach (var c in keyframeTools.Children) c.Margin = new Thickness(0, 0, 4, 4);

        var toPlayhead = new Button { Content = "An Abspielkopf", Padding = new Thickness(8, 3), FontSize = 11 };
        toPlayhead.Click += (_, _) =>
        {
            if (Timeline.SelectedTitleId is not { } id || _project?.Synchronization is not { } sync) return;
            EditTitle(id, t =>
            {
                var length = t.EndFrame - t.StartFrame;
                t.StartFrame = Math.Clamp(Timeline.PlayheadFrame, sync.StartFrame, sync.EndFrame - length);
                t.EndFrame = t.StartFrame + length;
            }, "Titel beginnt jetzt am Abspielkopf.");
        };
        var delete = new Button { Content = "Löschen", Classes = { "danger" }, Padding = new Thickness(8, 3), FontSize = 11 };
        delete.Click += (_, _) => { if (Timeline.SelectedTitleId is { } id) DeleteTitle(id); };
        var close = new Button { Content = "✕", Padding = new Thickness(7, 2), FontSize = 11 };
        close.Click += (_, _) => { CommitPendingTitleEdit(); Timeline.SelectTitle(null); TitlePanelHost.IsVisible = false; };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new TextBlock { Text = "TITEL", FontSize = 11, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#B9A4E0")), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(close, 1);
        header.Children.Add(close);

        StackPanel Pair(params Control[] controls) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }.With(controls);

        TitlePanelHost.Child = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                header,
                _titleText,
                _titleTiming,
                _titlePreset,
                Row("Schrift", _titleFont),
                Row("Größe", _titleSize),
                Row("Farbe", Pair(_titleColor, _titleBold, _titleItalic)),
                Row("Kontur", Pair(_titleOutline, _titleOutlineColor)),
                Row("Schatten", _titleShadow),
                _titleBox,
                Row("Kasten", Pair(_titleBoxColor, _titleBoxOpacity.WithWidth(110))),
                Row("Ausrichtung", _titleAlign),
                new TextBlock { Text = "BEWEGUNG", FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#B9A4E0")), Margin = new Thickness(0, 4, 0, 0) },
                place,
                Row("Waagerecht", _titleX),
                Row("Senkrecht", _titleY),
                Row("Größe %", _titleScale),
                Row("Deckkraft", _titleOpacity),
                Row("Drehung °", _titleRotation),
                keyframeTools,
                _keyframeList,
                _keyframeHint,
                Row("Einblenden", _titleFadeIn),
                Row("Ausblenden", _titleFadeOut),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { toPlayhead, delete } },
            },
        };
    }
}

internal static class PanelExtensions
{
    public static StackPanel With(this StackPanel panel, IEnumerable<Control> controls)
    {
        foreach (var c in controls) panel.Children.Add(c);
        return panel;
    }

    public static T WithWidth<T>(this T control, double width) where T : Control
    {
        control.Width = width;
        return control;
    }
}
