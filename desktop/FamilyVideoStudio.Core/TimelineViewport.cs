namespace FamilyVideoStudio.Core;

/// <summary>
/// The visible part of the timeline: which frames are shown and how many pixels one frame takes. X positions are
/// relative to the left edge of the track area. Zoom 1 shows the whole project; the highest zoom shows single
/// frames (<see cref="MaxPixelsPerFrame"/>). With a <see cref="FilmTimeMap"/> the removed ranges take no room:
/// callers keep working with concert frames, offsets and lengths count film frames.
/// </summary>
public sealed class TimelineViewport
{
    /// <summary>At the highest zoom one frame is this wide, enough to place a cut on a single frame.</summary>
    public const double MaxPixelsPerFrame = 24.0;

    /// <summary>From this zoom on every frame is at least this wide and the ruler counts frames.</summary>
    public const double FrameLevelPixelsPerFrame = 6.0;

    /// <summary>When following the playhead the view pages once the playhead passes this share of the width.</summary>
    public const double FollowRightEdge = 0.92;

    /// <summary>After paging, the playhead sits at this share of the width.</summary>
    public const double FollowLeftEdge = 0.08;

    public TimelineViewport(int startFrame, int endFrame, double widthPx)
    {
        StartFrame = startFrame;
        EndFrame = Math.Max(startFrame + 1, endFrame);
        WidthPx = Math.Max(1.0, widthPx);
        PixelsPerFrame = FitPixelsPerFrame;
        OffsetFrame = StartFrame;
    }

    /// <summary>Set while the timeline shows only the film; null shows the whole concert.</summary>
    public FilmTimeMap? Map { get; private set; }

    /// <summary>First and last position of the strip: concert frames, or film frames with a map.</summary>
    public int ViewStart => Map is null ? StartFrame : 0;
    public int ViewEnd => Map?.Length ?? EndFrame;

    public int StartFrame { get; private set; }
    public int EndFrame { get; private set; }
    public double WidthPx { get; private set; }
    public double PixelsPerFrame { get; private set; }

    /// <summary>Position at the left edge of the track area (fractional while zoomed in), in film frames with a map.</summary>
    public double OffsetFrame { get; private set; }

    public int TotalFrames => ViewEnd - ViewStart;
    public double FitPixelsPerFrame => WidthPx / TotalFrames;
    public double MaxZoom => Math.Max(1.0, MaxPixelsPerFrame / FitPixelsPerFrame);
    public double Zoom => PixelsPerFrame / FitPixelsPerFrame;
    public double VisibleFrames => WidthPx / PixelsPerFrame;
    public double VisibleStartFrame => ToConcert(OffsetFrame);
    public double VisibleEndFrame => ToConcert(OffsetFrame + VisibleFrames);
    public bool IsFrameLevel => PixelsPerFrame >= FrameLevelPixelsPerFrame;

    public double FrameToX(double frame) => (ToView(frame) - OffsetFrame) * PixelsPerFrame;

    public int XToFrame(double x) =>
        Math.Clamp((int)Math.Round(XToFrameExact(x)), StartFrame, EndFrame);

    /// <summary>Concert frame at a pixel, not rounded.</summary>
    public double XToFrameExact(double x) => ToConcert(OffsetFrame + x / PixelsPerFrame);

    /// <summary>The frame that lies <paramref name="deltaPx"/> away from another frame at the current zoom, ignoring removed ranges.</summary>
    public int OffsetFrameBy(int frame, double deltaPx) =>
        Math.Clamp((int)Math.Round(frame + deltaPx / PixelsPerFrame), StartFrame, EndFrame);

    private double ToView(double frame) => Map?.ToFilm(frame) ?? frame;
    private double ToConcert(double position) => Map?.ToConcert(position) ?? position;

    /// <summary>Switches between film (map) and whole concert (null). The switch shows everything; a new map after an edit keeps the zoom.</summary>
    public void SetMap(FilmTimeMap? map)
    {
        var zoom = Zoom;
        var switched = (Map is null) != (map is null);
        Map = map;
        if (switched)
        {
            FitAll();
            return;
        }
        PixelsPerFrame = Math.Clamp(zoom, 1.0, MaxZoom) * FitPixelsPerFrame;
        ScrollTo(OffsetFrame);
    }

    /// <summary>Changes project range or width. The zoom factor and the left frame stay where possible.</summary>
    public void Resize(int startFrame, int endFrame, double widthPx)
    {
        var zoom = Zoom;
        StartFrame = startFrame;
        EndFrame = Math.Max(startFrame + 1, endFrame);
        WidthPx = Math.Max(1.0, widthPx);
        PixelsPerFrame = Math.Clamp(zoom, 1.0, MaxZoom) * FitPixelsPerFrame;
        ScrollTo(OffsetFrame);
    }

    /// <summary>Sets the zoom factor and keeps the frame under <paramref name="anchorX"/> in place.</summary>
    public void SetZoom(double zoom, double anchorX)
    {
        var anchorFrame = OffsetFrame + anchorX / PixelsPerFrame;
        PixelsPerFrame = Math.Clamp(zoom, 1.0, MaxZoom) * FitPixelsPerFrame;
        ScrollTo(anchorFrame - anchorX / PixelsPerFrame);
    }

    public void ZoomAt(double factor, double anchorX) => SetZoom(Zoom * factor, anchorX);

    public void FitAll()
    {
        PixelsPerFrame = FitPixelsPerFrame;
        OffsetFrame = ViewStart;
    }

    /// <summary>Shows the range with a small margin on both sides, as far as the zoom limits allow.</summary>
    public void ZoomToRange(int startFrame, int endFrame)
    {
        var (from, to) = (ToView(startFrame), ToView(endFrame));
        var length = Math.Max(1, to - from);
        var margin = length * 0.05;
        var frames = length + 2 * margin;
        PixelsPerFrame = Math.Clamp(WidthPx / frames, FitPixelsPerFrame, MaxPixelsPerFrame);
        ScrollTo((from + to) / 2.0 - VisibleFrames / 2);
    }

    public void ScrollTo(double offsetFrame)
    {
        var max = Math.Max(ViewStart, ViewEnd - VisibleFrames);
        OffsetFrame = Math.Clamp(offsetFrame, ViewStart, max);
    }

    public void CenterOn(double frame) => ScrollTo(ToView(frame) - VisibleFrames / 2);

    /// <summary>
    /// Auto-follow during playback: when the frame leaves the view or passes its right edge, the view pages so the
    /// frame sits near the left edge. Returns true when the view moved.
    /// </summary>
    public bool Follow(int frame)
    {
        var x = FrameToX(frame);
        if (x >= 0 && x <= WidthPx * FollowRightEdge) return false;
        var before = OffsetFrame;
        ScrollTo(ToView(frame) - VisibleFrames * FollowLeftEdge);
        return Math.Abs(before - OffsetFrame) > 1e-9;
    }

    /// <summary>Ruler step in frames: the smallest "round" step that keeps labels at least <paramref name="minPx"/> apart.</summary>
    public int RulerStepFrames(int fps, double minPx)
    {
        fps = Math.Max(1, fps);
        int[] frameSteps = [1, 2, 5, 10];
        int[] secondSteps = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];
        foreach (var step in frameSteps.Where(s => s < fps).Concat(secondSteps.Select(s => s * fps)))
        {
            if (step * PixelsPerFrame >= minPx) return step;
        }
        return 3600 * fps * Math.Max(1, (int)Math.Ceiling(minPx / (3600 * fps * PixelsPerFrame)));
    }
}
