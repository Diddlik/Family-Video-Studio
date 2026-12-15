namespace FamilyVideoStudio.Core;

public sealed record SmartCutResult(
    string PresetId,
    string PresetName,
    int ShotCount,
    int KeptFrames,
    int TotalFrames,
    int AvoidedLowQualityShots,
    string Summary);

public static class SmartCutEngine
{

    public static SmartCutResult Apply(
        ProjectDocument project,
        EditPreset preset,
        MediaSignalAnalysis analysis,
        double? targetDurationSeconds = null)
    {
        var report = project.Synchronization
            ?? throw new InvalidOperationException("Das Projekt ist noch nicht synchronisiert.");
        // Work on a copy: the proposal is only adopted after it passed the validator.
        var draft = ConcertDraftEngine.CloneDraft(project.Draft
            ?? throw new InvalidOperationException("Das Projekt hat noch keinen Schnittentwurf."));

        var totalFrames = report.EndFrame - report.StartFrame;
        if (totalFrames <= 0)
            throw new InvalidOperationException("Die Synchronisation hat keine gültige Dauer.");

        var tracks = CollectSafeVideoTracks(report);
        int avoidedLowQuality = 0;
        // Shots and removed parts begin and end on scene boundaries (sound or picture changes, file boundaries).
        var scenes = SceneTrackEngine.ScenesFor(project, analysis);
        var sceneStarts = scenes.Select(sc => sc.StartFrame).Where(f => f > report.StartFrame && f < report.EndFrame).Distinct().Order().ToList();
        // A moving camera or a turning person: end the shot where the face moves to another camera.
        var recordingIds = project.Recordings.Select(r => r.Id).ToList();
        int FollowFace(int start, int end) =>
            FaceWeighting.FirstFaceSwitch(analysis, recordingIds, start, end, minFrames: 2 * report.Fps, stepFrames: report.Fps) ?? end;

        if (preset.Strategy == CutStrategy.KeepFullTimeline)
        {
            var kept = ConcertDraftEngine.KeptIntervals(draft.Cuts, report.StartFrame, report.EndFrame);
            var plannedVideo = new List<MediaSpan>();
            string? lastRecording = null;

            foreach (var (spanStart, spanEnd) in SplitAt(kept, sceneStarts))
            {
                var pos = spanStart;
                while (pos < spanEnd)
                {
                    var cutEnd = FollowFace(pos, ChooseMusicalCutPoint(pos, spanEnd, preset, analysis));
                    var (chosen, avoided) = ChooseBestCamera(pos, cutEnd, tracks, analysis, preset, lastRecording);
                    avoidedLowQuality += avoided;

                    if (chosen is null)
                    {
                        var nextTrackStart = tracks
                            .Where(t => t.Start > pos)
                            .Select(t => (int?)t.Start)
                            .Min() ?? spanEnd;
                        var gapEnd = Math.Min(spanEnd, nextTrackStart);
                        plannedVideo.Add(new MediaSpan { StartFrame = pos, EndFrame = gapEnd });
                        pos = gapEnd;
                        lastRecording = null;
                    }
                    else
                    {
                        var clipEnd = Math.Min(cutEnd, chosen.Value.End);
                        plannedVideo.Add(new MediaSpan
                        {
                            StartFrame = pos,
                            EndFrame = clipEnd,
                            Recording = chosen.Value.Recording,
                            SourceIndex = chosen.Value.SourceIndex,
                            StreamIndex = chosen.Value.StreamIndex,
                        });
                        lastRecording = chosen.Value.Recording;
                        pos = clipEnd;
                    }
                }
            }

            draft.Video = ConcertDraftEngine.CompactVideo(plannedVideo);
            FinalizeSmartDraft(project, draft, report);

            var keptFrames = draft.Video.Sum(v => v.EndFrame - v.StartFrame);
            var summary = avoidedLowQuality > 0
                ? $"{preset.Name}: {draft.Video.Count} Einstellungen an Audio-Phrasen · {avoidedLowQuality} schwache Stellen vermieden."
                : $"{preset.Name}: {draft.Video.Count} Einstellungen musikalisch ausgerichtet.";
            return new SmartCutResult(preset.Id, preset.Name, draft.Video.Count, keptFrames, totalFrames, avoidedLowQuality, summary);
        }
        else
        {
            // Strategy: CondenseHighlights (e.g. 2h vacation -> 15 min chronologically!)
            var targetSec = targetDurationSeconds ?? (totalFrames / (double)report.Fps * preset.DefaultKeepRatio);
            var targetFrames = Math.Clamp((int)Math.Round(targetSec * report.Fps), report.Fps, totalFrames);

            // Build candidate segments across the full timeline.
            var candidates = new List<HighlightCandidate>();
            string? prevRec = null;
            // A piece of music is kept or removed only as a whole: never cut into music (ticket 11).
            var musicUnits = SceneTrackEngine.MusicUnits(scenes, report.Fps);
            foreach (var (sceneStart, sceneEnd) in SplitAt([(report.StartFrame, report.EndFrame)], sceneStarts))
            {
                var pos = sceneStart;
                while (pos < sceneEnd)
                {
                    var segEnd = FollowFace(pos, ChooseMusicalCutPoint(pos, sceneEnd, preset, analysis));
                    var (chosen, avoided) = ChooseBestCamera(pos, segEnd, tracks, analysis, preset, prevRec);
                    avoidedLowQuality += avoided;

                    var actualEnd = chosen.HasValue ? Math.Min(segEnd, chosen.Value.End) : segEnd;
                    var visualScore = chosen.HasValue
                        ? AverageVideoScore(analysis, chosen.Value.Recording, pos, actualEnd, preset)
                        : 0.0;
                    var (avgEnergy, avgOnset, avgSpeech) = AverageAudioMetrics(analysis, pos, actualEnd);
                    var isProtectedMusic = draft.Sections.Any(s =>
                        s.Kind == "music" && s.StartFrame < actualEnd && pos < s.EndFrame);

                    var score = isProtectedMusic
                        ? 10.0 // Protected music is always retained.
                        : (0.55 * visualScore
                           + preset.AudioDynamicWeight * (0.65 * avgEnergy + 0.35 * avgOnset)
                           + preset.SpeechWeight * avgSpeech);

                    var unit = musicUnits.FindIndex(u => u.Start <= pos && pos < u.End);
                    candidates.Add(new HighlightCandidate(
                        pos, actualEnd, chosen, score, isProtectedMusic, unit >= 0 ? $"music-{unit}" : $"piece-{candidates.Count}"));
                    prevRec = chosen?.Recording;
                    pos = actualEnd;
                }
            }
            var groups = candidates.GroupBy(c => c.Group).Select(g => new HighlightGroup(g.ToList())).ToList();

            // Temporally stratified selection: size chapters to target segment budget so highlights span 0%..100%!
            var selected = new HashSet<HighlightGroup>();
            var accumulated = 0;

            // 1. Always keep protected music first.
            foreach (var c in groups.Where(c => c.MustKeep))
            {
                if (selected.Add(c))
                    accumulated += c.Frames;
            }

            // 2. Partition remaining timeline into evenly distributed chapters matching remaining budget.
            var remainingBudget = Math.Max(0, targetFrames - accumulated);
            var avgSegFrames = groups.Count > 0 ? groups.Average(c => c.Frames) : report.Fps * 5.0;
            var desiredBuckets = Math.Clamp((int)Math.Ceiling(remainingBudget / Math.Max(1.0, avgSegFrames)), 1, 20);
            var bucketCount = Math.Min(desiredBuckets, Math.Max(1, groups.Count));
            var bucketWidth = Math.Max(1.0, totalFrames / (double)bucketCount);
            var buckets = Enumerable.Range(0, bucketCount)
                .Select(_ => new List<HighlightGroup>())
                .ToArray();

            foreach (var c in groups)
            {
                if (selected.Contains(c)) continue;
                var mid = (c.StartFrame + c.EndFrame) / 2.0;
                var idx = Math.Clamp((int)((mid - report.StartFrame) / bucketWidth), 0, bucketCount - 1);
                buckets[idx].Add(c);
            }
            foreach (var bucket in buckets)
                bucket.Sort((a, b) => b.Score.CompareTo(a.Score));

            // 3. Round-robin pick best highlight from each chapter (start -> end) until targetFrames is reached.
            var round = 0;
            bool addedAny;
            do
            {
                addedAny = false;
                for (var b = 0; b < bucketCount && accumulated < targetFrames; b++)
                {
                    if (round >= buckets[b].Count) continue;
                    var candidate = buckets[b][round];
                    if (selected.Contains(candidate)) continue;
                    selected.Add(candidate);
                    accumulated += candidate.Frames;
                    addedAny = true;
                }
                round++;
            } while (accumulated < targetFrames && addedAny);

            // Guarantee at least 1 segment.
            if (selected.Count == 0 && groups.Count > 0)
                selected.Add(groups.OrderByDescending(c => c.Score).First());

            var orderedSelected = selected.SelectMany(g => g.Pieces).OrderBy(c => c.StartFrame).ToList();

            // Everything NOT selected becomes a cut (relabeling only 'protected' sub-intervals to 'break').
            var cuts = new List<FrameSpan>();
            var cursor = report.StartFrame;
            foreach (var seg in orderedSelected)
            {
                if (seg.StartFrame > cursor)
                    cuts.Add(new FrameSpan { StartFrame = cursor, EndFrame = seg.StartFrame });
                cursor = seg.EndFrame;
            }
            if (cursor < report.EndFrame)
                cuts.Add(new FrameSpan { StartFrame = cursor, EndFrame = report.EndFrame });

            // Relabel cut ranges from 'protected' -> 'break' while leaving explicit 'music' untouched.
            var updatedSections = draft.Sections.Select(s => s.Clone()).ToList();
            foreach (var cut in cuts)
                updatedSections = RelabelProtected(updatedSections, cut.StartFrame, cut.EndFrame, "break");

            draft.Sections = updatedSections;
            draft.Cuts = ConcertDraftEngine.MergeSpans(cuts);
            draft.Video = ConcertDraftEngine.CompactVideo(orderedSelected.Select(seg => seg.Choice is { } ch
                ? new MediaSpan
                {
                    StartFrame = seg.StartFrame,
                    EndFrame = seg.EndFrame,
                    Recording = ch.Recording,
                    SourceIndex = ch.SourceIndex,
                    StreamIndex = ch.StreamIndex,
                }
                : new MediaSpan { StartFrame = seg.StartFrame, EndFrame = seg.EndFrame }));

            FinalizeSmartDraft(project, draft, report);

            var keptFrames = draft.Video.Sum(v => v.EndFrame - v.StartFrame);
            var keptText = FormatMinSec(keptFrames / (double)report.Fps);
            var totalText = FormatMinSec(totalFrames / (double)report.Fps);
            var summary = $"{preset.Name}: {keptText} aus {totalText} gewählt ({orderedSelected.Count} Highlight-Clips).";
            return new SmartCutResult(preset.Id, preset.Name, draft.Video.Count, keptFrames, totalFrames, avoidedLowQuality, summary);
        }
    }

