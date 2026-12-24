using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FamilyVideoStudio.Core;

public sealed record RangeClipItem(
    int Index,
    int StartFrame,
    int EndFrame,
    string SourceLabel,
    string Activity,
    string AudioType,
    double? Score,
    double Highlight,
    double FaceScore,
    string StatusKind,
    string StatusLabel,
    string Reason,
    bool IsCurrentlyKept,
    string? RecordingId,
    int? SourceIndex,
    int? StreamIndex);

public sealed record SuggestedClip(int Index, int StartFrame, int EndFrame, string Reason);

public sealed record CutQuestionResult(string Explanation, IReadOnlyList<SuggestedClip> Suggestions);

public static class CutInspectorService
{
    public const string DefaultQuestion =
        "Warum wurden diese Szenen nicht in den Schnitt übernommen, und welche Clips daraus lohnen sich am meisten für die Timeline?";

    public static IReadOnlyList<RangeClipItem> BuildRangeItems(
        ProjectDocument project,
        int rangeStart,
        int rangeEnd,
        AiSceneCatalog? catalog = null,
        MediaSignalAnalysis? analysis = null)
    {
        var sync = project.Synchronization
            ?? throw new InvalidOperationException("Das Projekt hat keine Synchronisation.");
        var draft = project.Draft
            ?? throw new InvalidOperationException("Das Projekt hat keinen Schnittentwurf.");

        var clampedStart = Math.Clamp(rangeStart, sync.StartFrame, sync.EndFrame);
        var clampedEnd = Math.Clamp(rangeEnd, sync.StartFrame, sync.EndFrame);
        if (clampedEnd <= clampedStart)
            return [];

        var uncut = ConcertDraftEngine.UncutVideo(project);
        var rawItems = new List<(
            int Start, int End, string Activity, string AudioType,
            double? Score, double Highlight, double FaceScore,
            string Outcome, string Reason)>();

        var evals = project.DirectorEvaluations?
            .Where(e => e.StartFrame < clampedEnd && clampedStart < e.EndFrame)
            .OrderBy(e => e.StartFrame)
            .ToList();

        string FormatActivity(string baseActivity, int s, int en)
        {
            var act = string.IsNullOrWhiteSpace(baseActivity) ? "Szene" : baseActivity;
            var matchScene = catalog?.Scenes?.FirstOrDefault(sc => sc.StartFrame < en && s < sc.EndFrame);
            if (matchScene is null) return act;
            var tags = new List<string>();
            if (!string.IsNullOrWhiteSpace(matchScene.Category)) tags.Add(matchScene.Category);
            if (!string.IsNullOrWhiteSpace(matchScene.QualityNote)) tags.Add(matchScene.QualityNote);
            return tags.Count > 0 ? $"{act} [{string.Join(" · ", tags)}]" : act;
        }

        if (evals is { Count: > 0 })
        {
            foreach (var e in evals)
            {
                var s = Math.Max(clampedStart, e.StartFrame);
                var en = Math.Min(clampedEnd, e.EndFrame);
                if (s >= en) continue;
                rawItems.Add((
                    s, en,
                    FormatActivity(e.Activity, s, en),
                    e.AudioType,
                    e.AiScore ?? e.CombinedScore,
                    e.Highlight,
                    e.FaceScore,
                    e.Outcome,
                    e.Reason));
            }
        }
        else if (catalog?.Scenes is { Count: > 0 })
        {
            var scenes = catalog.Scenes
                .Where(sc => sc.StartFrame < clampedEnd && clampedStart < sc.EndFrame)
                .OrderBy(sc => sc.StartFrame)
                .ToList();

            var cursor = clampedStart;
            foreach (var sc in scenes)
            {
                var s = Math.Max(clampedStart, sc.StartFrame);
                var en = Math.Min(clampedEnd, sc.EndFrame);
                if (s > cursor)
                    rawItems.Add((cursor, s, "Ohne Szenenbeschreibung", "", null, 0.5, 0.0, "removed", "Keine gespeicherte KI-Begründung vorhanden."));
                if (s < en)
                {
                    rawItems.Add((
                        s, en,
                        string.IsNullOrWhiteSpace(sc.Activity) ? "Szene" : sc.Activity,
                        sc.AudioType,
                        null,
                        sc.Highlight,
                        0.0,
                        "removed",
                        string.IsNullOrWhiteSpace(sc.Notes) ? "Keine gespeicherte KI-Begründung vorhanden." : sc.Notes));
                    cursor = en;
                }
            }
            if (cursor < clampedEnd)
                rawItems.Add((cursor, clampedEnd, "Ohne Szenenbeschreibung", "", null, 0.5, 0.0, "removed", "Keine gespeicherte KI-Begründung vorhanden."));
        }
        else
        {
            foreach (var span in ConcertDraftEngine.Inside(uncut, [(clampedStart, clampedEnd)]))
            {
                rawItems.Add((span.StartFrame, span.EndFrame, "Clip aus Original", "", null, 0.5, 0.0, "removed",
                    "Keine gespeicherte KI-Begründung vorhanden (z. B. manuell entfernt oder vor dem Update erstellt)."));
            }
        }

        var result = new List<RangeClipItem>(rawItems.Count);
        for (var i = 0; i < rawItems.Count; i++)
        {
            var r = rawItems[i];
            var keptFrames = 0;
            foreach (var v in draft.Video)
            {
                var overlap = Math.Min(r.End, v.EndFrame) - Math.Max(r.Start, v.StartFrame);
                if (overlap > 0) keptFrames += overlap;
            }
            var isKept = keptFrames > (r.End - r.Start) / 2;

            var media = ResolvePrimaryMedia(uncut, r.Start, r.End);
            var sourceLabel = ResolveSourceLabel(project, sync, media);

            var (statusKind, statusLabel) = isKept
                ? ("kept", "Im Schnitt")
                : r.Outcome switch
                {
                    "ai_rejected" => ("ai_rejected", "KI aussortiert"),
                    "budget_cut" => ("budget_cut", "Zielzeit-Kürzung"),
                    _ => ("removed", "Entfernt"),
                };

            var face = r.FaceScore;
            if (face <= 0 && analysis is not null && media?.Recording is not null)
                face = EstimateFaceScore(analysis, media.Recording, r.Start, r.End);

            result.Add(new RangeClipItem(
                Index: i,
                StartFrame: r.Start,
                EndFrame: r.End,
                SourceLabel: sourceLabel,
                Activity: r.Activity,
                AudioType: r.AudioType,
                Score: r.Score,
                Highlight: r.Highlight,
                FaceScore: face,
                StatusKind: statusKind,
                StatusLabel: statusLabel,
                Reason: r.Reason,
                IsCurrentlyKept: isKept,
                RecordingId: media?.Recording,
                SourceIndex: media?.SourceIndex,
                StreamIndex: media?.StreamIndex));
        }
        return result;
    }

