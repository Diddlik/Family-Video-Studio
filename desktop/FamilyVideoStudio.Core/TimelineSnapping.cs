namespace FamilyVideoStudio.Core;

/// <summary>What a dragged edge can snap to. The order is the priority when two targets lie on the same frame.</summary>
public enum SnapKind
{
    Playhead,
    Selection,
    CutEdge,
    ClipEdge,
    Scene,
}

public sealed record SnapTarget(int Frame, SnapKind Kind)
{
    public string Label => Kind switch
    {
        SnapKind.Playhead => "Abspielkopf",
        SnapKind.Selection => "Auswahl",
        SnapKind.CutEdge => "Kante eines entfernten Bereichs",
        SnapKind.ClipEdge => "Schnittkante",
        SnapKind.Scene => "Szenengrenze",
        _ => "",
    };
}

public readonly record struct SnapResult(int Frame, SnapTarget? Target);

/// <summary>Snapping of dragged edges on the timeline (Ticket 13). Alt suspends it in the user interface.</summary>
public static class TimelineSnapping
{
    /// <summary>Snap distance on screen. It is converted to frames, so it stays the same size at every zoom.</summary>
    public const double TolerancePx = 8.0;

    public static double ToleranceFrames(TimelineViewport viewport, double tolerancePx = TolerancePx) =>
        tolerancePx / viewport.PixelsPerFrame;

    /// <summary>
    /// All snap targets, sorted by frame. <paramref name="excludeFrame"/> is the starting position of the dragged edge
    /// itself; it is left out so the edge does not stick to where it came from. Scene boundaries come from the scene
    /// detection (Ticket 11) and may be missing.
    /// </summary>
    public static IReadOnlyList<SnapTarget> CollectTargets(
        DraftDocument draft,
        int playheadFrame,
        (int Start, int End)? selection,
        IEnumerable<int>? sceneBoundaries,
        int? excludeFrame = null)
    {
        var targets = new List<SnapTarget> { new(playheadFrame, SnapKind.Playhead) };
        if (selection is { } sel)
        {
            targets.Add(new SnapTarget(sel.Start, SnapKind.Selection));
            targets.Add(new SnapTarget(sel.End, SnapKind.Selection));
        }
        foreach (var cut in draft.Cuts)
        {
            targets.Add(new SnapTarget(cut.StartFrame, SnapKind.CutEdge));
            targets.Add(new SnapTarget(cut.EndFrame, SnapKind.CutEdge));
        }
        foreach (var clip in draft.Video)
        {
            targets.Add(new SnapTarget(clip.StartFrame, SnapKind.ClipEdge));
            targets.Add(new SnapTarget(clip.EndFrame, SnapKind.ClipEdge));
        }
        if (sceneBoundaries is not null)
            targets.AddRange(sceneBoundaries.Select(frame => new SnapTarget(frame, SnapKind.Scene)));

        return targets
            .Where(t => t.Frame != excludeFrame)
            .Distinct()
            .OrderBy(t => t.Frame)
            .ThenBy(t => t.Kind)
            .ToList();
    }

    /// <summary>Moves <paramref name="frame"/> to the nearest target closer than the tolerance, if there is one.</summary>
    public static SnapResult Snap(int frame, IReadOnlyList<SnapTarget> sortedTargets, double toleranceFrames)
    {
        // Binary search for the first target at or after the frame; the nearest one is there or just before it.
        int lo = 0, hi = sortedTargets.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (sortedTargets[mid].Frame < frame) lo = mid + 1;
            else hi = mid;
        }
        SnapTarget? best = null;
        var bestDistance = double.MaxValue;
        foreach (var index in new[] { lo - 1, lo })
        {
            if (index < 0 || index >= sortedTargets.Count) continue;
            var candidate = sortedTargets[index];
            var distance = Math.Abs(candidate.Frame - frame);
            if (distance <= toleranceFrames && distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }
        return best is null ? new SnapResult(frame, null) : new SnapResult(best.Frame, best);
    }
}
