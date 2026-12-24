namespace FamilyVideoStudio.Core;

/// <summary>
/// Maps between concert frames and film frames. The film is the concert without the removed ranges, so the
/// timeline can show the film as one closed strip. Lookups are binary searches.
/// </summary>
public sealed class FilmTimeMap
{
    private readonly int[] _start; // concert frame where a kept span starts
    private readonly int[] _film;  // film frame where the same span starts; one extra entry holds the film length

    private FilmTimeMap(int[] start, int[] film)
    {
        _start = start;
        _film = film;
    }

    /// <summary>Length of the film in frames.</summary>
    public int Length => _film[^1];

    /// <summary>Builds the map from the removed ranges. Returns null when nothing would be left to show.</summary>
    public static FilmTimeMap? Create(IEnumerable<FrameSpan> cuts, int startFrame, int endFrame)
    {
        var starts = new List<int>();
        var film = new List<int>();
        var length = 0;
        var at = startFrame;
        foreach (var cut in cuts.OrderBy(c => c.StartFrame))
        {
            Keep(at, Math.Min(cut.StartFrame, endFrame));
            at = Math.Max(at, cut.EndFrame);
        }
        Keep(at, endFrame);
        if (length == 0) return null;
        film.Add(length);
        return new FilmTimeMap([.. starts], [.. film]);

        void Keep(int from, int to)
        {
            if (to <= from) return;
            starts.Add(from);
            film.Add(length);
            length += to - from;
        }
    }

    /// <summary>Film position of a concert frame. A removed frame lies on the seam where the film continues.</summary>
    public double ToFilm(double frame)
    {
        var i = SpanBefore(_start, _start.Length, frame);
        if (i < 0) return 0;
        return Math.Min(_film[i] + (frame - _start[i]), _film[i + 1]);
    }

    /// <summary>Concert frame of a film position. On a seam this is the first frame after the removed range.</summary>
    public double ToConcert(double filmFrame)
    {
        var clamped = Math.Clamp(filmFrame, 0, Length);
        var i = Math.Max(0, SpanBefore(_film, _start.Length, clamped));
        return _start[i] + (clamped - _film[i]);
    }

    /// <summary>True when the frame is part of the film.</summary>
    public bool IsKept(double frame)
    {
        var i = SpanBefore(_start, _start.Length, frame);
        return i >= 0 && frame - _start[i] < _film[i + 1] - _film[i];
    }

    /// <summary>Index of the last value that is not greater than <paramref name="x"/>, or -1.</summary>
    private static int SpanBefore(int[] values, int count, double x)
    {
        int lo = 0, hi = count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (values[mid] <= x) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }
}
