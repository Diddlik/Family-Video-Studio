using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop.Controls;

/// <summary>
/// Multi-track concert timeline. Ticket 13: brushes, pens and texts are cached, only the visible part is drawn,
/// the playhead lives on its own light layer, zoom reaches single frames, the master audio shows a waveform and the
/// camera tracks show preview images when zoomed in. Dragged edges snap (Alt suspends snapping).
/// </summary>
public sealed class TimelineControl : Control
{
    public const double HeaderWidth = 148;
    private const double RulerHeight = 26;
    private const double ProgramRowHeight = 24;
    private const double VideoRowHeight = 40;
    private const double AudioRowHeight = 36;
    private const double RowGap = 4;
    private const double SectionBarHeight = 16;
    private const double TitleRowHeight = 26;
    private const double SceneRowHeight = 22;
    private const double MusicRowHeight = 24;
    private const double TitleEdgeHit = 6;
    private const double HandleWidth = 10;
    private const double HandleHitSlack = 3;
    private const double BoundaryHitHalfWidth = 5;
    private const double WaveColumnWidth = 2;
    private const int ThumbGrabWidth = 128;

    // ---- Cached drawing resources (immutable, shared by all renders) ----

    private static readonly ImmutableSolidColorBrush BackgroundBrush = Solid("#101214");
    private static readonly ImmutableSolidColorBrush HeaderBrush = Solid("#15181A");
    private static readonly ImmutableSolidColorBrush RulerBrush = Solid("#101214");
    private static readonly ImmutableSolidColorBrush ProgramRowBrush = Solid("#101214");
    private static readonly ImmutableSolidColorBrush VideoRowBrush = Solid("#101214");
    private static readonly ImmutableSolidColorBrush AudioRowBrush = Solid("#101214");
    private static readonly ImmutableSolidColorBrush GapClipBrush = Solid("#2A2E35");
    private static readonly ImmutableSolidColorBrush AudioClipBrush = Solid("#1B322D");
    private static readonly ImmutableSolidColorBrush AudioMissingBrush = Solid("#8C4324");
    private static readonly ImmutableSolidColorBrush MusicMutedBrush = Solid("#2A3138");
    private static readonly ImmutableSolidColorBrush CutFillBrush = new ImmutableSolidColorBrush(Color.FromArgb(214, 0x10, 0x12, 0x14));
    private static readonly ImmutableSolidColorBrush RestoreButtonBrush = Solid("#1F5A4E");
    private static readonly ImmutableSolidColorBrush HatchFillBrush = new ImmutableSolidColorBrush(Color.FromArgb(45, 0xE0, 0xA0, 0x30));
    private static readonly ImmutableSolidColorBrush GhostBrush = new ImmutableSolidColorBrush(Color.FromArgb(110, 224, 82, 70));
    private static readonly ImmutableSolidColorBrush SelectionBrush = new ImmutableSolidColorBrush(Color.FromArgb(66, 0xFF, 0xC2, 0x66));
    private static readonly ImmutableSolidColorBrush HandleBrush = Solid("#C5CCCB");
    private static readonly ImmutableSolidColorBrush HandleHoverBrush = Solid("#FFFFFF");
    private static readonly ImmutableSolidColorBrush PlayheadBrush = Solid("#FFFFFF");
    private static readonly ImmutableSolidColorBrush SnapBrush = Solid("#FFE45C");
    private static readonly ImmutableSolidColorBrush SceneMarkBrush = Solid("#7FB2FF");
    private static readonly ImmutableSolidColorBrush WhiteBrush = Solid("#FFFFFF");
    private static readonly ImmutableSolidColorBrush TextMutedBrush = Solid("#98A1A3");
    private static readonly ImmutableSolidColorBrush TextRulerBrush = Solid("#98A1A3");
    private static readonly ImmutableSolidColorBrush TextHeaderBrush = Solid("#E8EBEA");
    private static readonly ImmutableSolidColorBrush TextSourceBrush = Solid("#E8EBEA");
    private static readonly ImmutableSolidColorBrush TextSectionBrush = Solid("#0B0E13");
    private static readonly ImmutableSolidColorBrush TextLabelBrush = Solid("#98A1A3");
    private static readonly ImmutableSolidColorBrush AccentProgramBrush = Solid("#1F5A4E");
    private static readonly ImmutableSolidColorBrush AccentAudioBrush = Solid("#1F5A4E");
    private static readonly ImmutableSolidColorBrush AccentTitleBrush = Solid("#57457A");
    private static readonly IBrush TransitionBrush = new ImmutableSolidColorBrush(Color.FromArgb(150, 255, 255, 255));
    private static readonly IBrush TransitionExceptionBrush = new ImmutableSolidColorBrush(Color.FromArgb(190, 0xFB, 0xBF, 0x24));
    private static readonly IPen TransitionPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(200, 20, 24, 32)), 1);
    private List<PlannedTransition> _transitions = [];
    private static readonly ImmutableSolidColorBrush TitleRowBrush = Solid("#101214");
    private static readonly ImmutableSolidColorBrush SceneRowBrush = Solid("#101214");
    private static readonly IPen SceneEdgePen = new ImmutablePen(Solid("#E8EBEA"), 2);
    private IReadOnlyList<SceneSpan> _scenes = [];
    private double _sceneTop;
    private int _sceneDragIndex = -1;
    private int _scenePreviewFrame;
    private static readonly ImmutableSolidColorBrush TitleClipBrush = Solid("#57457A");
    private static readonly ImmutableSolidColorBrush TitleHiddenBrush = new ImmutableSolidColorBrush(Color.FromArgb(90, 0x6D, 0x3F, 0xA8));
    private static readonly IPen TitleSelectedPen = new ImmutablePen(Solid("#F5E1FF"), 2);

    private static readonly IPen SeparatorPen = new ImmutablePen(Solid("#2A2F34"), 1);
    private static readonly IPen RowLinePen = new ImmutablePen(Solid("#2A2F34"), 1);
    private static readonly IPen TickPen = new ImmutablePen(Solid("#353B41"), 1);
    private static readonly IPen FrameTickPen = new ImmutablePen(Solid("#2A2F34"), 1);
    private static readonly IPen ClipBorderPen = new ImmutablePen(Solid("#0B0E13"), 1);
    private static readonly IPen ActiveClipPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(225, 255, 255, 255)), 1.3);
    private static readonly IPen UncertainHeaderPen = new ImmutablePen(Solid("#FFC266"), 1.5);
    private static readonly IPen HatchPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(170, 0xE0, 0xA0, 0x30)), 1.2);
    private static readonly IPen CutHoverPen = new ImmutablePen(Solid("#FF8A80"), 1.5);
    private static readonly IPen SeamHoverPen = new ImmutablePen(Solid("#FFC266"), 2.0);
    private static readonly IPen SeamDragPen = new ImmutablePen(Solid("#FFC266"), 2.5);
    private static readonly IPen SelectionPen = new ImmutablePen(Solid("#FFC266"), 2);
    private static readonly IPen HandleBorderPen = new ImmutablePen(Solid("#10141A"), 1);
    private static readonly IPen HandleGripPen = new ImmutablePen(Solid("#181D24"), 2);
    private static readonly IPen PlayheadPen = new ImmutablePen(PlayheadBrush, 2);
    private static readonly IPen SnapPen = new ImmutablePen(SnapBrush, 1.5, new ImmutableDashStyle([3, 3], 0));
    private static readonly IPen WavePen = new ImmutablePen(Solid("#5FD6BC"), 1.4);
    private static readonly IPen SceneMarkPen = new ImmutablePen(SceneMarkBrush, 1.5);

    private static readonly Color[] RecordingPalette =
    [
        Color.Parse("#3B7396"),
        Color.Parse("#8F6A1E"),
        Color.Parse("#A0553A"),
        Color.Parse("#744482"),
        Color.Parse("#4B7B3A"),
        Color.Parse("#8E4250"),
    ];

    private sealed record RecordingStyle(IBrush Solid, IBrush ActiveTint, IBrush MutedFill, IPen MutedBorder);

    private static readonly RecordingStyle[] RecordingStyles = RecordingPalette
        .Select(c => new RecordingStyle(
            new ImmutableSolidColorBrush(c),
            new ImmutableSolidColorBrush(Color.FromArgb(95, c.R, c.G, c.B)),
            new ImmutableSolidColorBrush(Color.FromArgb(80, c.R, c.G, c.B)),
            new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(130, c.R, c.G, c.B)), 1)))
        .ToArray();

    /// <summary>Section kinds with label and colour; also used for the legend below the timeline.</summary>
    public static readonly IReadOnlyList<(string Kind, string Label, Color Color)> SectionLegend =
    [
        ("music", "Musik", Color.Parse("#8FC7B5")),
        ("announcement", "Ansage", Color.Parse("#A5C9DC")),
        ("applause", "Applaus", Color.Parse("#F0CF8C")),
        ("break", "Pause", Color.Parse("#8D9598")),
        ("protected", "Unmarkiert", Color.Parse("#C4C9B0")),
    ];

    private static readonly Dictionary<string, (string Label, IBrush Brush)> SectionStyles = SectionLegend
        .ToDictionary(s => s.Kind, s => (s.Label, (IBrush)new ImmutableSolidColorBrush(s.Color)), StringComparer.Ordinal);

    private static readonly StreamGeometry PlayheadHead = CreatePlayheadHead();

    // ---- State ----

    private ProjectDocument? _project;
    private int _playheadFrame;
    private int? _selectionStart;
    private int? _selectionEnd;
    private readonly TimelineViewport _view = new(0, 1, 100);
    private readonly PlayheadOverlay _playheadLayer;

    private bool _videoSorted, _audioSorted, _cutsSorted, _sectionsSorted;
    private List<MediaSpan> _uncutVideo = [];
    private bool _uncutVideoSorted;
    private List<MediaSpan> _uncutAudio = [];
    private bool _uncutAudioSorted;
    private bool _showOriginal;

    /// <summary>When true, displays the full uncut original clips/waveform and subtle cut markers.</summary>
    public bool ShowOriginal
    {
        get => _showOriginal;
        set
        {
            if (_showOriginal == value) return;
            _showOriginal = value;
            InvalidateTracks();
        }
    }

    private static readonly IBrush CutOriginalFillBrush = new ImmutableSolidColorBrush(Color.FromArgb(168, 0x10, 0x12, 0x14));
    private readonly Dictionary<string, int> _recordingIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _uncertainText = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<FrameSpan>> _uncertainSpans = new(StringComparer.Ordinal);
    private int[] _sceneBoundaries = [];

    private Func<MediaSpan, WaveformPeaks?>? _waveformLookup;
    private bool _waveformLoading;
    private float[] _waveColumns = [];

    private ThumbnailCache<Bitmap>? _thumbnails;
    private int _thumbnailRedrawPending;
    private readonly HashSet<ThumbnailKey> _wantedThumbnails = [];

    private readonly Dictionary<TextKey, FormattedText> _textCache = new();

    private enum DragMode { None, Scrub, TrimStart, TrimEnd, Select, RollClipBoundary, TitleMove, TitleStart, TitleEnd, SceneEdge, CutStart, CutEnd }
    private DragMode _dragMode = DragMode.None;
    private int _dragAnchorFrame;
    private int _dragPreviewFrame;
    private int _dragCutIndex = -1;
    private int _dragOriginFrame;
    private double _pointerDownX;
    private IReadOnlyList<SnapTarget> _snapTargets = [];
    private SnapTarget? _activeSnap;

    private int _rollingLeftIndex = -1;
    private (int MinFrame, int MaxFrame) _rollingLimits;

    private enum HoverPart { None, TrimStart, TrimEnd, Seam, Cut, RestoreButton, Section, Header, Title, TitleStart, TitleEnd, Scene, SceneEdge, CutStartEdge, CutEndEdge }

    private double _titleTop;
    private string? _titleDragId;
    private int _titleDragGrabOffset;
    private (int Start, int End) _titlePreview;

    /// <summary>The title shown in the title panel; drawn highlighted.</summary>
    public string? SelectedTitleId { get; private set; }
    private HoverPart _hoverPart;
    private int _hoverIndex = -1;
    private Rect? _restoreButtonRect;
    private string? _toolTipText;

    private double _tracksTop;
    private double _tracksBottom;
    private double _sectionTop;
    private readonly List<(double Top, double Bottom, string RecordingId)> _videoRowHitMap = [];

    public event Action<int>? SeekRequested;
    public event Action<string, int>? TrimEdgeRequested;
    public event Action<int, int>? RestoreCutRequested;
    public event Action<int?, int?>? SelectionChanged;
    public event Action<int, string>? SwitchRecordingRequested;
    /// <summary>Right click on the tracks: frame under the pointer, for the camera context menu.</summary>
    public event Action<int>? ClipContextRequested;
    public event Action<MediaSpan, MediaSpan, int>? RollingEditPreview;
    public event Action<int, int>? RollingEditCommitted;
    public event Action? RollingEditEnded;
    /// <summary>A cut start/end edge was dragged: cutIndex, isStartEdge, newFrame.</summary>
    public event Action<int, bool, int>? CutEdgeMoved;
    /// <summary>Double click on the empty title track: create a title at this frame.</summary>
    public event Action<int>? TitleCreateRequested;
    /// <summary>A title was clicked (or null: the selection was cleared).</summary>
    public event Action<string?>? TitleSelected;
    /// <summary>A title was moved or resized on the title track: id, new start, new end.</summary>
    public event Action<string, int, int>? TitleMoved;
    /// <summary>Zoom or horizontal position changed (for the scroll bar and the zoom display).</summary>
    public event Action? ViewportChanged;

    public TimelineControl()
    {
        ClipToBounds = true;
        Focusable = true;
        _playheadLayer = new PlayheadOverlay(this) { IsHitTestVisible = false };
        VisualChildren.Add(_playheadLayer);
    }

    /// <summary>While playing, the view pages along with the playhead. The user can switch this off.</summary>
    public bool FollowPlayhead { get; set; } = true;

    /// <summary>Preview images on the camera tracks when zoomed in.</summary>
    public bool ThumbnailsEnabled { get; set; } = true;

    public int PlayheadFrame
    {
        get => _playheadFrame;
        set
        {
            if (_playheadFrame == value) return;
            _playheadFrame = value;
            if (FollowPlayhead && _dragMode == DragMode.None && HasTimeline && _view.Follow(value))
                OnViewportMoved();
            _playheadLayer.InvalidateVisual();
        }
    }

    /// <summary>Zoom factor: 1 shows the whole project, <see cref="MaxZoom"/> shows single frames.</summary>
    public double Zoom
    {
        get => _view.Zoom;
        set
        {
            _view.SetZoom(value, PlayheadAnchorX());
            OnViewportMoved();
        }
    }

    public double MaxZoom => _view.MaxZoom;
    public bool IsFrameLevel => _view.IsFrameLevel;
    /// <summary>Left edge of the view, on the same scale as <see cref="ProjectStartFrame"/> and <see cref="ProjectEndFrame"/>.</summary>
    public double VisibleStartFrame => _view.OffsetFrame;
    public double VisibleFrames => _view.VisibleFrames;
    public int ProjectStartFrame => _view.ViewStart;
    public int ProjectEndFrame => _view.ViewEnd;

    private bool _filmView;

    /// <summary>True shows only the film: removed ranges take no room. False shows the whole concert.</summary>
    public bool FilmView
    {
        get => _filmView;
        set
        {
            if (_filmView == value) return;
            _filmView = value;
            UpdateFilmMap();
            OnViewportMoved();
        }
    }

    private void UpdateFilmMap() =>
        _view.SetMap(_filmView && _project?.Synchronization is { } sync && _project.Draft is { } draft
            ? FilmTimeMap.Create(draft.Cuts, sync.StartFrame, sync.EndFrame)
            : null);

    /// <summary>The light layer that only draws the playhead; it is redrawn on every playhead move.</summary>
    public Control PlayheadLayer => _playheadLayer;

    public (int Start, int End)? Selection =>
        _selectionStart.HasValue && _selectionEnd.HasValue && _selectionStart.Value < _selectionEnd.Value
            ? (_selectionStart.Value, _selectionEnd.Value)
            : null;

    private bool HasTimeline => _project?.Synchronization is { } s && _project.Draft is not null && s.EndFrame > s.StartFrame;

    public void SetProject(ProjectDocument? project)
    {
        _project = project;
        _rollingLeftIndex = -1;
        _hoverPart = HoverPart.None;
        _hoverIndex = -1;
        _restoreButtonRect = null;
        _recordingIndex.Clear();
        _uncertainText.Clear();
        _uncertainSpans.Clear();
        if (project?.Synchronization is { } sync && project.Draft is { } draft)
        {
            _view.Resize(sync.StartFrame, sync.EndFrame, TrackWidth(Bounds.Width));
            UpdateFilmMap();
            for (var i = 0; i < project.Recordings.Count; i++)
            {
                var id = project.Recordings[i].Id;
                _recordingIndex[id] = i;
                _uncertainText[id] = AudioSyncEngine.DescribeUncertainSources(sync, id);
                _uncertainSpans[id] = _uncertainText[id] is null ? [] : AudioSyncEngine.UncertainSpans(sync, id).ToList();
            }
            try { _transitions = TransitionPlanner.Plan(project); }
            catch { _transitions = []; }
            _videoSorted = TimelineCulling.IsSortedAndDisjoint(draft.Video, c => c.StartFrame, c => c.EndFrame);
            _audioSorted = TimelineCulling.IsSortedAndDisjoint(draft.Audio, c => c.StartFrame, c => c.EndFrame);
            _cutsSorted = TimelineCulling.IsSortedAndDisjoint(draft.Cuts, c => c.StartFrame, c => c.EndFrame);
            _sectionsSorted = TimelineCulling.IsSortedAndDisjoint(draft.Sections, c => c.StartFrame, c => c.EndFrame);
            _uncutVideo = ConcertDraftEngine.UncutVideo(project);
            _uncutVideoSorted = TimelineCulling.IsSortedAndDisjoint(_uncutVideo, c => c.StartFrame, c => c.EndFrame);
            _uncutAudio = ConcertDraftEngine.BuildMasterAudio(sync);
            _uncutAudioSorted = TimelineCulling.IsSortedAndDisjoint(_uncutAudio, c => c.StartFrame, c => c.EndFrame);

            var inFrame = ConcertDraftEngine.LeadingCutEnd(draft, sync);
            if (_playheadFrame < sync.StartFrame || _playheadFrame >= sync.EndFrame)
                _playheadFrame = Math.Min(sync.EndFrame - 1, inFrame);
            if (_selectionStart.HasValue && _selectionEnd.HasValue)
            {
                var s = Math.Clamp(_selectionStart.Value, sync.StartFrame, sync.EndFrame);
                var e = Math.Clamp(_selectionEnd.Value, sync.StartFrame, sync.EndFrame);
                if (s < e) { _selectionStart = s; _selectionEnd = e; }
                else { _selectionStart = null; _selectionEnd = null; }
            }
        }
        else
        {
            _selectionStart = null;
            _selectionEnd = null;
            _uncutVideo = [];
            _uncutAudio = [];
        }
        UpdateToolTip(null);
        InvalidateMeasure();
        InvalidateTracks();
        ViewportChanged?.Invoke();
    }

    public void SetSelection(int? start, int? end)
    {
        if (start.HasValue && end.HasValue && start.Value < end.Value)
        {
            _selectionStart = start.Value;
            _selectionEnd = end.Value;
        }
        else
        {
            _selectionStart = null;
            _selectionEnd = null;
        }
        SelectionChanged?.Invoke(_selectionStart, _selectionEnd);
        InvalidateTracks();
    }

    /// <summary>Scene boundaries from the scene detection (Ticket 11); they are snap targets and marked on the ruler.</summary>
    public void SetSceneBoundaries(IEnumerable<int> frames)
    {
        _sceneBoundaries = frames.Distinct().Order().ToArray();
        InvalidateTracks();
    }

    /// <summary>Source of the master-audio waveform; <paramref name="loading"/> shows a note while peaks are still computed.</summary>
    public void SetWaveformSource(Func<MediaSpan, WaveformPeaks?>? lookup, bool loading)
    {
        _waveformLookup = lookup;
        _waveformLoading = loading;
        InvalidateTracks();
    }

    /// <summary>Redraws the track layer (everything except the playhead).</summary>
    public void InvalidateTracks() => InvalidateVisual();

    public void ZoomAt(double factor, double xInControl)
    {
        _view.ZoomAt(factor, Math.Clamp(xInControl - HeaderWidth, 0, _view.WidthPx));
        OnViewportMoved();
    }

    public void ZoomToFit()
    {
        _view.FitAll();
        OnViewportMoved();
    }

    public void ZoomToFrames()
    {
        _view.SetZoom(_view.MaxZoom, PlayheadAnchorX());
        OnViewportMoved();
    }

    public bool ZoomToSelection()
    {
        if (Selection is not { } sel) return false;
        _view.ZoomToRange(sel.Start, sel.End);
        OnViewportMoved();
        return true;
    }

    public void ScrollToFrame(int frame)
    {
        _view.CenterOn(frame);
        OnViewportMoved();
    }

    /// <summary>Sets the first visible frame (from the horizontal scroll bar).</summary>
    public void SetHorizontalOffset(double offsetFrame)
    {
        _view.ScrollTo(offsetFrame);
        OnViewportMoved();
    }

    /// <summary>Clips that the track layer draws in the current view, for the performance measurement.</summary>
    public (int Visible, int Total) CountVisibleClips()
    {
        if (_project?.Draft is not { } draft) return (0, 0);
        var (first, end) = VisibleIndices(draft.Video, _videoSorted, c => c.StartFrame, c => c.EndFrame);
        return (end - first, draft.Video.Count);
    }

    public double GetFrameX(int frame) => HeaderWidth + _view.FrameToX(frame);

    public int GetFrameAtX(double x) => HasTimeline ? _view.XToFrame(x - HeaderWidth) : 0;

    private double PlayheadAnchorX()
    {
        var x = _view.FrameToX(_playheadFrame);
        return x >= 0 && x <= _view.WidthPx ? x : _view.WidthPx / 2;
    }

    private void OnViewportMoved()
    {
        InvalidateTracks();
        _playheadLayer.InvalidateVisual();
        ViewportChanged?.Invoke();
    }

    private static double TrackWidth(double totalWidth) => Math.Max(100, totalWidth - HeaderWidth);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 900 : Math.Max(400, availableSize.Width);
        _playheadLayer.Measure(availableSize);
        return new Size(width, TotalHeight());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (HasTimeline)
        {
            var sync = _project!.Synchronization!;
            var before = (_view.WidthPx, _view.StartFrame, _view.EndFrame);
            _view.Resize(sync.StartFrame, sync.EndFrame, TrackWidth(finalSize.Width));
            if (before != (_view.WidthPx, _view.StartFrame, _view.EndFrame))
                Dispatcher.UIThread.Post(() => ViewportChanged?.Invoke());
        }
        _playheadLayer.Arrange(new Rect(finalSize));
        return finalSize;
    }

    private double TotalHeight()
    {
        var recCount = Math.Max(1, _project?.Recordings.Count ?? 1);
        return RulerHeight
            + RowGap + ProgramRowHeight
            + recCount * (VideoRowHeight + RowGap)
            + RowGap + AudioRowHeight
            + (_project?.Draft?.AudioTracks?.Count ?? 0) * (MusicRowHeight + RowGap)
            + RowGap + SectionBarHeight
            + RowGap + TitleRowHeight
            + RowGap + SceneRowHeight + 6;
    }

    private (int Start, int End) EffectiveClipSpan(DraftDocument draft, int clipIndex)
    {
        var clip = draft.Video[clipIndex];
        if (_dragMode == DragMode.RollClipBoundary)
        {
            if (clipIndex == _rollingLeftIndex)
                return (clip.StartFrame, _dragPreviewFrame);
            if (clipIndex == _rollingLeftIndex + 1)
                return (_dragPreviewFrame, clip.EndFrame);
        }
        return (clip.StartFrame, clip.EndFrame);
    }

    /// <summary>Visible index range, one span wider on both sides so rolling-edit previews and borders stay visible.</summary>
    private (int First, int End) VisibleIndices<T>(IReadOnlyList<T> spans, bool sorted, Func<T, int> start, Func<T, int> end)
    {
        if (!sorted) return (0, spans.Count);
        var (first, last) = TimelineCulling.VisibleRange(spans, start, end, _view.VisibleStartFrame, _view.VisibleEndFrame);
        return (Math.Max(0, first - 1), Math.Min(spans.Count, last + 1));
    }

    private double X(double frame) => HeaderWidth + _view.FrameToX(frame);

    /// <summary>Rectangle of a frame span clipped to the visible track area, or null when it is not visible.</summary>
    private Rect? SpanRect(double startFrame, double endFrame, double top, double height, double minWidth = 0.5)
    {
        var x1 = X(startFrame);
        var x2 = X(endFrame);
        if (x2 - x1 < minWidth) return null;
        var left = Math.Max(x1, HeaderWidth - 4);
        var right = Math.Min(x2, Bounds.Width + 4);
        if (right <= left) return null;
        return new Rect(left, top, right - left, height);
    }

    public override void Render(DrawingContext ctx)
    {
        _videoRowHitMap.Clear();
        _restoreButtonRect = null;
        var bounds = new Rect(Bounds.Size);
        ctx.FillRectangle(BackgroundBrush, bounds);

        var sync = _project?.Synchronization;
        var draft = _project?.Draft;
        if (sync is null || draft is null || sync.EndFrame <= sync.StartFrame)
        {
            ctx.DrawText(Text("Öffne ein Projekt links oder lege über „+ Neues Projekt“ ein neues an.", 13, TextMutedBrush),
                new Point(16, bounds.Height / 2 - 10));
            return;
        }

        var totalW = bounds.Width;
        ctx.FillRectangle(HeaderBrush, new Rect(0, 0, HeaderWidth, bounds.Height));

        // 1. Ruler
        ctx.FillRectangle(RulerBrush, new Rect(0, 0, totalW, RulerHeight));
        ctx.DrawLine(SeparatorPen, new Point(0, RulerHeight), new Point(totalW, RulerHeight));
        ctx.DrawText(Text("SPUREN", 10.5, TextLabelBrush, FontWeight.Bold), new Point(10, 6));
        using (ctx.PushClip(new Rect(HeaderWidth, 0, totalW - HeaderWidth, bounds.Height)))
            DrawRuler(ctx, sync);

        var y = RulerHeight + RowGap;
        _tracksTop = y;

        var displayVideo = _showOriginal ? _uncutVideo : draft.Video;
        var displayVideoSorted = _showOriginal ? _uncutVideoSorted : _videoSorted;
        var displayAudio = _showOriginal ? _uncutAudio : draft.Audio;
        var displayAudioSorted = _showOriginal ? _uncutAudioSorted : _audioSorted;

        // 2. Program output track (PGM)
        DrawTrackHeader(ctx, y, ProgramRowHeight, "PGM", _showOriginal ? "Original (ungeschnitten)" : "Aktiver Schnitt", AccentProgramBrush);
        ctx.FillRectangle(ProgramRowBrush, new Rect(HeaderWidth, y, totalW - HeaderWidth, ProgramRowHeight));
        var (vFirst, vEnd) = VisibleIndices(displayVideo, displayVideoSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = vFirst; i < vEnd; i++)
        {
            var clip = displayVideo[i];
            var (sFrame, eFrame) = _showOriginal ? (clip.StartFrame, clip.EndFrame) : EffectiveClipSpan(draft, i);
            if (SpanRect(sFrame, eFrame, y + 2, ProgramRowHeight - 4) is not { } rect) continue;
            var style = StyleFor(clip.Recording);
            DrawClip(ctx, style?.Solid ?? GapClipBrush, ClipBorderPen, rect);
            if (rect.Width > 36)
            {
                using (ctx.PushClip(rect.Deflate(3)))
                    ctx.DrawText(Text(RecordingName(clip.Recording) ?? "Lücke", 10.5, WhiteBrush, FontWeight.SemiBold), new Point(rect.X + 4, rect.Y + 3));
            }
        }
        // Transitions: where the pictures blend (white: project rule, amber: exception for this cut point).
        foreach (var t in _transitions)
        {
            var b = t.Boundary;
            if (_showOriginal && b.Kind != BoundaryKind.CameraChange) continue;
            var brush = t.Exception ? TransitionExceptionBrush : TransitionBrush;
            if (b.Kind == BoundaryKind.CameraChange)
                DrawTransition(ctx, b.Frame - t.Half, b.Frame + t.Half, y, brush);
            else
            {
                DrawTransition(ctx, b.Frame - t.Half, b.Frame, y, brush);
                DrawTransition(ctx, b.NextFrame, b.NextFrame + t.Half, y, brush);
            }
        }
        y += ProgramRowHeight + RowGap;

        // 3. One track per camera (V1, V2, ...)
        var thumbStep = ThumbnailsEnabled ? ThumbnailPlanner.StepFrames(_view, sync.Fps, ThumbWidth() + 4) : null;
        _wantedThumbnails.Clear();
        for (var idx = 0; idx < _project!.Recordings.Count; idx++)
        {
            var rec = _project.Recordings[idx];
            var style = RecordingStyles[idx % RecordingStyles.Length];
            var bright = draft.Brightness.GetValueOrDefault(rec.Id, 0);
            var subTitle = bright != 0 ? $"{rec.Name} ({(bright > 0 ? "+" : "−")}{Math.Abs(bright)} %)" : rec.Name;
            var uncertain = _uncertainText.GetValueOrDefault(rec.Id);
            DrawTrackHeader(ctx, y, VideoRowHeight, $"V{idx + 1}", uncertain is null ? subTitle : $"⚠ {subTitle}", style.Solid);
            if (uncertain is not null)
                ctx.DrawRectangle(null, UncertainHeaderPen, new Rect(2, y + 1, HeaderWidth - 6, VideoRowHeight - 2), 4, 4);
            ctx.FillRectangle(VideoRowBrush, new Rect(HeaderWidth, y, totalW - HeaderWidth, VideoRowHeight));
            ctx.DrawLine(RowLinePen, new Point(0, y + VideoRowHeight + RowGap / 2), new Point(totalW, y + VideoRowHeight + RowGap / 2));
            _videoRowHitMap.Add((y, y + VideoRowHeight, rec.Id));

            // Coverage of the synchronized source files of this camera
            if (sync.Recordings.TryGetValue(rec.Id, out var sources))
            {
                foreach (var src in sources)
                {
                    if (src.Video is null || SpanRect(src.Video.StartFrame, src.Video.EndFrame, y + 3, VideoRowHeight - 6, 1) is not { } sRect) continue;
                    ctx.DrawRectangle(style.MutedFill, style.MutedBorder, sRect, 3, 3);
                    if (sRect.Width > 54 && thumbStep is null)
                    {
                        using (ctx.PushClip(sRect.Deflate(4)))
                            ctx.DrawText(Text(Path.GetFileName(src.Path), 10, TextSourceBrush), new Point(sRect.X + 5, sRect.Y + 9));
                    }
                }
            }

            if (thumbStep is { } step)
                DrawThumbnails(ctx, sync, rec.Id, step, y);

            // Uncertain placements: hatched in warning colour at their estimated position.
            if (_uncertainSpans.TryGetValue(rec.Id, out var spans))
            {
                foreach (var span in spans)
                {
                    if (SpanRect(span.StartFrame, span.EndFrame, y + 3, VideoRowHeight - 6, 1) is not { } hRect) continue;
                    ctx.DrawRectangle(HatchFillBrush, HatchPen, hRect, 3, 3);
                    using (ctx.PushClip(hRect))
                    {
                        for (var hx = hRect.X - hRect.Height; hx < hRect.Right; hx += 8)
                            ctx.DrawLine(HatchPen, new Point(hx, hRect.Bottom), new Point(hx + hRect.Height, hRect.Y));
                    }
                }
            }

            // Active (on-air) clips of this camera, including the live rolling-edit preview.
            for (var cIdx = vFirst; cIdx < vEnd; cIdx++)
            {
                var clip = displayVideo[cIdx];
                if (clip.Recording != rec.Id) continue;
                var (sFrame, eFrame) = _showOriginal ? (clip.StartFrame, clip.EndFrame) : EffectiveClipSpan(draft, cIdx);
                if (SpanRect(sFrame, eFrame, y + 3, VideoRowHeight - 6, 0.8) is not { } aRect) continue;
                DrawClip(ctx, thumbStep is null ? style.Solid : style.ActiveTint, ActiveClipPen, aRect);
                if (aRect.Width > 44 && thumbStep is null)
                {
                    using (ctx.PushClip(aRect.Deflate(3)))
                        ctx.DrawText(Text("Aktiv", 10.5, WhiteBrush, FontWeight.SemiBold), new Point(aRect.X + 5, aRect.Y + 9));
                }
            }
            y += VideoRowHeight + RowGap;
        }
        _thumbnails?.KeepOnly(_wantedThumbnails);

        // 4. Master audio track (A1) with waveform
        var masterName = sync.Master is not null ? RecordingName(sync.Master) ?? "Master-Ton" : "Master-Ton";
        DrawTrackHeader(ctx, y, AudioRowHeight, "A1", _waveformLoading ? $"Ton · {masterName} (Wellenform lädt …)" : $"Ton · {masterName}", AccentAudioBrush);
        ctx.FillRectangle(AudioRowBrush, new Rect(HeaderWidth, y, totalW - HeaderWidth, AudioRowHeight));
        var (aFirst, aEnd) = VisibleIndices(displayAudio, displayAudioSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = aFirst; i < aEnd; i++)
        {
            var seg = displayAudio[i];
            if (SpanRect(seg.StartFrame, seg.EndFrame, y + 2, AudioRowHeight - 4) is not { } aRect) continue;
            DrawClip(ctx, seg.Recording is not null ? AudioClipBrush : AudioMissingBrush, ClipBorderPen, aRect);
        }
        DrawWaveform(ctx, sync, displayAudio, displayAudioSorted, y);
        _tracksBottom = y + AudioRowHeight;
        var allTracksHeight = _tracksBottom - _tracksTop;
        y = _tracksBottom + RowGap;
        y = DrawMusicRows(ctx, draft, sync, y, totalW);
        _sectionTop = y;

        // 5. Removed ranges across all tracks
        var (cFirst, cEnd) = VisibleIndices(draft.Cuts, _cutsSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = cFirst; i < cEnd && _view.Map is null; i++)
            DrawCut(ctx, draft.Cuts[i], i, allTracksHeight);

        // 6. Section bar
        ctx.DrawText(Text("Abschnitte", 10, TextLabelBrush), new Point(10, y + 1));
        var (sFirst, sEnd) = VisibleIndices(draft.Sections, _sectionsSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = sFirst; i < sEnd; i++)
        {
            var sec = draft.Sections[i];
            if (SpanRect(sec.StartFrame, sec.EndFrame, y, SectionBarHeight, 0) is not { } secRect) continue;
            var (label, brush) = SectionStyle(sec.Kind);
            ctx.FillRectangle(brush, new Rect(secRect.X, secRect.Y, Math.Max(1, secRect.Width - 1), secRect.Height));
            if (secRect.Width > 48)
            {
                using (ctx.PushClip(secRect.Deflate(2)))
                    ctx.DrawText(Text(label, 10, TextSectionBrush, FontWeight.SemiBold), new Point(secRect.X + 4, secRect.Y + 1));
            }
        }

        // 6b. Title track (Ticket 23): titles sit on concert time, like everything above.
        DrawTitleRow(ctx, draft, _sectionTop + SectionBarHeight + RowGap, totalW);
        DrawSceneRow(ctx, _titleTop + TitleRowHeight + RowGap, totalW);

        // 7. Hovered or dragged clip seam or cut edge
        var activeSeamIdx = _dragMode == DragMode.RollClipBoundary ? _rollingLeftIndex : (_hoverPart == HoverPart.Seam ? _hoverIndex : -1);
        if (activeSeamIdx >= 0 && activeSeamIdx + 1 < draft.Video.Count)
        {
            var seamFrame = _dragMode == DragMode.RollClipBoundary ? _dragPreviewFrame : draft.Video[activeSeamIdx].EndFrame;
            var sx = X(seamFrame);
            ctx.DrawLine(_dragMode == DragMode.RollClipBoundary ? SeamDragPen : SeamHoverPen, new Point(sx, _tracksTop), new Point(sx, _tracksBottom));
        }
        if (_dragMode is DragMode.CutStart or DragMode.CutEnd && _dragCutIndex >= 0 && _dragCutIndex < draft.Cuts.Count)
        {
            // Inside a removed range the film view has no position of its own, so the line follows the pointer.
            var ex = _view.Map is { } map && !map.IsKept(_dragPreviewFrame)
                ? X(_dragOriginFrame) + (_dragPreviewFrame - _dragOriginFrame) * _view.PixelsPerFrame
                : X(_dragPreviewFrame);
            ctx.DrawLine(SeamDragPen, new Point(ex, _tracksTop), new Point(ex, _tracksBottom));
        }
        else if (_hoverPart is HoverPart.CutStartEdge or HoverPart.CutEndEdge && _hoverIndex >= 0 && _hoverIndex < draft.Cuts.Count)
        {
            var edgeFrame = _hoverPart == HoverPart.CutStartEdge ? draft.Cuts[_hoverIndex].StartFrame : draft.Cuts[_hoverIndex].EndFrame;
            var ex = X(edgeFrame);
            ctx.DrawLine(SeamHoverPen, new Point(ex, _tracksTop), new Point(ex, _tracksBottom));
        }

        // 8. Drag ghost for start/end trim
        var inFrame = _dragMode == DragMode.TrimStart ? _dragPreviewFrame : ConcertDraftEngine.LeadingCutEnd(draft, sync);
        var outFrame = _dragMode == DragMode.TrimEnd ? _dragPreviewFrame : ConcertDraftEngine.TrailingCutStart(draft, sync);
        if (_dragMode == DragMode.TrimStart && SpanRect(sync.StartFrame, inFrame, _tracksTop, allTracksHeight) is { } startGhost)
            ctx.FillRectangle(GhostBrush, startGhost);
        if (_dragMode == DragMode.TrimEnd && SpanRect(outFrame, sync.EndFrame, _tracksTop, allTracksHeight) is { } endGhost)
            ctx.FillRectangle(GhostBrush, endGhost);

        // 9. Selection
        if (Selection is { } sel && SpanRect(sel.Start, sel.End, _tracksTop, allTracksHeight, 0) is { } selRect)
        {
            ctx.FillRectangle(SelectionBrush, new Rect(selRect.X, selRect.Y, Math.Max(2, selRect.Width), selRect.Height));
            ctx.DrawLine(SelectionPen, new Point(X(sel.Start), _tracksTop), new Point(X(sel.Start), _tracksBottom));
            ctx.DrawLine(SelectionPen, new Point(X(sel.End), _tracksTop), new Point(X(sel.End), _tracksBottom));
        }

        // 10. Start/end handles
        DrawHandle(ctx, X(inFrame), _tracksTop, allTracksHeight, isStart: true,
            hovered: _hoverPart == HoverPart.TrimStart || _dragMode == DragMode.TrimStart);
        DrawHandle(ctx, X(outFrame), _tracksTop, allTracksHeight, isStart: false,
            hovered: _hoverPart == HoverPart.TrimEnd || _dragMode == DragMode.TrimEnd);

        // 11. Snap indicator while dragging
        if (_dragMode != DragMode.None && _activeSnap is { } snap)
        {
            var snapX = X(snap.Frame);
            ctx.DrawLine(SnapPen, new Point(snapX, 0), new Point(snapX, bounds.Height));
            var label = Text(snap.Label, 10, TextSectionBrush, FontWeight.SemiBold);
            var lx = Math.Clamp(snapX + 4, HeaderWidth, totalW - label.Width - 8);
            ctx.FillRectangle(SnapBrush, new Rect(lx - 3, RulerHeight + 1, label.Width + 6, label.Height + 2), 3);
            ctx.DrawText(label, new Point(lx, RulerHeight + 2));
        }

        ctx.DrawLine(SeparatorPen, new Point(HeaderWidth, 0), new Point(HeaderWidth, bounds.Height));
    }

    public void SelectTitle(string? id)
    {
        if (SelectedTitleId == id) return;
        SelectedTitleId = id;
        InvalidateTracks();
    }

    private (int Start, int End) TitleSpanOf(TitleSpan t) =>
        _titleDragId == t.Id && _dragMode is DragMode.TitleMove or DragMode.TitleStart or DragMode.TitleEnd
            ? _titlePreview
            : (t.StartFrame, t.EndFrame);

    private void DrawTransition(DrawingContext ctx, int start, int end, double y, IBrush brush)
    {
        if (SpanRect(start, end, y + 2, ProgramRowHeight - 4, 4) is not { } r) return;
        ctx.FillRectangle(brush, r);
        ctx.DrawLine(TransitionPen, r.TopLeft, r.BottomRight);
        ctx.DrawLine(TransitionPen, r.BottomLeft, r.TopRight);
    }

    /// <summary>
    /// Free sound tracks (ticket 32), one row each, below the cut tracks: they run through removed parts, so the bar
    /// reaches as far into the concert as the film plays the track.
    /// </summary>
    private double DrawMusicRows(DrawingContext ctx, DraftDocument draft, SyncReport sync, double y, double totalW)
    {
        if (draft.AudioTracks is not { Count: > 0 } tracks) return y;
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            DrawTrackHeader(ctx, y, MusicRowHeight, $"M{i + 1}", track.Muted ? $"{track.Name} (stumm)" : track.Name, AccentAudioBrush);
            ctx.FillRectangle(AudioRowBrush, new Rect(HeaderWidth, y, totalW - HeaderWidth, MusicRowHeight));
            if (AudioTrackPlanner.PlaceOne(draft, track, sync.Fps) is { } placement)
            {
                var (start, end) = AudioTrackPlanner.ConcertSpan(draft, placement, sync.Fps);
                if (SpanRect(start, end, y + 2, MusicRowHeight - 4, 2) is { } rect)
                {
                    DrawClip(ctx, track.Muted ? MusicMutedBrush : AudioClipBrush, ClipBorderPen, rect);
                    if (rect.Width > 40)
                        using (ctx.PushClip(rect.Deflate(2)))
                            ctx.DrawText(Text(placement.FadeStart is null ? track.Name : $"{track.Name} · blendet am Filmende aus", 10, TextLabelBrush),
                                new Point(rect.X + 4, rect.Y + 3));
                }
            }
            y += MusicRowHeight + RowGap;
        }
        return y;
    }

    private void DrawTitleRow(DrawingContext ctx, DraftDocument draft, double y, double totalW)
    {
        _titleTop = y;
        DrawTrackHeader(ctx, y, TitleRowHeight, "T", "Titel (Doppelklick: neu)", AccentTitleBrush);
        ctx.FillRectangle(TitleRowBrush, new Rect(HeaderWidth, y, totalW - HeaderWidth, TitleRowHeight));
        foreach (var t in draft.Titles ?? [])
        {
            var (start, end) = TitleSpanOf(t);
            if (SpanRect(start, end, y + 2, TitleRowHeight - 4, 2) is not { } rect) continue;
            // A title wholly inside a removed range is kept but not shown in the film.
            var hidden = !_showOriginal && draft.Cuts.Any(c => c.StartFrame <= start && end <= c.EndFrame);
            DrawClip(ctx, hidden ? TitleHiddenBrush : TitleClipBrush, t.Id == SelectedTitleId ? TitleSelectedPen : ClipBorderPen, rect);
            if (rect.Width > 24)
            {
                var label = (hidden ? "(ausgeblendet) " : "") + t.Text.Split('\n')[0];
                using (ctx.PushClip(rect.Deflate(3)))
                    ctx.DrawText(Text(label, 10.5, WhiteBrush, FontWeight.SemiBold), new Point(rect.X + 5, rect.Y + 4));
            }
        }
    }

    // ---- Scene track (ticket 11) ----

    /// <summary>Right click on the scene track: frame under the pointer.</summary>
    public event Action<int>? SceneContextRequested;
    /// <summary>A scene boundary was dragged: index of the scene that starts there, new frame.</summary>
    public event Action<int, int>? SceneBoundaryMoved;

    public void SetScenes(IReadOnlyList<SceneSpan>? scenes)
    {
        _scenes = scenes ?? [];
        InvalidateTracks();
    }

    private static IBrush SceneBrush(string kind) => kind switch
    {
        SceneSpan.Music => Solid("#3E7466"),
        SceneSpan.Speech => Solid("#3F6F88"),
        SceneSpan.Applause => Solid("#8A6A2A"),
        SceneSpan.Ambient => Solid("#5C6350"),
        _ => Solid("#4A5361"),
    };

    private void DrawSceneRow(DrawingContext ctx, double y, double totalW)
    {
        _sceneTop = y;
        DrawTrackHeader(ctx, y, SceneRowHeight, "S", _scenes.Count == 0 ? "Szenen (nach der Analyse)" : "Szenen · Rechtsklick", AccentProgramBrush);
        ctx.FillRectangle(SceneRowBrush, new Rect(HeaderWidth, y, totalW - HeaderWidth, SceneRowHeight));
        for (var i = 0; i < _scenes.Count; i++)
        {
            var (start, end) = SceneSpanOf(i);
            if (SpanRect(start, end, y + 2, SceneRowHeight - 4, 1) is not { } rect) continue;
            ctx.FillRectangle(SceneBrush(_scenes[i].Kind), rect);
            if (rect.Width > 30)
                using (ctx.PushClip(rect.Deflate(2)))
                    ctx.DrawText(Text(SceneSpan.KindLabel(_scenes[i].Kind), 10, WhiteBrush, FontWeight.SemiBold), new Point(rect.X + 4, rect.Y + 2));
            if (i > 0 && (_hoverPart == HoverPart.SceneEdge && _hoverIndex == i || _sceneDragIndex == i))
                ctx.DrawLine(SceneEdgePen, new Point(rect.X, y), new Point(rect.X, y + SceneRowHeight));
        }
    }

    private (int Start, int End) SceneSpanOf(int i)
    {
        var (start, end) = (_scenes[i].StartFrame, _scenes[i].EndFrame);
        if (_sceneDragIndex == i) start = _scenePreviewFrame;
        if (_sceneDragIndex == i + 1) end = _scenePreviewFrame;
        return (start, end);
    }

    private bool InSceneRow(Point pos) => pos.X >= HeaderWidth && pos.Y >= _sceneTop && pos.Y <= _sceneTop + SceneRowHeight;

    /// <summary>The scene under the pointer, or the boundary at the start of a scene (within a few pixels).</summary>
    private (HoverPart Part, int Index) SceneAt(Point pos)
    {
        if (!InSceneRow(pos) || _scenes.Count == 0) return (HoverPart.None, -1);
        for (var i = 1; i < _scenes.Count; i++)
            if (Math.Abs(pos.X - X(_scenes[i].StartFrame)) <= TitleEdgeHit) return (HoverPart.SceneEdge, i);
        var frame = FrameAt(pos.X);
        for (var i = 0; i < _scenes.Count; i++)
            if (_scenes[i].StartFrame <= frame && frame < _scenes[i].EndFrame) return (HoverPart.Scene, i);
        return (HoverPart.None, -1);
    }

    private string DescribeScene(int index, int fps)
    {
        var s = _scenes[index];
        var camera = s.Camera is not null ? RecordingName(s.Camera) : null;
        return $"Szene {SceneSpan.KindLabel(s.Kind)}: {TimeFormat.Timecode(s.StartFrame, fps)} – {TimeFormat.Timecode(s.EndFrame, fps)}"
            + $" ({TimeFormat.Seconds(s.EndFrame - s.StartFrame, fps)} s). Grenze: {(string.IsNullOrEmpty(s.Reason) ? "Start" : s.Reason)}."
            + (camera is not null ? $" Vorgeschlagene Kamera: {camera}." : "")
            + " Ränder ziehen verschiebt die Grenze, Rechtsklick: umbenennen, Grenze entfernen, als Abschnitte übernehmen.";
    }

    private bool InTitleRow(Point pos) => pos.X >= HeaderWidth && pos.Y >= _titleTop && pos.Y <= _titleTop + TitleRowHeight;

    /// <summary>The topmost title under the pointer and which part of it: body, start edge or end edge.</summary>
    private (TitleSpan? Title, HoverPart Part) TitleAt(Point pos, DraftDocument draft)
    {
        if (!InTitleRow(pos) || draft.Titles is null) return (null, HoverPart.None);
        for (var i = draft.Titles.Count - 1; i >= 0; i--)
        {
            var t = draft.Titles[i];
            var (x1, x2) = (X(t.StartFrame), X(t.EndFrame));
            if (pos.X < x1 - 2 || pos.X > x2 + 2) continue;
            if (x2 - x1 > 3 * TitleEdgeHit)
            {
                if (pos.X <= x1 + TitleEdgeHit) return (t, HoverPart.TitleStart);
                if (pos.X >= x2 - TitleEdgeHit) return (t, HoverPart.TitleEnd);
            }
            return (t, HoverPart.Title);
        }
        return (null, HoverPart.None);
    }

    private void DrawRuler(DrawingContext ctx, SyncReport sync)
    {
        var step = _view.RulerStepFrames(sync.Fps, 90);
        if (_view.Map is { } map)
        {
            // Film view: the ruler counts film time.
            var end = Math.Min(map.Length, _view.OffsetFrame + _view.VisibleFrames);
            for (var film = (int)Math.Floor(_view.OffsetFrame / step) * step; film < end; film += step)
            {
                var fx = HeaderWidth + (film - _view.OffsetFrame) * _view.PixelsPerFrame;
                ctx.DrawLine(TickPen, new Point(fx, RulerHeight - 8), new Point(fx, RulerHeight));
                var label = step < sync.Fps ? TimeFormat.Timecode(film, sync.Fps) : FormatTime(film, sync.Fps);
                ctx.DrawText(Text(label, 11, TextRulerBrush), new Point(fx + 3, 5));
            }
            return;
        }
        var frameLabels = step < sync.Fps;
        if (_view.IsFrameLevel)
        {
            // One small tick per frame, so single frames can be counted.
            var f0 = (int)Math.Floor(_view.VisibleStartFrame);
            for (var f = f0; f <= _view.VisibleEndFrame; f++)
            {
                var fx = X(f);
                ctx.DrawLine(FrameTickPen, new Point(fx, RulerHeight - 4), new Point(fx, RulerHeight));
            }
        }
        var first = (int)Math.Floor((_view.VisibleStartFrame - sync.StartFrame) / step) * step + sync.StartFrame;
        for (var frame = first; frame <= _view.VisibleEndFrame + step; frame += step)
        {
            var x = X(frame);
            ctx.DrawLine(TickPen, new Point(x, RulerHeight - 8), new Point(x, RulerHeight));
            var text = frameLabels || _view.IsFrameLevel ? TimeFormat.Timecode(frame, sync.Fps) : FormatTime(frame, sync.Fps);
            ctx.DrawText(Text(text, 11, TextRulerBrush), new Point(x + 3, 5));
        }
        // Scene boundaries (Ticket 11) as small marks on the ruler.
        if (_sceneBoundaries.Length > 0)
        {
            var i = Array.BinarySearch(_sceneBoundaries, (int)Math.Floor(_view.VisibleStartFrame));
            for (i = i < 0 ? ~i : i; i < _sceneBoundaries.Length && _sceneBoundaries[i] <= _view.VisibleEndFrame; i++)
            {
                var sx = X(_sceneBoundaries[i]);
                ctx.DrawLine(SceneMarkPen, new Point(sx, RulerHeight - 12), new Point(sx, RulerHeight));
            }
        }
    }

    private double ThumbWidth() => Math.Round((VideoRowHeight - 6) * 16.0 / 9.0);

    private void DrawThumbnails(DrawingContext ctx, SyncReport sync, string recordingId, int stepFrames, double rowTop)
    {
        _thumbnails ??= CreateThumbnailCache();
        var thumbW = ThumbWidth();
        var rowRect = new Rect(HeaderWidth, rowTop + 3, Math.Max(0, Bounds.Width - HeaderWidth), VideoRowHeight - 6);
        using (ctx.PushClip(rowRect))
        using (ctx.PushOpacity(0.85))
        {
            foreach (var slot in ThumbnailPlanner.SlotFrames(_view, stepFrames))
            {
                if (ThumbnailPlanner.KeyAt(sync, recordingId, slot) is not { } key) continue;
                _wantedThumbnails.Add(key);
                if (_thumbnails.Get(key) is { } bitmap)
                    ctx.DrawImage(bitmap, new Rect(X(slot), rowRect.Y, thumbW, rowRect.Height));
            }
        }
    }

    private ThumbnailCache<Bitmap> CreateThumbnailCache()
    {
        var directory = ThumbnailDiskStore.DefaultDirectory;
        var cache = new ThumbnailCache<Bitmap>(async (key, ct) =>
        {
            var bytes = await ThumbnailDiskStore.GetOrCreateAsync(directory, key, ThumbGrabWidth,
                c => FrameGrabber.GrabSourceFrameJpegAsync(key.Path, key.StreamIndex, key.SourceMillis / 1000.0, ThumbGrabWidth, c), ct);
            if (bytes is null) return null;
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }, capacity: 400, maxConcurrent: 2, evicted: bitmap => bitmap.Dispose());
        cache.Loaded += () =>
        {
            // Coalesce: many images arriving in a burst cause one redraw.
            if (Interlocked.Exchange(ref _thumbnailRedrawPending, 1) == 1) return;
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _thumbnailRedrawPending, 0);
                InvalidateTracks();
            }, DispatcherPriority.Background);
        };
        return cache;
    }

    private void DrawWaveform(DrawingContext ctx, SyncReport sync, IReadOnlyList<MediaSpan> audio, bool sorted, double rowTop)
    {
        if (_waveformLookup is null || !sorted) return;
        var columns = (int)Math.Ceiling(_view.WidthPx / WaveColumnWidth);
        if (_waveColumns.Length != columns) _waveColumns = new float[columns];
        TimelineWaveform.FillColumns(_waveColumns, _view, WaveColumnWidth, audio, sync, _waveformLookup);
        var mid = rowTop + AudioRowHeight / 2;
        var half = AudioRowHeight / 2 - 4;
        var geometry = new StreamGeometry();
        var any = false;
        using (var g = geometry.Open())
        {
            for (var c = 0; c < columns; c++)
            {
                var peak = _waveColumns[c];
                if (peak < 0.01f) continue;
                var x = HeaderWidth + c * WaveColumnWidth + WaveColumnWidth / 2;
                var h = Math.Max(0.5, peak * half);
                g.BeginFigure(new Point(x, mid - h), false);
                g.LineTo(new Point(x, mid + h));
                g.EndFigure(false);
                any = true;
            }
        }
        if (any) ctx.DrawGeometry(null, WavePen, geometry);
    }

    private void DrawCut(DrawingContext ctx, FrameSpan cut, int index, double allTracksHeight)
    {
        if (SpanRect(cut.StartFrame, cut.EndFrame, _tracksTop, allTracksHeight, 0) is not { } rect) return;
        if (rect.Width < 2) rect = new Rect(rect.X, rect.Y, 2, rect.Height);
        var hovered = (_hoverPart is HoverPart.Cut or HoverPart.RestoreButton) && _hoverIndex == index;
        // The original stays recognisable under the shade, so a removed range can be judged before it is restored.
        ctx.FillRectangle(_showOriginal ? CutOriginalFillBrush : CutFillBrush, rect);
        if (hovered)
            ctx.DrawRectangle(null, CutHoverPen, rect);

        if (hovered && rect.Width >= 30)
        {
            // Explicit restore: a button inside the removed range, only while the pointer is over it.
            var label = Text(rect.Width >= 130 ? "↺ Wiederherstellen" : "↺", 11, WhiteBrush, FontWeight.SemiBold);
            var bw = label.Width + 14;
            var bh = label.Height + 6;
            var bx = rect.X + (rect.Width - bw) / 2;
            var by = rect.Y + (rect.Height - bh) / 2;
            var button = new Rect(bx, by, bw, bh);
            ctx.FillRectangle(RestoreButtonBrush, button, 4);
            ctx.DrawText(label, new Point(bx + 7, by + 3));
            _restoreButtonRect = button;
        }
    }

    /// <summary>Clip block: narrow clips (zoomed far out) are plain rectangles, which is much cheaper to rasterize.</summary>
    private static void DrawClip(DrawingContext ctx, IBrush fill, IPen border, Rect rect)
    {
        if (rect.Width < 6)
            ctx.FillRectangle(fill, rect);
        else
            ctx.DrawRectangle(fill, border, rect, 3, 3);
    }

    private void DrawTrackHeader(DrawingContext ctx, double y, double height, string tag, string name, IBrush accent)
    {
        var badgeRect = new Rect(8, y + (height - 18) / 2, 34, 18);
        ctx.FillRectangle(accent, badgeRect, 4);
        var tagTxt = Text(tag, 10, WhiteBrush, FontWeight.Bold);
        ctx.DrawText(tagTxt, new Point(badgeRect.X + (badgeRect.Width - tagTxt.Width) / 2, badgeRect.Y + 2));

        var nameRect = new Rect(48, y, HeaderWidth - 54, height);
        using (ctx.PushClip(nameRect))
        {
            var nameTxt = Text(name, 11.5, TextHeaderBrush, FontWeight.Medium);
            ctx.DrawText(nameTxt, new Point(nameRect.X, y + (height - nameTxt.Height) / 2));
        }
    }

    private static void DrawHandle(DrawingContext ctx, double x, double top, double height, bool isStart, bool hovered)
    {
        var rect = isStart ? new Rect(x, top, HandleWidth, height) : new Rect(x - HandleWidth, top, HandleWidth, height);
        ctx.DrawRectangle(hovered ? HandleHoverBrush : HandleBrush, HandleBorderPen, rect, 2, 2);
        var gripX = rect.X + rect.Width / 2;
        ctx.DrawLine(HandleGripPen, new Point(gripX, top + height * 0.35), new Point(gripX, top + height * 0.65));
    }

    // ---- Hit testing ----

    private bool InTracks(Point pos) => pos.X >= HeaderWidth && pos.Y > RulerHeight && pos.Y <= _tracksBottom;

    private bool OnStartHandle(Point pos, int inFrame)
    {
        var x = X(inFrame);
        return InTracks(pos) && pos.X >= x - HandleHitSlack && pos.X <= x + HandleWidth + HandleHitSlack;
    }

    private bool OnEndHandle(Point pos, int outFrame)
    {
        var x = X(outFrame);
        return InTracks(pos) && pos.X >= x - HandleWidth - HandleHitSlack && pos.X <= x + HandleHitSlack;
    }

    private (bool IsStart, int CutIndex)? FindCutEdgeAt(Point pos, DraftDocument draft, SyncReport sync)
    {
        if (!InTracks(pos)) return null;
        var (first, end) = VisibleIndices(draft.Cuts, _cutsSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = first; i < end; i++)
        {
            var cut = draft.Cuts[i];
            if (_view.Map is not null)
            {
                // Film view: both edges lie on one seam. Left of it the end of the previous clip moves, right of it the next one's start.
                if (cut.StartFrame <= sync.StartFrame || cut.EndFrame >= sync.EndFrame || Math.Abs(pos.X - X(cut.StartFrame)) > BoundaryHitHalfWidth) continue;
                return (pos.X <= X(cut.StartFrame), i);
            }
            if (cut.StartFrame > sync.StartFrame && Math.Abs(pos.X - X(cut.StartFrame)) <= BoundaryHitHalfWidth)
                return (true, i);
            if (cut.EndFrame < sync.EndFrame && Math.Abs(pos.X - X(cut.EndFrame)) <= BoundaryHitHalfWidth)
                return (false, i);
        }
        return null;
    }

    private int FindCutBoundaryAt(Point pos, DraftDocument draft)
    {
        if (!InTracks(pos)) return -1;
        var inProgramRow = pos.Y <= RulerHeight + RowGap + ProgramRowHeight + 2;
        var hitRow = _videoRowHitMap.FirstOrDefault(r => pos.Y >= r.Top && pos.Y <= r.Bottom);
        if (!inProgramRow && hitRow.RecordingId is null) return -1;
        var (first, end) = VisibleIndices(draft.Video, _videoSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = Math.Max(0, first); i + 1 < Math.Min(draft.Video.Count, end + 1); i++)
        {
            var left = draft.Video[i];
            var right = draft.Video[i + 1];
            if (left.EndFrame != right.StartFrame) continue;
            if (!inProgramRow && hitRow.RecordingId != left.Recording && hitRow.RecordingId != right.Recording)
                continue;
            if (Math.Abs(pos.X - X(left.EndFrame)) <= BoundaryHitHalfWidth
                && ConcertDraftEngine.GetCutBoundaryLimits(_project!, i).HasValue)
                return i;
        }
        return -1;
    }

    private int FindCutAt(int frame, DraftDocument draft)
    {
        var (first, end) = VisibleIndices(draft.Cuts, _cutsSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = first; i < end; i++)
        {
            if (frame >= draft.Cuts[i].StartFrame && frame < draft.Cuts[i].EndFrame) return i;
        }
        return -1;
    }

    private int FindSectionAt(int frame, DraftDocument draft)
    {
        var (first, end) = VisibleIndices(draft.Sections, _sectionsSorted, c => c.StartFrame, c => c.EndFrame);
        for (var i = first; i < end; i++)
        {
            if (frame >= draft.Sections[i].StartFrame && frame < draft.Sections[i].EndFrame) return i;
        }
        return -1;
    }

    private (HoverPart Part, int Index) HitTest(Point pos, SyncReport sync, DraftDocument draft)
    {
        if (pos.X < HeaderWidth)
        {
            var row = _videoRowHitMap.FirstOrDefault(r => pos.Y >= r.Top && pos.Y <= r.Bottom);
            return row.RecordingId is not null && _uncertainText.GetValueOrDefault(row.RecordingId) is not null
                ? (HoverPart.Header, _recordingIndex.GetValueOrDefault(row.RecordingId, -1))
                : (HoverPart.None, -1);
        }
        if (_restoreButtonRect is { } button && button.Inflate(2).Contains(pos))
            return (HoverPart.RestoreButton, _hoverIndex);
        if (TitleAt(pos, draft) is { Title: { } title, Part: var titlePart })
            return (titlePart, draft.Titles!.IndexOf(title));
        if (SceneAt(pos) is { Part: not HoverPart.None } scene)
            return scene;
        if (OnStartHandle(pos, ConcertDraftEngine.LeadingCutEnd(draft, sync))) return (HoverPart.TrimStart, -1);
        if (OnEndHandle(pos, ConcertDraftEngine.TrailingCutStart(draft, sync))) return (HoverPart.TrimEnd, -1);
        if (FindCutBoundaryAt(pos, draft) is var seam and >= 0) return (HoverPart.Seam, seam);
        if (FindCutEdgeAt(pos, draft, sync) is { } cutEdge)
            return (cutEdge.IsStart ? HoverPart.CutStartEdge : HoverPart.CutEndEdge, cutEdge.CutIndex);
        var frame = _view.XToFrame(pos.X - HeaderWidth);
        if (InTracks(pos) && FindCutAt(frame, draft) is var cut and >= 0) return (HoverPart.Cut, cut);
        if (pos.Y >= _sectionTop && pos.Y <= _sectionTop + SectionBarHeight && FindSectionAt(frame, draft) is var sec and >= 0)
            return (HoverPart.Section, sec);
        return (HoverPart.None, -1);
    }

    private string? DescribeHover(HoverPart part, int index, SyncReport sync, DraftDocument draft)
    {
        var fps = sync.Fps;
        switch (part)
        {
            case HoverPart.Header:
                var rec = index >= 0 && index < _project!.Recordings.Count ? _project.Recordings[index].Id : null;
                return rec is null ? null : _uncertainText.GetValueOrDefault(rec);
            case HoverPart.TrimStart:
                return $"Anfang ziehen: Konzertbeginn verschieben (jetzt {TimeFormat.Timecode(ConcertDraftEngine.LeadingCutEnd(draft, sync), fps)}). "
                    + "Rastet an Abspielkopf, Schnittkanten und Auswahl ein, Alt hält das Einrasten an.";
            case HoverPart.TrimEnd:
                return $"Ende ziehen: Konzertende verschieben (jetzt {TimeFormat.Timecode(ConcertDraftEngine.TrailingCutStart(draft, sync), fps)}). "
                    + "Rastet an Abspielkopf, Schnittkanten und Auswahl ein, Alt hält das Einrasten an.";
            case HoverPart.Seam when index >= 0 && index + 1 < draft.Video.Count:
                var left = RecordingName(draft.Video[index].Recording) ?? "Lücke";
                var right = RecordingName(draft.Video[index + 1].Recording) ?? "Lücke";
                return $"Schnittkante ziehen: Übergang {left} → {right} verschieben (jetzt {TimeFormat.Timecode(draft.Video[index].EndFrame, fps)}). Alt: ohne Einrasten.";
            case HoverPart.Cut or HoverPart.RestoreButton when index >= 0 && index < draft.Cuts.Count:
                var cut = draft.Cuts[index];
                return $"Entfernt: {TimeFormat.Timecode(cut.StartFrame, fps)} – {TimeFormat.Timecode(cut.EndFrame, fps)} "
                    + $"({TimeFormat.Seconds(cut.EndFrame - cut.StartFrame, fps)} s). Wiederherstellen über die Schaltfläche oder per Rechtsklick.";
            case HoverPart.CutStartEdge or HoverPart.CutEndEdge when index >= 0 && index < draft.Cuts.Count:
                var ec = draft.Cuts[index];
                var edgeLbl = part == HoverPart.CutStartEdge ? "Beginn" : "Ende";
                return $"Schnittkante ziehen: {edgeLbl} des entfernten Bereichs ({TimeFormat.Timecode(ec.StartFrame, fps)} – {TimeFormat.Timecode(ec.EndFrame, fps)}) verschieben. Alt: ohne Einrasten.";
            case HoverPart.Title or HoverPart.TitleStart or HoverPart.TitleEnd when draft.Titles is { } ts && index >= 0 && index < ts.Count:
                return $"Titel „{ts[index].Text.Split('\n')[0]}“: {TimeFormat.Timecode(ts[index].StartFrame, fps)} – {TimeFormat.Timecode(ts[index].EndFrame, fps)}. "
                    + "Ziehen verschiebt, die Ränder ändern die Dauer, Entf löscht.";
            case HoverPart.Scene or HoverPart.SceneEdge when index >= 0 && index < _scenes.Count:
                return DescribeScene(index, fps);
            case HoverPart.Section when index >= 0 && index < draft.Sections.Count:
                var sec = draft.Sections[index];
                return $"Abschnitt {SectionStyle(sec.Kind).Label}: {TimeFormat.Timecode(sec.StartFrame, fps)} – {TimeFormat.Timecode(sec.EndFrame, fps)} "
                    + $"({TimeFormat.Seconds(sec.EndFrame - sec.StartFrame, fps)} s)";
            default:
                return null;
        }
    }

    private void UpdateToolTip(string? text)
    {
        if (text == _toolTipText) return;
        _toolTipText = text;
        ToolTip.SetTip(this, text);
        ToolTip.SetIsOpen(this, text is not null);
    }

    // ---- Input ----

    private int FrameAt(double x) => _view.XToFrame(x - HeaderWidth);

    /// <summary>
    /// Frame for a dragged edge. In the film view, pulling a clip longer reaches into the removed range, which takes no
    /// room on screen; there the distance from the start of the drag counts.
    /// </summary>
    private int EdgeFrameAt(double x, bool extendsRight)
    {
        var dx = x - _pointerDownX;
        return _view.Map is not null && (extendsRight ? dx > 0 : dx < 0)
            ? _view.OffsetFrameBy(_dragOriginFrame, dx)
            : FrameAt(x);
    }

    private void BeginSnapping(DraftDocument draft, int? excludeFrame, bool includePlayhead = true)
    {
        var targets = TimelineSnapping.CollectTargets(draft, _playheadFrame, Selection, _sceneBoundaries, excludeFrame);
        _snapTargets = includePlayhead ? targets : targets.Where(t => t.Kind != SnapKind.Playhead).ToList();
        _activeSnap = null;
    }

    private int SnapFrame(int frame, KeyModifiers modifiers)
    {
        if ((modifiers & KeyModifiers.Alt) != 0 || _snapTargets.Count == 0)
        {
            _activeSnap = null;
            return frame;
        }
        var result = TimelineSnapping.Snap(frame, _snapTargets, TimelineSnapping.ToleranceFrames(_view));
        _activeSnap = result.Target;
        return result.Frame;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!HasTimeline) return;
        var pos = e.GetPosition(this);
        if ((e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            ZoomAt(Math.Pow(1.25, e.Delta.Y), pos.X);
            e.Handled = true;
        }
        else if ((e.KeyModifiers & KeyModifiers.Shift) != 0 || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
        {
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            SetHorizontalOffset(_view.OffsetFrame - delta * _view.VisibleFrames * 0.1);
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var sync = _project?.Synchronization;
        var draft = _project?.Draft;
        if (sync is null || draft is null) return;

        Focus();
        var pos = e.GetPosition(this);
        if (pos.X < HeaderWidth) return;
        _pointerDownX = pos.X;

        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            if (InSceneRow(pos))
                SceneContextRequested?.Invoke(Math.Clamp(FrameAt(pos.X), sync.StartFrame, sync.EndFrame - 1));
            else if (pos.Y > RulerHeight)
                ClipContextRequested?.Invoke(Math.Clamp(FrameAt(pos.X), sync.StartFrame, sync.EndFrame - 1));
            e.Handled = true;
            return;
        }

        if (InSceneRow(pos))
        {
            var (scenePart, sceneIndex) = SceneAt(pos);
            if (scenePart == HoverPart.SceneEdge)
            {
                _sceneDragIndex = sceneIndex;
                _scenePreviewFrame = _scenes[sceneIndex].StartFrame;
                _dragMode = DragMode.SceneEdge;
                BeginSnapping(draft, excludeFrame: _scenePreviewFrame);
                UpdateToolTip(null);
                e.Pointer.Capture(this);
            }
            else
            {
                // A click on a scene moves the playhead there, like the ruler.
                var frame = Math.Clamp(FrameAt(pos.X), sync.StartFrame, sync.EndFrame - 1);
                PlayheadFrame = frame;
                SeekRequested?.Invoke(frame);
            }
            e.Handled = true;
            return;
        }

        if (InTitleRow(pos))
        {
            var (title, part) = TitleAt(pos, draft);
            var frame = Math.Clamp(FrameAt(pos.X), sync.StartFrame, sync.EndFrame - 1);
            if (title is null)
            {
                SelectTitle(null);
                TitleSelected?.Invoke(null);
                if (e.ClickCount == 2) TitleCreateRequested?.Invoke(frame);
                e.Handled = true;
                return;
            }
            SelectTitle(title.Id);
            TitleSelected?.Invoke(title.Id);
            _titleDragId = title.Id;
            _titlePreview = (title.StartFrame, title.EndFrame);
            _titleDragGrabOffset = frame - title.StartFrame;
            _dragMode = part switch { HoverPart.TitleStart => DragMode.TitleStart, HoverPart.TitleEnd => DragMode.TitleEnd, _ => DragMode.TitleMove };
            BeginSnapping(draft, excludeFrame: null);
            UpdateToolTip(null);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (_restoreButtonRect is { } button && button.Inflate(2).Contains(pos)
            && _hoverIndex >= 0 && _hoverIndex < draft.Cuts.Count)
        {
            var cut = draft.Cuts[_hoverIndex];
            RestoreCutRequested?.Invoke(cut.StartFrame, cut.EndFrame);
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2 && pos.Y > RulerHeight)
        {
            var hitRow = _videoRowHitMap.FirstOrDefault(r => pos.Y >= r.Top && pos.Y <= r.Bottom);
            if (!string.IsNullOrEmpty(hitRow.RecordingId))
            {
                var frame = Math.Clamp(FrameAt(pos.X), sync.StartFrame, sync.EndFrame - 1);
                SwitchRecordingRequested?.Invoke(frame, hitRow.RecordingId);
                e.Handled = true;
                return;
            }
        }

        var inFrame = ConcertDraftEngine.LeadingCutEnd(draft, sync);
        var outFrame = ConcertDraftEngine.TrailingCutStart(draft, sync);

        if (pos.Y <= RulerHeight)
        {
            _dragMode = DragMode.Scrub;
            BeginSnapping(draft, excludeFrame: null, includePlayhead: false);
            _playheadFrame = Math.Clamp(SnapFrame(FrameAt(pos.X), e.KeyModifiers), sync.StartFrame, sync.EndFrame - 1);
            SeekRequested?.Invoke(_playheadFrame);
            _playheadLayer.InvalidateVisual();
            InvalidateTracks();
        }
        else if (OnStartHandle(pos, inFrame))
        {
            _dragMode = DragMode.TrimStart;
            _dragPreviewFrame = _dragOriginFrame = inFrame;
            BeginSnapping(draft, excludeFrame: inFrame);
        }
        else if (OnEndHandle(pos, outFrame))
        {
            _dragMode = DragMode.TrimEnd;
            _dragPreviewFrame = _dragOriginFrame = outFrame;
            BeginSnapping(draft, excludeFrame: outFrame);
        }
        else if (FindCutBoundaryAt(pos, draft) is var seamIdx and >= 0)
        {
            var limits = ConcertDraftEngine.GetCutBoundaryLimits(_project!, seamIdx);
            if (limits.HasValue)
            {
                _dragMode = DragMode.RollClipBoundary;
                _rollingLeftIndex = seamIdx;
                _rollingLimits = limits.Value;
                _dragPreviewFrame = draft.Video[seamIdx].EndFrame;
                BeginSnapping(draft, excludeFrame: _dragPreviewFrame);
                RollingEditPreview?.Invoke(draft.Video[seamIdx], draft.Video[seamIdx + 1], _dragPreviewFrame);
                InvalidateTracks();
            }
        }
        else if (FindCutEdgeAt(pos, draft, sync) is { } cutEdge
            && ConcertDraftEngine.GetCutEdgeLimits(_project!, cutEdge.CutIndex, cutEdge.IsStart) is { } edgeLimits)
        {
            _dragMode = cutEdge.IsStart ? DragMode.CutStart : DragMode.CutEnd;
            _dragCutIndex = cutEdge.CutIndex;
            _rollingLimits = edgeLimits;
            _dragPreviewFrame = cutEdge.IsStart ? draft.Cuts[cutEdge.CutIndex].StartFrame : draft.Cuts[cutEdge.CutIndex].EndFrame;
            _dragOriginFrame = _dragPreviewFrame;
            BeginSnapping(draft, excludeFrame: _dragPreviewFrame);
            InvalidateTracks();
        }
        else
        {
            _dragMode = DragMode.Select;
            BeginSnapping(draft, excludeFrame: null);
            _dragAnchorFrame = Math.Clamp(SnapFrame(FrameAt(pos.X), e.KeyModifiers), sync.StartFrame, sync.EndFrame);
            _activeSnap = null;
        }

        UpdateToolTip(null);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var sync = _project?.Synchronization;
        var draft = _project?.Draft;
        if (sync is null || draft is null) return;

        var pos = e.GetPosition(this);

        if (_dragMode == DragMode.None)
        {
            var (part, index) = HitTest(pos, sync, draft);
            Cursor = part switch
            {
                HoverPart.TrimStart or HoverPart.TrimEnd or HoverPart.Seam or HoverPart.CutStartEdge or HoverPart.CutEndEdge or HoverPart.TitleStart or HoverPart.TitleEnd or HoverPart.SceneEdge => new Cursor(StandardCursorType.SizeWestEast),
                HoverPart.Title => new Cursor(StandardCursorType.SizeAll),
                HoverPart.RestoreButton => new Cursor(StandardCursorType.Hand),
                _ => Cursor.Default,
            };
            if (part != _hoverPart || index != _hoverIndex)
            {
                // Keep the hovered cut while the pointer moves onto its restore button.
                _hoverPart = part;
                _hoverIndex = index;
                InvalidateTracks();
            }
            UpdateToolTip(DescribeHover(part, index, sync, draft));
            return;
        }

        var raw = FrameAt(pos.X);
        if (_dragMode == DragMode.Scrub)
        {
            _playheadFrame = Math.Clamp(SnapFrame(raw, e.KeyModifiers), sync.StartFrame, sync.EndFrame - 1);
            SeekRequested?.Invoke(_playheadFrame);
            _playheadLayer.InvalidateVisual();
            InvalidateTracks();
        }
        else if (_dragMode == DragMode.TrimStart)
        {
            var outFrame = ConcertDraftEngine.TrailingCutStart(draft, sync);
            _dragPreviewFrame = Math.Clamp(SnapFrame(EdgeFrameAt(pos.X, extendsRight: false), e.KeyModifiers), sync.StartFrame, outFrame - 1);
            _playheadFrame = _dragPreviewFrame;
            SeekRequested?.Invoke(_playheadFrame);
            _playheadLayer.InvalidateVisual();
            InvalidateTracks();
        }
        else if (_dragMode == DragMode.TrimEnd)
        {
            var inFrame = ConcertDraftEngine.LeadingCutEnd(draft, sync);
            _dragPreviewFrame = Math.Clamp(SnapFrame(EdgeFrameAt(pos.X, extendsRight: true), e.KeyModifiers), inFrame + 1, sync.EndFrame);
            _playheadFrame = Math.Min(sync.EndFrame - 1, _dragPreviewFrame);
            SeekRequested?.Invoke(_playheadFrame);
            _playheadLayer.InvalidateVisual();
            InvalidateTracks();
        }
        else if (_dragMode == DragMode.RollClipBoundary && _rollingLeftIndex >= 0)
        {
            var clamped = Math.Clamp(SnapFrame(raw, e.KeyModifiers), _rollingLimits.MinFrame, _rollingLimits.MaxFrame);
            if (clamped != _dragPreviewFrame)
            {
                _dragPreviewFrame = clamped;
                _playheadFrame = clamped;
                RollingEditPreview?.Invoke(draft.Video[_rollingLeftIndex], draft.Video[_rollingLeftIndex + 1], clamped);
                _playheadLayer.InvalidateVisual();
            }
            InvalidateTracks();
        }
        else if (_dragMode is DragMode.CutStart or DragMode.CutEnd && _dragCutIndex >= 0)
        {
            var edge = EdgeFrameAt(pos.X, extendsRight: _dragMode == DragMode.CutStart);
            var clamped = Math.Clamp(SnapFrame(edge, e.KeyModifiers), _rollingLimits.MinFrame, _rollingLimits.MaxFrame);
            if (clamped != _dragPreviewFrame)
            {
                _dragPreviewFrame = clamped;
                _playheadFrame = Math.Clamp(clamped, sync.StartFrame, sync.EndFrame - 1);
                SeekRequested?.Invoke(_playheadFrame);
                _playheadLayer.InvalidateVisual();
                InvalidateTracks();
            }
        }
        else if (_dragMode == DragMode.SceneEdge && _sceneDragIndex > 0 && _sceneDragIndex < _scenes.Count)
        {
            // Both neighbours keep at least one second, as the engine requires.
            var lo = _scenes[_sceneDragIndex - 1].StartFrame + sync.Fps;
            var hi = _scenes[_sceneDragIndex].EndFrame - sync.Fps;
            var frame = Math.Clamp(SnapFrame(raw, e.KeyModifiers), lo, Math.Max(lo, hi));
            if (frame != _scenePreviewFrame)
            {
                _scenePreviewFrame = frame;
                InvalidateTracks();
            }
        }
        else if (_dragMode is DragMode.TitleMove or DragMode.TitleStart or DragMode.TitleEnd)
        {
            var min = Math.Max(1, sync.Fps / 5);
            var (start, end) = _titlePreview;
            var length = end - start;
            if (_dragMode == DragMode.TitleMove)
            {
                var newStart = SnapFrame(raw - _titleDragGrabOffset, e.KeyModifiers);
                // The end may snap too: whichever edge is closer to a snap target wins.
                if (_activeSnap is null) newStart = SnapFrame(raw - _titleDragGrabOffset + length, e.KeyModifiers) - length;
                start = Math.Clamp(newStart, sync.StartFrame, sync.EndFrame - length);
                end = start + length;
            }
            else if (_dragMode == DragMode.TitleStart)
                start = Math.Clamp(SnapFrame(raw, e.KeyModifiers), sync.StartFrame, end - min);
            else
                end = Math.Clamp(SnapFrame(raw, e.KeyModifiers), start + min, sync.EndFrame);
            if ((start, end) != _titlePreview)
            {
                _titlePreview = (start, end);
                InvalidateTracks();
            }
        }
        else if (_dragMode == DragMode.Select && Math.Abs(pos.X - _pointerDownX) >= 5)
        {
            var clamped = Math.Clamp(SnapFrame(raw, e.KeyModifiers), sync.StartFrame, sync.EndFrame);
            var first = Math.Min(_dragAnchorFrame, clamped);
            var last = Math.Max(_dragAnchorFrame, clamped);
            SetSelection(first < last ? first : null, first < last ? last : null);
            _playheadFrame = Math.Clamp(clamped, sync.StartFrame, sync.EndFrame - 1);
            _playheadLayer.InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_dragMode != DragMode.None || _hoverPart == HoverPart.None) return;
        _hoverPart = HoverPart.None;
        _hoverIndex = -1;
        UpdateToolTip(null);
        InvalidateTracks();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var sync = _project?.Synchronization;
        var draft = _project?.Draft;
        var mode = _dragMode;
        var rollIdx = _rollingLeftIndex;
        _dragMode = DragMode.None;
        _rollingLeftIndex = -1;
        _activeSnap = null;
        _snapTargets = [];
        e.Pointer.Capture(null);

        if (sync is null || draft is null) return;

        var pos = e.GetPosition(this);
        if (mode == DragMode.SceneEdge)
        {
            var index = _sceneDragIndex;
            _sceneDragIndex = -1;
            if (index > 0 && index < _scenes.Count && _scenes[index].StartFrame != _scenePreviewFrame)
                SceneBoundaryMoved?.Invoke(index, _scenePreviewFrame);
            InvalidateTracks();
            return;
        }
        if (mode is DragMode.TitleMove or DragMode.TitleStart or DragMode.TitleEnd)
        {
            var id = _titleDragId;
            _titleDragId = null;
            var title = draft.Titles?.FirstOrDefault(t => t.Id == id);
            if (title is not null && (title.StartFrame, title.EndFrame) != _titlePreview)
                TitleMoved?.Invoke(title.Id, _titlePreview.Start, _titlePreview.End);
            InvalidateTracks();
            return;
        }
        if (mode == DragMode.TrimStart)
        {
            if (_dragPreviewFrame != ConcertDraftEngine.LeadingCutEnd(draft, sync))
                TrimEdgeRequested?.Invoke("start", _dragPreviewFrame);
        }
        else if (mode == DragMode.TrimEnd)
        {
            if (_dragPreviewFrame != ConcertDraftEngine.TrailingCutStart(draft, sync))
                TrimEdgeRequested?.Invoke("end", _dragPreviewFrame);
        }
        else if (mode == DragMode.RollClipBoundary)
        {
            RollingEditEnded?.Invoke();
            if (rollIdx >= 0 && rollIdx + 1 < draft.Video.Count && _dragPreviewFrame != draft.Video[rollIdx].EndFrame)
                RollingEditCommitted?.Invoke(rollIdx, _dragPreviewFrame);
        }
        else if (mode is DragMode.CutStart or DragMode.CutEnd)
        {
            var cutIdx = _dragCutIndex;
            _dragCutIndex = -1;
            var isStart = mode == DragMode.CutStart;
            if (cutIdx >= 0 && cutIdx < draft.Cuts.Count)
            {
                var orig = isStart ? draft.Cuts[cutIdx].StartFrame : draft.Cuts[cutIdx].EndFrame;
                if (_dragPreviewFrame != orig)
                    CutEdgeMoved?.Invoke(cutIdx, isStart, _dragPreviewFrame);
            }
        }
        else if (mode == DragMode.Select && Math.Abs(pos.X - _pointerDownX) < 5)
        {
            // A plain click only moves the playhead, also inside a removed range (restore is explicit, Ticket 13).
            _playheadFrame = Math.Clamp(FrameAt(pos.X), sync.StartFrame, sync.EndFrame - 1);
            SeekRequested?.Invoke(_playheadFrame);
            _playheadLayer.InvalidateVisual();
        }
        InvalidateTracks();
    }

    // ---- Helpers ----

    private RecordingStyle? StyleFor(string? recordingId) =>
        recordingId is not null && _recordingIndex.TryGetValue(recordingId, out var idx)
            ? RecordingStyles[idx % RecordingStyles.Length]
            : null;

    private string? RecordingName(string? recordingId) =>
        recordingId is not null && _recordingIndex.TryGetValue(recordingId, out var idx) ? _project!.Recordings[idx].Name : null;

    private static (string Label, IBrush Brush) SectionStyle(string kind) =>
        SectionStyles.TryGetValue(kind, out var style) ? style : (kind, SectionStyles["protected"].Brush);

    public static string FormatTime(int frame, int fps) => TimeFormat.Short(frame, fps);

    private readonly record struct TextKey(string Text, double Size, IBrush Brush, FontWeight Weight);

    private static readonly Typeface[] Typefaces = new[] { FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold, FontWeight.Bold }
        .Select(w => new Typeface("fonts:Inter#Inter, Segoe UI", FontStyle.Normal, w)).ToArray();

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Cached text layout: ruler labels, names and badges are created once and reused across renders.</summary>
    private FormattedText Text(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal)
    {
        var key = new TextKey(text, size, brush, weight);
        if (_textCache.TryGetValue(key, out var cached)) return cached;
        if (_textCache.Count > 4096) _textCache.Clear();
        var typeface = Typefaces.FirstOrDefault(t => t.Weight == weight, Typefaces[0]);
        var formatted = new FormattedText(text, German, FlowDirection.LeftToRight, typeface, size, brush);
        _textCache[key] = formatted;
        return formatted;
    }

    private static ImmutableSolidColorBrush Solid(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    private static StreamGeometry CreatePlayheadHead()
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        g.BeginFigure(new Point(-6, 0), true);
        g.LineTo(new Point(6, 0));
        g.LineTo(new Point(0, 9));
        g.EndFigure(true);
        return geometry;
    }

    /// <summary>Draws only the playhead. Moving the playhead redraws this layer, not the tracks below.</summary>
    private sealed class PlayheadOverlay(TimelineControl owner) : Control
    {
        public override void Render(DrawingContext ctx)
        {
            if (!owner.HasTimeline) return;
            var x = owner.X(owner._playheadFrame);
            if (x < HeaderWidth - 1 || x > Bounds.Width + 1) return;
            using (ctx.PushClip(new Rect(HeaderWidth - 6, 0, Math.Max(0, Bounds.Width - HeaderWidth + 6), Bounds.Height)))
            {
                ctx.DrawLine(PlayheadPen, new Point(x, 0), new Point(x, Bounds.Height));
                using (ctx.PushTransform(Matrix.CreateTranslation(x, 0)))
                    ctx.DrawGeometry(PlayheadBrush, null, PlayheadHead);
            }
        }
    }
}
