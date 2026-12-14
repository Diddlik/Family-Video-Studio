using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop.Controls;

public sealed class TimelineControl : Control
{
    public const double HeaderWidth = 148;
    private const double RulerHeight = 26;
    private const double ProgramRowHeight = 24;
    private const double VideoRowHeight = 34;
    private const double AudioRowHeight = 24;
    private const double RowGap = 4;
    private const double SectionBarHeight = 10;
    private const double HandleHitWidth = 14;
    private const double BoundaryHitHalfWidth = 7;

    private static readonly Color[] RecordingPalette =
    [
        Color.Parse("#2B7A6E"),
        Color.Parse("#366294"),
        Color.Parse("#9A632C"),
        Color.Parse("#744482"),
        Color.Parse("#4B7B3A"),
        Color.Parse("#8E4250"),
    ];

    private ProjectDocument? _project;
    private int _playheadFrame;
    private int? _selectionStart;
    private int? _selectionEnd;
    private double _zoom = 1.0;

    private enum DragMode { None, Scrub, TrimStart, TrimEnd, Select, RollClipBoundary }
    private DragMode _dragMode = DragMode.None;
    private int _dragAnchorFrame;
    private int _dragPreviewFrame;
    private double _pointerDownX;

    private int _rollingLeftIndex = -1;
    private (int MinFrame, int MaxFrame) _rollingLimits;
    private int _hoveredBoundaryIndex = -1;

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

    public int PlayheadFrame
    {
        get => _playheadFrame;
        set
        {
            if (_playheadFrame == value) return;
            _playheadFrame = value;
            InvalidateVisual();
        }
    }

