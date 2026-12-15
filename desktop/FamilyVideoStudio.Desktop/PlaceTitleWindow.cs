using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

/// <summary>
/// "Platzieren" (Ticket 24): a still of the film at the playhead with the title on top. Drag the text to move it,
/// drag the corner to resize, turn the mouse wheel to rotate. The live monitor cannot be drawn over (it is a native
/// window), so placing happens here; the monitor shows the exact result afterwards.
/// </summary>
public sealed class PlaceTitleWindow : Window
{
    private const double CanvasWidth = 960;
    private const double CanvasHeight = 540;
    private const double Ratio = CanvasWidth / TitleRenderer.ReferenceWidth;

    private readonly TitleSpan _title;
    private readonly Canvas _canvas = new() { Width = CanvasWidth, Height = CanvasHeight, Background = Brushes.Black, ClipToBounds = true };
    private readonly Border _textBox = new() { Cursor = new Cursor(StandardCursorType.SizeAll) };
    private readonly TextBlock _text = new();
    private readonly Border _handle = new()
    {
        Width = 14, Height = 14, Background = new SolidColorBrush(Color.Parse("#C084FC")), BorderBrush = Brushes.White,
        BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(3), Cursor = new Cursor(StandardCursorType.BottomRightCorner),
    };
    private readonly Slider _scale = new() { Minimum = 5, Maximum = 400, Width = 160 };
    private readonly Slider _opacity = new() { Minimum = 0, Maximum = 100, Width = 120 };
    private readonly Slider _rotation = new() { Minimum = -180, Maximum = 180, Width = 160 };
    private readonly TextBlock _readout = new() { Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")), VerticalAlignment = VerticalAlignment.Center };
    private TitleState _state;
    private bool _syncing;

    private enum Drag { None, Move, Scale }
    private Drag _drag;
    private Point _dragStart;
    private TitleState _dragFrom;
    private double _dragDistance;

    public TitleState? Result { get; private set; }
    public bool AsKeyframe { get; private set; }

    public PlaceTitleWindow(TitleSpan title, int offsetMs, string timeText, Bitmap? still, bool playheadInside)
    {
        _title = title;
        _state = title.StateAt(offsetMs);
        Title = $"Titel platzieren · {timeText}";
        Width = CanvasWidth + 40;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        if (still is not null)
        {
            var image = new Image { Source = still, Width = CanvasWidth, Height = CanvasHeight, Stretch = Stretch.Uniform };
            _canvas.Children.Add(image);
        }
        else
        {
            _canvas.Children.Add(new TextBlock { Text = "Kein Standbild verfügbar", Foreground = Brushes.Gray, Margin = new Thickness(16) });
        }
        // Safe area: what most TVs show for sure.
        _canvas.Children.Add(new Border
        {
            Width = CanvasWidth * 0.9, Height = CanvasHeight * 0.9, BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1), [Canvas.LeftProperty] = CanvasWidth * 0.05, [Canvas.TopProperty] = CanvasHeight * 0.05,
            IsHitTestVisible = false,
        });

        var s = title.Style;
        _text.Text = title.Text;
        _text.FontFamily = new FontFamily(s.Font);
        _text.FontWeight = s.Bold ? FontWeight.Bold : FontWeight.Normal;
        _text.FontStyle = s.Italic ? FontStyle.Italic : FontStyle.Normal;
        _text.Foreground = new SolidColorBrush(Color.Parse(s.Color));
        _text.TextAlignment = s.Align switch { "left" => TextAlignment.Left, "right" => TextAlignment.Right, _ => TextAlignment.Center };
        _textBox.Child = _text;
        _textBox.Padding = s.Box ? new Thickness(s.Outline * Ratio) : new Thickness(0);
        _textBox.Background = s.Box
            ? new SolidColorBrush(Color.Parse(s.BoxColor), s.BoxOpacity)
            : new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // hit-testable, invisible
        _textBox.BorderBrush = new SolidColorBrush(Color.FromArgb(160, 0xC0, 0x84, 0xFC));
        _textBox.BorderThickness = new Thickness(1);
        _text.Effect = s.Box || s.Shadow <= 0 ? null : new DropShadowEffect { OffsetX = s.Shadow * Ratio, OffsetY = s.Shadow * Ratio, BlurRadius = 0, Color = Colors.Black, Opacity = 0.5 };
        _canvas.Children.Add(_textBox);
        _canvas.Children.Add(_handle);

        _textBox.PointerPressed += (_, e) => BeginDrag(e, Drag.Move);
        _handle.PointerPressed += (_, e) => BeginDrag(e, Drag.Scale);
        _canvas.PointerMoved += OnDragMove;
        _canvas.PointerReleased += (_, e) => { _drag = Drag.None; e.Pointer.Capture(null); };
        _canvas.PointerWheelChanged += (_, e) =>
        {
            var step = (e.KeyModifiers & KeyModifiers.Shift) != 0 ? 1 : 5;
            Set(_state with { Rotation = Math.Clamp(Math.Round(_state.Rotation + Math.Sign(e.Delta.Y) * step), -180, 180) });
            e.Handled = true;
        };
        _textBox.SizeChanged += (_, _) => Layout();
        _scale.ValueChanged += (_, _) => { if (!_syncing) Set(_state with { Scale = _scale.Value / 100 }); };
        _opacity.ValueChanged += (_, _) => { if (!_syncing) Set(_state with { Opacity = _opacity.Value / 100 }); };
        _rotation.ValueChanged += (_, _) => { if (!_syncing) Set(_state with { Rotation = _rotation.Value }); };

        var apply = new Button { Content = title.IsAnimated ? "Als Keyframe übernehmen" : "Übernehmen", Classes = { "accent" } };
        apply.Click += (_, _) => { Result = _state; AsKeyframe = title.IsAnimated; Close(); };
        var keyframe = new Button { Content = "◆ Als Keyframe setzen", IsVisible = !title.IsAnimated };
        keyframe.Click += (_, _) => { Result = _state; AsKeyframe = true; Close(); };
        var cancel = new Button { Content = "Abbrechen" };
        cancel.Click += (_, _) => Close();
        var center = new Button { Content = "Zentrieren" };
        center.Click += (_, _) => Set(_state with { X = 0.5, Y = 0.5 });

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = playheadInside
                        ? "Text ziehen: verschieben · Ecke ziehen: Größe · Mausrad: drehen (Umschalt: fein). Der Rahmen zeigt den sicheren Bildbereich."
                        : "Der Abspielkopf steht außerhalb des Titels; gezeigt wird der Titelanfang.",
                    TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")),
                },
                new Border { BorderBrush = new SolidColorBrush(Color.Parse("#2B3543")), BorderThickness = new Thickness(1), Child = _canvas, HorizontalAlignment = HorizontalAlignment.Left },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10,
                    Children = { Label("Größe"), _scale, Label("Deckkraft"), _opacity, Label("Drehung"), _rotation, center },
                },
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        _readout,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, [Grid.ColumnProperty] = 1, Children = { cancel, keyframe, apply } },
                    },
                },
            },
        };
        Set(_state);
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    private void BeginDrag(PointerPressedEventArgs e, Drag mode)
    {
        _drag = mode;
        _dragStart = e.GetPosition(_canvas);
        _dragFrom = _state;
        var anchor = new Point(_state.X * CanvasWidth, _state.Y * CanvasHeight);
        _dragDistance = Math.Max(4, Distance(_dragStart, anchor));
        e.Pointer.Capture(_canvas);
        e.Handled = true;
    }

    private void OnDragMove(object? sender, PointerEventArgs e)
    {
        if (_drag == Drag.None) return;
        var p = e.GetPosition(_canvas);
        if (_drag == Drag.Move)
        {
            var x = _dragFrom.X + (p.X - _dragStart.X) / CanvasWidth;
            var y = _dragFrom.Y + (p.Y - _dragStart.Y) / CanvasHeight;
            // Snap to the middle lines unless Alt is held.
            if ((e.KeyModifiers & KeyModifiers.Alt) == 0)
            {
                if (Math.Abs(x - 0.5) < 0.012) x = 0.5;
                if (Math.Abs(y - 0.5) < 0.012) y = 0.5;
            }
            Set(_dragFrom with { X = Math.Clamp(x, -0.5, 1.5), Y = Math.Clamp(y, -0.5, 1.5) });
        }
        else
        {
            var anchor = new Point(_dragFrom.X * CanvasWidth, _dragFrom.Y * CanvasHeight);
            var scale = _dragFrom.Scale * Distance(p, anchor) / _dragDistance;
            Set(_dragFrom with { Scale = Math.Clamp(Math.Round(scale, 3), 0.05, 4) });
        }
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void Set(TitleState state)
    {
        _state = state;
        _syncing = true;
        _scale.Value = state.Scale * 100;
        _opacity.Value = state.Opacity * 100;
        _rotation.Value = state.Rotation;
        _syncing = false;
        _text.FontSize = Math.Max(1, _title.Style.Size * state.Scale * Ratio);
        _textBox.Opacity = state.Opacity;
        _readout.Text = $"Position {state.X * 100:0} % / {state.Y * 100:0} % · Größe {state.Scale * 100:0} % · Deckkraft {state.Opacity * 100:0} % · Drehung {state.Rotation:0}°";
        Layout();
    }

    /// <summary>Places the text like libass does: the anchor sits at X/Y, left, centre or right of the text by alignment.</summary>
    private void Layout()
    {
        var size = _textBox.Bounds.Size;
        if (size.Width <= 0) size = _textBox.DesiredSize;
        var ax = _state.X * CanvasWidth;
        var ay = _state.Y * CanvasHeight;
        var originX = _title.Style.Align switch { "left" => 0.0, "right" => 1.0, _ => 0.5 };
        var left = ax - size.Width * originX;
        var top = ay - size.Height / 2;
        Canvas.SetLeft(_textBox, left);
        Canvas.SetTop(_textBox, top);
        _textBox.RenderTransformOrigin = new RelativePoint(originX, 0.5, RelativeUnit.Relative);
        _textBox.RenderTransform = new RotateTransform(_state.Rotation);
        // The resize handle sits at the rotated bottom-right corner.
        var corner = new Point(size.Width * (1 - originX), size.Height / 2);
        var r = _state.Rotation * Math.PI / 180;
        var cx = ax + corner.X * Math.Cos(r) - corner.Y * Math.Sin(r);
        var cy = ay + corner.X * Math.Sin(r) + corner.Y * Math.Cos(r);
        Canvas.SetLeft(_handle, cx - 7);
        Canvas.SetTop(_handle, cy - 7);
    }
}
