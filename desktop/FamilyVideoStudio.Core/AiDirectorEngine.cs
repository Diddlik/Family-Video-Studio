using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FamilyVideoStudio.Core;

public sealed record AiDirectorResult(
    string Model,
    int ShotCount,
    int KeptFrames,
    int TotalFrames,
    IReadOnlyDictionary<int, string> ReasonsByStartFrame,
    string Summary);

public static class AiDirectorEngine
{

    private sealed record CandidateSegment(
        int Id,
        int StartFrame,
        int EndFrame,
        string AudioType,
        string Activity,
        string? VisionBestCamera,
        double Highlight,
        bool ProtectedMusic,
        List<CameraOption> AvailableCameras,
        string Category = "",
        bool? HasPeople = null,
        string QualityNote = "");

    private sealed record CameraOption(
        string RecordingId,
        string TrackLabel,
        string Name,
        int SourceIndex,
        int StreamIndex,
        double VisualScore,
        double FaceScore);

    private sealed record AiSegmentDecision(
        bool Keep,
        string? Camera,
        string Reason,
        double? Score);

    private sealed class DirectorGroup(List<CandidateSegment> pieces, double score)
    {
        public List<CandidateSegment> Pieces { get; } = pieces;
        public int StartFrame => Pieces[0].StartFrame;
        public int EndFrame => Pieces[^1].EndFrame;
        public int Frames => Pieces.Sum(p => p.EndFrame - p.StartFrame);
        public bool MustKeep => Pieces.Any(p => p.ProtectedMusic);
        public double Score { get; } = score;

        public bool AiKeep(Dictionary<int, AiSegmentDecision> decisions) =>
            MustKeep || Pieces.Any(p => decisions.GetValueOrDefault(p.Id)?.Keep ?? (p.Highlight >= 0.45));
    }

    public static async Task<AiDirectorResult> ApplyAsync(
        ProjectDocument project,
        EditPreset preset,
        MediaSignalAnalysis analysis,
        AiSceneCatalog? catalog,
        string userPrompt,
        IOllamaClient ollama,
        string model,
        double? targetDurationSeconds = null,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken ct = default)
    {
        var report = project.Synchronization
            ?? throw new InvalidOperationException("Das Projekt ist noch nicht synchronisiert.");
        // Work on a copy: the proposal is only adopted after it passed the validator.
        var draft = ConcertDraftEngine.CloneDraft(project.Draft
            ?? throw new InvalidOperationException("Das Projekt hat noch keinen Schnittentwurf."));

        var totalFrames = report.EndFrame - report.StartFrame;
        if (totalFrames <= 0)
            throw new InvalidOperationException("Die Synchronisation hat keine gültige Dauer.");

        var trackByRec = project.Recordings
            .Select((r, idx) => (r.Id, Label: $"V{idx + 1}", r.Name))
            .ToDictionary(x => x.Id, x => (x.Label, x.Name), StringComparer.Ordinal);

        // 1. Build clean, pre-validated candidate segments aligned to audio & preset pacing.
        var candidates = BuildCandidates(project, preset, analysis, catalog, trackByRec);
        if (candidates.Count == 0)
            throw new InvalidOperationException("Keine gültigen Segmente für die KI-Regie gefunden.");

        // 2. Ask local Ollama model for structured JSON decisions per segment (chunked for long videos).
        var decisions = new Dictionary<int, AiSegmentDecision>();
        var camProfilesText = BuildCameraProfilesText(project, catalog, trackByRec);
        var allowCutting = preset.Strategy == CutStrategy.CondenseHighlights || targetDurationSeconds.HasValue;
        var targetSec = targetDurationSeconds ?? (allowCutting ? totalFrames / (double)report.Fps * preset.DefaultKeepRatio : (double?)null);

        const int batchSize = 45;
        var batchCount = (candidates.Count + batchSize - 1) / batchSize;

        var failedBatches = 0;
        for (var b = 0; b < batchCount; b++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new AnalysisProgress(1, 1, $"KI-Regie ({b + 1}/{batchCount})",
                b / (double)batchCount * 100.0, b, batchCount));

            var slice = candidates.Skip(b * batchSize).Take(batchSize).ToList();
            var totalSec = totalFrames / (double)report.Fps;
            var sysPrompt = BuildSystemPrompt(allowCutting, project.Recordings.Count > 1, targetSec, totalSec);
            var userMessage = BuildBatchPrompt(preset, camProfilesText, userPrompt, slice, report.Fps, report.StartFrame, allowCutting, targetSec, totalSec);

            var rawJson = await ollama.ChatJsonAsync(model, sysPrompt, userMessage, null, ct);
            if (!TryParseBatchDecisions(rawJson, decisions)) failedBatches++;
        }
        if (failedBatches == batchCount)
        {
            throw new InvalidOperationException(
                $"Das Modell „{model}“ hat keine verwertbare Antwort geliefert. Bitte erneut versuchen oder für die Regie ein anderes Modell wählen, zum Beispiel gemma3:12b. Der Schnitt bleibt unverändert.");
        }
        progress?.Report(new AnalysisProgress(1, 1, "KI-Regie abgeschlossen", 100, batchCount, batchCount));