    private static int ChooseMusicalCutPoint(int startFrame, int maxEndFrame, EditPreset preset, MediaSignalAnalysis analysis)
    {
        var fps = analysis.Fps;
        var minFrames = Math.Max(fps, (int)Math.Round(preset.MinShotSeconds * fps));
        var maxFrames = Math.Max(minFrames + 1, (int)Math.Round(preset.MaxShotSeconds * fps));

        if (maxEndFrame - startFrame <= minFrames)
            return maxEndFrame;

        // Adapt target shot duration to local audio energy: quiet -> longer, energetic -> shorter!
        var lookAheadEnd = Math.Min(maxEndFrame, startFrame + maxFrames);
        var (avgEnergy, _, _) = AverageAudioMetrics(analysis, startFrame, lookAheadEnd);
        var tempoFactor = 1.0 - preset.AudioDynamicWeight * avgEnergy; // 1.0 (quiet) .. (1 - w) (loud)
        var targetFrames = minFrames + (int)Math.Round((maxFrames - minFrames) * Math.Clamp(tempoFactor, 0.0, 1.0));
        var idealCut = Math.Min(maxEndFrame, startFrame + targetFrames);

        // If remaining tail after idealCut would be tiny (< minFrames), just extend to maxEndFrame cleanly!
        if (maxEndFrame - idealCut < minFrames && maxEndFrame - startFrame <= maxFrames + minFrames / 2)
            return maxEndFrame;

        // Search around idealCut for the strongest musical onset / phrase boundary.
        var searchStart = Math.Max(startFrame + minFrames, idealCut - (int)(1.5 * fps));
        var searchEnd = Math.Min(maxEndFrame, Math.Min(startFrame + maxFrames, idealCut + (int)(1.5 * fps)));
        if (searchEnd <= searchStart)
            return idealCut;

        var bestFrame = idealCut;
        var bestScore = -1.0;
        foreach (var bin in analysis.AudioBins)
        {
            if (bin.StartFrame < searchStart || bin.StartFrame > searchEnd) continue;
            var distPenalty = Math.Abs(bin.StartFrame - idealCut) / (double)(2 * fps);
            var candidateScore = bin.Onset - 0.25 * distPenalty;
            if (candidateScore > bestScore)
            {
                bestScore = candidateScore;
                bestFrame = bin.StartFrame;
            }
        }
        return bestScore > 0.15 ? bestFrame : idealCut;
    }

