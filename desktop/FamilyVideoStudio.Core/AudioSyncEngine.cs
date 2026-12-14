using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FamilyVideoStudio.Core;

public static class AudioSyncEngine
{
    private const int Fps = 25;
    private const int SampleRate = 8000;
    private const int HopSamples = 160; // 20 ms -> 50 Hz envelope
    private const double EnvelopeRate = SampleRate / (double)HopSamples; // 50.0 Hz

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

    public static async Task SynchronizeProjectAsync(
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

        // 2. Pick master recording (longest total readable duration with audio, fallback longest readable).
        string masterId = project.Master is not null && probed.ContainsKey(project.Master)
            ? project.Master
            : project.Recordings
                .OrderByDescending(r => probed[r.Id].Where(p => p.Error is null && p.AudioStreamIndex.HasValue).Sum(p => p.Duration))
                .ThenByDescending(r => probed[r.Id].Where(p => p.Error is null).Sum(p => p.Duration))
                .First().Id;
        project.Master = masterId;

        var reportRecordings = new Dictionary<string, List<SyncSourceReport>>(StringComparer.Ordinal);
        var masterAudioSegments = new List<MasterAudioSegment>();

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
                    SourceIndex = i, Path = p.Path, Status = "uncertain", Reason = p.Error,
                });
                break;
            }
            var f0 = (int)Math.Round(masterCursorSec * Fps);
            var f1 = Math.Max(f0 + 1, (int)Math.Round((masterCursorSec + p.Duration) * Fps));
            masterReports.Add(new SyncSourceReport
            {
                SourceIndex = i,
                Path = p.Path,
                Status = "reference",
                Duration = p.Duration,
                OffsetSeconds = masterCursorSec,
                Rate = 1.0,
                Video = p.VideoStreamIndex.HasValue ? new TrackCoverage { StreamIndex = p.VideoStreamIndex.Value, StartFrame = f0, EndFrame = f1 } : null,
                Audio = p.AudioStreamIndex.HasValue ? new TrackCoverage { StreamIndex = p.AudioStreamIndex.Value, StartFrame = f0, EndFrame = f1 } : null,
            });
            if (p.AudioStreamIndex.HasValue)
            {
                masterAudioSegments.Add(new MasterAudioSegment
                {
                    StartFrame = f0, EndFrame = f1, Recording = masterId,
                    SourceIndex = i, StreamIndex = p.AudioStreamIndex.Value, Kind = "reference",
                });
            }
            masterCursorSec += p.Duration;
        }
        reportRecordings[masterId] = masterReports;

        var minFrame = 0;
        var maxFrame = Math.Max(1, (int)Math.Round(masterCursorSec * Fps));

        // 4. For additional cameras (if any), align via audio envelope cross-correlation!
        var otherRecordings = project.Recordings.Where(r => r.Id != masterId).ToList();
        if (otherRecordings.Count > 0 && masterCursorSec > 0)
        {
            progress?.Report(new AnalysisProgress(2, 2, "Master-Ton-Hüllkurve", 5, 0, masterCursorSec));
            var masterEnvelope = await BuildConcatenatedEnvelopeAsync(masterReports, masterCursorSec, ct);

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

                    if (p.Error is not null || !p.AudioStreamIndex.HasValue || masterEnvelope.Length < 50)
                    {
                        list.Add(new SyncSourceReport
                        {
                            SourceIndex = i, Path = p.Path, Status = "uncertain",
                            Duration = p.Duration,
                            Reason = p.Error ?? "Keine Tonspur für automatische Synchronisation vorhanden.",
                        });
                        otherDone++;
                        continue;
                    }

                    var srcEnv = await ExtractEnvelopeAsync(p.Path, p.AudioStreamIndex.Value, ct);
                    var (matched, offsetSec, rate, confidence) = AlignEnvelope(masterEnvelope, srcEnv);
                    if (matched)
                    {
                        var f0 = (int)Math.Round(offsetSec * Fps);
                        var f1 = Math.Max(f0 + 1, (int)Math.Round((offsetSec + p.Duration * rate) * Fps));
                        minFrame = Math.Min(minFrame, f0);
                        maxFrame = Math.Max(maxFrame, f1);
                        list.Add(new SyncSourceReport
                        {
                            SourceIndex = i,
                            Path = p.Path,
                            Status = "aligned",
                            Duration = p.Duration,
                            OffsetSeconds = offsetSec,
                            Rate = rate,
                            Video = p.VideoStreamIndex.HasValue ? new TrackCoverage { StreamIndex = p.VideoStreamIndex.Value, StartFrame = f0, EndFrame = f1 } : null,
                            Audio = new TrackCoverage { StreamIndex = p.AudioStreamIndex.Value, StartFrame = f0, EndFrame = f1 },
                        });
                    }
                    else
                    {
                        list.Add(new SyncSourceReport
                        {
                            SourceIndex = i, Path = p.Path, Status = "uncertain",
                            Duration = p.Duration, OffsetSeconds = offsetSec, Rate = 1.0,
                            Reason = $"Keine eindeutige gemeinsame Tonstelle gefunden (Korrelation {confidence:0.00}).",
                        });
                    }
                    otherDone++;
                }
                reportRecordings[rec.Id] = list;
            }
        }
        progress?.Report(new AnalysisProgress(2, 2, "Synchronisation abgeschlossen", 100, masterCursorSec, masterCursorSec));

        var syncReport = new SyncReport
        {
            Fps = Fps,
            StartFrame = minFrame,
            EndFrame = maxFrame,
            DurationFrames = maxFrame - minFrame,
            Master = masterId,
            SuggestedMaster = masterId,
            MasterTimelineComplete = masterComplete,
            Recordings = reportRecordings,
            MasterAudio = new MasterAudioReport { Segments = masterAudioSegments },
        };
        project.Synchronization = syncReport;

        var syncDigest = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(syncReport)))).ToLowerInvariant();
        var direction = new DirectionSpec { ShotFrames = 8 * Fps, Preferred = [masterId] };
        var video = ConcertDraftEngine.PlanVideo(project, direction);
        var audio = ConcertDraftEngine.BuildMasterAudio(syncReport);
        var warnings = video.Where(v => v.Recording is null)
            .Select(v => new WarningSpan { Kind = "video", StartFrame = v.StartFrame, EndFrame = v.EndFrame })
            .Concat(audio.Where(a => a.Recording is null)
                .Select(a => new WarningSpan { Kind = "audio", StartFrame = a.StartFrame, EndFrame = a.EndFrame }))
            .ToList();

        var draft = new DraftDocument
        {
            SyncDigest = syncDigest,
            Direction = direction,
            Sections = [new SectionSpan { StartFrame = minFrame, EndFrame = maxFrame, Kind = "protected" }],
            Cuts = [],
            Brightness = new Dictionary<string, int>(StringComparer.Ordinal),
            Video = video,
            Audio = audio,
            Warnings = warnings,
        };
        draft.Digest = ConcertDraftEngine.ComputeDraftDigest(draft);
        project.Draft = draft;
        project.ExportApproval = null;
    }

    public static (bool Matched, double OffsetSeconds, double Rate, double Confidence) AlignEnvelope(
        double[] masterEnv, double[] sourceEnv)
    {
        if (masterEnv.Length < 40 || sourceEnv.Length < 40)
            return (false, 0.0, 1.0, 0.0);

        // Pick a central anchor window (up to 25 s) from source to find coarse offset quickly!
        var anchorLen = Math.Min(sourceEnv.Length, (int)(25 * EnvelopeRate));
        var anchorStart = (sourceEnv.Length - anchorLen) / 2;

        // Coarse search at 5-bin (100 ms) stride across the full master timeline.
        var minLag = -anchorStart;
        var maxLag = masterEnv.Length - (anchorStart + anchorLen);
        if (maxLag < minLag)
            return (false, 0.0, 1.0, 0.0);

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
            return (false, offsetSec, 1.0, refinedCorr);

        // Optional two-anchor clock-drift refinement on clips >= 60 s.
        var rate = 1.0;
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
                    }
                }
            }
        }

        return (true, offsetSec, rate, refinedCorr);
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
