using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FamilyVideoStudio.Core;

public sealed record DraftSnapshot(
    List<SectionSpan> Sections,
    List<FrameSpan> Cuts,
    List<MediaSpan> Video,
    List<TitleSpan>? Titles = null,
    TitleCard? Intro = null,
    TitleCard? Outro = null,
    TransitionSettings? Transitions = null,
    List<AudioTrack>? AudioTracks = null);

public static class ConcertDraftEngine
{
    public const int BrightnessMin = -50;
    public const int BrightnessMax = 100;

    private static IReadOnlySet<string> SectionKinds => ConcertDraftValidator.SectionKinds;
    private static IReadOnlySet<string> TrimmableKinds => ConcertDraftValidator.TrimmableKinds;

    public static DraftSnapshot CaptureSnapshot(DraftDocument draft) =>
        new(
            draft.Sections.Select(s => s.Clone()).ToList(),
            draft.Cuts.Select(c => c.Clone()).ToList(),
            draft.Video.Select(v => v.Clone()).ToList(),
            draft.Titles?.Select(t => t.Clone()).ToList(),
            draft.Intro?.Clone(),
            draft.Outro?.Clone(),
            draft.Transitions?.Clone(),
            draft.AudioTracks?.Select(t => t.Clone()).ToList());

    public static int LeadingCutEnd(DraftDocument draft, SyncReport report) =>
        draft.Cuts.Count > 0 && draft.Cuts[0].StartFrame == report.StartFrame
            ? draft.Cuts[0].EndFrame
            : report.StartFrame;

    public static int TrailingCutStart(DraftDocument draft, SyncReport report) =>
        draft.Cuts.Count > 0 && draft.Cuts[^1].EndFrame == report.EndFrame
            ? draft.Cuts[^1].StartFrame
            : report.EndFrame;

    public static List<(int Start, int End)> KeptIntervals(IEnumerable<FrameSpan> cuts, int startFrame, int endFrame)
    {
        var result = new List<(int, int)>();
        var pos = startFrame;
        foreach (var cut in cuts.OrderBy(c => c.StartFrame))
        {
            if (cut.StartFrame > pos)
                result.Add((pos, cut.StartFrame));
            pos = Math.Max(pos, cut.EndFrame);
        }
        if (pos < endFrame)
            result.Add((pos, endFrame));
        return result;
    }

    public static List<FrameSpan> MergeSpans(IEnumerable<FrameSpan> spans)
    {
        var merged = new List<FrameSpan>();
        foreach (var entry in spans.OrderBy(s => s.StartFrame).ThenBy(s => s.EndFrame))
        {
            if (merged.Count > 0 && entry.StartFrame <= merged[^1].EndFrame)
            {
                merged[^1].EndFrame = Math.Max(merged[^1].EndFrame, entry.EndFrame);
            }
            else
            {
                merged.Add(entry.Clone());
            }
        }
        return merged;
    }

    public static List<MediaSpan> Inside(IEnumerable<MediaSpan> clips, IEnumerable<(int Start, int End)> intervals)
    {
        var result = new List<MediaSpan>();
        foreach (var (start, end) in intervals)
        {
            foreach (var clip in clips)
            {
                var first = Math.Max(start, clip.StartFrame);
                var last = Math.Min(end, clip.EndFrame);
                if (first < last)
                {
                    result.Add(new MediaSpan
                    {
                        StartFrame = first,
                        EndFrame = last,
                        Recording = clip.Recording,
                        SourceIndex = clip.SourceIndex,
                        StreamIndex = clip.StreamIndex,
                    });
                }
            }
        }
        return result;
    }

    public static List<MediaSpan> CompactVideo(IEnumerable<MediaSpan> clips)
    {
        var compacted = new List<MediaSpan>();
        foreach (var clip in clips.OrderBy(c => c.StartFrame))
        {
            if (compacted.Count > 0
                && compacted[^1].EndFrame == clip.StartFrame
                && compacted[^1].Recording == clip.Recording
                && compacted[^1].SourceIndex == clip.SourceIndex
                && compacted[^1].StreamIndex == clip.StreamIndex)
            {
                compacted[^1].EndFrame = clip.EndFrame;
            }
            else
            {
                compacted.Add(clip.Clone());
            }
        }
        return compacted;
    }

    public static List<MediaSpan> BuildMasterAudio(SyncReport report)
    {
        var clips = new List<MediaSpan>();
        var pos = report.StartFrame;
        foreach (var seg in report.MasterAudio.Segments.OrderBy(s => s.StartFrame))
        {
            if (seg.StartFrame > pos)
                clips.Add(new MediaSpan { StartFrame = pos, EndFrame = seg.StartFrame });
            clips.Add(new MediaSpan
            {
                StartFrame = seg.StartFrame,
                EndFrame = seg.EndFrame,
                Recording = seg.Recording,
                SourceIndex = seg.SourceIndex,
                StreamIndex = seg.StreamIndex,
            });
            pos = seg.EndFrame;
        }
        if (pos < report.EndFrame)
            clips.Add(new MediaSpan { StartFrame = pos, EndFrame = report.EndFrame });
        return CompactVideo(clips);
    }

    public static List<MediaSpan> PlanVideo(ProjectDocument project, DirectionSpec direction) =>
        PlanVideo(project, RequireTimeline(project), direction);

    /// <summary>Plans the picture for <paramref name="report"/>, which need not be stored in the project yet.</summary>
    internal static List<MediaSpan> PlanVideo(ProjectDocument project, SyncReport report, DirectionSpec direction)
    {
        var order = new List<string>();
        foreach (var id in direction.Preferred)
            if (!order.Contains(id)) order.Add(id);
        if (report.Master is not null && !order.Contains(report.Master))
            order.Add(report.Master);
        foreach (var rec in project.Recordings)
            if (!order.Contains(rec.Id)) order.Add(rec.Id);

        var rotation = direction.Restricted && direction.Preferred.Count > 0
            ? direction.Preferred.Count
            : order.Count;

        var videoTracks = new List<(string Recording, int SourceIndex, int StreamIndex, int Start, int End)>();
        foreach (var (recId, sources) in report.Recordings)
        {
            foreach (var src in sources)
            {
                if (SyncStatus.IsSafe(src.Status) && src.Video is not null)
                {
                    videoTracks.Add((recId, src.SourceIndex, src.Video.StreamIndex, src.Video.StartFrame, src.Video.EndFrame));
                }
            }
        }

        var byOrder = order.Select((id, idx) => (id, idx)).ToDictionary(x => x.id, x => x.idx);
        var preferredVideo = videoTracks.Where(t => byOrder.TryGetValue(t.Recording, out var idx) && idx < rotation).ToList();

        var clips = new List<MediaSpan>();
        var pos = report.StartFrame;
        var endFrame = report.EndFrame;
        var nextChoice = 0;

        while (pos < endFrame)
        {
            var shotEnd = Math.Min(pos + Math.Max(1, direction.ShotFrames), endFrame);
            var candidates = videoTracks.Where(t => t.Start <= pos && pos + 1 <= t.End).ToList();
            if (candidates.Count > 0)
            {
                var ordered = order.Skip(nextChoice).Take(rotation - nextChoice)
                    .Concat(order.Take(nextChoice))
                    .Concat(order.Skip(rotation))
                    .Select((id, idx) => (id, idx))
                    .ToDictionary(x => x.id, x => x.idx);

                var selected = candidates
                    .OrderBy(c => ordered.GetValueOrDefault(c.Recording, int.MaxValue))
                    .ThenByDescending(c => c.End)
                    .ThenBy(c => c.SourceIndex)
                    .First();

                var end = Math.Min(shotEnd, selected.End);
                if (byOrder.TryGetValue(selected.Recording, out var selIdx) && selIdx < rotation)
                {
                    nextChoice = (selIdx + 1) % rotation;
                }
                else
                {
                    var nextPreferred = preferredVideo
                        .Where(t => pos < t.Start && t.Start < end)
                        .Select(t => (int?)t.Start)
                        .Min();
                    if (nextPreferred.HasValue)
                        end = nextPreferred.Value;
                }
                clips.Add(new MediaSpan
                {
                    StartFrame = pos,
                    EndFrame = end,
                    Recording = selected.Recording,
                    SourceIndex = selected.SourceIndex,
                    StreamIndex = selected.StreamIndex,
                });
                pos = end;
            }
            else
            {
                var nextStart = videoTracks
                    .Where(t => t.Start > pos)
                    .Select(t => (int?)t.Start)
                    .Min() ?? endFrame;
                var end = Math.Min(endFrame, nextStart);
                clips.Add(new MediaSpan { StartFrame = pos, EndFrame = end });
                pos = end;
            }
        }
        return CompactVideo(clips);
    }

