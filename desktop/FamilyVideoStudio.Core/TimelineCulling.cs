namespace FamilyVideoStudio.Core;

/// <summary>Finds the spans the timeline has to draw for the visible frame range.</summary>
public static class TimelineCulling
{
    /// <summary>
    /// Index range [First, End) of the spans that overlap [visibleStart, visibleEnd). The list must be sorted and
    /// disjoint (see <see cref="IsSortedAndDisjoint{T}"/>); the search is a binary search, so the cost does not
    /// grow with the number of spans outside the view.
    /// </summary>
    public static (int First, int End) VisibleRange<T>(
        IReadOnlyList<T> spans, Func<T, int> start, Func<T, int> end, double visibleStart, double visibleEnd)
    {
        // First span whose end lies after the visible start.
        int lo = 0, hi = spans.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (end(spans[mid]) <= visibleStart) lo = mid + 1;
            else hi = mid;
        }
        var first = lo;
        // First span that starts at or after the visible end.
        hi = spans.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (start(spans[mid]) < visibleEnd) lo = mid + 1;
            else hi = mid;
        }
        return (first, Math.Max(first, lo));
    }

    /// <summary>True when the spans are ordered by start and do not overlap, the precondition of <see cref="VisibleRange{T}"/>.</summary>
    public static bool IsSortedAndDisjoint<T>(IReadOnlyList<T> spans, Func<T, int> start, Func<T, int> end)
    {
        for (var i = 1; i < spans.Count; i++)
        {
            if (start(spans[i]) < end(spans[i - 1])) return false;
        }
        return true;
    }
}