        // 3. Apply validated decisions safely to draft (respecting coverage, music protection, and Master-Ton!).
        var keptSegments = new List<(CandidateSegment Seg, CameraOption? Cam, string Reason)>();
        string? lastRec = null;
        // Never cut into a piece of music: if the model keeps part of it, the whole piece stays (ticket 11).
        var musicUnits = SceneTrackEngine.MusicUnits(SceneTrackEngine.ScenesFor(project, analysis, catalog), report.Fps);
        int UnitOf(CandidateSegment seg) => musicUnits.FindIndex(u => u.Start <= seg.StartFrame && seg.StartFrame < u.End);

        HashSet<int> keptIds;
        if (!allowCutting || !targetSec.HasValue)
        {
            bool Keeps(CandidateSegment seg) =>
                !allowCutting || seg.ProtectedMusic || (decisions.GetValueOrDefault(seg.Id)?.Keep ?? (seg.Highlight >= 0.45));
            var keptUnits = candidates.Where(Keeps).Select(UnitOf).Where(u => u >= 0).ToHashSet();
            keptIds = candidates
                .Where(seg => Keeps(seg) || keptUnits.Contains(UnitOf(seg)))
                .Select(seg => seg.Id)
                .ToHashSet();
        }
        else
        {
            keptIds = SelectWithGlobalBudget(candidates, decisions, musicUnits, report.StartFrame, report.EndFrame, report.Fps, targetSec.Value);
        }

        foreach (var seg in candidates)
        {
            decisions.TryGetValue(seg.Id, out var dec);
            if (!keptIds.Contains(seg.Id)) continue;

            // Spoken scenes (poem, announcement): only cameras that see the speaker's face; switching between them is fine.
            var requested = dec?.Camera ?? (seg.AudioType == "speech" ? seg.VisionBestCamera : null);
            var chosen = ResolveCamera(OnlyFaceCameras(seg), requested, lastRec, preset.VarietyBonus);
            lastRec = chosen?.RecordingId;
            var reason = string.IsNullOrWhiteSpace(dec?.Reason)
                ? (chosen is not null ? $"{seg.Activity} → {chosen.Name}" : seg.Activity)
                : dec!.Reason.Trim();
            keptSegments.Add((seg, chosen, reason));
        }

        // Guarantee at least 1 segment remains.
        if (keptSegments.Count == 0)
        {
            var top = candidates.OrderByDescending(c => c.Highlight).First();
            keptSegments.Add((top, ResolveCamera(top, null, null, 0), "Fallback: bestbewertetes Segment"));
        }

        var ordered = keptSegments.OrderBy(x => x.Seg.StartFrame).ToList();

        // Build cuts for any removed ranges when cutting is active.
        var cuts = new List<FrameSpan>();
        if (allowCutting)
        {
            var cursor = report.StartFrame;
            foreach (var item in ordered)
            {
                if (item.Seg.StartFrame > cursor)
                    cuts.Add(new FrameSpan { StartFrame = cursor, EndFrame = item.Seg.StartFrame });
                cursor = item.Seg.EndFrame;
            }
            if (cursor < report.EndFrame)
                cuts.Add(new FrameSpan { StartFrame = cursor, EndFrame = report.EndFrame });

            var updatedSections = draft.Sections.Select(s => s.Clone()).ToList();
            foreach (var cut in cuts)
                updatedSections = RelabelProtected(updatedSections, cut.StartFrame, cut.EndFrame, "break");
            draft.Sections = updatedSections;
            draft.Cuts = ConcertDraftEngine.MergeSpans(cuts);
        }

        var reasons = new Dictionary<int, string>();
        var cameraNamesByStart = new Dictionary<int, string?>();
        var videoSpans = new List<MediaSpan>();
        foreach (var (seg, cam, reason) in ordered)
        {
            reasons[seg.StartFrame] = reason;
            cameraNamesByStart[seg.StartFrame] = cam?.Name;
            videoSpans.Add(cam is not null
                ? new MediaSpan
                {
                    StartFrame = seg.StartFrame,
                    EndFrame = seg.EndFrame,
                    Recording = cam.RecordingId,
                    SourceIndex = cam.SourceIndex,
                    StreamIndex = cam.StreamIndex,
                }
                : new MediaSpan { StartFrame = seg.StartFrame, EndFrame = seg.EndFrame });
        }

