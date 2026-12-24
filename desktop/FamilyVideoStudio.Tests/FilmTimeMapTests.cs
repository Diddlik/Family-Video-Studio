using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Tests;

public sealed class FilmTimeMapTests
{
    private static FrameSpan Cut(int start, int end) => new() { StartFrame = start, EndFrame = end };

    // Concert 100..1000, removed 100..200, 400..700 and 900..1000: the film is 200..400 + 700..900 = 400 frames.
    private static FilmTimeMap Map() => FilmTimeMap.Create([Cut(400, 700), Cut(100, 200), Cut(900, 1000)], 100, 1000)!;

    [Fact]
    public void Length_is_the_concert_without_the_removed_ranges() => Assert.Equal(400, Map().Length);

    [Fact]
    public void Kept_frames_go_to_film_time_and_back()
    {
        var map = Map();
        foreach (var frame in Enumerable.Range(200, 200).Concat(Enumerable.Range(700, 200)))
            Assert.Equal(frame, (int)map.ToConcert(map.ToFilm(frame)));
        Assert.Equal(0, (int)map.ToFilm(200));
        Assert.Equal(200, (int)map.ToFilm(700));
    }

    [Fact]
    public void Removed_frames_lie_on_the_seam()
    {
        var map = Map();
        Assert.Equal(0, (int)map.ToFilm(150));
        Assert.Equal(200, (int)map.ToFilm(550));
        Assert.Equal(400, (int)map.ToFilm(950));
        Assert.False(map.IsKept(550));
        Assert.True(map.IsKept(399));
        Assert.False(map.IsKept(400));
    }

    [Fact]
    public void Overlapping_ranges_count_once() =>
        Assert.Equal(600, FilmTimeMap.Create([Cut(100, 400), Cut(300, 500)], 100, 1100)!.Length);

    [Fact]
    public void Nothing_left_gives_no_map() => Assert.True(FilmTimeMap.Create([Cut(0, 100)], 0, 100) is null);

    [Fact]
    public void Film_view_fits_the_film_and_finds_concert_frames_under_the_pointer()
    {
        var view = new TimelineViewport(100, 1000, 800);
        view.SetMap(Map());
        Assert.Equal(1.0, view.Zoom, 6);
        Assert.Equal(2.0, view.PixelsPerFrame, 6);
        Assert.Equal(0.0, view.FrameToX(200), 6);
        Assert.Equal(800.0, view.FrameToX(900), 6);
        Assert.Equal(710, view.XToFrame(420));
        foreach (var x in new[] { 0.0, 250, 420, 700 })
            Assert.Equal(x, view.FrameToX(view.XToFrame(x)), 6);
    }

    [Fact]
    public void Zoom_survives_an_edit_and_the_switch_shows_everything()
    {
        var view = new TimelineViewport(100, 1000, 800);
        view.SetMap(Map());
        view.SetZoom(4, 400);
        view.SetMap(FilmTimeMap.Create([Cut(400, 700)], 100, 1000));
        Assert.Equal(4.0, view.Zoom, 6);
        view.SetMap(null);
        Assert.Equal(1.0, view.Zoom, 6);
        Assert.Equal(100.0, view.VisibleStartFrame, 6);
        Assert.Equal(1000.0, view.VisibleEndFrame, 6);
    }

    [Fact]
    public void Dragging_an_edge_into_a_removed_range_counts_from_where_the_drag_began()
    {
        var view = new TimelineViewport(100, 1000, 800);
        view.SetMap(Map()); // 2 px per film frame, the seam 400|700 lies at x = 400
        Assert.Equal(700, view.XToFrame(400));
        Assert.Equal(425, view.OffsetFrameBy(400, 50));
        Assert.Equal(675, view.OffsetFrameBy(700, -50));
        Assert.Equal(1000, view.OffsetFrameBy(990, 500));
    }
}
