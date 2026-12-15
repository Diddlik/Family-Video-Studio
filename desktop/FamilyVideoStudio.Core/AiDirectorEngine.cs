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
        List<CameraOption> AvailableCameras);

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
        string Reason);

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
            var sysPrompt = BuildSystemPrompt(allowCutting, targetSec, totalFrames / (double)report.Fps);
            var userMessage = BuildBatchPrompt(preset, camProfilesText, userPrompt, slice, report.Fps, report.StartFrame, allowCutting, targetSec);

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
        bool Keeps(CandidateSegment seg) =>
            !allowCutting || seg.ProtectedMusic || (decisions.GetValueOrDefault(seg.Id)?.Keep ?? (seg.Highlight >= 0.45));
        // Never cut into a piece of music: if the model keeps part of it, the whole piece stays (ticket 11).
        var musicUnits = SceneTrackEngine.MusicUnits(SceneTrackEngine.ScenesFor(project, analysis, catalog), report.Fps);
        int UnitOf(CandidateSegment seg) => musicUnits.FindIndex(u => u.Start <= seg.StartFrame && seg.StartFrame < u.End);
        var keptUnits = candidates.Where(Keeps).Select(UnitOf).Where(u => u >= 0).ToHashSet();

        foreach (var seg in candidates)
        {
            decisions.TryGetValue(seg.Id, out var dec);
            var keep = Keeps(seg) || keptUnits.Contains(UnitOf(seg));
            if (!keep) continue;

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
        var videoSpans = new List<MediaSpan>();
        foreach (var (seg, cam, reason) in ordered)
        {
            reasons[seg.StartFrame] = reason;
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
                    isProtectedMusic, available));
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

    private static string BuildSystemPrompt(bool allowCutting, double? targetSec, double totalSec)
    {
        var cutRule = allowCutting
            ? $"Du darfst Segmente auf keep=false setzen, um die Gesamtdauer Richtung Zielzeit ({(targetSec.HasValue ? FormatDuration(targetSec.Value) : "kompakt")} von {FormatDuration(totalSec)}) zu kürzen. Segmente mit protected_music=true MÜSSEN immer keep=true bleiben!"
            : "Behalte ALLE Segmente (keep=true) und wähle für jedes Segment die inhaltlich und filmisch passendste verfügbare Kamera gemäß dem Regiewunsch.";

        return
            "Du bist ein erfahrener Film-Regisseur und Cutter. " +
            cutRule + " " +
            "Wähle für 'camera' AUSSCHLIESSLICH eine Spur-Kennung (z.B. V1, V2, V3) aus der Liste 'available' des jeweiligen Segments. " +
            "Vermeide unnötige Hektik, folge dem Regiewunsch des Benutzers präzise und achte auf Bildqualität (q=0.0..1.0). " +
            "face (0..1) misst pro Kamera, wie gut gerade ein Gesicht frontal zu sehen ist. Bei audio=speech (Gedicht, Rede, Ansage) wähle eine Kamera mit hohem face-Wert; zwischen mehreren solchen Kameras darf gewechselt werden, nie auf eine Kamera ohne Gesicht. " +
            "Antworte ausschließlich als JSON-Objekt im Format: " +
            "{\"decisions\":[{\"id\":0,\"keep\":true,\"camera\":\"V1\",\"reason\":\"kurzer Grund max 8 Wörter\"}]}";
    }

    private static string BuildBatchPrompt(
        EditPreset preset,
        string camProfiles,
        string userPrompt,
        List<CandidateSegment> slice,
        int fps,
        int originFrame,
        bool allowCutting,
        double? targetSec)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Preset: {preset.Name} ({preset.Description})");
        if (allowCutting && targetSec.HasValue)
            sb.AppendLine($"Gewünschte Zielzeit gesamt: ca. {FormatDuration(targetSec.Value)}");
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
            var musicTag = seg.ProtectedMusic ? " | protected_music=true" : "";
            sb.AppendLine($"id={seg.Id} | {t0:0.0}s-{t1:0.0}s | audio={seg.AudioType} | szene=\"{seg.Activity}\" | hl={seg.Highlight:0.00}{bestHint}{musicTag} | available=[{cams}]");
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
            target[id] = new AiSegmentDecision(keep, cam, reason);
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