    public static async Task<CutQuestionResult> AskAiAboutRangeAsync(
        ProjectDocument project,
        int rangeStart,
        int rangeEnd,
        IReadOnlyList<RangeClipItem> items,
        string? userQuestion,
        IOllamaClient aiClient,
        string model,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
            return new CutQuestionResult("In diesem Bereich gibt es keine Clips zu bewerten.", []);

        var fps = project.Synchronization?.Fps ?? 25;
        var lastRun = project.DirectorHistory?.FirstOrDefault();
        var question = string.IsNullOrWhiteSpace(userQuestion) ? DefaultQuestion : userQuestion.Trim();

        const string systemPrompt =
            "Du bist ein hilfreicher Film-Cutter und erklärst dem Benutzer verständlich auf Deutsch, warum Szenen entfernt wurden und welche Clips daraus sich am meisten für die Timeline lohnen. " +
            "Antworte ausschließlich als JSON-Objekt im Format: " +
            "{\"explanation\":\"2-4 klare Sätze auf Deutsch\",\"suggestions\":[{\"index\":0,\"reason\":\"kurzer Grund max 12 Wörter\"}]}";

        var sb = new StringBuilder();
        if (lastRun is not null)
        {
            sb.AppendLine($"Letzter KI-Regie-Lauf: Preset=\"{lastRun.Preset}\"");
            if (lastRun.TargetMinutes is { } targetMins)
                sb.AppendLine($"Zielzeit: {targetMins:0.#} min");
            if (!string.IsNullOrWhiteSpace(lastRun.Prompt))
                sb.AppendLine($"Regiewunsch: {lastRun.Prompt}");
            sb.AppendLine();
        }
        sb.AppendLine($"Geprüfter Bereich: {TimeFormat.Short(rangeStart, fps)} – {TimeFormat.Short(rangeEnd, fps)} ({TimeFormat.Short(rangeEnd - rangeStart, fps)})");
        sb.AppendLine();
        sb.AppendLine("Clips in diesem Bereich:");
        foreach (var item in items)
        {
            var dur = (item.EndFrame - item.StartFrame) / (double)fps;
            var scoreText = item.Score.HasValue ? item.Score.Value.ToString("0.00", CultureInfo.InvariantCulture) : "—";
            sb.AppendLine(
                $"index={item.Index} | {TimeFormat.Short(item.StartFrame, fps)}-{TimeFormat.Short(item.EndFrame, fps)} ({dur:0.0}s) | status=\"{item.StatusLabel}\" | score={scoreText} | hl={item.Highlight.ToString("0.00", CultureInfo.InvariantCulture)} | face={item.FaceScore.ToString("0.00", CultureInfo.InvariantCulture)} | audio={item.AudioType} | szene=\"{item.Activity}\" | grund=\"{item.Reason}\"");
        }
        sb.AppendLine();
        sb.AppendLine($"Frage / Wunsch des Benutzers: {question}");

        var raw = await aiClient.ChatJsonAsync(model, systemPrompt, sb.ToString(), null, ct).ConfigureAwait(false);
        var json = OllamaClient.ExtractJsonObject(raw)
            ?? throw new InvalidOperationException("Das KI-Modell hat keine gültige JSON-Antwort geliefert.");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var explanation = root.TryGetProperty("explanation", out var expEl) && expEl.ValueKind == JsonValueKind.String
            ? (expEl.GetString() ?? "").Trim()
            : "";

        var seen = new HashSet<int>();
        var suggestions = new List<SuggestedClip>();
        if (root.TryGetProperty("suggestions", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in arr.EnumerateArray())
            {
                if (!entry.TryGetProperty("index", out var idxEl) || idxEl.ValueKind != JsonValueKind.Number)
                    continue;
                var idx = idxEl.GetInt32();
                if (idx < 0 || idx >= items.Count || !seen.Add(idx))
                    continue;
                var reason = entry.TryGetProperty("reason", out var rEl) && rEl.ValueKind == JsonValueKind.String
                    ? (rEl.GetString() ?? "").Trim()
                    : "Empfohlen von der KI";
                var item = items[idx];
                suggestions.Add(new SuggestedClip(idx, item.StartFrame, item.EndFrame, reason));
            }
        }

        if (string.IsNullOrWhiteSpace(explanation))
            explanation = "Die KI hat diesen Bereich analysiert und passende Clips markiert.";

        return new CutQuestionResult(explanation, suggestions);
    }