    public static List<MediaSpan> UncutVideo(ProjectDocument project)
    {
        var draft = RequireDraft(project);
        if (draft.Cuts.Count == 0)
            return CompactVideo(draft.Video);
        var cutIntervals = draft.Cuts.Select(c => (c.StartFrame, c.EndFrame));
        var fill = Inside(PlanVideo(project, draft.Direction), cutIntervals);
        return CompactVideo(draft.Video.Concat(fill));
    }

    public static void ApplyCut(ProjectDocument project, int startFrame, int endFrame, string kind = "break", bool allowUnlockMusic = false)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        CheckSpan(startFrame, endFrame, report);
        if (allowUnlockMusic)
            draft.Sections = RelabelMusic(draft.Sections, startFrame, endFrame, kind);
        ApplyCutInternal(draft, report, startFrame, endFrame, kind);
        FinalizeDraft(project, draft, report);
    }

    /// <summary>Valid frame limits for dragging either the start or end edge of an existing cut.</summary>
    public static (int MinFrame, int MaxFrame)? GetCutEdgeLimits(ProjectDocument project, int cutIndex, bool isStartEdge)
    {
        var report = project.Synchronization;
        var draft = project.Draft;
        if (report is null || draft is null || cutIndex < 0 || cutIndex >= draft.Cuts.Count) return null;
        var cut = draft.Cuts[cutIndex];
        var prevLimit = cutIndex > 0 ? draft.Cuts[cutIndex - 1].EndFrame + 1 : report.StartFrame + 1;
        var nextLimit = cutIndex + 1 < draft.Cuts.Count ? draft.Cuts[cutIndex + 1].StartFrame - 1 : report.EndFrame - 1;
        if (isStartEdge)
            return (Math.Min(prevLimit, cut.EndFrame), cut.EndFrame);
        return (cut.StartFrame, Math.Max(cut.StartFrame, nextLimit));
    }

    /// <summary>
    /// Moves either edge of an existing cut: pulling outward cuts more, pulling inward restores part (or all) of the cut.
    /// </summary>
    public static void MoveCutEdge(ProjectDocument project, int cutIndex, bool isStartEdge, int newFrame, string kind = "break", bool allowUnlockMusic = false)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        if (cutIndex < 0 || cutIndex >= draft.Cuts.Count)
            throw new InvalidOperationException("Die ausgewählte Kürzung wurde nicht gefunden.");
        var cut = draft.Cuts[cutIndex];
        var limits = GetCutEdgeLimits(project, cutIndex, isStartEdge)!.Value;
        var target = Math.Clamp(newFrame, limits.MinFrame, limits.MaxFrame);

        if (isStartEdge)
        {
            if (target < cut.StartFrame)
            {
                if (allowUnlockMusic)
                    draft.Sections = RelabelMusic(draft.Sections, target, cut.StartFrame, kind);
                ApplyCutInternal(draft, report, target, cut.StartFrame, kind);
            }
            else if (target > cut.StartFrame)
            {
                ApplyRestoreInternal(project, draft, report, cut.StartFrame, target);
            }
        }
        else
        {
            if (target > cut.EndFrame)
            {
                if (allowUnlockMusic)
                    draft.Sections = RelabelMusic(draft.Sections, cut.EndFrame, target, kind);
                ApplyCutInternal(draft, report, cut.EndFrame, target, kind);
            }
            else if (target < cut.EndFrame)
            {
                ApplyRestoreInternal(project, draft, report, target, cut.EndFrame);
            }
        }
        FinalizeDraft(project, draft, report);
    }

    private static List<SectionSpan> RelabelMusic(List<SectionSpan> sections, int first, int last, string newKind)
    {
        var updated = new List<SectionSpan>();
        foreach (var sec in sections)
        {
            if (sec.EndFrame <= first || last <= sec.StartFrame || sec.Kind != "music")
            {
                AppendSection(updated, sec.Clone());
                continue;
            }
            var parts = new[]
            {
                (sec.StartFrame, Math.Min(first, sec.EndFrame), "music"),
                (Math.Max(sec.StartFrame, first), Math.Min(sec.EndFrame, last), "protected"),
                (Math.Max(sec.StartFrame, last), sec.EndFrame, "music"),
            };
            foreach (var (l, r, lbl) in parts)
                if (l < r) AppendSection(updated, new SectionSpan { StartFrame = l, EndFrame = r, Kind = lbl });
        }
        return updated;
    }

    public static void TrimEdge(ProjectDocument project, string edge, int frame, string kind = "break")
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        if (edge == "start")
        {
            if (frame < report.StartFrame || frame >= report.EndFrame)
                throw new InvalidOperationException("Wähle einen gültigen neuen Anfang innerhalb des Konzerts.");
            var old = LeadingCutEnd(draft, report);
            if (frame > old)
                ApplyCutInternal(draft, report, old, frame, kind);
            else if (frame < old)
                ApplyRestoreInternal(project, draft, report, frame, old);
        }
        else if (edge == "end")
        {
            if (frame <= report.StartFrame || frame > report.EndFrame)
                throw new InvalidOperationException("Wähle ein gültiges neues Ende innerhalb des Konzerts.");
            var old = TrailingCutStart(draft, report);
            if (frame < old)
                ApplyCutInternal(draft, report, frame, old, kind);
            else if (frame > old)
                ApplyRestoreInternal(project, draft, report, old, frame);
        }
        else
        {
            throw new InvalidOperationException("Wähle Anfang oder Ende zum Kürzen.");
        }
        FinalizeDraft(project, draft, report);
    }

    public static void RestoreCut(ProjectDocument project, int startFrame, int endFrame)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        CheckSpan(startFrame, endFrame, report);
        ApplyRestoreInternal(project, draft, report, startFrame, endFrame);
        FinalizeDraft(project, draft, report);
    }

    public static void RestoreCuts(ProjectDocument project, IEnumerable<(int StartFrame, int EndFrame)> spans)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var valid = spans.Where(s => s.StartFrame < s.EndFrame).ToList();
        if (valid.Count == 0) return;
        foreach (var (startFrame, endFrame) in valid)
        {
            CheckSpan(startFrame, endFrame, report);
            ApplyRestoreInternal(project, draft, report, startFrame, endFrame);
        }
        FinalizeDraft(project, draft, report);
    }

    public static void LabelSection(ProjectDocument project, int startFrame, int endFrame, string kind)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        CheckSpan(startFrame, endFrame, report);
        if (!SectionKinds.Contains(kind))
            throw new InvalidOperationException("Wähle eine gültige Abschnittsmarkierung.");
        draft.Sections = Relabel(draft.Sections, startFrame, endFrame, kind);
        FinalizeDraft(project, draft, report);
    }

    /// <summary>
    /// Takes the scene track over as section marking (ticket 11): music becomes protected music, speech an announcement,
    /// applause applause, quiet a pause. Only unmarked ("protected") time changes, so the user's own marks stay.
    /// Returns how much time is now marked as music.
    /// </summary>
    public static int AdoptSceneSections(ProjectDocument project, IEnumerable<SceneSpan> scenes)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var sections = draft.Sections.Select(s => s.Clone()).ToList();
        foreach (var scene in scenes)
        {
            var kind = SceneSpan.SectionKind(scene.Kind);
            var open = sections
                .Where(s => s.Kind == "protected" && s.StartFrame < scene.EndFrame && scene.StartFrame < s.EndFrame)
                .Select(s => (Math.Max(s.StartFrame, scene.StartFrame), Math.Min(s.EndFrame, scene.EndFrame)))
                .ToList();
            foreach (var (a, b) in open)
                sections = Relabel(sections, Math.Max(a, report.StartFrame), Math.Min(b, report.EndFrame), kind);
        }
        draft.Sections = sections;
        FinalizeDraft(project, draft, report);
        return draft.Sections.Where(s => s.Kind == "music").Sum(s => s.EndFrame - s.StartFrame);
    }

    public static void SetBrightness(ProjectDocument project, Dictionary<string, int> values)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        draft.Brightness = NormalizeBrightness(values, project);
        FinalizeDraft(project, draft, report);
    }

    /// <summary>Swaps the camera of the shot under <paramref name="frame"/> (see <see cref="ShotAt"/>).</summary>
    public static void ReplaceClipAtFrame(ProjectDocument project, int frame, string targetRecordingId)
    {
        var (start, end) = ShotAt(project, frame)
            ?? throw new InvalidOperationException("An dieser Stelle gibt es keinen aktiven Clip.");
        ReplaceRange(project, start, end, targetRecordingId);
    }

    /// <summary>
    /// Live cut as in a multicam edit: from <paramref name="frame"/> to the end of the shot under it, the picture
    /// comes from <paramref name="targetRecordingId"/>.
    /// </summary>
    public static void SwitchCameraFrom(ProjectDocument project, int frame, string targetRecordingId)
    {
        var (_, end) = ShotAt(project, frame)
            ?? throw new InvalidOperationException("An dieser Stelle gibt es keinen aktiven Clip.");
        ReplaceRange(project, frame, end, targetRecordingId);
    }

    /// <summary>
    /// The shot under <paramref name="frame"/>: the picture clip there, extended over neighbouring clips of the same
    /// recording that only continue it in another source file. A split made by the user (same file on both sides)
    /// ends the shot. Null when the frame has no picture (cut away or outside the concert).
    /// </summary>
    public static (int Start, int End)? ShotAt(ProjectDocument project, int frame)
    {
        var video = project.Draft?.Video;
        if (video is null) return null;
        var index = video.FindIndex(c => frame >= c.StartFrame && frame < c.EndFrame);
        if (index < 0) return null;
        var (first, last) = (index, index);
        while (first > 0 && ContinuesInNextFile(video[first - 1], video[first])) first--;
        while (last + 1 < video.Count && ContinuesInNextFile(video[last], video[last + 1])) last++;
        return (video[first].StartFrame, video[last].EndFrame);
    }

    /// <summary>The safely synchronized source file of <paramref name="recordingId"/> with picture at <paramref name="frame"/>, if any.</summary>
    public static SyncSourceReport? VideoSourceAt(ProjectDocument project, string recordingId, int frame) =>
        project.Synchronization?.Recordings.GetValueOrDefault(recordingId)?
            .Where(s => SyncStatus.IsSafe(s.Status) && s.Video is not null
                && s.Video.StartFrame <= frame && frame < s.Video.EndFrame)
            .OrderByDescending(s => s.Video!.EndFrame)
            .ThenBy(s => s.SourceIndex)
            .FirstOrDefault();

    private static bool ContinuesInNextFile(MediaSpan left, MediaSpan right) =>
        left.EndFrame == right.StartFrame
        && left.Recording is not null
        && left.Recording == right.Recording
        && left.SourceIndex != right.SourceIndex;

    /// <summary>
    /// Splits the picture clip under <paramref name="frame"/> into two clips at that frame, so that each part can get
    /// its own camera. Nothing changes when the frame already is a clip boundary.
    /// </summary>
    public static void SplitClipAt(ProjectDocument project, int frame)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var index = draft.Video.FindIndex(c => frame >= c.StartFrame && frame < c.EndFrame);
        if (index < 0)
            throw new InvalidOperationException("An dieser Stelle gibt es keinen aktiven Clip.");
        var clip = draft.Video[index];
        if (clip.StartFrame == frame)
            return;
        var right = clip.Clone();
        right.StartFrame = frame;
        clip.EndFrame = frame;
        draft.Video.Insert(index + 1, right);
        FinalizeDraft(project, draft, report);
    }

    /// <summary>
    /// Why <paramref name="recordingId"/> cannot show the picture in <paramref name="startFrame"/>–<paramref name="endFrame"/>,
    /// naming the time span; null when it can. Only the parts of the range that are not cut away count.
    /// </summary>
    public static string? DescribeCoverageProblem(ProjectDocument project, int startFrame, int endFrame, string recordingId)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        return PlanRange(project, report, draft, startFrame, endFrame, recordingId).Problem;
    }

    /// <summary>
    /// Shows <paramref name="targetRecordingId"/> in the not cut away parts of <paramref name="startFrame"/>–<paramref name="endFrame"/>.
    /// The range is spread over the recording's source files. A real gap in its coverage or an uncertain
    /// synchronization rejects the swap with the time span; then nothing changes. The master audio is not touched.
    /// </summary>
    public static void ReplaceRange(ProjectDocument project, int startFrame, int endFrame, string targetRecordingId)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        CheckSpan(startFrame, endFrame, report);
        var (pieces, problem) = PlanRange(project, report, draft, startFrame, endFrame, targetRecordingId);
        if (problem is not null)
            throw new InvalidOperationException(problem);
        if (pieces.Count == 0)
            throw new InvalidOperationException("Im gewählten Bereich ist kein Bild vorhanden, er ist vollständig gekürzt.");

        var outside = new List<(int, int)>();
        if (report.StartFrame < startFrame) outside.Add((report.StartFrame, startFrame));
        if (endFrame < report.EndFrame) outside.Add((endFrame, report.EndFrame));
        // Clips outside the range keep their boundaries, so splits made by the user survive.
        var updated = Inside(draft.Video, outside).Concat(CompactVideo(pieces)).OrderBy(c => c.StartFrame).ToList();
        if (updated.Select(Key).SequenceEqual(draft.Video.Select(Key)))
            return;
        draft.Video = updated;
        FinalizeDraft(project, draft, report);

        static (int, int, string?, int?, int?) Key(MediaSpan c) => (c.StartFrame, c.EndFrame, c.Recording, c.SourceIndex, c.StreamIndex);
    }

    private static (List<MediaSpan> Pieces, string? Problem) PlanRange(
        ProjectDocument project, SyncReport report, DraftDocument draft, int startFrame, int endFrame, string recordingId)
    {
        if (!report.Recordings.TryGetValue(recordingId, out var sources))
            throw new InvalidOperationException("Unbekannte Aufnahme.");
        var name = project.Recordings.FirstOrDefault(r => r.Id == recordingId)?.Name ?? recordingId;
        var safe = sources.Where(s => SyncStatus.IsSafe(s.Status) && s.Video is not null).ToList();
        var uncertain = sources.Where(s => !SyncStatus.IsSafe(s.Status) && s.Video is not null).ToList();

        var pieces = new List<MediaSpan>();
        foreach (var part in Inside(draft.Video, [(startFrame, endFrame)]))
        {
            var pos = part.StartFrame;
            while (pos < part.EndFrame)
            {
                var source = safe
                    .Where(s => s.Video!.StartFrame <= pos && pos < s.Video.EndFrame)
                    .OrderByDescending(s => s.Video!.EndFrame)
                    .ThenBy(s => s.SourceIndex)
                    .FirstOrDefault();
                if (source is null)
                {
                    var resume = safe.Select(s => s.Video!.StartFrame).Where(f => f > pos).DefaultIfEmpty(part.EndFrame).Min();
                    var until = Math.Min(resume, part.EndFrame);
                    var span = TimeFormat.SecondsSpan(pos, until, report.Fps);
                    var unsure = uncertain.Any(s => s.Video!.StartFrame < until && pos < s.Video.EndFrame);
                    return (pieces, unsure
                        ? $"Die Synchronisation von „{name}“ ist bei {span} unsicher. Prüfe sie zuerst im Bereich Synchronisation."
                        : $"„{name}“ hat bei {span} kein Bild. Wähle dort eine andere Kamera.");
                }
                var end = Math.Min(part.EndFrame, source.Video!.EndFrame);
                pieces.Add(new MediaSpan
                {
                    StartFrame = pos, EndFrame = end,
                    Recording = recordingId, SourceIndex = source.SourceIndex, StreamIndex = source.Video.StreamIndex,
                });
                pos = end;
            }
        }
        return (pieces, null);
    }

    public static (int MinFrame, int MaxFrame)? GetCutBoundaryLimits(ProjectDocument project, int leftClipIndex)
    {
        var report = project.Synchronization;
        var draft = project.Draft;
        if (report is null || draft is null) return null;
        if (leftClipIndex < 0 || leftClipIndex + 1 >= draft.Video.Count) return null;

        var left = draft.Video[leftClipIndex];
        var right = draft.Video[leftClipIndex + 1];
        if (left.EndFrame != right.StartFrame) return null; // Not contiguous (separated by a cut).

        var minFrame = left.StartFrame + 1;
        var maxFrame = right.EndFrame - 1;

        if (left.Recording is not null && left.SourceIndex is not null
            && report.Recordings.TryGetValue(left.Recording, out var leftSources)
            && left.SourceIndex.Value < leftSources.Count
            && leftSources[left.SourceIndex.Value].Video is { } leftTrack)
        {
            maxFrame = Math.Min(maxFrame, leftTrack.EndFrame);
        }

        if (right.Recording is not null && right.SourceIndex is not null
            && report.Recordings.TryGetValue(right.Recording, out var rightSources)
            && right.SourceIndex.Value < rightSources.Count
            && rightSources[right.SourceIndex.Value].Video is { } rightTrack)
        {
            minFrame = Math.Max(minFrame, rightTrack.StartFrame);
        }

        return minFrame <= maxFrame ? (minFrame, maxFrame) : null;
    }

    public static void MoveCutBoundary(ProjectDocument project, int leftClipIndex, int newBoundaryFrame)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var limits = GetCutBoundaryLimits(project, leftClipIndex)
            ?? throw new InvalidOperationException("Diese Schnittkante kann nicht verschoben werden.");

        if (newBoundaryFrame < limits.MinFrame || newBoundaryFrame > limits.MaxFrame)
            throw new InvalidOperationException("Die gewählte Schnittposition liegt außerhalb der synchronisierten Kameraabdeckung.");

        var left = draft.Video[leftClipIndex];
        var right = draft.Video[leftClipIndex + 1];
        if (left.EndFrame == newBoundaryFrame) return;

        left.EndFrame = newBoundaryFrame;
        right.StartFrame = newBoundaryFrame;
        draft.Video = CompactVideo(draft.Video);
        FinalizeDraft(project, draft, report);
    }

    public static void RestoreSnapshot(ProjectDocument project, DraftSnapshot snapshot)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        draft.Sections = snapshot.Sections.Select(s => s.Clone()).ToList();
        draft.Cuts = snapshot.Cuts.Select(c => c.Clone()).ToList();
        draft.Video = snapshot.Video.Select(v => v.Clone()).ToList();
        draft.Titles = snapshot.Titles?.Select(t => t.Clone()).ToList();
        draft.Intro = snapshot.Intro?.Clone();
        draft.Outro = snapshot.Outro?.Clone();
        draft.Transitions = snapshot.Transitions?.Clone();
        draft.AudioTracks = snapshot.AudioTracks?.Select(t => t.Clone()).ToList();
        FinalizeDraft(project, draft, report);
    }

    public static Dictionary<string, int> NormalizeBrightness(Dictionary<string, int> values, ProjectDocument project)
    {
        var known = project.Recordings.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var normalized = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (rec, level) in values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!known.Contains(rec))
                throw new InvalidOperationException("Wähle eine vorhandene Aufnahme für die Helligkeit.");
            if (level < BrightnessMin || level > BrightnessMax)
                throw new InvalidOperationException($"Die Helligkeit muss zwischen {BrightnessMin} und {BrightnessMax} Prozent liegen.");
            if (level != 0)
                normalized[rec] = level;
        }
        return normalized;
    }

    /// <summary>Checks sections and cuts against the timeline; same rules as <see cref="ConcertDraftValidator"/>.</summary>
    public static void ValidateTimeline(DraftDocument draft, SyncReport report) =>
        ConcertDraftValidator.ValidateTimeline(draft, report);

    /// <summary>
    /// Approves the reviewed draft for export, bound to its digest. Any later draft change clears it.
    /// </summary>
    public static void ApproveExport(ProjectDocument project, bool incomplete)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        ConcertDraftValidator.Validate(project, draft);
        if (draft.Preview != draft.Digest)
            throw new InvalidOperationException(PreviewRequiredMessage);
        if (draft.Warnings.Count > 0 && !incomplete)
        {
            var first = draft.Warnings.MinBy(w => w.StartFrame)!;
            throw new InvalidOperationException(
                $"Quelllücke bei {TimeFormat.SecondsSpan(first.StartFrame, first.EndFrame, report.Fps)} im Original. Gib die geprüfte Fassung ausdrücklich als unvollständig frei.");
        }
        if (draft.Warnings.Count == 0 && incomplete)
            throw new InvalidOperationException("Die Schnittfassung hat keine Quelllücken. Gib sie als vollständig frei.");
        project.ExportApproval = new ExportApproval
        {
            Digest = draft.Digest,
            Mode = ApprovalMode.For(incomplete),
        };
    }

    public const string PreviewRequiredMessage = "Prüfe zuerst die Vorschau der aktuellen Schnittfassung.";

    /// <summary>
    /// Records that the preview of the current draft was checked (playback of its EDL started).
    /// Approval needs it; every draft change clears it again. The mark is not part of the digest.
    /// </summary>
    public static void MarkPreviewChecked(ProjectDocument project)
    {
        var draft = RequireDraft(project);
        ConcertDraftValidator.Validate(project, draft);
        draft.Preview = draft.Digest;
    }

    /// <summary>True when the preview of the current draft was checked.</summary>
    public static bool IsPreviewChecked(ProjectDocument project) =>
        project.Draft is { } draft && draft.Preview is not null && draft.Preview == draft.Digest;

    /// <summary>
    /// Lists the source gaps of the draft in original time, e.g. "Ton: 4,00–6,00 s", for the approval confirmation.
    /// </summary>
    public static List<string> DescribeSourceGaps(ProjectDocument project)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        return draft.Warnings
            .OrderBy(w => w.StartFrame)
            .ThenBy(w => w.Kind, StringComparer.Ordinal)
            .Select(w => $"{(w.Kind == "audio" ? "Ton" : "Bild")}: {TimeFormat.SecondsSpan(w.StartFrame, w.EndFrame, report.Fps)}")
            .ToList();
    }

    /// <summary>
    /// Returns the current export approval when it still belongs to the reviewed draft, otherwise throws.
    /// </summary>
    public static ExportApproval RequireApprovedExport(ProjectDocument project)
    {
        var approval = project.ExportApproval;
        if (approval is null || !IsExportApproved(project))
            throw new InvalidOperationException("Gib zuerst die aktuelle Schnittfassung frei.");
        return approval;
    }

    public static string ComputeDraftDigest(DraftDocument draft)
    {
        var canonical = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["audio"] = draft.Audio,
            ["brightness"] = new SortedDictionary<string, int>(draft.Brightness, StringComparer.Ordinal),
            ["cuts"] = draft.Cuts,
            ["direction"] = draft.Direction,
            ["sections"] = draft.Sections,
            ["sync_digest"] = draft.SyncDigest,
            ["video"] = draft.Video,
            ["warnings"] = draft.Warnings,
        };
        // Only drafts with titles hash them, so drafts and approvals from before ticket 23 keep their digest.
        if (draft.Titles is { Count: > 0 } titles)
            canonical["titles"] = titles;
        // Likewise for the cards of ticket 25.
        if (draft.Intro is not null) canonical["intro"] = draft.Intro;
        if (draft.Outro is not null) canonical["outro"] = draft.Outro;
        if (draft.Transitions is not null) canonical["transitions"] = draft.Transitions;
        if (draft.AudioTracks is { Count: > 0 } tracks) canonical["audio_tracks"] = tracks;
        var raw = JsonSerializer.Serialize(canonical);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Deep copy, so that engines can build a proposal without touching the adopted draft.</summary>
    public static DraftDocument CloneDraft(DraftDocument draft) =>
        JsonSerializer.Deserialize<DraftDocument>(JsonSerializer.Serialize(draft))!;

    public static string ComputeSyncDigest(SyncReport report) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(report)))).ToLowerInvariant();

    private static void ApplyCutInternal(DraftDocument draft, SyncReport report, int first, int last, string kind)
    {
        if (!TrimmableKinds.Contains(kind))
            throw new InvalidOperationException("Wähle Ansage, Applaus oder Pause als Grund für die Kürzung.");
        if (draft.Sections.Any(s => s.Kind == "music" && s.StartFrame < last && first < s.EndFrame))
            throw new InvalidOperationException("Als Musik markierte Abschnitte sind geschützt. Ändere zuerst die Abschnittsmarkierung.");

        var updated = new List<SectionSpan>();
        foreach (var sec in draft.Sections)
        {
            if (sec.EndFrame <= first || last <= sec.StartFrame || sec.Kind != "protected")
            {
                AppendSection(updated, sec.Clone());
                continue;
            }
            var parts = new[]
            {
                (sec.StartFrame, Math.Min(first, sec.EndFrame), "protected"),
                (Math.Max(sec.StartFrame, first), Math.Min(sec.EndFrame, last), kind),
                (Math.Max(sec.StartFrame, last), sec.EndFrame, "protected"),
            };
            foreach (var (l, r, lbl) in parts)
                if (l < r) AppendSection(updated, new SectionSpan { StartFrame = l, EndFrame = r, Kind = lbl });
        }
        draft.Sections = updated;
        draft.Cuts = MergeSpans(draft.Cuts.Append(new FrameSpan { StartFrame = first, EndFrame = last }));
        draft.Video = Inside(draft.Video, KeptIntervals(draft.Cuts, report.StartFrame, report.EndFrame));
    }

    private static void ApplyRestoreInternal(ProjectDocument project, DraftDocument draft, SyncReport report, int first, int last)
    {
        var remaining = new List<FrameSpan>();
        var restored = new List<(int, int)>();
        foreach (var cut in draft.Cuts)
        {
            if (cut.EndFrame <= first || last <= cut.StartFrame)
            {
                remaining.Add(cut.Clone());
                continue;
            }
            if (cut.StartFrame < first)
                remaining.Add(new FrameSpan { StartFrame = cut.StartFrame, EndFrame = first });
            restored.Add((Math.Max(cut.StartFrame, first), Math.Min(cut.EndFrame, last)));
            if (cut.EndFrame > last)
                remaining.Add(new FrameSpan { StartFrame = last, EndFrame = cut.EndFrame });
        }
        if (restored.Count == 0)
            throw new InvalidOperationException("Wähle eine vorhandene Kürzung zum Wiederherstellen.");

        draft.Cuts = remaining;
        var additions = Inside(PlanVideo(project, draft.Direction), restored);
        draft.Video = CompactVideo(draft.Video.Concat(additions));
    }

    private static List<SectionSpan> Relabel(List<SectionSpan> sections, int start, int end, string kind)
    {
        var updated = new List<SectionSpan>();
        foreach (var sec in sections)
        {
            if (sec.EndFrame <= start || end <= sec.StartFrame)
            {
                AppendSection(updated, sec.Clone());
                continue;
            }
            var parts = new[]
            {
                (sec.StartFrame, Math.Min(start, sec.EndFrame), sec.Kind),
                (Math.Max(sec.StartFrame, start), Math.Min(sec.EndFrame, end), kind),
                (Math.Max(sec.StartFrame, end), sec.EndFrame, sec.Kind),
            };
            foreach (var (l, r, lbl) in parts)
                if (l < r) AppendSection(updated, new SectionSpan { StartFrame = l, EndFrame = r, Kind = lbl });
        }
        return updated;
    }

    private static void AppendSection(List<SectionSpan> list, SectionSpan entry)
    {
        if (list.Count > 0 && list[^1].EndFrame == entry.StartFrame && list[^1].Kind == entry.Kind)
            list[^1].EndFrame = entry.EndFrame;
        else
            list.Add(entry);
    }

    /// <summary>Replaces all titles of the draft; every change to them withdraws the approval like a cut does.</summary>
    public static void SetTitles(ProjectDocument project, IEnumerable<TitleSpan> titles)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var list = titles.Select(t => t.Clone()).ToList();
        var previous = draft.Titles;
        draft.Titles = list.Count == 0 ? null : list;
        try
        {
            ValidateTitles(draft, report);
        }
        catch
        {
            draft.Titles = previous; // an invalid title changes nothing
            throw;
        }
        FinalizeDraft(project, draft, report);
    }

    private static void ValidateTitles(DraftDocument draft, SyncReport report)
    {
        if (draft.Titles is null) return;
        if (draft.Titles.Count == 0) { draft.Titles = null; return; }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in draft.Titles)
        {
            if (string.IsNullOrWhiteSpace(t.Id) || !ids.Add(t.Id))
                throw new InvalidOperationException("Jeder Titel braucht eine eigene Kennung.");
            if (string.IsNullOrWhiteSpace(t.Text) || t.Text.Length > 500)
                throw new InvalidOperationException("Ein Titel braucht Text (höchstens 500 Zeichen).");
            if (t.StartFrame < report.StartFrame || t.EndFrame > report.EndFrame || t.EndFrame - t.StartFrame < Math.Max(1, report.Fps / 5))
                throw new InvalidOperationException("Ein Titel muss im Konzert liegen und mindestens 0,2 s lang sein.");
            var s = t.Style;
            if (s.Size is < 8 or > 400 || s.Outline is < 0 or > 60 || s.Shadow is < 0 or > 40
                || s.FadeInMs is < 0 or > 10_000 || s.FadeOutMs is < 0 or > 10_000
                || s.Align is not ("left" or "center" or "right") || string.IsNullOrWhiteSpace(s.Font)
                || !ValidState(new TitleState(s.X, s.Y, s.Scale, s.Opacity, s.Rotation)))
                throw new InvalidOperationException("Der Titelstil enthält ungültige Werte.");
            if (t.Keyframes is { } keys)
            {
                var durationMs = (t.EndFrame - t.StartFrame) * 1000 / report.Fps;
                for (var i = 0; i < keys.Count; i++)
                {
                    var k = keys[i];
                    if (k.OffsetMs < 0 || k.OffsetMs > durationMs || (i > 0 && k.OffsetMs <= keys[i - 1].OffsetMs)
                        || k.Easing is not (TitleKeyframe.Linear or TitleKeyframe.Smooth) || !ValidState(k.State))
                        throw new InvalidOperationException("Ein Keyframe des Titels liegt außerhalb des Titels oder hat ungültige Werte.");
                }
                if (keys.Count == 0) t.Keyframes = null;
            }
        }
    }

    /// <summary>Sets or removes the title card and the closing card; like any edit it withdraws the approval.</summary>
    public static void SetCards(ProjectDocument project, TitleCard? intro, TitleCard? outro)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var (oldIntro, oldOutro) = (draft.Intro, draft.Outro);
        draft.Intro = intro?.Clone();
        draft.Outro = outro?.Clone();
        try
        {
            ValidateCards(draft, report);
        }
        catch
        {
            (draft.Intro, draft.Outro) = (oldIntro, oldOutro);
            throw;
        }
        FinalizeDraft(project, draft, report);
    }

    private static void ValidateCards(DraftDocument draft, SyncReport report)
    {
        var film = draft.Video.Sum(c => c.EndFrame - c.StartFrame) * 1000L / report.Fps;
        long over = 0;
        foreach (var card in new[] { draft.Intro, draft.Outro })
        {
            if (card is null) continue;
            var s = card.Style;
            if (card.Text.Length > 500 || card.DurationMs is < 1000 or > 30_000 || card.FadeMs < 0 || card.FadeMs * 2 > card.DurationMs
                || card.Audio is not (TitleCard.AudioOver or TitleCard.AudioSilence)
                || card.Background is not (TitleCard.BackgroundColor or TitleCard.BackgroundGradient or TitleCard.BackgroundImage or TitleCard.BackgroundStill)
                || s.Size is < 8 or > 400 || s.Outline is < 0 or > 60 || s.Shadow is < 0 or > 40
                || s.FadeInMs is < 0 or > 10_000 || s.FadeOutMs is < 0 or > 10_000
                || s.Align is not ("left" or "center" or "right") || string.IsNullOrWhiteSpace(s.Font)
                || !ValidState(new TitleState(s.X, s.Y, s.Scale, s.Opacity, s.Rotation)))
                throw new InvalidOperationException("Die Titelkarte enthält ungültige Werte (Dauer 1–30 s, Blende höchstens die halbe Dauer).");
            if (card.Background == TitleCard.BackgroundImage && string.IsNullOrWhiteSpace(card.ImagePath))
                throw new InvalidOperationException("Wähle ein Bild für den Hintergrund der Titelkarte.");
            if (card.Background == TitleCard.BackgroundStill && (card.StillFrame is not { } f || f < report.StartFrame || f >= report.EndFrame))
                throw new InvalidOperationException("Das Standbild der Titelkarte muss im Konzert liegen.");
            if (card.KenBurns is { } kb && (!ValidView(kb.From) || !ValidView(kb.To) || kb.Easing is not (TitleKeyframe.Linear or TitleKeyframe.Smooth)))
                throw new InvalidOperationException("Die Ken-Burns-Bewegung enthält ungültige Werte (Zoom 1–4).");
            if (card.Audio == TitleCard.AudioOver) over += card.DurationMs;
        }
        if (over > film)
            throw new InvalidOperationException("Titelkarte und Abspann, die über dem Film liegen, sind zusammen länger als der Film.");
    }

    /// <summary>Replaces the free sound tracks (ticket 32); like any edit it withdraws the approval.</summary>
    public static void SetAudioTracks(ProjectDocument project, IEnumerable<AudioTrack> tracks)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var list = tracks.Select(t => t.Clone()).ToList();
        var previous = draft.AudioTracks;
        draft.AudioTracks = list.Count == 0 ? null : list;
        try
        {
            AudioTrackPlanner.Validate(draft, report);
        }
        catch
        {
            draft.AudioTracks = previous;
            throw;
        }
        FinalizeDraft(project, draft, report);
    }

    /// <summary>Sets the transition rules and exceptions; like any edit it withdraws the approval.</summary>
    public static void SetTransitions(ProjectDocument project, TransitionSettings? settings)
    {
        var report = RequireTimeline(project);
        var draft = RequireDraft(project);
        var previous = draft.Transitions;
        draft.Transitions = settings?.Clone();
        try
        {
            ValidateTransitions(draft);
        }
        catch
        {
            draft.Transitions = previous;
            throw;
        }
        FinalizeDraft(project, draft, report);
    }

    /// <summary>Checks the values and drops exceptions at cut points that no longer exist.</summary>
    private static void ValidateTransitions(DraftDocument draft)
    {
        if (draft.Transitions is not { } t) return;
        foreach (var spec in t.Overrides.Select(o => o.Spec).Append(t.CameraRule).Append(t.CutRule))
        {
            if (spec is null) continue;
            if (!TransitionSpec.Kinds.Contains(spec.Kind) || !TransitionSpec.Directions.Contains(spec.Direction)
                || spec.DurationMs is < TransitionPlanner.MinDurationMs or > TransitionPlanner.MaxDurationMs)
                throw new InvalidOperationException("Ein Übergang enthält ungültige Werte (Dauer 0,1–5 s).");
        }
        var frames = TransitionPlanner.Boundaries(draft).Select(b => b.Frame).ToHashSet();
        t.Overrides = t.Overrides.Where(o => frames.Contains(o.Frame)).GroupBy(o => o.Frame).Select(g => g.Last()).OrderBy(o => o.Frame).ToList();
        if (t.CameraRule?.IsNone == true) t.CameraRule = null;
        if (t.CutRule?.IsNone == true) t.CutRule = null;
        if (t.CameraRule is null && t.CutRule is null && t.Overrides.Count == 0) draft.Transitions = null;
    }

    private static bool ValidView(KenBurnsView v) => v.Zoom is >= 1 and <= 4 && v.X is >= 0 and <= 1 && v.Y is >= 0 and <= 1;

    private static bool ValidState(TitleState s) =>
        s.X is >= -0.5 and <= 1.5 && s.Y is >= -0.5 and <= 1.5 && s.Scale is >= 0.05 and <= 10
        && s.Opacity is >= 0 and <= 1 && s.Rotation is >= -720 and <= 720;

    internal static void FinalizeDraft(ProjectDocument project, DraftDocument draft, SyncReport report)
    {
        Seal(project, draft, report);
        project.ExportApproval = null;
    }

    /// <summary>Checks the timeline and rebuilds audio, warnings and digest. Changes nothing outside the draft.</summary>
    private static void Seal(ProjectDocument project, DraftDocument draft, SyncReport report)
    {
        ValidateTimeline(draft, report);
        ValidateTitles(draft, report);
        ValidateCards(draft, report);
        ValidateTransitions(draft);
        AudioTrackPlanner.Validate(draft, report);
        draft.Brightness = NormalizeBrightness(draft.Brightness, project);
        var keep = KeptIntervals(draft.Cuts, report.StartFrame, report.EndFrame);
        draft.Audio = Inside(BuildMasterAudio(report), keep);
        draft.Warnings = BuildWarnings(draft);
        draft.Preview = null;
        draft.Digest = ComputeDraftDigest(draft);
    }

    /// <summary>
    /// Builds the draft for a new synchronization <paramref name="report"/> from <paramref name="previous"/>:
    /// sections, cuts, direction and brightness stay where they are valid on the new timeline, sections and cuts are
    /// clipped to it, and cuts stay only over trimmable sections. The picture is planned again with the kept direction.
    /// Neither the project nor <paramref name="previous"/> is changed. Returns what had to be discarded.
    /// </summary>
    /// <summary>
    /// Keeps the camera chosen for every moment (by hand, Smart-Schnitt or KI-Regie) where that camera still has
    /// safely synchronized picture on the new timeline; clip boundaries and splits stay. Only where it does not,
    /// and where there was no picture before, the newly <paramref name="planned"/> picture is used.
    /// </summary>
    private static List<MediaSpan> CarryVideo(
        ProjectDocument project, SyncReport report, IReadOnlyList<MediaSpan>? previous, List<MediaSpan> planned, List<string> discarded)
    {
        if (previous is not { Count: > 0 }) return planned;
        var (start, end) = (report.StartFrame, report.EndFrame);
        var result = new List<MediaSpan>();
        var pos = start;
        void Fill(int a, int b)
        {
            if (a < b) result.AddRange(Inside(planned, [(a, b)]));
        }
        foreach (var clip in previous.OrderBy(c => c.StartFrame))
        {
            var first = Math.Max(Math.Max(clip.StartFrame, start), pos);
            var last = Math.Min(clip.EndFrame, end);
            if (first >= last) continue;
            Fill(pos, first);
            pos = first;
            var sources = clip.Recording is not null && report.Recordings.TryGetValue(clip.Recording, out var list)
                ? list.Where(x => SyncStatus.IsSafe(x.Status) && x.Video is not null).ToList()
                : [];
            var lost = 0;
            while (pos < last)
            {
                // The source the clip used, if it still covers this moment; else another file of the same camera.
                var source = sources.Where(x => x.Video!.StartFrame <= pos && pos < x.Video.EndFrame)
                    .OrderByDescending(x => x.SourceIndex == clip.SourceIndex)
                    .FirstOrDefault();
                if (source is null)
                {
                    var next = sources.Select(x => x.Video!.StartFrame).Where(f => f > pos && f < last).DefaultIfEmpty(last).Min();
                    if (clip.Recording is not null) lost += next - pos;
                    Fill(pos, next);
                    pos = next;
                    continue;
                }
                var stop = Math.Min(last, source.Video!.EndFrame);
                result.Add(new MediaSpan
                {
                    StartFrame = pos, EndFrame = stop, Recording = clip.Recording,
                    SourceIndex = source.SourceIndex, StreamIndex = source.Video.StreamIndex,
                });
                pos = stop;
            }
            if (lost > 0)
            {
                var name = project.Recordings.FirstOrDefault(r => r.Id == clip.Recording)?.Name ?? clip.Recording;
                discarded.Add($"Kamera „{name}“ {TimeFormat.SecondsSpan(first, last, report.Fps)} hat in der neuen Synchronisation "
                    + $"{TimeFormat.Seconds(lost, report.Fps)} s kein sicheres Bild mehr; dort wurde neu geplant.");
            }
        }
        Fill(pos, end);
        return result;
    }

    internal static (DraftDocument Draft, List<string> Discarded) CarryOver(ProjectDocument project, SyncReport report, DraftDocument? previous)
    {
        var (start, end) = (report.StartFrame, report.EndFrame);
        var discarded = new List<string>();
        var known = project.Recordings.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

        var sections = new List<SectionSpan>();
        var pos = start;
        foreach (var section in previous?.Sections.OrderBy(x => x.StartFrame) ?? Enumerable.Empty<SectionSpan>())
        {
            var first = Math.Max(Math.Max(section.StartFrame, start), pos);
            var last = Math.Min(section.EndFrame, end);
            if (section.Kind != "protected" && SectionKinds.Contains(section.Kind))
                foreach (var (a, b) in Outside(section.StartFrame, section.EndFrame, first, last))
                    discarded.Add($"Abschnitt „{SectionKindName(section.Kind)}“ {TimeFormat.SecondsSpan(a, b, report.Fps)} liegt außerhalb der neuen Zeitachse.");
            if (first >= last)
                continue;
            if (first > pos)
                AppendSection(sections, new SectionSpan { StartFrame = pos, EndFrame = first, Kind = "protected" });
            AppendSection(sections, new SectionSpan
            {
                StartFrame = first, EndFrame = last, Kind = SectionKinds.Contains(section.Kind) ? section.Kind : "protected",
            });
            pos = last;
        }
        if (pos < end)
            AppendSection(sections, new SectionSpan { StartFrame = pos, EndFrame = end, Kind = "protected" });

        var trimmable = sections.Where(x => TrimmableKinds.Contains(x.Kind)).ToList();
        var pieces = new List<FrameSpan>();
        foreach (var cut in previous?.Cuts ?? [])
        {
            var kept = trimmable
                .Select(x => (First: Math.Max(cut.StartFrame, x.StartFrame), Last: Math.Min(cut.EndFrame, x.EndFrame)))
                .Where(x => x.First < x.Last)
                .ToList();
            var lost = kept.Aggregate(cut.EndFrame - cut.StartFrame, (rest, x) => rest - (x.Last - x.First));
            if (lost > 0)
                discarded.Add($"Kürzung {TimeFormat.SecondsSpan(cut.StartFrame, cut.EndFrame, report.Fps)} liegt nicht mehr vollständig über Ansage, Applaus oder Pause der neuen Zeitachse.");
            pieces.AddRange(kept.Select(x => new FrameSpan { StartFrame = x.First, EndFrame = x.Last }));
        }
        var cuts = MergeSpans(pieces);
        if (cuts.Count > 0 && KeptIntervals(cuts, start, end).Count == 0)
        {
            discarded.Add("Alle Kürzungen wurden verworfen, sonst bliebe vom Konzert nichts übrig.");
            cuts = [];
        }

        var brightness = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (recording, level) in previous?.Brightness ?? [])
        {
            if (level == 0) continue;
            if (known.Contains(recording) && level is >= BrightnessMin and <= BrightnessMax)
                brightness[recording] = level;
            else
                discarded.Add($"Helligkeit {level} % für „{project.Recordings.FirstOrDefault(r => r.Id == recording)?.Name ?? recording}“ ist ungültig.");
        }

        var direction = previous?.Direction is { } old
            ? new DirectionSpec
            {
                Prompt = old.Prompt, Restricted = old.Restricted, ShotFrames = old.ShotFrames,
                Preferred = old.Preferred.Where(known.Contains).ToList(),
            }
            : new DirectionSpec { ShotFrames = 8 * report.Fps, Preferred = report.Master is { } master ? [master] : [] };

        var draft = new DraftDocument
        {
            SyncDigest = ComputeSyncDigest(report),
            Direction = direction,
            Sections = sections,
            Cuts = cuts,
            Brightness = brightness,
            Video = Inside(CarryVideo(project, report, previous?.Video, PlanVideo(project, report, direction), discarded), KeptIntervals(cuts, start, end)),
        };
        var minTitle = Math.Max(1, report.Fps / 5);
        var titles = new List<TitleSpan>();
        foreach (var title in previous?.Titles ?? [])
        {
            var kept = title.Clone();
            kept.StartFrame = Math.Max(title.StartFrame, start);
            kept.EndFrame = Math.Min(title.EndFrame, end);
            if (kept.EndFrame - kept.StartFrame >= minTitle)
                titles.Add(kept);
            else
                discarded.Add($"Titel „{title.Text.Split('\n')[0]}“ liegt nicht mehr im Konzert.");
        }
        draft.Titles = titles.Count > 0 ? titles : null;
        // Cards belong to the start and end of the film, not to a moment of the concert; a still outside the concert falls back to colour.
        foreach (var (card, set) in new (TitleCard?, Action<TitleCard?>)[] { (previous?.Intro, c => draft.Intro = c), (previous?.Outro, c => draft.Outro = c) })
        {
            if (card is null) continue;
            var kept = card.Clone();
            if (kept.Background == TitleCard.BackgroundStill && (kept.StillFrame is not { } f || f < start || f >= end))
            {
                kept.Background = TitleCard.BackgroundGradient;
                kept.StillFrame = null;
                discarded.Add("Das Standbild der Titelkarte liegt nicht mehr im Konzert; die Karte hat jetzt einen Farbverlauf.");
            }
            set(kept);
        }
        draft.Transitions = previous?.Transitions?.Clone();
        var tracks = new List<AudioTrack>();
        foreach (var track in previous?.AudioTracks ?? [])
        {
            if (track.StartFrame >= end)
            {
                discarded.Add($"Tonspur „{track.Name}“ beginnt nach dem Konzert und wurde entfernt.");
                continue;
            }
            var kept = track.Clone();
            kept.StartFrame = Math.Max(track.StartFrame, start);
            tracks.Add(kept);
        }
        draft.AudioTracks = tracks.Count > 0 ? tracks : null;
        try { ValidateCards(draft, report); }
        catch
        {
            draft.Intro = draft.Outro = null;
            discarded.Add("Titelkarte und Abspann passen nicht mehr in den kürzeren Film und wurden entfernt.");
        }
        Seal(project, draft, report);
        if (previous is not null && previous.Digest == draft.Digest)
            draft.Preview = previous.Preview;
        return (draft, discarded);
    }

    private static IEnumerable<(int Start, int End)> Outside(int start, int end, int keptStart, int keptEnd)
    {
        if (keptStart >= keptEnd)
        {
            yield return (start, end);
            yield break;
        }
        if (start < keptStart) yield return (start, keptStart);
        if (keptEnd < end) yield return (keptEnd, end);
    }

    public static string SectionKindName(string kind) => kind switch
    {
        "music" => "Musik",
        "announcement" => "Ansage",
        "applause" => "Applaus",
        "break" => "Pause",
        _ => "Geschützt",
    };

    /// <summary>
    /// True when the stored approval belongs to the current draft and fits its gaps, so export is allowed.
    /// </summary>
    public static bool IsExportApproved(ProjectDocument project) =>
        project.ExportApproval is { } approval
        && project.Draft is { } draft
        && approval.Digest == draft.Digest
        && draft.Digest == ComputeDraftDigest(draft)
        && approval.Mode == ApprovalMode.For(draft.Warnings.Count > 0);

    private static List<WarningSpan> BuildWarnings(DraftDocument draft)
    {
        var warnings = new List<WarningSpan>();
        foreach (var clip in draft.Video)
            if (clip.Recording is null)
                warnings.Add(new WarningSpan { Kind = "video", StartFrame = clip.StartFrame, EndFrame = clip.EndFrame });
        foreach (var clip in draft.Audio)
            if (clip.Recording is null)
                warnings.Add(new WarningSpan { Kind = "audio", StartFrame = clip.StartFrame, EndFrame = clip.EndFrame });
        return warnings;
    }

    private static SyncReport RequireTimeline(ProjectDocument project) => ConcertDraftValidator.RequireTimeline(project);

    private static DraftDocument RequireDraft(ProjectDocument project) =>
        project.Draft ?? throw new InvalidOperationException("Das Projekt hat noch keinen Schnittentwurf.");

    private static void CheckSpan(int first, int last, SyncReport report) => ConcertDraftValidator.CheckSpan(first, last, report);
}