        var evaluations = new List<DirectorSegmentEvaluation>(candidates.Count);
        foreach (var seg in candidates.OrderBy(c => c.StartFrame))
        {
            decisions.TryGetValue(seg.Id, out var dec);
            var kept = keptIds.Contains(seg.Id);
            var outcome = kept
                ? "kept"
                : (dec is null ? "fallback" : (!dec.Keep ? "ai_rejected" : "budget_cut"));
            var bestVisual = seg.AvailableCameras.Count > 0 ? seg.AvailableCameras.Max(c => c.VisualScore) : 0.5;
            var bestFace = seg.AvailableCameras.Count > 0 ? seg.AvailableCameras.Max(c => c.FaceScore) : 0.0;
            var reason = !string.IsNullOrWhiteSpace(dec?.Reason)
                ? dec!.Reason.Trim()
                : outcome switch
                {
                    "budget_cut" => "Zielzeit-Kürzung: andere Szenen hatten höheren Score",
                    "ai_rejected" => "Von KI-Regie aussortiert",
                    "fallback" => "Ohne KI-Antwort (Standardregel)",
                    _ => seg.Activity,
                };
            cameraNamesByStart.TryGetValue(seg.StartFrame, out var camName);
            evaluations.Add(new DirectorSegmentEvaluation
            {
                StartFrame = seg.StartFrame,
                EndFrame = seg.EndFrame,
                Kept = kept,
                Outcome = outcome,
                AiKeep = dec?.Keep,
                AiScore = dec?.Score,
                CombinedScore = Math.Round(ComputeCombinedScore(seg, dec), 3),
                Highlight = Math.Round(seg.Highlight, 3),
                VisualScore = Math.Round(bestVisual, 3),
                FaceScore = Math.Round(bestFace, 3),
                AudioType = seg.AudioType,
                Activity = seg.Activity,
                Reason = reason,
                CameraName = camName,
            });
        }

        draft.Video = ConcertDraftEngine.CompactVideo(videoSpans);
        var keepIntervals = ConcertDraftEngine.KeptIntervals(draft.Cuts, report.StartFrame, report.EndFrame);
        draft.Audio = ConcertDraftEngine.Inside(ConcertDraftEngine.BuildMasterAudio(report), keepIntervals);
        draft.Warnings = [
            .. draft.Video.Where(v => v.Recording is null).Select(v => new WarningSpan { Kind = "video", StartFrame = v.StartFrame, EndFrame = v.EndFrame }),
            .. draft.Audio.Where(a => a.Recording is null).Select(a => new WarningSpan { Kind = "audio", StartFrame = a.StartFrame, EndFrame = a.EndFrame }),
        ];
        draft.Preview = null;
        draft.Digest = ConcertDraftEngine.ComputeDraftDigest(draft);
        ConcertDraftValidator.Validate(project, draft);
        project.Draft = draft;
        project.DirectorEvaluations = evaluations;
        project.ExportApproval = null;

        var keptFrames = draft.Video.Sum(v => v.EndFrame - v.StartFrame);
        var summary = allowCutting
            ? $"KI-Regie ({model}): {FormatDuration(keptFrames / (double)report.Fps)} aus {FormatDuration(totalFrames / (double)report.Fps)} ({draft.Video.Count} Schnitte)."
            : $"KI-Regie ({model}): {draft.Video.Count} Schnitte nach Regiewunsch erstellt.";
        if (failedBatches > 0)
            summary += $" {failedBatches} von {batchCount} Abschnitten ohne verwertbare KI-Antwort, dort gilt die Standardregel.";