    private static MediaSpan? ResolvePrimaryMedia(IReadOnlyList<MediaSpan> uncut, int start, int end)
    {
        MediaSpan? best = null;
        var bestOverlap = 0;
        foreach (var span in uncut)
        {
            if (span.Recording is null) continue;
            var overlap = Math.Min(end, span.EndFrame) - Math.Max(start, span.StartFrame);
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = span;
            }
        }
        return best;
    }

    private static string ResolveSourceLabel(ProjectDocument project, SyncReport sync, MediaSpan? media)
    {
        if (media?.Recording is null) return "Lücke";
        var recName = project.Recordings.FirstOrDefault(r => r.Id == media.Recording)?.Name ?? "Kamera";
        if (media.SourceIndex is { } idx
            && sync.Recordings.TryGetValue(media.Recording, out var sources)
            && idx >= 0 && idx < sources.Count)
        {
            return $"{recName} · {Path.GetFileName(sources[idx].Path)}";
        }
        return recName;
    }

    private static double EstimateFaceScore(MediaSignalAnalysis analysis, string recordingId, int start, int end)
    {
        if (!analysis.VideoByRecording.TryGetValue(recordingId, out var samples) || samples.Count == 0)
            return 0.0;
        var inside = samples.Where(s => s.Frame >= start && s.Frame < end).ToList();
        return inside.Count == 0 ? 0.0 : inside.Average(s => s.FaceScore);
    }
}