    public double Zoom
    {
        get => _zoom;
        set
        {
            var clamped = Math.Clamp(value, 1.0, 16.0);
            if (Math.Abs(_zoom - clamped) < 0.01) return;
            _zoom = clamped;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public (int Start, int End)? Selection =>
        _selectionStart.HasValue && _selectionEnd.HasValue && _selectionStart.Value < _selectionEnd.Value
            ? (_selectionStart.Value, _selectionEnd.Value)
            : null;

    public TimelineControl()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public void SetProject(ProjectDocument? project)
    {
        _project = project;
        _rollingLeftIndex = -1;
        _hoveredBoundaryIndex = -1;
        if (project?.Synchronization is { } sync && project.Draft is { } draft)
        {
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
        }
        InvalidateMeasure();
        InvalidateVisual();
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
        InvalidateVisual();
    }

    public double GetFrameX(int frame)
    {
        var sync = _project?.Synchronization;
        if (sync is null || sync.EndFrame <= sync.StartFrame) return HeaderWidth;
        var trackW = Math.Max(100, Bounds.Width - HeaderWidth);
        return FrameToX(frame, sync, HeaderWidth, trackW);
    }

    public int GetFrameAtX(double x)
    {
        var sync = _project?.Synchronization;
        if (sync is null || sync.EndFrame <= sync.StartFrame) return 0;
        var trackW = Math.Max(100, Bounds.Width - HeaderWidth);
        return Math.Clamp(XToFrame(x, sync, HeaderWidth, trackW), sync.StartFrame, sync.EndFrame);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var baseWidth = double.IsInfinity(availableSize.Width) ? 900 : Math.Max(640, availableSize.Width);
        var recCount = Math.Max(1, _project?.Recordings.Count ?? 1);
        var height = RulerHeight
            + RowGap + ProgramRowHeight
            + recCount * (VideoRowHeight + RowGap)
            + RowGap + AudioRowHeight
            + RowGap + SectionBarHeight + 6;
        var trackWidth = Math.Max(400, (baseWidth - HeaderWidth) * _zoom);
        return new Size(HeaderWidth + trackWidth, height);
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

    public override void Render(DrawingContext ctx)
    {
        _videoRowHitMap.Clear();
        var bounds = new Rect(Bounds.Size);
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#0E1217")), bounds);

        var sync = _project?.Synchronization;
        var draft = _project?.Draft;
        if (sync is null || draft is null || sync.EndFrame <= sync.StartFrame)
        {
            var emptyText = MakeText("Öffne ein Projekt links oder lege über „+ Neues Projekt“ ein neues an.", 13, Color.Parse("#8B949E"));
            ctx.DrawText(emptyText, new Point(16, bounds.Height / 2 - 10));
            return;
        }

        var totalW = bounds.Width;
        var trackLeft = HeaderWidth;
        var trackW = Math.Max(100, totalW - HeaderWidth);

        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#131820")), new Rect(0, 0, HeaderWidth, bounds.Height));
        ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#2B333E")), 1),
            new Point(HeaderWidth, 0), new Point(HeaderWidth, bounds.Height));

        // 1. Ruler
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#151B23")), new Rect(0, 0, totalW, RulerHeight));
        ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#2B333E")), 1),
            new Point(0, RulerHeight), new Point(totalW, RulerHeight));
        ctx.DrawText(MakeText("SPUREN", 10.5, Color.Parse("#7F8C9A"), FontWeight.Bold), new Point(10, 6));

        var totalFrames = sync.EndFrame - sync.StartFrame;
        var tickCount = Math.Clamp((int)(trackW / 95), 4, 48);
        var tickPen = new Pen(new SolidColorBrush(Color.Parse("#36404D")), 1);
        for (var i = 0; i <= tickCount; i++)
        {
            var frame = sync.StartFrame + (int)Math.Round(i / (double)tickCount * totalFrames);
            var x = FrameToX(frame, sync, trackLeft, trackW);
            ctx.DrawLine(tickPen, new Point(x, RulerHeight - 7), new Point(x, RulerHeight));
            var label = MakeText(FormatTime(frame, sync.Fps), 11, Color.Parse("#9AA6B2"));
            var tx = i == tickCount ? Math.Max(trackLeft, x - label.Width - 2)
                : (i == 0 ? trackLeft + 4 : Math.Clamp(x - label.Width / 2, trackLeft + 2, totalW - label.Width - 2));
            ctx.DrawText(label, new Point(tx, 5));
        }

        var recNames = _project!.Recordings.ToDictionary(r => r.Id, r => r.Name, StringComparer.Ordinal);
        var recColors = _project.Recordings
            .Select((r, idx) => (r.Id, Color: RecordingPalette[idx % RecordingPalette.Length]))
            .ToDictionary(x => x.Id, x => x.Color, StringComparer.Ordinal);

        var y = RulerHeight + RowGap;
        var tracksTop = y;

        // 2. Program Output Track (PGM)
        DrawTrackHeader(ctx, y, ProgramRowHeight, "PGM", "Aktiver Schnitt", Color.Parse("#2EA08A"));
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#12171E")), new Rect(trackLeft, y, trackW, ProgramRowHeight));
        var clipBorderPen = new Pen(new SolidColorBrush(Color.Parse("#0B0E13")), 1);
        for (var i = 0; i < draft.Video.Count; i++)
        {
            var clip = draft.Video[i];
            var (sFrame, eFrame) = EffectiveClipSpan(draft, i);
            var x1 = FrameToX(sFrame, sync, trackLeft, trackW);
            var x2 = FrameToX(eFrame, sync, trackLeft, trackW);
            if (x2 - x1 < 0.5) continue;
            var rect = new Rect(x1, y + 2, x2 - x1, ProgramRowHeight - 4);
            var color = clip.Recording is not null && recColors.TryGetValue(clip.Recording, out var c)
                ? c : Color.Parse("#2A2E35");
            ctx.DrawRectangle(new SolidColorBrush(color), clipBorderPen, rect, 3, 3);
            if (rect.Width > 36)
            {
                var name = clip.Recording is not null && recNames.TryGetValue(clip.Recording, out var n) ? n : "Lücke";
                using (ctx.PushClip(rect.Deflate(3)))
                {
                    ctx.DrawText(MakeText(name, 10.5, Colors.White, FontWeight.SemiBold), new Point(rect.X + 4, rect.Y + 3));
                }
            }
        }
        y += ProgramRowHeight + RowGap;

        // 3. Dedicated Track per Video Recording (V1, V2, V3 ...)
        for (var idx = 0; idx < _project.Recordings.Count; idx++)
        {
            var rec = _project.Recordings[idx];
            var baseColor = recColors[rec.Id];
            var bright = draft.Brightness.GetValueOrDefault(rec.Id, 0);
            var subTitle = bright != 0 ? $"{rec.Name} ({(bright > 0 ? "+" : "−")}{Math.Abs(bright)} %)" : rec.Name;
            var uncertain = AudioSyncEngine.DescribeUncertainSources(sync, rec.Id);
            DrawTrackHeader(ctx, y, VideoRowHeight, $"V{idx + 1}", uncertain is null ? subTitle : $"⚠ {subTitle}", baseColor);
            if (uncertain is not null)
            {
                // Uncertain source files have no trusted placement: mark the whole header in warning colour.
                ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#E0A030")), 1.5),
                    new Rect(2, y + 1, HeaderWidth - 6, VideoRowHeight - 2), 4, 4);
            }
            ctx.FillRectangle(new SolidColorBrush(Color.Parse("#11161D")), new Rect(trackLeft, y, trackW, VideoRowHeight));
            ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#1F2630")), 1),
                new Point(0, y + VideoRowHeight + RowGap / 2), new Point(totalW, y + VideoRowHeight + RowGap / 2));

            _videoRowHitMap.Add((y, y + VideoRowHeight, rec.Id));

            // Background coverage for all synchronized source files of this camera
            if (sync.Recordings.TryGetValue(rec.Id, out var sources))
            {
                var mutedFill = new SolidColorBrush(Color.FromArgb(80, baseColor.R, baseColor.G, baseColor.B));
                var mutedBorder = new Pen(new SolidColorBrush(Color.FromArgb(130, baseColor.R, baseColor.G, baseColor.B)), 1);
                foreach (var src in sources)
                {
                    if (src.Video is null) continue;
                    var sx1 = FrameToX(src.Video.StartFrame, sync, trackLeft, trackW);
                    var sx2 = FrameToX(src.Video.EndFrame, sync, trackLeft, trackW);
                    if (sx2 - sx1 < 1) continue;
                    var sRect = new Rect(sx1, y + 3, sx2 - sx1, VideoRowHeight - 6);
                    ctx.DrawRectangle(mutedFill, mutedBorder, sRect, 3, 3);
                    if (sRect.Width > 54)
                    {
                        var fileName = Path.GetFileName(src.Path);
                        using (ctx.PushClip(sRect.Deflate(4)))
                        {
                            ctx.DrawText(MakeText(fileName, 10, Color.Parse("#B8C4D0")), new Point(sRect.X + 5, sRect.Y + 7));
                        }
                    }
                }
            }

            // Uncertain placements: hatched in warning colour at their (estimated) time position.
            if (uncertain is not null)
            {
                var hatchFill = new SolidColorBrush(Color.FromArgb(45, 0xE0, 0xA0, 0x30));
                var hatchPen = new Pen(new SolidColorBrush(Color.FromArgb(170, 0xE0, 0xA0, 0x30)), 1.2);
                foreach (var span in AudioSyncEngine.UncertainSpans(sync, rec.Id))
                {
                    var hx1 = FrameToX(span.StartFrame, sync, trackLeft, trackW);
                    var hx2 = FrameToX(span.EndFrame, sync, trackLeft, trackW);
                    if (hx2 - hx1 < 1) continue;
                    var hRect = new Rect(hx1, y + 3, hx2 - hx1, VideoRowHeight - 6);
                    ctx.DrawRectangle(hatchFill, hatchPen, hRect, 3, 3);
                    using (ctx.PushClip(hRect))
                    {
                        for (var hx = hRect.X - hRect.Height; hx < hRect.Right; hx += 8)
                            ctx.DrawLine(hatchPen, new Point(hx, hRect.Bottom), new Point(hx + hRect.Height, hRect.Y));
                    }
                }
            }

            // Highlight active (on-air) clips on this camera track (reflecting live rolling-edit drag!)
            var activeFill = new SolidColorBrush(baseColor);
            var activePen = new Pen(new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)), 1.3);
            for (var cIdx = 0; cIdx < draft.Video.Count; cIdx++)
            {
                var clip = draft.Video[cIdx];
                if (clip.Recording != rec.Id) continue;
                var (sFrame, eFrame) = EffectiveClipSpan(draft, cIdx);
                var ax1 = FrameToX(sFrame, sync, trackLeft, trackW);
                var ax2 = FrameToX(eFrame, sync, trackLeft, trackW);
                if (ax2 - ax1 < 0.8) continue;
                var aRect = new Rect(ax1, y + 3, ax2 - ax1, VideoRowHeight - 6);
                ctx.DrawRectangle(activeFill, activePen, aRect, 3, 3);
                if (aRect.Width > 44)
                {
                    using (ctx.PushClip(aRect.Deflate(3)))
                    {
                        ctx.DrawText(MakeText("Aktiv", 10.5, Colors.White, FontWeight.SemiBold), new Point(aRect.X + 5, aRect.Y + 6));
                    }
                }
            }

            y += VideoRowHeight + RowGap;
        }

        // 4. Master-Ton Audio Track (A1)
        var masterName = sync.Master is not null && recNames.TryGetValue(sync.Master, out var mn) ? mn : "Master-Ton";
        DrawTrackHeader(ctx, y, AudioRowHeight, "A1", $"Ton · {masterName}", Color.Parse("#2DA47A"));
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#10171A")), new Rect(trackLeft, y, trackW, AudioRowHeight));
        foreach (var seg in draft.Audio)
        {
            var ax1 = FrameToX(seg.StartFrame, sync, trackLeft, trackW);
            var ax2 = FrameToX(seg.EndFrame, sync, trackLeft, trackW);
            if (ax2 - ax1 < 0.5) continue;
            var aRect = new Rect(ax1, y + 3, ax2 - ax1, AudioRowHeight - 6);
            var fill = seg.Recording is not null ? Color.Parse("#1F6B54") : Color.Parse("#8C4324");
            ctx.DrawRectangle(new SolidColorBrush(fill), clipBorderPen, aRect, 3, 3);
        }
        var tracksBottom = y + AudioRowHeight;
        var allTracksHeight = tracksBottom - tracksTop;
        y = tracksBottom + RowGap;

        // 5. Cut overlays across ALL tracks
        var cutFill = new SolidColorBrush(Color.FromArgb(185, 22, 13, 14));
        var cutStripePen = new Pen(new SolidColorBrush(Color.FromArgb(135, 224, 82, 70)), 1.5);
        foreach (var cut in draft.Cuts)
        {
            var x1 = FrameToX(cut.StartFrame, sync, trackLeft, trackW);
            var x2 = FrameToX(cut.EndFrame, sync, trackLeft, trackW);
            var rect = new Rect(x1, tracksTop, Math.Max(2, x2 - x1), allTracksHeight);
            ctx.FillRectangle(cutFill, rect);
            using (ctx.PushClip(rect))
            {
                for (var sx = x1 - allTracksHeight; sx < x2 + allTracksHeight; sx += 14)
                    ctx.DrawLine(cutStripePen, new Point(sx, tracksBottom), new Point(sx + allTracksHeight, tracksTop));
            }
            if (rect.Width > 54)
            {
                var badge = MakeText("Entfernt", 10.5, Color.Parse("#FFBCB6"), FontWeight.SemiBold);
                var bx = rect.X + (rect.Width - badge.Width) / 2;
                var by = rect.Y + (rect.Height - badge.Height) / 2;
                ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(210, 14, 18, 23)),
                    new Rect(bx - 5, by - 2, badge.Width + 10, badge.Height + 4), 3);
                ctx.DrawText(badge, new Point(bx, by));
            }
        }

        // 6. Section bar along bottom
        ctx.DrawText(MakeText("Abschnitte", 9.5, Color.Parse("#6E7A88")), new Point(10, y - 1));
        foreach (var sec in draft.Sections)
        {
            var x1 = FrameToX(sec.StartFrame, sync, trackLeft, trackW);
            var x2 = FrameToX(sec.EndFrame, sync, trackLeft, trackW);
            var secColor = sec.Kind switch
            {
                "music" => Color.Parse("#2DA47A"),
                "announcement" => Color.Parse("#D29922"),
                "applause" => Color.Parse("#DB6D28"),
                "break" => Color.Parse("#9E8349"),
                _ => Color.Parse("#3D4754"),
            };
            ctx.FillRectangle(new SolidColorBrush(secColor), new Rect(x1, y, Math.Max(1, x2 - x1), SectionBarHeight));
        }

        // 7. Highlight hovered or actively dragged Rolling-Edit cut seam
        var activeSeamIdx = _dragMode == DragMode.RollClipBoundary ? _rollingLeftIndex : _hoveredBoundaryIndex;
        if (activeSeamIdx >= 0 && activeSeamIdx + 1 < draft.Video.Count)
        {
            var seamFrame = _dragMode == DragMode.RollClipBoundary
                ? _dragPreviewFrame
                : draft.Video[activeSeamIdx].EndFrame;
            var sx = FrameToX(seamFrame, sync, trackLeft, trackW);
            var seamPen = new Pen(new SolidColorBrush(Color.Parse("#5CE6F5")), _dragMode == DragMode.RollClipBoundary ? 2.5 : 2.0);
            ctx.DrawLine(seamPen, new Point(sx, tracksTop), new Point(sx, tracksBottom));
        }

        // 8. Drag ghost for start/end trim
        var inFrame = _dragMode == DragMode.TrimStart ? _dragPreviewFrame : ConcertDraftEngine.LeadingCutEnd(draft, sync);
        var outFrame = _dragMode == DragMode.TrimEnd ? _dragPreviewFrame : ConcertDraftEngine.TrailingCutStart(draft, sync);
        if (_dragMode is DragMode.TrimStart or DragMode.TrimEnd)
        {
            var ghostBrush = new SolidColorBrush(Color.FromArgb(110, 224, 82, 70));
            if (_dragMode == DragMode.TrimStart)
            {
                var gx = FrameToX(inFrame, sync, trackLeft, trackW);
                ctx.FillRectangle(ghostBrush, new Rect(trackLeft, tracksTop, gx - trackLeft, allTracksHeight));
            }
            else
            {
                var gx = FrameToX(outFrame, sync, trackLeft, trackW);
                ctx.FillRectangle(ghostBrush, new Rect(gx, tracksTop, totalW - gx, allTracksHeight));
            }
        }

        // 9. Active middle selection overlay
        if (Selection is { } sel)
        {
            var sx1 = FrameToX(sel.Start, sync, trackLeft, trackW);
            var sx2 = FrameToX(sel.End, sync, trackLeft, trackW);
            var selRect = new Rect(sx1, tracksTop, Math.Max(2, sx2 - sx1), allTracksHeight);
            ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(80, 64, 200, 214)), selRect);
            var selPen = new Pen(new SolidColorBrush(Color.Parse("#5CE6F5")), 2);
            ctx.DrawLine(selPen, new Point(sx1, tracksTop), new Point(sx1, tracksBottom));
            ctx.DrawLine(selPen, new Point(sx2, tracksTop), new Point(sx2, tracksBottom));
        }

        // 10. Start/End Trim Handles spanning all tracks
        DrawHandle(ctx, FrameToX(inFrame, sync, trackLeft, trackW), tracksTop, allTracksHeight, isStart: true);
        DrawHandle(ctx, FrameToX(outFrame, sync, trackLeft, trackW), tracksTop, allTracksHeight, isStart: false);

        // 11. Playhead
        var px = FrameToX(_playheadFrame, sync, trackLeft, trackW);
        var playheadBrush = new SolidColorBrush(Color.Parse("#FF5247"));
        ctx.DrawLine(new Pen(playheadBrush, 2), new Point(px, 0), new Point(px, bounds.Height));
        var headGeo = new StreamGeometry();
        using (var g = headGeo.Open())
        {
            g.BeginFigure(new Point(px - 6, 0), true);
            g.LineTo(new Point(px + 6, 0));
            g.LineTo(new Point(px, 9));
            g.EndFigure(true);
        }
        ctx.DrawGeometry(playheadBrush, null, headGeo);
    }

    private int FindCutBoundaryAt(Point pos, SyncReport sync, DraftDocument draft, double trackW)
    {
        if (pos.X < HeaderWidth || pos.Y <= RulerHeight) return -1;
        var inProgramRow = pos.Y <= RulerHeight + RowGap + ProgramRowHeight + 2;
        var hitRow = _videoRowHitMap.FirstOrDefault(r => pos.Y >= r.Top && pos.Y <= r.Bottom);

        for (var i = 0; i + 1 < draft.Video.Count; i++)
        {
            var left = draft.Video[i];
            var right = draft.Video[i + 1];
            if (left.EndFrame != right.StartFrame) continue;
            if (!inProgramRow && hitRow.RecordingId != left.Recording && hitRow.RecordingId != right.Recording)
                continue;
            var bx = FrameToX(left.EndFrame, sync, HeaderWidth, trackW);
            if (Math.Abs(pos.X - bx) <= BoundaryHitHalfWidth)
            {
                if (ConcertDraftEngine.GetCutBoundaryLimits(_project!, i).HasValue)
                    return i;
            }
        }
        return -1;
    }

    private string? _toolTipText;

    private void UpdateUncertainToolTip(Point pos, SyncReport sync)
    {
        string? text = null;
        if (pos.X < HeaderWidth)
        {
            var row = _videoRowHitMap.FirstOrDefault(r => pos.Y >= r.Top && pos.Y <= r.Bottom);
            if (row.RecordingId is not null)
                text = AudioSyncEngine.DescribeUncertainSources(sync, row.RecordingId);
        }
        if (text == _toolTipText) return;
        _toolTipText = text;
        ToolTip.SetTip(this, text);
        ToolTip.SetIsOpen(this, text is not null);
    }

    private static void DrawTrackHeader(DrawingContext ctx, double y, double height, string tag, string name, Color accent)
    {
        var badgeRect = new Rect(8, y + (height - 18) / 2, 34, 18);
        ctx.FillRectangle(new SolidColorBrush(accent), badgeRect, 4);
        var tagTxt = MakeText(tag, 10, Colors.White, FontWeight.Bold);
        ctx.DrawText(tagTxt, new Point(badgeRect.X + (badgeRect.Width - tagTxt.Width) / 2, badgeRect.Y + 2));

        var nameRect = new Rect(48, y, HeaderWidth - 54, height);
        using (ctx.PushClip(nameRect))
        {
            var nameTxt = MakeText(name, 11.5, Color.Parse("#D0D7DE"), FontWeight.Medium);
            ctx.DrawText(nameTxt, new Point(nameRect.X, y + (height - nameTxt.Height) / 2));
        }
    }

    private static void DrawHandle(DrawingContext ctx, double x, double top, double height, bool isStart)
    {
        var width = 10.0;
        var rect = isStart ? new Rect(x, top, width, height) : new Rect(x - width, top, width, height);
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#F2B84B")), new Pen(new SolidColorBrush(Color.Parse("#10141A")), 1), rect, 2, 2);
        var gripX = rect.X + rect.Width / 2;
        ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#181D24")), 2),
            new Point(gripX, top + height * 0.35), new Point(gripX, top + height * 0.65));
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

        var trackW = Math.Max(100, Bounds.Width - HeaderWidth);
        _pointerDownX = pos.X;

        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            if (pos.Y > RulerHeight)
                ClipContextRequested?.Invoke(Math.Clamp(XToFrame(pos.X, sync, HeaderWidth, trackW), sync.StartFrame, sync.EndFrame - 1));
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2 && pos.Y > RulerHeight)
        {
            var hitRow = _videoRowHitMap.FirstOrDefault(r => pos.Y >= r.Top && pos.Y <= r.Bottom);
            if (!string.IsNullOrEmpty(hitRow.RecordingId))
            {
                var frame = Math.Clamp(XToFrame(pos.X, sync, HeaderWidth, trackW), sync.StartFrame, sync.EndFrame - 1);
                SwitchRecordingRequested?.Invoke(frame, hitRow.RecordingId);
                e.Handled = true;
                return;
            }
        }

        var inFrame = ConcertDraftEngine.LeadingCutEnd(draft, sync);
        var outFrame = ConcertDraftEngine.TrailingCutStart(draft, sync);
        var inX = FrameToX(inFrame, sync, HeaderWidth, trackW);
        var outX = FrameToX(outFrame, sync, HeaderWidth, trackW);

        if (pos.Y <= RulerHeight)
        {
            _dragMode = DragMode.Scrub;
            var frame = XToFrame(pos.X, sync, HeaderWidth, trackW);
            _playheadFrame = Math.Clamp(frame, sync.StartFrame, sync.EndFrame - 1);
            SeekRequested?.Invoke(_playheadFrame);
            InvalidateVisual();
        }
        else if (Math.Abs(pos.X - (inX + 5)) <= HandleHitWidth)
        {
            _dragMode = DragMode.TrimStart;
            _dragPreviewFrame = inFrame;
        }
        else if (Math.Abs(pos.X - (outX - 5)) <= HandleHitWidth)
        {
            _dragMode = DragMode.TrimEnd;
            _dragPreviewFrame = outFrame;
        }
        else if (FindCutBoundaryAt(pos, sync, draft, trackW) is var seamIdx and >= 0)
        {
            var limits = ConcertDraftEngine.GetCutBoundaryLimits(_project!, seamIdx);
            if (limits.HasValue)
            {
                _dragMode = DragMode.RollClipBoundary;
                _rollingLeftIndex = seamIdx;
                _rollingLimits = limits.Value;
                _dragPreviewFrame = draft.Video[seamIdx].EndFrame;
                RollingEditPreview?.Invoke(draft.Video[seamIdx], draft.Video[seamIdx + 1], _dragPreviewFrame);
                InvalidateVisual();
            }
        }
        else
        {
            _dragMode = DragMode.Select;
            _dragAnchorFrame = Math.Clamp(XToFrame(pos.X, sync, HeaderWidth, trackW), sync.StartFrame, sync.EndFrame);
        }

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
        var trackW = Math.Max(100, Bounds.Width - HeaderWidth);

        if (_dragMode == DragMode.None)
        {
            UpdateUncertainToolTip(pos, sync);
            var inX = FrameToX(ConcertDraftEngine.LeadingCutEnd(draft, sync), sync, HeaderWidth, trackW);
            var outX = FrameToX(ConcertDraftEngine.TrailingCutStart(draft, sync), sync, HeaderWidth, trackW);
            var seam = FindCutBoundaryAt(pos, sync, draft, trackW);
            var onEdge = pos.Y > RulerHeight && (Math.Abs(pos.X - (inX + 5)) <= HandleHitWidth
                || Math.Abs(pos.X - (outX - 5)) <= HandleHitWidth || seam >= 0);
            Cursor = onEdge ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
            if (seam != _hoveredBoundaryIndex)
            {
                _hoveredBoundaryIndex = seam;
                InvalidateVisual();
            }
            return;
        }

        var frame = XToFrame(pos.X, sync, HeaderWidth, trackW);
        if (_dragMode == DragMode.Scrub)
        {
            _playheadFrame = Math.Clamp(frame, sync.StartFrame, sync.EndFrame - 1);
            SeekRequested?.Invoke(_playheadFrame);
            InvalidateVisual();
        }
        else if (_dragMode == DragMode.TrimStart)
        {
            var outFrame = ConcertDraftEngine.TrailingCutStart(draft, sync);
            _dragPreviewFrame = Math.Clamp(frame, sync.StartFrame, outFrame - 1);
            _playheadFrame = _dragPreviewFrame;
            SeekRequested?.Invoke(_playheadFrame);
            InvalidateVisual();
        }
        else if (_dragMode == DragMode.TrimEnd)
        {
            var inFrame = ConcertDraftEngine.LeadingCutEnd(draft, sync);
            _dragPreviewFrame = Math.Clamp(frame, inFrame + 1, sync.EndFrame);
            _playheadFrame = Math.Min(sync.EndFrame - 1, _dragPreviewFrame);
            SeekRequested?.Invoke(_playheadFrame);
            InvalidateVisual();
        }
        else if (_dragMode == DragMode.RollClipBoundary && _rollingLeftIndex >= 0)
        {
            var clamped = Math.Clamp(frame, _rollingLimits.MinFrame, _rollingLimits.MaxFrame);
            if (clamped != _dragPreviewFrame)
            {
                _dragPreviewFrame = clamped;
                _playheadFrame = clamped;
                RollingEditPreview?.Invoke(draft.Video[_rollingLeftIndex], draft.Video[_rollingLeftIndex + 1], clamped);
                InvalidateVisual();
            }
        }
        else if (_dragMode == DragMode.Select && Math.Abs(pos.X - _pointerDownX) >= 5)
        {
            var clamped = Math.Clamp(frame, sync.StartFrame, sync.EndFrame);
            var first = Math.Min(_dragAnchorFrame, clamped);
            var last = Math.Max(_dragAnchorFrame, clamped);
            SetSelection(first < last ? first : null, first < last ? last : null);
            _playheadFrame = Math.Clamp(clamped, sync.StartFrame, sync.EndFrame - 1);
            InvalidateVisual();
        }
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
        e.Pointer.Capture(null);

        if (sync is null || draft is null) return;

        var pos = e.GetPosition(this);
        var trackW = Math.Max(100, Bounds.Width - HeaderWidth);
        if (mode == DragMode.TrimStart)
        {
            var old = ConcertDraftEngine.LeadingCutEnd(draft, sync);
            if (_dragPreviewFrame != old)
                TrimEdgeRequested?.Invoke("start", _dragPreviewFrame);
            InvalidateVisual();
        }
        else if (mode == DragMode.TrimEnd)
        {
            var old = ConcertDraftEngine.TrailingCutStart(draft, sync);
            if (_dragPreviewFrame != old)
                TrimEdgeRequested?.Invoke("end", _dragPreviewFrame);
            InvalidateVisual();
        }
        else if (mode == DragMode.RollClipBoundary)
        {
            RollingEditEnded?.Invoke();
            if (rollIdx >= 0 && rollIdx + 1 < draft.Video.Count && _dragPreviewFrame != draft.Video[rollIdx].EndFrame)
                RollingEditCommitted?.Invoke(rollIdx, _dragPreviewFrame);
            InvalidateVisual();
        }
        else if (mode == DragMode.Select && Math.Abs(pos.X - _pointerDownX) < 5)
        {
            var clickedFrame = Math.Clamp(XToFrame(pos.X, sync, HeaderWidth, trackW), sync.StartFrame, sync.EndFrame - 1);
            var hitCut = draft.Cuts.FirstOrDefault(c => clickedFrame >= c.StartFrame && clickedFrame < c.EndFrame);
            if (hitCut is not null)
            {
                RestoreCutRequested?.Invoke(hitCut.StartFrame, hitCut.EndFrame);
            }
            else
            {
                _playheadFrame = clickedFrame;
                SeekRequested?.Invoke(_playheadFrame);
                InvalidateVisual();
            }
        }
    }

    private static double FrameToX(int frame, SyncReport sync, double left, double width) =>
        left + (frame - sync.StartFrame) / (double)(sync.EndFrame - sync.StartFrame) * width;

    private static int XToFrame(double x, SyncReport sync, double left, double width)
    {
        var ratio = width > 0 ? Math.Clamp((x - left) / width, 0.0, 1.0) : 0.0;
        return sync.StartFrame + (int)Math.Round(ratio * (sync.EndFrame - sync.StartFrame));
    }

    public static string FormatTime(int frame, int fps) => TimeFormat.Short(frame, fps);

    private static FormattedText MakeText(string text, double size, Color color, FontWeight weight = default) =>
        new(
            text,
            CultureInfo.GetCultureInfo("de-DE"),
            FlowDirection.LeftToRight,
            new Typeface("Inter, Segoe UI", FontStyle.Normal, weight == default ? FontWeight.Normal : weight),
            size,
            new SolidColorBrush(color));
}
