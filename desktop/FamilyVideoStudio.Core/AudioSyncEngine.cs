using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FamilyVideoStudio.Core;

/// <summary>Outcome of a synchronization for the draft: whether it changed, and what could not be carried over.</summary>
public sealed record ResyncResult(bool DraftChanged, IReadOnlyList<string> Discarded);

public static class AudioSyncEngine
{
    private const int Fps = ConcertDraftValidator.Fps;
    private const int SampleRate = 8000;
    private const int HopSamples = 160; // 20 ms -> 50 Hz envelope
    private const double EnvelopeRate = SampleRate / (double)HopSamples; // 50.0 Hz
    private const double FrameSlack = 0.00001; // as FRAME_SLACK in the predecessor

    public static async Task<ProjectDocument> CreateAndSynchronizeAsync(
        string name,
        string profile,
        IReadOnlyList<(string Name, List<string> Sources)> recordings,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Ein Projektname ist erforderlich.");
        if (recordings.Count == 0 || recordings.All(r => r.Sources.Count == 0))
            throw new InvalidOperationException("Füge mindestens eine Aufnahme mit Quelldateien hinzu.");

        var project = new ProjectDocument
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name.Trim(),
            Profile = string.IsNullOrWhiteSpace(profile) ? "konzert" : profile,
            Recordings = recordings
                .Where(r => r.Sources.Count > 0)
                .Select(r => new RecordingEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = r.Name.Trim(),
                    Sources = r.Sources.ToList(),
                })
                .ToList(),
        };

        await SynchronizeProjectAsync(project, progress, cancellationToken);
        return project;
    }

    /// <summary>
    /// Synchronizes all source files and carries the draft over to the new timeline. The project is changed only at
    /// the end and all at once. The result says whether the draft changed and what had to be discarded.
    /// </summary>
    public static async Task<ResyncResult> SynchronizeProjectAsync(
        ProjectDocument project,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken ct = default)
    {
        var totalFiles = Math.Max(1, project.Recordings.Sum(r => r.Sources.Count));
        var probed = new Dictionary<string, List<ProbeResult>>(StringComparer.Ordinal);
        var doneFiles = 0;

        // 1. Probe all source files via ffprobe.
        foreach (var rec in project.Recordings)
        {
            var list = new List<ProbeResult>();
            foreach (var src in rec.Sources)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new AnalysisProgress(1, 2, $"Prüfe {rec.Name}", doneFiles / (double)totalFiles * 100.0, doneFiles, totalFiles));
                list.Add(await MediaProbe.ProbeAsync(src, ct));
                doneFiles++;
            }
            probed[rec.Id] = list;
        }
        progress?.Report(new AnalysisProgress(1, 2, "Dateiprüfung", 100, totalFiles, totalFiles));

        // 2. Pick master recording: the chosen preferred audio source, otherwise the suggestion
        //    (longest total readable duration with audio, fallback longest readable).
        var suggestedId = project.Recordings
            .OrderByDescending(r => probed[r.Id].Where(p => p.Error is null && p.AudioStreamIndex.HasValue).Sum(p => p.Duration))
            .ThenByDescending(r => probed[r.Id].Where(p => p.Error is null).Sum(p => p.Duration))
            .First().Id;
        string masterId = project.Master is not null && probed.ContainsKey(project.Master)
            ? project.Master
            : suggestedId;
        project.Master = masterId;

        var reportRecordings = new Dictionary<string, List<SyncSourceReport>>(StringComparer.Ordinal);

        // 3. Build reference timeline from master recording (sequentially concatenated).
        var masterReports = new List<SyncSourceReport>();
        var masterCursorSec = 0.0;
        var masterComplete = true;
        for (var i = 0; i < probed[masterId].Count; i++)
        {
            var p = probed[masterId][i];
            if (p.Error is not null)
            {
                masterComplete = false;
                masterReports.Add(new SyncSourceReport
                {
                    SourceIndex = i, Path = p.Path, Status = SyncStatus.Uncertain, Reason = p.Error,
                });
                break;
            }
            var (audioStream, audioError) = ResolveAudioStream(p, SettingFor(project, masterId, p.Path));
            masterReports.Add(new SyncSourceReport
            {
                SourceIndex = i,
                Path = p.Path,
                Status = SyncStatus.Reference,
                Duration = p.Duration,
                OffsetSeconds = masterCursorSec,
                Rate = 1.0,
                Video = Cover(p.VideoStreamIndex, masterCursorSec, 1.0, p.Duration),
                Audio = Cover(audioStream, masterCursorSec, 1.0, p.Duration),
                AudioError = audioError,
                AudioStreams = AudioStreamsOf(p),
            });
            masterCursorSec += p.Duration;
        }
        reportRecordings[masterId] = masterReports;

        var minFrame = 0;
        var maxFrame = Math.Max(1, (int)Math.Round(masterCursorSec * Fps));

        // 4. Place additional cameras: manual sync points win, otherwise audio envelope cross-correlation.
        var otherRecordings = project.Recordings.Where(r => r.Id != masterId).ToList();
        double[]? masterEnvelope = null;
        var otherTotal = Math.Max(1, otherRecordings.Sum(r => probed[r.Id].Count));
        var otherDone = 0;
        foreach (var rec in otherRecordings)
        {
            var list = new List<SyncSourceReport>();
            for (var i = 0; i < probed[rec.Id].Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var p = probed[rec.Id][i];
                progress?.Report(new AnalysisProgress(2, 2, $"Synchronisiere {rec.Name}",
                    10 + otherDone / (double)otherTotal * 90.0, otherDone, otherTotal));
                otherDone++;

                var setting = SettingFor(project, rec.Id, p.Path);
                var (audioStream, audioError) = p.Error is null ? ResolveAudioStream(p, setting) : (null, null);
                var result = new SyncSourceReport
                {
                    SourceIndex = i, Path = p.Path, Status = SyncStatus.Uncertain, Duration = p.Duration,
                    AudioError = audioError, AudioStreams = p.Error is null ? AudioStreamsOf(p) : null,
                };
                list.Add(result);

                if (p.Error is not null)
                {
                    result.Reason = p.Error;
                    continue;
                }

                double offsetSec, rate;
                if (setting is { Anchors.Count: > 0 })
                {
                    var anchors = setting.Anchors.OrderBy(a => a.SourceSeconds).ToList();
                    if (anchors[^1].SourceSeconds > p.Duration)
                    {
                        result.Reason = "Ein manueller Synchronpunkt liegt außerhalb der Quelldatei.";
                        continue;
                    }
                    (offsetSec, rate) = ManualMapping(anchors);
                    result.Status = SyncStatus.Manual;
                    result.Anchors = anchors.Select(a => a.Clone()).ToList();
                }
                else
                {
                    if (audioStream is null)
                    {
                        result.Reason = audioError ?? "Keine Tonspur für automatische Synchronisation vorhanden.";
                        continue;
                    }
                    if (masterCursorSec <= 0)
                    {
                        result.Reason = "Die bevorzugte Tonquelle hat keine lesbare Zeitbasis.";
                        continue;
                    }
                    if (masterEnvelope is null)
                    {
                        progress?.Report(new AnalysisProgress(2, 2, "Master-Ton-Hüllkurve", 5, 0, masterCursorSec));
                        masterEnvelope = await BuildConcatenatedEnvelopeAsync(masterReports, masterCursorSec, ct);
                    }
                    if (masterEnvelope.Length < 50)
                    {
                        result.Reason = "Keine Tonspur für automatische Synchronisation vorhanden.";
                        continue;
                    }
                    var srcEnv = await ExtractEnvelopeAsync(p.Path, audioStream.Value, ct);
                    var alignment = AlignWithEvidence(masterEnvelope, srcEnv);
                    result.OffsetSeconds = alignment.OffsetSeconds;
                    if (!alignment.Matched)
                    {
                        result.Reason = $"Keine eindeutige gemeinsame Tonstelle gefunden (Korrelation {alignment.Confidence:0.00}).";
                        continue;
                    }
                    (offsetSec, rate) = (alignment.OffsetSeconds, alignment.Rate);
                    result.Status = SyncStatus.Aligned;
                    // The matched windows bound the audio evidence; replacement audio is only offered between them.
                    result.Anchors = [.. new[] { alignment.EvidenceStart, alignment.EvidenceEnd }.Select(local => new SyncAnchor
                    {
                        SourceSeconds = Math.Round(local, 6),
                        ProjectSeconds = Math.Round(offsetSec + rate * local, 6),
                        Correlation = Math.Round(alignment.Confidence, 3),
                    })];
                }

                result.OffsetSeconds = offsetSec;
                result.Rate = rate;
                result.Video = Cover(p.VideoStreamIndex, offsetSec, rate, p.Duration);
                result.Audio = Cover(audioStream, offsetSec, rate, p.Duration);
                foreach (var track in new[] { result.Video, result.Audio })
                {
                    if (track is null) continue;
                    minFrame = Math.Min(minFrame, track.StartFrame);
                    maxFrame = Math.Max(maxFrame, track.EndFrame);
                }
            }
            reportRecordings[rec.Id] = list;
        }
        progress?.Report(new AnalysisProgress(2, 2, "Synchronisation abgeschlossen", 100, masterCursorSec, masterCursorSec));

        foreach (var source in reportRecordings.Values.SelectMany(list => list))
            source.Identity = SourceIdentity.TryRead(source.Path);

        var syncReport = new SyncReport
        {
            Fps = Fps,
            StartFrame = minFrame,
            EndFrame = maxFrame,
            DurationFrames = maxFrame - minFrame,
            Master = masterId,
            SuggestedMaster = suggestedId,
            MasterTimelineComplete = masterComplete,
            Recordings = reportRecordings,
        };
        syncReport.MasterAudio = MasterAudioPlan(syncReport, project.Synchronization);

        // Compute everything first, then assign: a failure leaves the project untouched.
        var previous = project.Draft;
        var (draft, discarded) = previous is not null
            && previous.SyncDigest == ConcertDraftEngine.ComputeSyncDigest(syncReport)
            && previous.Digest == ConcertDraftEngine.ComputeDraftDigest(previous)
                ? (previous, [])
                : ConcertDraftEngine.CarryOver(project, syncReport, previous);
        var changed = previous is null || draft.Digest != previous.Digest;

        project.Synchronization = syncReport;
        project.Draft = draft;
        if (changed)
            project.ExportApproval = null;
        return new ResyncResult(changed, discarded);
    }

    /// <summary>
    /// Sets a manual sync point: <paramref name="sourceSeconds"/> in the source file plays at
    /// <paramref name="projectSeconds"/> in project time. One point fixes the offset, two also the drift.
    /// A third point replaces the existing point nearest in source time. Run the synchronization afterwards.
    /// </summary>
    public static void SetSyncPoint(ProjectDocument project, string recordingId, string path, double sourceSeconds, double projectSeconds)
    {
        RequireSource(project, recordingId, path);
        if (recordingId == project.Master)
            throw new InvalidOperationException("Die bevorzugte Tonquelle ist die Zeitbasis und braucht keine Synchronpunkte.");
        if (!IsValidSeconds(sourceSeconds) || !IsValidSeconds(projectSeconds))
            throw new InvalidOperationException("Synchronpunkte brauchen gültige, nichtnegative Sekundenwerte.");

        var setting = SettingFor(project, recordingId, path);
        var anchors = setting?.Anchors.Select(a => a.Clone()).ToList() ?? [];
        var point = new SyncAnchor { SourceSeconds = sourceSeconds, ProjectSeconds = projectSeconds };
        var same = anchors.FindIndex(a => Math.Abs(a.SourceSeconds - sourceSeconds) < 1.0 / Fps);
        if (same >= 0)
            anchors[same] = point;
        else if (anchors.Count >= 2)
            anchors[anchors.Select((a, i) => (Distance: Math.Abs(a.SourceSeconds - sourceSeconds), i)).Min().i] = point;
        else
            anchors.Add(point);
        anchors = anchors.OrderBy(a => a.SourceSeconds).ToList();

        if (anchors.Count == 2)
        {
            var span = anchors[1].SourceSeconds - anchors[0].SourceSeconds;
            var projectSpan = anchors[1].ProjectSeconds - anchors[0].ProjectSeconds;
            if (span <= 0 || projectSpan < 0.5 * span || projectSpan > 2 * span)
                throw new InvalidOperationException("Die zwei Synchronpunkte müssen vorwärts laufen und eine gültige Drift ergeben.");
        }
        UpdateSetting(project, recordingId, path, s => s.Anchors = anchors);
    }

    public static void ClearSyncPoints(ProjectDocument project, string recordingId, string path)
    {
        RequireSource(project, recordingId, path);
        UpdateSetting(project, recordingId, path, s => s.Anchors = []);
    }

    /// <summary>Selects the audio stream of a source file; <c>null</c> means the first audio stream.</summary>
    public static void SetAudioStream(ProjectDocument project, string recordingId, string path, int? streamIndex)
    {
        RequireSource(project, recordingId, path);
        if (streamIndex is < 0)
            throw new InvalidOperationException("Die gewählte Tonspur braucht eine gültige Stream-Kennung.");
        UpdateSetting(project, recordingId, path, s => s.AudioStream = streamIndex);
    }

    /// <summary>
    /// Chooses the preferred audio source. The sync settings stay, as in the predecessor: the synchronization
    /// ignores the manual points of the new time base and uses them again when it stops being the time base.
    /// </summary>
    public static void SetMaster(ProjectDocument project, string recordingId)
    {
        if (project.Recordings.All(r => r.Id != recordingId))
            throw new InvalidOperationException("Die bevorzugte Tonquelle muss eine vorhandene Aufnahme sein.");
        project.Master = recordingId;
    }

    /// <summary>The sync settings of one source file, or null.</summary>
    public static SyncSetting? SettingFor(ProjectDocument project, string recordingId, string path) =>
        project.SyncSettings?.FirstOrDefault(s => s.Recording == recordingId && s.Path == path);

    private static void UpdateSetting(ProjectDocument project, string recordingId, string path, Action<SyncSetting> update)
    {
        project.SyncSettings ??= [];
        var setting = SettingFor(project, recordingId, path);
        if (setting is null)
        {
            setting = new SyncSetting { Recording = recordingId, Path = path };
            project.SyncSettings.Add(setting);
        }
        update(setting);
        PruneSettings(project);
    }

    private static void PruneSettings(ProjectDocument project)
    {
        if (project.SyncSettings is null) return;
        project.SyncSettings = project.SyncSettings
            .Where(s => s.Anchors.Count > 0 || s.AudioStream is not null)
            .OrderBy(s => s.Recording, StringComparer.Ordinal)
            .ThenBy(s => s.Path, StringComparer.Ordinal)
            .ToList();
    }

    private static void RequireSource(ProjectDocument project, string recordingId, string path)
    {
        if (!project.Recordings.Any(r => r.Id == recordingId && r.Sources.Contains(path)))
            throw new InvalidOperationException("Die Quelldatei gehört nicht zu dieser Aufnahme.");
    }

    private static bool IsValidSeconds(double value) => double.IsFinite(value) && value is >= 0 and <= 1e9;

    private static (double Offset, double Rate) ManualMapping(IReadOnlyList<SyncAnchor> anchors)
    {
        var first = anchors[0];
        var rate = 1.0;
        if (anchors.Count >= 2)
        {
            var last = anchors[^1];
            rate = (last.ProjectSeconds - first.ProjectSeconds) / (last.SourceSeconds - first.SourceSeconds);
        }
        return (first.ProjectSeconds - rate * first.SourceSeconds, rate);
    }

    private static (int? Stream, string? Error) ResolveAudioStream(ProbeResult probe, SyncSetting? setting)
    {
        var streams = AudioStreamsOf(probe);
        if (setting?.AudioStream is int selected)
            return streams.Contains(selected)
                ? (selected, null)
                : (null, $"Die gewählte Tonspur {selected} ist nicht verfügbar.");
        return probe.AudioStreamIndex is int first ? (first, null) : (null, "Keine Tonspur vorhanden.");
    }

    private static List<int> AudioStreamsOf(ProbeResult probe) =>
        probe.AudioStreams?.ToList() ?? (probe.AudioStreamIndex is int index ? [index] : []);

    private static TrackCoverage? Cover(int? streamIndex, double offsetSeconds, double rate, double duration)
    {
        if (streamIndex is null) return null;
        var f0 = (int)Math.Round(offsetSeconds * Fps);
        var f1 = Math.Max(f0 + 1, (int)Math.Round((offsetSeconds + duration * rate) * Fps));
        return new TrackCoverage { StreamIndex = streamIndex.Value, StartFrame = f0, EndFrame = f1 };
    }

    /// <summary>
    /// Builds the master audio plan like the Python precursor: reference segments of the preferred
    /// audio source, gaps where it has no sound, and synchronized replacement candidates per gap.
    /// Gap and candidate IDs derive from the frames and the candidate's time mapping, so a confirmation
    /// from <paramref name="previous"/> survives only while that synchronization is unchanged.
    /// </summary>
    private static MasterAudioReport MasterAudioPlan(SyncReport report, SyncReport? previous)
    {
        var segments = new List<MasterAudioSegment>();
        var alternatives = new List<(MasterAudioSegment Clip, string Key)>();
        foreach (var (recording, sources) in report.Recordings)
        {
            foreach (var src in sources)
            {
                if (src.Audio is null) continue;
                var clip = new MasterAudioSegment
                {
                    StartFrame = src.Audio.StartFrame, EndFrame = src.Audio.EndFrame, Recording = recording,
                    SourceIndex = src.SourceIndex, StreamIndex = src.Audio.StreamIndex,
                };
                if (recording == report.Master)
                {
                    clip.Kind = "reference";
                    segments.Add(clip);
                }
                else if (SyncStatus.IsSafe(src.Status))
                {
                    if (src.Status == SyncStatus.Aligned)
                    {
                        // Automatic evidence must bracket the proposed replacement (project_sync.py master_audio_plan).
                        if (src.Anchors is not { Count: > 0 } anchors) continue;
                        clip.StartFrame = Math.Max(clip.StartFrame, (int)Math.Ceiling(anchors[0].ProjectSeconds * Fps - FrameSlack));
                        clip.EndFrame = Math.Min(clip.EndFrame, (int)Math.Floor(anchors[^1].ProjectSeconds * Fps + FrameSlack));
                        if (clip.EndFrame <= clip.StartFrame) continue;
                    }
                    var key = string.Join('|', recording, src.SourceIndex, src.Audio.StreamIndex, src.Path,
                        src.OffsetSeconds.ToString("R", CultureInfo.InvariantCulture), src.Rate.ToString("R", CultureInfo.InvariantCulture));
                    alternatives.Add((clip, key));
                }
            }
        }
        segments = segments.OrderBy(s => s.StartFrame).ToList();

        var gaps = new List<MasterAudioGap>();
        var position = report.StartFrame;
        foreach (var (start, end) in segments.Select(s => (s.StartFrame, s.EndFrame)).Append((report.EndFrame, report.EndFrame)))
        {
            if (start > position)
                gaps.AddRange(ReplacementGaps(position, start, alternatives));
            position = Math.Max(position, end);
        }

        var approvals = previous?.MasterAudio.Gaps
            .Where(g => g.ApprovedCandidate is not null)
            .ToDictionary(g => g.Id, g => g.ApprovedCandidate!) ?? [];
        foreach (var gap in gaps)
        {
            if (approvals.TryGetValue(gap.Id, out var approved) && gap.Candidates.FirstOrDefault(c => c.Id == approved) is { } candidate)
            {
                gap.ApprovedCandidate = approved;
                segments.Add(ApprovedSegment(gap, candidate));
            }
        }
        return new MasterAudioReport { Segments = segments.OrderBy(s => s.StartFrame).ToList(), Gaps = gaps };
    }

    private static IEnumerable<MasterAudioGap> ReplacementGaps(int start, int end, List<(MasterAudioSegment Clip, string Key)> alternatives)
    {
        var covering = alternatives.Where(a => a.Clip.StartFrame < end && start < a.Clip.EndFrame).ToList();
        var complete = covering.Where(a => a.Clip.StartFrame <= start && end <= a.Clip.EndFrame).ToList();
        if (complete.Count > 0)
            covering = complete;
        var boundaries = covering
            .SelectMany(a => new[] { Math.Max(start, a.Clip.StartFrame), Math.Min(end, a.Clip.EndFrame) })
            .Append(start).Append(end)
            .Distinct().Order().ToList();
        for (var i = 0; i + 1 < boundaries.Count; i++)
        {
            var (first, last) = (boundaries[i], boundaries[i + 1]);
            var gapId = ShortHash($"gap|{first}|{last}");
            var candidates = covering
                .Where(a => a.Clip.StartFrame <= first && last <= a.Clip.EndFrame)
                .Select(a =>
                {
                    var candidate = a.Clip.Clone();
                    candidate.StartFrame = first;
                    candidate.EndFrame = last;
                    candidate.Kind = "replacement";
                    candidate.Id = ShortHash($"candidate|{gapId}|{a.Key}");
                    return candidate;
                })
                .ToList();
            yield return new MasterAudioGap { Id = gapId, StartFrame = first, EndFrame = last, Candidates = candidates };
        }
    }

    /// <summary>
    /// Confirms a replacement candidate for a gap of the preferred audio source. Only then does the
    /// master audio use it. The draft audio is rebuilt and an export approval is withdrawn.
    /// </summary>
    public static void ConfirmReplacement(ProjectDocument project, string gapId, string candidateId)
    {
        var report = project.Synchronization ?? throw new InvalidOperationException("Berechne zuerst die Synchronisation.");
        var gap = report.MasterAudio.Gaps.FirstOrDefault(g => g.Id == gapId)
            ?? throw new InvalidOperationException("Der Tonabschnitt gehört nicht zur aktuellen Synchronisation.");
        var candidate = gap.Candidates.FirstOrDefault(c => c.Id == candidateId)
            ?? throw new InvalidOperationException("Wähle einen gültigen Ersatzabschnitt für diese Lücke.");

        gap.ApprovedCandidate = candidate.Id;
        report.MasterAudio.Segments = report.MasterAudio.Segments
            .Where(s => s.Gap != gap.Id)
            .Append(ApprovedSegment(gap, candidate))
            .OrderBy(s => s.StartFrame)
            .ToList();

        if (project.Draft is { } draft)
        {
            draft.SyncDigest = ConcertDraftEngine.ComputeSyncDigest(report);
            ConcertDraftEngine.FinalizeDraft(project, draft, report);
        }
        project.ExportApproval = null;
    }

    /// <summary>Tooltip text naming the uncertain source files of a recording and why; <c>null</c> if none.</summary>
    public static string? DescribeUncertainSources(SyncReport report, string recordingId)
    {
        var lines = (report.Recordings.GetValueOrDefault(recordingId) ?? [])
            .Where(s => s.Status == SyncStatus.Uncertain)
            .Select(s => $"{Path.GetFileName(s.Path)}: {s.Reason ?? "Keine sichere Zuordnung."}")
            .ToList();
        return lines.Count == 0 ? null : "Unsicher zugeordnet:\n" + string.Join('\n', lines);
    }

    /// <summary>
    /// Time spans of the uncertain source files of a recording on the timeline: the video span if known, otherwise the
    /// estimate from the best offset and the file duration. Clipped to the timeline; files without duration are skipped.
    /// </summary>
    public static List<FrameSpan> UncertainSpans(SyncReport report, string recordingId)
    {
        var spans = new List<FrameSpan>();
        foreach (var source in report.Recordings.GetValueOrDefault(recordingId) ?? [])
        {
            if (source.Status != SyncStatus.Uncertain) continue;
            var (start, end) = source.Video is { } video
                ? (video.StartFrame, video.EndFrame)
                : ((int)Math.Round(source.OffsetSeconds * report.Fps),
                   (int)Math.Round((source.OffsetSeconds + source.Duration * (source.Rate > 0 ? source.Rate : 1.0)) * report.Fps));
            start = Math.Max(start, report.StartFrame);
            end = Math.Min(end, report.EndFrame);
            if (start < end)
                spans.Add(new FrameSpan { StartFrame = start, EndFrame = end });
        }
        return spans;
    }

    private static MasterAudioSegment ApprovedSegment(MasterAudioGap gap, MasterAudioSegment candidate)
    {
        var segment = candidate.Clone();
        segment.Gap = gap.Id;
        return segment;
    }

    private static string ShortHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant();

    public static (bool Matched, double OffsetSeconds, double Rate, double Confidence) AlignEnvelope(
        double[] masterEnv, double[] sourceEnv)
    {
        var result = AlignWithEvidence(masterEnv, sourceEnv);
        return (result.Matched, result.OffsetSeconds, result.Rate, result.Confidence);
    }

    private sealed record Alignment(bool Matched, double OffsetSeconds, double Rate, double Confidence, double EvidenceStart = 0, double EvidenceEnd = 0);

    /// <summary>Like <see cref="AlignEnvelope"/>, plus the span in source seconds whose audio windows matched.</summary>
    private static Alignment AlignWithEvidence(double[] masterEnv, double[] sourceEnv)
    {
        if (masterEnv.Length < 40 || sourceEnv.Length < 40)
            return new(false, 0.0, 1.0, 0.0);

        // Pick a central anchor window (up to 25 s) from source to find coarse offset quickly!
        var anchorLen = Math.Min(sourceEnv.Length, (int)(25 * EnvelopeRate));
        var anchorStart = (sourceEnv.Length - anchorLen) / 2;

        // Coarse search at 5-bin (100 ms) stride across the full master timeline.
        var minLag = -anchorStart;
        var maxLag = masterEnv.Length - (anchorStart + anchorLen);
        if (maxLag < minLag)
            return new(false, 0.0, 1.0, 0.0);

        var bestLag = 0;
        var bestCorr = -1.0;
        var secondCorr = -1.0;
        var coarseScores = new List<(int Lag, double Corr)>();

        for (var lag = minLag; lag <= maxLag; lag += 5)
        {
            var corr = NormalizedCorrelation(masterEnv, sourceEnv, anchorStart, anchorLen, lag);
            coarseScores.Add((lag, corr));
            if (corr > bestCorr)
            {
                bestCorr = corr;
                bestLag = lag;
            }
        }

        // Refine at 1-bin (20 ms) resolution around bestLag.
        var refinedLag = bestLag;
        var refinedCorr = bestCorr;
        for (var lag = Math.Max(minLag, bestLag - 6); lag <= Math.Min(maxLag, bestLag + 6); lag++)
        {
            var corr = NormalizedCorrelation(masterEnv, sourceEnv, anchorStart, anchorLen, lag);
            if (corr > refinedCorr)
            {
                refinedCorr = corr;
                refinedLag = lag;
            }
        }

        // Find strongest runner-up far (> 1 s = 50 bins) from refinedLag to ensure uniqueness.
        foreach (var (lag, corr) in coarseScores)
        {
            if (Math.Abs(lag - refinedLag) > 50 && corr > secondCorr)
                secondCorr = corr;
        }

        var offsetSec = refinedLag / EnvelopeRate;
        var confident = refinedCorr >= 0.35 && (refinedCorr - Math.Max(0, secondCorr)) >= 0.12;
        if (!confident)
            return new(false, offsetSec, 1.0, refinedCorr);

        // Optional two-anchor clock-drift refinement on clips >= 60 s.
        var rate = 1.0;
        var evidenceStart = anchorStart / EnvelopeRate;
        var evidenceEnd = (anchorStart + anchorLen) / EnvelopeRate;
        if (sourceEnv.Length >= (int)(60 * EnvelopeRate))
        {
            var win = (int)(12 * EnvelopeRate);
            var earlyPos = (int)(2 * EnvelopeRate);
            var latePos = sourceEnv.Length - win - (int)(2 * EnvelopeRate);
            if (latePos > earlyPos + (int)(30 * EnvelopeRate))
            {
                var (earlyLag, earlyC) = RefineLocal(masterEnv, sourceEnv, earlyPos, win, refinedLag, 20);
                var (lateLag, lateC) = RefineLocal(masterEnv, sourceEnv, latePos, win, refinedLag, 20);
                if (earlyC >= 0.35 && lateC >= 0.35)
                {
                    var span = (latePos - earlyPos) / EnvelopeRate;
                    var projSpan = (latePos + lateLag - (earlyPos + earlyLag)) / EnvelopeRate;
                    var candidateRate = projSpan / span;
                    if (candidateRate is >= 0.995 and <= 1.005)
                    {
                        rate = candidateRate;
                        offsetSec = (earlyPos + earlyLag) / EnvelopeRate - rate * (earlyPos / EnvelopeRate);
                        evidenceStart = Math.Min(evidenceStart, earlyPos / EnvelopeRate);
                        evidenceEnd = Math.Max(evidenceEnd, (latePos + win) / EnvelopeRate);
                    }
                }
            }
        }

        return new(true, offsetSec, rate, refinedCorr, evidenceStart, evidenceEnd);
    }

    private static (int Lag, double Corr) RefineLocal(double[] master, double[] source, int anchorStart, int len, int centerLag, int radius)
    {
        var bestLag = centerLag;
        var bestCorr = -1.0;
        for (var lag = centerLag - radius; lag <= centerLag + radius; lag++)
        {
            var corr = NormalizedCorrelation(master, source, anchorStart, len, lag);
            if (corr > bestCorr)
            {
                bestCorr = corr;
                bestLag = lag;
            }
        }
        return (bestLag, bestCorr);
    }

    private static double NormalizedCorrelation(double[] master, double[] source, int anchorStart, int len, int lag)
    {
        var mStart = anchorStart + lag;
        if (mStart < 0 || mStart + len > master.Length) return -1.0;

        double sumA = 0, sumB = 0;
        for (var i = 0; i < len; i++)
        {
            sumA += master[mStart + i];
            sumB += source[anchorStart + i];
        }
        var meanA = sumA / len;
        var meanB = sumB / len;

        double num = 0, denA = 0, denB = 0;
        for (var i = 0; i < len; i++)
        {
            var da = master[mStart + i] - meanA;
            var db = source[anchorStart + i] - meanB;
            num += da * db;
            denA += da * da;
            denB += db * db;
        }
        var denom = Math.Sqrt(denA * denB);
        return denom > 1e-9 ? num / denom : 0.0;
    }

    private static async Task<double[]> BuildConcatenatedEnvelopeAsync(
        List<SyncSourceReport> masterReports, double totalSec, CancellationToken ct)
    {
        var totalBins = Math.Max(1, (int)Math.Ceiling(totalSec * EnvelopeRate));
        var combined = new double[totalBins];
        foreach (var src in masterReports)
        {
            if (src.Audio is null || !File.Exists(src.Path)) continue;
            var env = await ExtractEnvelopeAsync(src.Path, src.Audio.StreamIndex, ct);
            var startBin = Math.Max(0, (int)Math.Round(src.OffsetSeconds * EnvelopeRate));
            for (var i = 0; i < env.Length && startBin + i < combined.Length; i++)
                combined[startBin + i] = env[i];
        }
        return combined;
    }

    private static async Task<double[]> ExtractEnvelopeAsync(string path, int streamIndex, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
        {
            "-v", "error", "-nostdin", "-protocol_whitelist", "file",
            "-i", path, "-map", $"0:{streamIndex}", "-vn",
            "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "-"
        })
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("ffmpeg wurde nicht gefunden.");
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

        using var ms = new MemoryStream();
        var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(copyTask, errTask);
        await proc.WaitForExitAsync(ct);

        var bytes = ms.ToArray();
        var totalSamples = bytes.Length / 2;
        var bins = totalSamples / HopSamples;
        var env = new double[bins];
        for (var b = 0; b < bins; b++)
        {
            double sumSq = 0;
            var baseIdx = b * HopSamples;
            for (var s = 0; s < HopSamples; s++)
            {
                var v = BitConverter.ToInt16(bytes, (baseIdx + s) * 2) / 32768.0;
                sumSq += v * v;
            }
            env[b] = Math.Log10(1.0 + 50.0 * Math.Sqrt(sumSq / HopSamples));
        }
        return env;
    }
}
