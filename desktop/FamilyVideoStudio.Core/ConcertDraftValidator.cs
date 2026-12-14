using System.Text.Json;

namespace FamilyVideoStudio.Core;

/// <summary>Rejection of a draft by <see cref="ConcertDraftValidator"/>. Names the reason and, where possible, the time position.</summary>
public sealed class ConcertDraftValidationException : InvalidOperationException
{
    public ConcertDraftValidationException(string reason, int? frame = null, int fps = 25)
        : base(frame is { } f ? $"{reason} Zeitstelle: {FormatTime(f, fps)}." : reason)
    {
        Reason = reason;
        Frame = frame;
    }

    public string Reason { get; }

    /// <summary>Frame on the concert timeline where the problem starts, or null for whole-draft problems.</summary>
    public int? Frame { get; }

    private static string FormatTime(int frame, int fps)
    {
        var seconds = frame / (double)Math.Max(1, fps);
        var sign = seconds < 0 ? "-" : "";
        seconds = Math.Abs(seconds);
        var minutes = (int)(seconds / 60);
        return $"{sign}{minutes}:{seconds - minutes * 60:00.00}".Replace('.', ',');
    }
}

/// <summary>
/// Independent check of a concert draft against the concert profile and the current synchronization
/// (counterpart of <c>validate_draft</c> in the Python predecessor).
/// Runs before preview and export and after every AI direction or smart cut.
/// </summary>
public static class ConcertDraftValidator
{
    private const int Fps = 25;
    private static readonly HashSet<string> SectionKinds = ["protected", "music", "announcement", "applause", "break"];
    private static readonly HashSet<string> TrimmableKinds = ["announcement", "applause", "break"];
    private static readonly HashSet<string> SafeSync = ["reference", "aligned", "manual"];

    public static void Validate(ProjectDocument project, DraftDocument? draft = null)
    {
        draft ??= project.Draft ?? throw new ConcertDraftValidationException("Erstelle zuerst einen Schnittentwurf.");
        var report = RequireTimeline(project);

        if (draft.SyncDigest != ConcertDraftEngine.ComputeSyncDigest(report)
            || draft.Digest != ConcertDraftEngine.ComputeDraftDigest(draft))
            throw new ConcertDraftValidationException("Der Schnittentwurf gehört nicht zur aktuellen Projektfassung.");

        var sources = SynchronizedSources(project, report);
        var keep = ValidateTimeline(draft, report);
        ValidateVideo(draft.Video, keep, report, sources);
        ValidateBrightness(draft.Brightness, project);
        ValidateAudio(draft.Audio, keep, report, sources);
        ValidateWarnings(draft);
    }

    private static SyncReport RequireTimeline(ProjectDocument project)
    {
        var report = project.Synchronization
            ?? throw new ConcertDraftValidationException("Berechne zuerst die Synchronisation.");
        if (!report.MasterTimelineComplete || report.DurationFrames < 1 || report.EndFrame <= report.StartFrame)
            throw new ConcertDraftValidationException("Für den Schnittentwurf muss die Dauer der bevorzugten Aufnahme vollständig bekannt sein.");
        if (report.Fps != Fps)
            throw new ConcertDraftValidationException("Die Synchronisation verwendet eine unbekannte Zeitbasis.");
        return report;
    }

