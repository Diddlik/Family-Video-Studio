using System.Text.Json;

namespace FamilyVideoStudio.Core;

/// <summary>Rejection of a draft by <see cref="ConcertDraftValidator"/>. Names the reason and, where possible, the time position.</summary>
public sealed class ConcertDraftValidationException : InvalidOperationException
{
    public ConcertDraftValidationException(string reason, int? frame = null, int fps = 25)
        : base(frame is { } f ? $"{reason} Zeitstelle: {TimeFormat.Clock(f, fps)}." : reason)
    {
        Reason = reason;
        Frame = frame;
    }

    public string Reason { get; }

    /// <summary>Frame on the concert timeline where the problem starts, or null for whole-draft problems.</summary>
    public int? Frame { get; }
}

/// <summary>
/// Independent check of a concert draft against the concert profile and the current synchronization
/// (counterpart of <c>validate_draft</c> in the Python predecessor).
/// Runs before preview and export and after every AI direction or smart cut.
/// </summary>
public static class ConcertDraftValidator
{
    /// <summary>The only time base of concert projects (FPS in the predecessor).</summary>
    public const int Fps = 25;
    internal static readonly IReadOnlySet<string> SectionKinds = new HashSet<string>(["protected", "music", "announcement", "applause", "break"], StringComparer.Ordinal);
    internal static readonly IReadOnlySet<string> TrimmableKinds = new HashSet<string>(["announcement", "applause", "break"], StringComparer.Ordinal);

    public const string LegacyProjectMessage = "Projekt aus älterer Version: bitte neu synchronisieren.";

    public static void Validate(ProjectDocument project, DraftDocument? draft = null)
    {
        RejectLegacyProject(project);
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

    /// <summary>True if the synchronization was computed by the Python predecessor. Its digests and file identities differ.</summary>
    public static bool IsLegacyProject(ProjectDocument project) =>
        project.Synchronization?.Recordings.Values.Any(sources => sources.Any(s => s.Identity?.IsLegacy == true)) == true;

    /// <summary>Rejects a project synchronized by the Python predecessor with a clear request to synchronize again.</summary>
    public static void RejectLegacyProject(ProjectDocument project)
    {
        if (IsLegacyProject(project))
            throw new ConcertDraftValidationException(LegacyProjectMessage);
    }

    /// <summary>The synchronization, if its timeline is complete and uses the known time base.</summary>
    internal static SyncReport RequireTimeline(ProjectDocument project)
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
                var current = SourceIdentity.TryRead(source.Path);
                // Without a recorded identity the file cannot be checked. Only a source that was missing at
                // synchronization time and is still missing may lack it, as in the predecessor.
                if (source.Identity is null && (SyncStatus.IsSafe(source.Status) || current is not null))
                    throw new ConcertDraftValidationException(LegacyProjectMessage);
                if (source.Identity != current)
                    throw new ConcertDraftValidationException($"Quelldatei geändert oder nicht verfügbar. Synchronisiere erneut: {source.Path}");
                if (SyncStatus.IsSafe(source.Status))
                    resolved[(recording, index)] = source;
            }
        }
        return resolved;
    }

    /// <summary>Sections cover the concert without gaps, cuts lie only over trimmable sections. Returns the kept intervals.</summary>
    internal static List<(int Start, int End)> ValidateTimeline(DraftDocument draft, SyncReport report)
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

    private static bool IsApprovedGapReplacement(MasterAudioSegment segment, List<MasterAudioGap> gaps) =>
        segment.Gap is { } gapId
        && gaps.Any(gap => gap.Id == gapId
            && gap.StartFrame == segment.StartFrame && gap.EndFrame == segment.EndFrame
            && gap.ApprovedCandidate is { } approved
            && gap.Candidates.Any(candidate => candidate.Id == approved
                && candidate.Recording == segment.Recording
                && candidate.SourceIndex == segment.SourceIndex
                && candidate.StreamIndex == segment.StreamIndex
                && candidate.StartFrame == segment.StartFrame
                && candidate.EndFrame == segment.EndFrame));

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

    internal static void CheckSpan(int first, int last, SyncReport report)
    {
        if (first < report.StartFrame || first >= last || last > report.EndFrame)
            throw new ConcertDraftValidationException("Wähle einen gültigen Zeitbereich innerhalb des Konzerts.", first);
    }
}