        return new AiDirectorResult(model, draft.Video.Count, keptFrames, totalFrames, reasons, summary);
    }

    private static List<CandidateSegment> BuildCandidates(
        ProjectDocument project,
        EditPreset preset,
        MediaSignalAnalysis analysis,
        AiSceneCatalog? catalog,
        Dictionary<string, (string Label, string Name)> trackByRec)
    {
        var report = project.Synchronization!;
        var draft = project.Draft!;
        var fps = report.Fps;
        var minFrames = Math.Max(fps * 2, (int)Math.Round(preset.MinShotSeconds * fps));
        var maxFrames = Math.Max(minFrames + fps, (int)Math.Round(preset.MaxShotSeconds * fps));

        // In KeepFullTimeline mode, operate on currently kept intervals (preserving existing user cuts!).
        var baseSpans = preset.Strategy == CutStrategy.KeepFullTimeline
            ? ConcertDraftEngine.KeptIntervals(draft.Cuts, report.StartFrame, report.EndFrame)
            : [(report.StartFrame, report.EndFrame)];

        // Intersect with detected scene boundaries so shots NEVER straddle e.g. poem -> piano or beach -> car!
        // The user's scene track first, then the catalog, then fresh detection (ticket 11).
        var sceneBoundaries = SceneTrackEngine.ScenesFor(project, analysis, catalog)
            .SelectMany(s => new[] { s.StartFrame, s.EndFrame }).Distinct().OrderBy(f => f).ToList();

        var spans = new List<(int Start, int End)>();
        foreach (var (bStart, bEnd) in baseSpans)
        {
            var cur = bStart;
            foreach (var b in sceneBoundaries)
            {
                if (b <= cur || b >= bEnd) continue;
                spans.Add((cur, b));
                cur = b;
            }
            if (cur < bEnd) spans.Add((cur, bEnd));
        }

        var candidates = new List<CandidateSegment>();
        var id = 0;

        foreach (var (spanStart, spanEnd) in spans)
        {
            var pos = spanStart;
            while (pos < spanEnd)
            {
                var targetEnd = Math.Min(spanEnd, pos + (minFrames + maxFrames) / 2);
                var searchStart = Math.Max(pos + minFrames, targetEnd - fps);
                var searchEnd = Math.Min(spanEnd, Math.Min(pos + maxFrames, targetEnd + fps));
                var cutEnd = targetEnd;
                if (spanEnd - pos <= maxFrames || (spanEnd - targetEnd < minFrames && spanEnd - pos <= maxFrames + minFrames / 2))
                {
                    cutEnd = spanEnd;
                }
                else if (searchEnd > searchStart)
                {
                    var bestOnset = analysis.AudioBins
                        .Where(b => b.StartFrame >= searchStart && b.StartFrame <= searchEnd)
                        .OrderByDescending(b => b.Onset)
                        .FirstOrDefault();
                    if (bestOnset is not null && bestOnset.Onset > 0.15)
                        cutEnd = bestOnset.StartFrame;
                }

                // A moving camera or a turning person: end the shot where the face moves to another camera.
                var faceSwitch = FaceWeighting.FirstFaceSwitch(
                    analysis, project.Recordings.Select(r => r.Id).ToList(), pos, cutEnd, minFrames: 2 * fps, stepFrames: fps);
                if (faceSwitch is int switchFrame) cutEnd = switchFrame;

                var audioType = AiSceneCatalogBuilder.ClassifyAudioType(analysis, pos, cutEnd);
                var mid = (pos + cutEnd) / 2;
                var scene = catalog?.Scenes.FirstOrDefault(s => s.StartFrame <= mid && mid < s.EndFrame);
                var activity = scene is not null && !string.IsNullOrWhiteSpace(scene.Activity)
                    ? scene.Activity
                    : audioType switch
                    {
                        "speech" => "Sprache / Ansage / Gedicht",
                        "applause" => "Applaus",
                        "quiet" => "Pause / Ruhig",
                        _ => "Musik / Szene",
                    };

                var available = new List<CameraOption>();
                foreach (var rec in project.Recordings)
                {
                    if (!report.Recordings.TryGetValue(rec.Id, out var sources)) continue;
                    var covering = sources.FirstOrDefault(s =>
                        SyncStatus.IsSafe(s.Status) && s.Video is not null
                        && s.Video.StartFrame <= pos && s.Video.EndFrame >= cutEnd);
                    if (covering is null) continue;
                    var visual = AverageScore(analysis, rec.Id, pos, cutEnd);
                    var (label, name) = trackByRec[rec.Id];
                    available.Add(new CameraOption(rec.Id, label, name, covering.SourceIndex, covering.Video!.StreamIndex, visual,
                        FaceWeighting.Average(analysis, rec.Id, pos, cutEnd)));
                }

                // If no single source covers the full segment, trim cutEnd to the earliest covering source end.
                if (available.Count == 0)
                {
                    var partialEnd = report.Recordings.Values.SelectMany(list => list)
                        .Where(s => SyncStatus.IsSafe(s.Status) && s.Video is not null && s.Video.StartFrame <= pos && s.Video.EndFrame > pos)
                        .Select(s => (int?)s.Video!.EndFrame)
                        .Max();
                    if (partialEnd.HasValue && partialEnd.Value > pos && partialEnd.Value < cutEnd)
                    {
                        cutEnd = partialEnd.Value;
                        foreach (var rec in project.Recordings)
                        {
                            if (!report.Recordings.TryGetValue(rec.Id, out var sources)) continue;
                            var covering = sources.FirstOrDefault(s =>
                                SyncStatus.IsSafe(s.Status) && s.Video is not null
                                && s.Video.StartFrame <= pos && s.Video.EndFrame >= cutEnd);
                            if (covering is null) continue;
                            var (label, name) = trackByRec[rec.Id];
                            available.Add(new CameraOption(rec.Id, label, name, covering.SourceIndex, covering.Video!.StreamIndex,
                                AverageScore(analysis, rec.Id, pos, cutEnd), FaceWeighting.Average(analysis, rec.Id, pos, cutEnd)));
                        }
                    }
                }

                var isProtectedMusic = draft.Sections.Any(s =>
                    s.Kind == "music" && s.StartFrame < cutEnd && pos < s.EndFrame);

                candidates.Add(new CandidateSegment(
                    id++, pos, cutEnd, audioType, activity,
                    scene?.BestCamera, scene?.Highlight ?? (audioType == "quiet" ? 0.25 : 0.65),
                    isProtectedMusic, available,
                    scene?.Category ?? "", scene?.HasPeople, scene?.QualityNote ?? ""));
                pos = cutEnd;
            }
        }
        return candidates;
    }

    private static string BuildCameraProfilesText(
        ProjectDocument project,
        AiSceneCatalog? catalog,
        Dictionary<string, (string Label, string Name)> trackByRec)
    {
        var sb = new StringBuilder();
        foreach (var rec in project.Recordings)
        {
            var (label, name) = trackByRec[rec.Id];
            var prof = catalog?.Cameras.FirstOrDefault(c => c.RecordingId == rec.Id);
            if (prof is not null)
                sb.AppendLine($"- {label} ({name}) [Rolle: {prof.Role}]: {prof.Description}");
            else
                sb.AppendLine($"- {label} ({name})");
        }
        return sb.ToString();
    }

    private static HashSet<int> SelectWithGlobalBudget(
        List<CandidateSegment> candidates,
        Dictionary<int, AiSegmentDecision> decisions,
        List<(int Start, int End)> musicUnits,
        int startFrame,
        int endFrame,
        int fps,
        double targetSec)
    {
        var totalFrames = Math.Max(1, endFrame - startFrame);
        var targetFrames = Math.Clamp((int)Math.Round(targetSec * fps), fps, totalFrames);

        int UnitOf(CandidateSegment seg) => musicUnits.FindIndex(u => u.Start <= seg.StartFrame && seg.StartFrame < u.End);
        double PieceScore(CandidateSegment seg) =>
            ComputeCombinedScore(seg, decisions.GetValueOrDefault(seg.Id));

        var groups = candidates
            .Select((seg, idx) =>
            {
                var unit = UnitOf(seg);
                return (Seg: seg, Key: unit >= 0 ? $"music-{unit}" : $"piece-{idx}");
            })
            .GroupBy(x => x.Key)
            .Select(g =>
            {
                var pieces = g.Select(x => x.Seg).ToList();
                var frames = Math.Max(1, pieces.Sum(p => p.EndFrame - p.StartFrame));
                var weightedScore = pieces.Sum(p => PieceScore(p) * (p.EndFrame - p.StartFrame)) / frames;
                return new DirectorGroup(pieces, weightedScore);
            })
            .ToList();

        if (groups.Count == 0)
            return [];

        var avgGroupFrames = groups.Average(g => g.Frames);
        var margin = Math.Max((int)Math.Round(targetFrames * 0.15), (int)Math.Round(avgGroupFrames));
        var aiKept = groups.Where(g => g.AiKeep(decisions)).ToList();
        var aiFrames = aiKept.Sum(g => g.Frames);

        HashSet<DirectorGroup> selected;
        if (aiFrames >= targetFrames - margin && aiFrames <= targetFrames + margin)
        {
            selected = aiKept.ToHashSet();
        }
        else if (aiFrames > targetFrames + margin)
        {
            selected = groups.Where(g => g.MustKeep).ToHashSet();
            var accumulated = selected.Sum(g => g.Frames);
            var pool = aiKept.Where(g => !g.MustKeep).ToList();
            if (pool.Count > 0 && accumulated < targetFrames)
            {
                var bucketCount = Math.Min(
                    Math.Clamp((int)Math.Ceiling(Math.Max(1, targetFrames - accumulated) / Math.Max(1.0, avgGroupFrames)), 1, 24),
                    pool.Count);
                var bucketWidth = Math.Max(1.0, totalFrames / (double)bucketCount);
                var buckets = Enumerable.Range(0, bucketCount).Select(_ => new List<DirectorGroup>()).ToArray();
                foreach (var g in pool)
                {
                    var mid = (g.StartFrame + g.EndFrame) / 2.0;
                    var idx = Math.Clamp((int)((mid - startFrame) / bucketWidth), 0, bucketCount - 1);
                    buckets[idx].Add(g);
                }
                foreach (var bucket in buckets)
                    bucket.Sort((a, b) => b.Score.CompareTo(a.Score));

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
                        if (selected.Count > 0 && accumulated > 0
                            && accumulated + candidate.Frames > targetFrames
                            && (accumulated + candidate.Frames - targetFrames) > (targetFrames - accumulated)
                            && accumulated >= targetFrames - margin)
                        {
                            continue;
                        }
                        if (selected.Add(candidate))
                        {
                            accumulated += candidate.Frames;
                            addedAny = true;
                        }
                    }
                    round++;
                } while (accumulated < targetFrames && addedAny);
            }
        }
        else
        {
            selected = aiKept.ToHashSet();
            var accumulated = aiFrames;
            var extraPool = groups.Where(g => !selected.Contains(g)).ToList();
            if (extraPool.Count > 0 && accumulated < targetFrames)
            {
                var bucketCount = Math.Min(
                    Math.Clamp((int)Math.Ceiling(Math.Max(1, targetFrames) / Math.Max(1.0, avgGroupFrames)), 1, 24),
                    groups.Count);
                var bucketWidth = Math.Max(1.0, totalFrames / (double)bucketCount);
                int BucketIndex(DirectorGroup g) =>
                    Math.Clamp((int)(((g.StartFrame + g.EndFrame) / 2.0 - startFrame) / bucketWidth), 0, bucketCount - 1);

                var buckets = Enumerable.Range(0, bucketCount).Select(_ => new List<DirectorGroup>()).ToArray();
                var selectedFramesByBucket = new int[bucketCount];
                foreach (var g in selected)
                    selectedFramesByBucket[BucketIndex(g)] += g.Frames;
                foreach (var g in extraPool)
                    buckets[BucketIndex(g)].Add(g);
                foreach (var bucket in buckets)
                    bucket.Sort((a, b) => b.Score.CompareTo(a.Score));

                var bucketOrder = Enumerable.Range(0, bucketCount)
                    .OrderBy(b => selectedFramesByBucket[b])
                    .ThenBy(b => b)
                    .ToArray();

                var round = 0;
                bool addedAny;
                do
                {
                    addedAny = false;
                    foreach (var b in bucketOrder)
                    {
                        if (accumulated >= targetFrames) break;
                        if (round >= buckets[b].Count) continue;
                        var candidate = buckets[b][round];
                        if (selected.Contains(candidate)) continue;
                        if (selected.Count > 0 && accumulated > 0
                            && accumulated + candidate.Frames > targetFrames
                            && (accumulated + candidate.Frames - targetFrames) > (targetFrames - accumulated)
                            && accumulated >= targetFrames - margin)
                        {
                            continue;
                        }
                        if (selected.Add(candidate))
                        {
                            accumulated += candidate.Frames;
                            selectedFramesByBucket[b] += candidate.Frames;
                            addedAny = true;
                        }
                    }
                    round++;
                } while (accumulated < targetFrames && addedAny);
            }
        }

        if (selected.Count == 0)
            selected.Add(groups.OrderByDescending(g => g.Score).First());

        return selected.SelectMany(g => g.Pieces).Select(p => p.Id).ToHashSet();
    }

    private static double ComputeCombinedScore(CandidateSegment seg, AiSegmentDecision? dec)
    {
        var bestVisual = seg.AvailableCameras.Count > 0 ? seg.AvailableCameras.Max(c => c.VisualScore) : 0.5;
        if (dec?.Score is double s)
            return 0.75 * s + 0.15 * seg.Highlight + 0.10 * bestVisual;
        var fallbackKeep = dec?.Keep ?? (seg.Highlight >= 0.45);
        return (fallbackKeep ? 0.70 : 0.25) + 0.20 * seg.Highlight + 0.10 * bestVisual;
    }

    private static string BuildSystemPrompt(bool allowCutting, bool isMultiCamera, double? targetSec, double totalSec)
    {
        var cutRule = allowCutting
            ? $"Du darfst Segmente auf keep=false setzen, um die Gesamtdauer Richtung Zielzeit ({(targetSec.HasValue ? FormatDuration(targetSec.Value) : "kompakt")} von {FormatDuration(totalSec)}) zu kürzen. Bewerte jedes Segment zusätzlich mit 'score' (0.0–1.0) nach Relevanz für den Regiewunsch und Bild-/Highlight-Stärke. Segmente mit protected_music=true MÜSSEN immer keep=true bleiben!"
            : "Behalte ALLE Segmente (keep=true) und wähle für jedes Segment die inhaltlich und filmisch passendste verfügbare Kamera gemäß dem Regiewunsch.";

        var faceRule = isMultiCamera
            ? "face (0..1) misst pro Kamera, wie gut ein Gesicht frontal zu sehen ist. Bei Ansagen, Gedichten oder Reden (audio=speech) mit mehreren Kameras bevorzuge eine Kamera mit gut sichtbarem Gesicht; bei Landschafts-, Detail- oder Umgebungsaufnahmen ist face=0 ausdrücklich normal und kein Makel. "
            : "face (0..1) zeigt nur an, ob gerade ein Gesicht frontal sichtbar ist – bei Landschaften, Architektur, Natur, Wegen oder Stimmungsbildern ist face=0 ausdrücklich völlig normal und darf nicht automatisch abgewertet werden. ";

        var jsonFormat = allowCutting
            ? "{\"decisions\":[{\"id\":0,\"keep\":true,\"score\":0.85,\"camera\":\"V1\",\"reason\":\"kurzer Grund max 8 Wörter\"}]}"
            : "{\"decisions\":[{\"id\":0,\"keep\":true,\"camera\":\"V1\",\"reason\":\"kurzer Grund max 8 Wörter\"}]}";

        return
            "Du bist ein erfahrener Film-Regisseur und Cutter. " +
            cutRule + " " +
            "Wähle für 'camera' AUSSCHLIESSLICH eine Spur-Kennung (z.B. V1, V2, V3) aus der Liste 'available' des jeweiligen Segments. " +
            "Vermeide unnötige Hektik, folge dem Regiewunsch des Benutzers präzise und achte auf Bildqualität (q=0.0..1.0) sowie thematische Abwechslung über den gesamten Zeitraum. " +
            faceRule +
            "Antworte ausschließlich als JSON-Objekt im Format: " +
            jsonFormat;
    }

    private static string BuildBatchPrompt(
        EditPreset preset,
        string camProfiles,
        string userPrompt,
        List<CandidateSegment> slice,
        int fps,
        int originFrame,
        bool allowCutting,
        double? targetSec,
        double totalSec)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Preset: {preset.Name} ({preset.Description})");
        if (allowCutting && targetSec.HasValue)
        {
            var batchSec = slice.Sum(s => (s.EndFrame - s.StartFrame) / (double)fps);
            var batchTargetSec = batchSec * Math.Clamp(targetSec.Value / Math.Max(1.0, totalSec), 0.01, 1.0);
            sb.AppendLine($"Gewünschte Zielzeit gesamt: ca. {FormatDuration(targetSec.Value)} von {FormatDuration(totalSec)}.");
            sb.AppendLine($"Richtwert für diesen Abschnitt ({FormatDuration(batchSec)}): grob ca. {FormatDuration(batchTargetSec)} behalten (bei besonders starken/schwachen Stellen abweichen und jedes Segment mit score 0.0–1.0 bewerten).");
        }
        sb.AppendLine();
        sb.AppendLine("Kameras:");
        sb.Append(camProfiles);
        sb.AppendLine();
        sb.AppendLine("Regiewunsch des Benutzers:");
        sb.AppendLine(string.IsNullOrWhiteSpace(userPrompt)
            ? "(Kein spezieller Zusatzwunsch – wende das Preset sinnvoll und abwechslungsreich an.)"
            : userPrompt.Trim());
        sb.AppendLine();
        sb.AppendLine("Segmente (wähle für jede id):");
        foreach (var seg in slice)
        {
            var t0 = (seg.StartFrame - originFrame) / (double)fps;
            var t1 = (seg.EndFrame - originFrame) / (double)fps;
            var cams = string.Join(", ", seg.AvailableCameras.Select(c =>
                $"{c.TrackLabel}({c.Name}, q={c.VisualScore.ToString("0.00", CultureInfo.InvariantCulture)}, face={c.FaceScore.ToString("0.0#", CultureInfo.InvariantCulture)})"));
            var bestHint = !string.IsNullOrWhiteSpace(seg.VisionBestCamera) ? $" | vision_tip={seg.VisionBestCamera}" : "";
            var catTag = !string.IsNullOrWhiteSpace(seg.Category) ? $" | cat={seg.Category}" : "";
            var peopleTag = seg.HasPeople.HasValue ? $" | people={(seg.HasPeople.Value ? "true" : "false")}" : "";
            var qualTag = !string.IsNullOrWhiteSpace(seg.QualityNote) ? $" | qual={seg.QualityNote}" : "";
            var musicTag = seg.ProtectedMusic ? " | protected_music=true" : "";
            sb.AppendLine($"id={seg.Id} | {t0:0.0}s-{t1:0.0}s | audio={seg.AudioType} | szene=\"{seg.Activity}\" | hl={seg.Highlight:0.00}{catTag}{peopleTag}{qualTag}{bestHint}{musicTag} | available=[{cams}]");
        }
        return sb.ToString();
    }

    /// <summary>Reads the decisions of one batch. False if the model gave no usable JSON (empty, prose, truncated).</summary>
    private static bool TryParseBatchDecisions(string rawAnswer, Dictionary<int, AiSegmentDecision> target)
    {
        if (OllamaClient.ExtractJsonObject(rawAnswer) is not { } json) return false;
        try
        {
            ParseBatchDecisions(json, target);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    private static void ParseBatchDecisions(string rawJson, Dictionary<int, AiSegmentDecision> target)
    {
        using var doc = JsonDocument.Parse(rawJson);
        if (!doc.RootElement.TryGetProperty("decisions", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new JsonException("Antwort ohne decisions-Liste.");

        foreach (var item in arr.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)
                continue;
            var id = idEl.GetInt32();
            var keep = !item.TryGetProperty("keep", out var kEl) || kEl.ValueKind != JsonValueKind.False;
            var cam = item.TryGetProperty("camera", out var cEl) ? cEl.GetString() : null;
            var reason = item.TryGetProperty("reason", out var rEl) ? (rEl.GetString() ?? "") : "";
            double? score = item.TryGetProperty("score", out var sEl) && sEl.ValueKind == JsonValueKind.Number
                ? Math.Clamp(sEl.GetDouble(), 0.0, 1.0)
                : null;
            target[id] = new AiSegmentDecision(keep, cam, reason, score);
        }
    }

    /// <summary>In a spoken scene, cameras without a visible face are not offered if any camera shows one.</summary>
    private static CandidateSegment OnlyFaceCameras(CandidateSegment seg)
    {
        if (seg.AudioType != "speech") return seg;
        var faces = seg.AvailableCameras.Where(c => c.FaceScore >= FaceWeighting.SpeechFaceThreshold).ToList();
        return faces.Count > 0 ? seg with { AvailableCameras = faces } : seg;
    }

    private static CameraOption? ResolveCamera(CandidateSegment seg, string? requested, string? lastRec, double varietyBonus)
    {
        if (seg.AvailableCameras.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(requested))
        {
            var trimmed = requested.Trim();
            var direct = seg.AvailableCameras.FirstOrDefault(c =>
                c.TrackLabel.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || c.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || c.RecordingId.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (direct is not null) return direct;
        }

        // Fallback to highest-scoring safe camera (preferring variety if quality is decent).
        return seg.AvailableCameras
            .OrderByDescending(c => c.VisualScore + FaceWeighting.Weight(seg.AudioType) * c.FaceScore
                + (lastRec is not null && c.RecordingId != lastRec && c.VisualScore >= 0.45 ? varietyBonus : 0.0))
            .First();
    }

    private static double AverageScore(MediaSignalAnalysis analysis, string recId, int startFrame, int endFrame)
    {
        if (!analysis.VideoByRecording.TryGetValue(recId, out var samples) || samples.Count == 0)
            return 0.65;
        var inRange = samples.Where(s => s.Frame >= startFrame && s.Frame < endFrame).ToList();
        if (inRange.Count > 0) return inRange.Average(s => s.Score);
        var mid = (startFrame + endFrame) / 2;
        return samples.OrderBy(s => Math.Abs(s.Frame - mid)).First().Score;
    }

    private static List<SectionSpan> RelabelProtected(List<SectionSpan> sections, int first, int last, string kind)
    {
        var result = new List<SectionSpan>();
        foreach (var sec in sections)
        {
            if (sec.EndFrame <= first || last <= sec.StartFrame || sec.Kind != "protected")
            {
                AppendSection(result, sec.Clone());
                continue;
            }
            var parts = new[]
            {
                (sec.StartFrame, Math.Min(first, sec.EndFrame), "protected"),
                (Math.Max(sec.StartFrame, first), Math.Min(sec.EndFrame, last), kind),
                (Math.Max(sec.StartFrame, last), sec.EndFrame, "protected"),
            };
            foreach (var (l, r, lbl) in parts)
                if (l < r) AppendSection(result, new SectionSpan { StartFrame = l, EndFrame = r, Kind = lbl });
        }
        return result;
    }

    private static void AppendSection(List<SectionSpan> list, SectionSpan entry)
    {
        if (list.Count > 0 && list[^1].EndFrame == entry.StartFrame && list[^1].Kind == entry.Kind)
            list[^1].EndFrame = entry.EndFrame;
        else
            list.Add(entry);
    }

    private static string FormatDuration(double seconds)
    {
        var total = Math.Max(0, (int)Math.Round(seconds));
        return total >= 60 ? $"{total / 60}:{total % 60:00} min" : $"{total} s";
    }
}