    /// <summary>Safely synchronized sources by (recording, source index), after checking the sync state against the registered files.</summary>
    private static Dictionary<(string Recording, int Index), SyncSourceReport> SynchronizedSources(ProjectDocument project, SyncReport report)
    {
        var registered = project.Recordings.ToDictionary(r => r.Id, r => r.Sources, StringComparer.Ordinal);
        if (registered.Count != report.Recordings.Count || !registered.Keys.All(report.Recordings.ContainsKey))
            throw new ConcertDraftValidationException("Die Synchronisation gehört nicht zu den vorhandenen Aufnahmen.");

        var resolved = new Dictionary<(string, int), SyncSourceReport>();
        foreach (var (recording, paths) in registered)
        {
            var sources = report.Recordings[recording];
            if (!sources.Select(s => s.Path).SequenceEqual(paths, StringComparer.Ordinal))
                throw new ConcertDraftValidationException("Die Synchronisation gehört nicht zu den registrierten Quelldateien.");
            for (var index = 0; index < sources.Count; index++)
            {
                var source = sources[index];
                if (source.SourceIndex != index)
                    throw new ConcertDraftValidationException("Berechne die Synchronisation für den Schnittentwurf erneut.");
                if (source.Identity is not null && source.Identity != SourceIdentity.TryRead(source.Path))
                    throw new ConcertDraftValidationException($"Quelldatei geändert oder nicht verfügbar. Synchronisiere erneut: {source.Path}");
                if (SafeSync.Contains(source.Status))
                    resolved[(recording, index)] = source;
            }
        }
        return resolved;
    }

    private static List<(int Start, int End)> ValidateTimeline(DraftDocument draft, SyncReport report)
    {
        var pos = report.StartFrame;
        foreach (var section in draft.Sections)
        {
            CheckSpan(section.StartFrame, section.EndFrame, report);
            if (section.StartFrame != pos || !SectionKinds.Contains(section.Kind))
                throw new ConcertDraftValidationException(
                    "Die Abschnittsmarkierungen müssen das Konzert lückenlos und in Originalreihenfolge erfassen.", section.StartFrame);
            pos = section.EndFrame;
        }
        if (pos != report.EndFrame)
            throw new ConcertDraftValidationException("Die Abschnittsmarkierungen müssen die volle Konzertdauer erfassen.", pos);

        pos = report.StartFrame;
        foreach (var cut in draft.Cuts)
        {
            CheckSpan(cut.StartFrame, cut.EndFrame, report);
            var trimmable = draft.Sections
                .Where(s => TrimmableKinds.Contains(s.Kind))
                .Sum(s => Math.Max(0, Math.Min(cut.EndFrame, s.EndFrame) - Math.Max(cut.StartFrame, s.StartFrame)));
            if (cut.StartFrame < pos || trimmable != cut.EndFrame - cut.StartFrame)
                throw new ConcertDraftValidationException(
                    "Nur ausdrücklich als Ansage, Applaus oder Pause markierte Zeit darf gekürzt werden.", cut.StartFrame);
            pos = cut.EndFrame;
        }

        var keep = ConcertDraftEngine.KeptIntervals(draft.Cuts, report.StartFrame, report.EndFrame);
        if (keep.Count == 0)
            throw new ConcertDraftValidationException("Der Schnittentwurf muss mindestens einen Frame enthalten.");
        return keep;
    }

    private static void ValidateVideo(
        List<MediaSpan> clips, List<(int Start, int End)> keep, SyncReport report,
        Dictionary<(string Recording, int Index), SyncSourceReport> sources)
    {
        var safeVideo = sources.Values.Select(s => s.Video).OfType<TrackCoverage>().ToList();
        var index = 0;
        foreach (var (start, end) in keep)
        {
            var pos = start;
            while (pos < end)
            {
                if (index >= clips.Count)
                    throw new ConcertDraftValidationException("Im Bildschnitt fehlt ein Zeitbereich.", pos);
                var clip = clips[index++];
                CheckSpan(clip.StartFrame, clip.EndFrame, report);
                if (clip.StartFrame != pos || clip.EndFrame > end)
                    throw new ConcertDraftValidationException(
                        "Der Bildschnitt muss alle ungekürzten Zeitbereiche in Originalreihenfolge enthalten.", Math.Min(pos, clip.StartFrame));
                if (clip.Recording is null && clip.SourceIndex is null && clip.StreamIndex is null)
                {
                    if (safeVideo.Any(t => t.StartFrame < clip.EndFrame && clip.StartFrame < t.EndFrame))
                        throw new ConcertDraftValidationException(
                            "Für die markierte Bildlücke ist eine sicher synchronisierte Perspektive vorhanden.", clip.StartFrame);
                }
                else if (!ValidMedia(clip, isVideo: true, sources))
                {
                    throw new ConcertDraftValidationException(
                        "Diese Perspektive deckt die ganze Einstellung nicht sicher synchronisiert ab.", clip.StartFrame);
                }
                pos = clip.EndFrame;
            }
        }
        if (index < clips.Count)
            throw new ConcertDraftValidationException("Der Bildschnitt enthält überzählige Einstellungen.", clips[index].StartFrame);
    }