    private static (SafeVideoTrack? Choice, int AvoidedLowQuality) ChooseBestCamera(
        int startFrame, int endFrame,
        List<SafeVideoTrack> tracks,
        MediaSignalAnalysis analysis,
        EditPreset preset,
        string? lastRecording)
    {
        var covering = tracks.Where(t => t.Start <= startFrame && startFrame + 1 <= t.End).ToList();
        if (covering.Count == 0) return (null, 0);
        var faceWeight = FaceWeighting.Weight(AiSceneCatalogBuilder.ClassifyAudioType(analysis, startFrame, endFrame));

        SafeVideoTrack? best = null;
        var bestScore = double.NegativeInfinity;
        var lowQualityCount = 0;

        foreach (var track in covering)
        {
            var checkEnd = Math.Min(endFrame, track.End);
            var visual = AverageVideoScore(analysis, track.Recording, startFrame, checkEnd, preset);
            if (visual < 0.35) lowQualityCount++;

            var coverageRatio = (checkEnd - startFrame) / (double)Math.Max(1, endFrame - startFrame);
            // Apply variety bonus only when the alternative camera actually has acceptable visual quality!
            var variety = (lastRecording is not null && track.Recording != lastRecording && visual >= 0.45)
                ? preset.VarietyBonus
                : 0.0;
            var face = FaceWeighting.Average(analysis, track.Recording, startFrame, checkEnd);
            var score = visual + variety + 0.10 * coverageRatio + faceWeight * face;

            if (score > bestScore)
            {
                bestScore = score;
                best = track;
            }
        }

        var avoided = (best.HasValue && AverageVideoScore(analysis, best.Value.Recording, startFrame, Math.Min(endFrame, best.Value.End), preset) >= 0.35)
            ? lowQualityCount
            : 0;
        return (best, avoided);
    }