    private static void ValidateBrightness(Dictionary<string, int> brightness, ProjectDocument project)
    {
        var known = project.Recordings.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (recording, level) in brightness)
        {
            if (!known.Contains(recording))
                throw new ConcertDraftValidationException("Die Helligkeitseinstellungen sind ungültig: Die Aufnahme ist nicht vorhanden.");
            if (level < ConcertDraftEngine.BrightnessMin || level > ConcertDraftEngine.BrightnessMax || level == 0)
                throw new ConcertDraftValidationException(
                    $"Die Helligkeitseinstellungen sind ungültig: erlaubt sind ganze Zahlen von {ConcertDraftEngine.BrightnessMin} bis {ConcertDraftEngine.BrightnessMax} Prozent außer 0.");
        }
    }

    /// <summary>
    /// The master sound must come from the confirmed synchronization only and cover every kept range
    /// without following the picture cut.
    /// </summary>
    private static void ValidateAudio(
        List<MediaSpan> audio, List<(int Start, int End)> keep, SyncReport report,
        Dictionary<(string Recording, int Index), SyncSourceReport> sources)
    {
        var pos = report.StartFrame;
        foreach (var segment in report.MasterAudio.Segments)
        {
            var trusted = segment.Kind == "reference"
                ? segment.Recording is not null && segment.Recording == report.Master
                : IsApprovedGapReplacement(segment, report.MasterAudio.Gaps);
            var clip = new MediaSpan
            {
                StartFrame = segment.StartFrame, EndFrame = segment.EndFrame,
                Recording = segment.Recording, SourceIndex = segment.SourceIndex, StreamIndex = segment.StreamIndex,
            };
            if (!trusted || segment.StartFrame < pos || segment.EndFrame > report.EndFrame || !ValidMedia(clip, isVideo: false, sources))
                throw new ConcertDraftValidationException(
                    "Der gewählte Master-Ton stimmt nicht mit der bestätigten Synchronisation überein.", segment.StartFrame);
            pos = segment.EndFrame;
        }

        var expected = ConcertDraftEngine.Inside(ConcertDraftEngine.BuildMasterAudio(report), keep);
        for (var i = 0; i < Math.Max(expected.Count, audio.Count); i++)
        {
            int? frame = null;
            if (i >= audio.Count)
                frame = expected[i].StartFrame;
            else if (i >= expected.Count)
                frame = audio[i].StartFrame;
            else if (audio[i].StartFrame != expected[i].StartFrame)
                frame = Math.Min(audio[i].StartFrame, expected[i].StartFrame);
            else if (!SameReference(audio[i], expected[i]))
                frame = audio[i].StartFrame;
            else if (audio[i].EndFrame != expected[i].EndFrame)
                frame = Math.Min(audio[i].EndFrame, expected[i].EndFrame);
            if (frame is not null)
                throw new ConcertDraftValidationException(
                    "Der Master-Ton muss alle ungekürzten Zeitbereiche mit bestätigtem Ton oder markierter Lücke abdecken und darf dem Bildschnitt nicht folgen.",
                    frame);
        }
    }

    private static bool IsApprovedGapReplacement(MasterAudioSegment segment, List<JsonElement> gaps)
    {
        if (segment.Extra is null || !segment.Extra.TryGetValue("gap", out var gapId) || gapId.ValueKind != JsonValueKind.String)
            return false;
        foreach (var gap in gaps)
        {
            if (gap.ValueKind != JsonValueKind.Object
                || !StringProperty(gap, "id", out var id) || id != gapId.GetString()
                || !IntProperty(gap, "start_frame", out var start) || start != segment.StartFrame
                || !IntProperty(gap, "end_frame", out var end) || end != segment.EndFrame
                || !StringProperty(gap, "approved_candidate", out var approved)
                || !gap.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var candidate in candidates.EnumerateArray())
            {
                if (candidate.ValueKind == JsonValueKind.Object
                    && StringProperty(candidate, "id", out var candidateId) && candidateId == approved
                    && StringProperty(candidate, "recording", out var recording) && recording == segment.Recording
                    && IntProperty(candidate, "source_index", out var sourceIndex) && sourceIndex == segment.SourceIndex
                    && IntProperty(candidate, "stream_index", out var streamIndex) && streamIndex == segment.StreamIndex
                    && IntProperty(candidate, "start_frame", out var candidateStart) && candidateStart == segment.StartFrame
                    && IntProperty(candidate, "end_frame", out var candidateEnd) && candidateEnd == segment.EndFrame)
                    return true;
            }
        }
        return false;
    }

    private static bool StringProperty(JsonElement element, string name, out string? value)
    {
        value = element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
        return value is not null;
    }

    private static bool IntProperty(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value);
    }

    private static void ValidateWarnings(DraftDocument draft)
    {
        var expected = draft.Video.Where(c => c.Recording is null).Select(c => ("video", c.StartFrame, c.EndFrame))
            .Concat(draft.Audio.Where(c => c.Recording is null).Select(c => ("audio", c.StartFrame, c.EndFrame)))
            .ToList();
        var actual = draft.Warnings.Select(w => (w.Kind, w.StartFrame, w.EndFrame)).ToList();
        if (!actual.SequenceEqual(expected))
        {
            var frame = actual.Except(expected).Concat(expected.Except(actual)).Select(w => (int?)w.Item2).FirstOrDefault();
            throw new ConcertDraftValidationException("Die markierten Bild- und Tonlücken müssen zur Schnittfassung passen.", frame);
        }
    }

    private static bool SameReference(MediaSpan a, MediaSpan b) =>
        a.Recording == b.Recording && a.SourceIndex == b.SourceIndex && a.StreamIndex == b.StreamIndex;

    /// <summary>The clip references an existing, safely synchronized stream that covers the whole clip.</summary>
    private static bool ValidMedia(MediaSpan clip, bool isVideo, Dictionary<(string Recording, int Index), SyncSourceReport> sources)
    {
        if (clip.Recording is null || clip.SourceIndex is not { } sourceIndex || clip.StreamIndex is not { } streamIndex)
            return false;
        if (!sources.TryGetValue((clip.Recording, sourceIndex), out var source))
            return false;
        var track = isVideo ? source.Video : source.Audio;
        if (track is null || track.StreamIndex != streamIndex)
            return false;
        if (!double.IsFinite(source.OffsetSeconds) || !double.IsFinite(source.Rate) || source.Rate < 0.5 || source.Rate > 2)
            return false;
        // Frame positions are rounded during synchronization, so allow one frame of tolerance against the file duration.
        const double tolerance = 1.0 / Fps;
        var start = (clip.StartFrame / (double)Fps - source.OffsetSeconds) / source.Rate;
        var end = (clip.EndFrame / (double)Fps - source.OffsetSeconds) / source.Rate;
        return start >= -tolerance && end <= source.Duration + tolerance
            && track.StartFrame <= clip.StartFrame && clip.StartFrame < clip.EndFrame && clip.EndFrame <= track.EndFrame;
    }

    private static void CheckSpan(int first, int last, SyncReport report)
    {
        if (first < report.StartFrame || first >= last || last > report.EndFrame)
            throw new ConcertDraftValidationException("Wähle einen gültigen Zeitbereich innerhalb des Konzerts.", first);
    }
}