    private static double AverageVideoScore(
        MediaSignalAnalysis analysis, string recordingId, int startFrame, int endFrame, EditPreset preset)
    {
        if (!analysis.VideoByRecording.TryGetValue(recordingId, out var samples) || samples.Count == 0)
            return 0.65; // Neutral default if no visual samples available (e.g. synthetic unit tests).

        double sum = 0;
        var count = 0;
        var wTotal = Math.Max(0.01, preset.SharpnessWeight + preset.StabilityWeight + 0.20);

        foreach (var s in samples)
        {
            if (s.Frame < startFrame || s.Frame >= endFrame) continue;
            var weighted = (preset.SharpnessWeight * s.Sharpness
                            + preset.StabilityWeight * s.Stability
                            + 0.20 * s.Exposure) / wTotal;
            sum += weighted;
            count++;
        }
        if (count > 0) return sum / count;

        // Fallback to nearest sample if shot is shorter than sampling interval.
        var mid = (startFrame + endFrame) / 2;
        var nearest = samples.OrderBy(s => Math.Abs(s.Frame - mid)).First();
        return (preset.SharpnessWeight * nearest.Sharpness
                + preset.StabilityWeight * nearest.Stability
                + 0.20 * nearest.Exposure) / wTotal;
    }

    private static (double Energy, double Onset, double Speech) AverageAudioMetrics(
        MediaSignalAnalysis analysis, int startFrame, int endFrame)
    {
        double e = 0, o = 0, sp = 0;
        var count = 0;
        foreach (var bin in analysis.AudioBins)
        {
            if (bin.EndFrame <= startFrame || bin.StartFrame >= endFrame) continue;
            e += bin.Energy;
            o += bin.Onset;
            sp += bin.SpeechActivity;
            count++;
        }
        return count > 0 ? (e / count, o / count, sp / count) : (0.5, 0.0, 0.2);
    }

    private static List<SafeVideoTrack> CollectSafeVideoTracks(SyncReport report)
    {
        var tracks = new List<SafeVideoTrack>();
        foreach (var (recId, sources) in report.Recordings)
        {
            foreach (var src in sources)
            {
                if (SyncStatus.IsSafe(src.Status) && src.Video is not null)
                {
                    tracks.Add(new SafeVideoTrack(recId, src.SourceIndex, src.Video.StreamIndex,
                        src.Video.StartFrame, src.Video.EndFrame));
                }
            }
        }
        return tracks;
    }

    private static List<SectionSpan> RelabelProtected(List<SectionSpan> sections, int first, int last, string kind)
    {
        var result = new List<SectionSpan>();
        foreach (var sec in sections)
        {
            if (sec.EndFrame <= first || last <= sec.StartFrame || sec.Kind != "protected")
            {
                AppendMergedSection(result, sec.Clone());
                continue;
            }
            var parts = new[]
            {
                (sec.StartFrame, Math.Min(first, sec.EndFrame), "protected"),
                (Math.Max(sec.StartFrame, first), Math.Min(sec.EndFrame, last), kind),
                (Math.Max(sec.StartFrame, last), sec.EndFrame, "protected"),
            };
            foreach (var (l, r, lbl) in parts)
                if (l < r) AppendMergedSection(result, new SectionSpan { StartFrame = l, EndFrame = r, Kind = lbl });
        }
        return result;
    }

    private static void AppendMergedSection(List<SectionSpan> list, SectionSpan entry)
    {
        if (list.Count > 0 && list[^1].EndFrame == entry.StartFrame && list[^1].Kind == entry.Kind)
            list[^1].EndFrame = entry.EndFrame;
        else
            list.Add(entry);
    }

    private static void FinalizeSmartDraft(ProjectDocument project, DraftDocument draft, SyncReport report)
    {
        var keep = ConcertDraftEngine.KeptIntervals(draft.Cuts, report.StartFrame, report.EndFrame);
        draft.Audio = ConcertDraftEngine.Inside(ConcertDraftEngine.BuildMasterAudio(report), keep);
        draft.Warnings = [
            .. draft.Video.Where(v => v.Recording is null).Select(v => new WarningSpan { Kind = "video", StartFrame = v.StartFrame, EndFrame = v.EndFrame }),
            .. draft.Audio.Where(a => a.Recording is null).Select(a => new WarningSpan { Kind = "audio", StartFrame = a.StartFrame, EndFrame = a.EndFrame }),
        ];
        draft.Preview = null;
        draft.Digest = ConcertDraftEngine.ComputeDraftDigest(draft);
        ConcertDraftValidator.Validate(project, draft);
        project.Draft = draft;
        project.ExportApproval = null;
    }

    private static string FormatMinSec(double seconds)
    {
        var total = Math.Max(0, (int)Math.Round(seconds));
        return total >= 60 ? $"{total / 60}:{total % 60:00} min" : $"{total} s";
    }

    private readonly record struct SafeVideoTrack(string Recording, int SourceIndex, int StreamIndex, int Start, int End);

    private sealed record HighlightCandidate(
        int StartFrame,
        int EndFrame,
        SafeVideoTrack? Choice,
        double Score,
        bool MustKeep,
        string Group);

    /// <summary>What is kept or removed together: one candidate, or all candidates of one piece of music.</summary>
    private sealed class HighlightGroup(List<HighlightCandidate> pieces)
    {
        public List<HighlightCandidate> Pieces { get; } = pieces;
        public int StartFrame => Pieces[0].StartFrame;
        public int EndFrame => Pieces[^1].EndFrame;
        public int Frames => Pieces.Sum(p => p.EndFrame - p.StartFrame);
        public bool MustKeep => Pieces.Any(p => p.MustKeep);
        public double Score => Pieces.Sum(p => p.Score * (p.EndFrame - p.StartFrame)) / Math.Max(1, Frames);
    }

    /// <summary>Splits spans at the given frames.</summary>
    internal static List<(int Start, int End)> SplitAt(IEnumerable<(int Start, int End)> spans, IReadOnlyList<int> frames)
    {
        var result = new List<(int, int)>();
        foreach (var (start, end) in spans)
        {
            var cur = start;
            foreach (var f in frames)
            {
                if (f <= cur || f >= end) continue;
                result.Add((cur, f));
                cur = f;
            }
            if (cur < end) result.Add((cur, end));
        }
        return result;
    }
}
