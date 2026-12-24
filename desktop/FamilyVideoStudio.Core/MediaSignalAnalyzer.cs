using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FamilyVideoStudio.Core;

public sealed record AnalysisProgress(
    int StepIndex,
    int TotalSteps,
    string Label,
    double Percent,
    double ProcessedSeconds,
    double TotalSeconds)
{
    public string FormatText()
    {
        var pct = Math.Clamp((int)Math.Round(Percent), 0, 100);
        return $"{StepIndex}/{TotalSteps} {Label} · {pct} % ({FormatDuration(ProcessedSeconds)} / {FormatDuration(TotalSeconds)})";
    }

    private static string FormatDuration(double seconds)
    {
        var total = Math.Max(0, (int)Math.Round(seconds));
        if (total >= 3600)
            return $"{total / 3600}:{(total % 3600) / 60:00}:{total % 60:00} h";
        if (total >= 60)
            return $"{total / 60}:{total % 60:00} min";
        return $"{total} s";
    }
}

public sealed record AudioBin(
    int StartFrame,
    int EndFrame,
    double Energy,
    double Onset,
    double SpeechActivity);

public sealed record VideoSample(
    int Frame,
    double Sharpness,
    double Stability,
    double Exposure,
    double Score,
    double SceneDelta = 0.0,
    double FaceScore = 0.0);

public sealed record MediaSignalAnalysis(
    string SyncDigest,
    int Fps,
    int StartFrame,
    int EndFrame,
    IReadOnlyList<AudioBin> AudioBins,
    IReadOnlyDictionary<string, IReadOnlyList<VideoSample>> VideoByRecording);

public static class MediaSignalAnalyzer
{
    private const int AudioSampleRate = 8000;
    private const int AudioBinFrames = 5; // 0.2s at 25fps
    private const int ThumbWidth = 128;
    private const int ThumbHeight = 72;
    // Frames for face detection; the 128x72 thumbnails are box-averaged from them (factor 5 each way).
    private const int FaceFrameWidth = ThumbWidth * 5;
    private const int FaceFrameHeight = ThumbHeight * 5;

    /// <summary>Bump when the analysis method changes, so stored results from the old method are ignored.</summary>
    private const int CacheFormatVersion = 3; // 2: speech from syllable rhythm and pauses; 3: face score per video sample

    private sealed record CachedAnalysis(int FormatVersion, MediaSignalAnalysis Analysis);

    public static string CachePath(string projectsDirectory, string projectId) =>
        Path.Combine(projectsDirectory, $"{projectId}.signal-analysis.json");

    /// <summary>The stored analysis of this project, or null if it is missing, broken or belongs to another synchronization.</summary>
    public static MediaSignalAnalysis? TryLoadCached(string projectsDirectory, string projectId, string syncDigest)
    {
        var path = CachePath(projectsDirectory, projectId);
        if (!File.Exists(path)) return null;
        try
        {
            var cached = JsonSerializer.Deserialize<CachedAnalysis>(File.ReadAllText(path));
            return cached is { FormatVersion: CacheFormatVersion } && cached.Analysis.SyncDigest == syncDigest
                ? cached.Analysis
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    public static void SaveCached(string projectsDirectory, string projectId, MediaSignalAnalysis analysis)
    {
        Directory.CreateDirectory(projectsDirectory);
        var path = CachePath(projectsDirectory, projectId);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(new CachedAnalysis(CacheFormatVersion, analysis)), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { }
        }
    }

    public static async Task<MediaSignalAnalysis> AnalyzeAsync(
        ProjectDocument project,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var report = project.Synchronization
            ?? throw new InvalidOperationException("Das Projekt ist noch nicht synchronisiert.");
        var draft = project.Draft
            ?? throw new InvalidOperationException("Das Projekt hat noch keinen Schnittentwurf.");

        var totalSteps = 1 + project.Recordings.Count;
        var audioBins = await AnalyzeMasterAudioAsync(report, 1, totalSteps, progress, cancellationToken);

        var videoMap = new Dictionary<string, IReadOnlyList<VideoSample>>(StringComparer.Ordinal);
        for (var i = 0; i < project.Recordings.Count; i++)
        {
            var rec = project.Recordings[i];
            var samples = await AnalyzeRecordingVideoAsync(report, rec.Id, rec.Name, i + 2, totalSteps, progress, cancellationToken);
            videoMap[rec.Id] = samples;
        }

        return new MediaSignalAnalysis(
            draft.SyncDigest,
            report.Fps,
            report.StartFrame,
            report.EndFrame,
            audioBins,
            videoMap);
    }

    private static async Task<IReadOnlyList<AudioBin>> AnalyzeMasterAudioAsync(
        SyncReport report, int stepIndex, int totalSteps, IProgress<AnalysisProgress>? progress, CancellationToken ct)
    {
        var totalFrames = Math.Max(1, report.EndFrame - report.StartFrame);
        var binCount = (totalFrames + AudioBinFrames - 1) / AudioBinFrames;
        var energy = new double[binCount];
        // Speech-band power (300–3400 Hz) at 100 frames per second, for the syllable/pause speech feature.
        var speechBandEnvelope = new double[binCount * SpeechFeature.FramesPerBin];

        var segments = ConcertDraftEngine.BuildMasterAudio(report);
        var totalAudioSec = Math.Max(0.1, segments.Sum(s => (s.EndFrame - s.StartFrame) / (double)report.Fps));
        var doneAudioSec = 0.0;
        progress?.Report(new AnalysisProgress(stepIndex, totalSteps, "Master-Ton", 0, 0, totalAudioSec));

        foreach (var seg in segments)
        {
            ct.ThrowIfCancellationRequested();
            var segDurSec = (seg.EndFrame - seg.StartFrame) / (double)report.Fps;
            if (seg.Recording is null || seg.SourceIndex is null || seg.StreamIndex is null
                || !report.Recordings.TryGetValue(seg.Recording, out var sources))
            {
                doneAudioSec += segDurSec;
                continue;
            }
            var source = sources[seg.SourceIndex.Value];
            if (!File.Exists(source.Path))
            {
                doneAudioSec += segDurSec;
                continue;
            }

            var rate = source.Rate > 0 ? source.Rate : 1.0;
            var seek = Math.Max(0.0, (seg.StartFrame / (double)report.Fps - source.OffsetSeconds) / rate);
            var dur = segDurSec / rate;
            if (dur <= 0.05)
            {
                doneAudioSec += segDurSec;
                continue;
            }

            var segBaseDone = doneAudioSec;
            var pcm = await ReadAudioPcmStreamingAsync(
                source.Path, seg.StreamIndex.Value, seek, dur,
                bytesRead =>
                {
                    var secInSeg = Math.Min(segDurSec, (bytesRead / (double)(AudioSampleRate * 2)) * rate);
                    var cur = Math.Min(totalAudioSec, segBaseDone + secInSeg);
                    progress?.Report(new AnalysisProgress(stepIndex, totalSteps, "Master-Ton",
                        cur / totalAudioSec * 100.0, cur, totalAudioSec));
                }, ct);

            doneAudioSec += segDurSec;
            progress?.Report(new AnalysisProgress(stepIndex, totalSteps, "Master-Ton",
                Math.Min(100.0, doneAudioSec / totalAudioSec * 100.0), Math.Min(totalAudioSec, doneAudioSec), totalAudioSec));

            if (pcm.Length < 4) continue;

            var firstEnvelopeFrame = (seg.StartFrame - report.StartFrame) * SpeechFeature.FramesPerSecond / report.Fps;
            SpeechFeature.AddBandEnvelope(pcm, rate, speechBandEnvelope, firstEnvelopeFrame);

            var samplesPerBin = Math.Max(1, AudioSampleRate * AudioBinFrames / report.Fps);
            var totalSamples = pcm.Length / 2;
            var segBinCount = (seg.EndFrame - seg.StartFrame + AudioBinFrames - 1) / AudioBinFrames;

            for (var b = 0; b < segBinCount; b++)
            {
                var s0 = (int)Math.Floor(b * samplesPerBin / rate);
                var s1 = Math.Min(totalSamples, (int)Math.Floor((b + 1) * samplesPerBin / rate));
                if (s1 <= s0) continue;

                double sumSq = 0;
                for (var s = s0; s < s1; s++)
                {
                    var norm = BitConverter.ToInt16(pcm, s * 2) / 32768.0;
                    sumSq += norm * norm;
                }
                var rms = Math.Sqrt(sumSq / (s1 - s0));

                var globalFrame = seg.StartFrame + b * AudioBinFrames;
                var globalBin = (globalFrame - report.StartFrame) / AudioBinFrames;
                if (globalBin >= 0 && globalBin < binCount)
                {
                    energy[globalBin] = rms;
                }
            }
        }

        var sortedEnergy = energy.OrderBy(e => e).ToArray();
        var refPeak = sortedEnergy.Length > 0 ? Math.Max(0.02, sortedEnergy[(int)(sortedEnergy.Length * 0.95)]) : 1.0;

        var bins = new List<AudioBin>(binCount);
        double prevNorm = 0;
        for (var i = 0; i < binCount; i++)
        {
            var normE = Math.Clamp(energy[i] / refPeak, 0.0, 1.0);
            var onset = Math.Clamp((normE - prevNorm) * 2.5, 0.0, 1.0);
            prevNorm = normE;
            var f0 = report.StartFrame + i * AudioBinFrames;
            var f1 = Math.Min(report.EndFrame, f0 + AudioBinFrames);
            var speech = SpeechFeature.Score(speechBandEnvelope, i * SpeechFeature.FramesPerBin + SpeechFeature.FramesPerBin / 2);
            bins.Add(new AudioBin(f0, f1, normE, onset, speech));
        }
        return bins;
    }

    private static async Task<IReadOnlyList<VideoSample>> AnalyzeRecordingVideoAsync(
        SyncReport report, string recordingId, string recordingName,
        int stepIndex, int totalSteps, IProgress<AnalysisProgress>? progress, CancellationToken ct)
    {
        var samples = new List<VideoSample>();
        if (!report.Recordings.TryGetValue(recordingId, out var sources))
            return samples;

        var eligible = sources.Where(s => SyncStatus.IsSafe(s.Status) && s.Video is not null && File.Exists(s.Path)).ToList();
        var totalRecSec = Math.Max(0.1, eligible.Sum(s => Math.Max(0.0, s.Duration)));
        var doneRecSec = 0.0;
        progress?.Report(new AnalysisProgress(stepIndex, totalSteps, recordingName, 0, 0, totalRecSec));

        var totalSeconds = Math.Max(1.0, (report.EndFrame - report.StartFrame) / (double)report.Fps);
        var sampleIntervalSec = totalSeconds > 1800 ? 4.0 : (totalSeconds > 300 ? 2.0 : 1.0);
        var detector = FaceDetector.Shared;

        foreach (var src in eligible)
        {
            ct.ThrowIfCancellationRequested();
            var srcBaseDone = doneRecSec;
            var srcDur = Math.Max(0.1, src.Duration);
            var srcIntervalSec = Math.Min(sampleIntervalSec, Math.Max(0.5, src.Duration / 2.0));
            var srcSampleFps = 1.0 / srcIntervalSec;
            using var thumbs = new MemoryStream();
            var faceScores = new List<double>();
            var thumb = new byte[ThumbWidth * ThumbHeight];
            var framesRead = 0;
            await ReadColorFramesAsync(src.Path, src.Video!.StreamIndex, srcSampleFps, frame =>
            {
                DownscaleToGrayThumb(frame, thumb);
                thumbs.Write(thumb);
                faceScores.Add(detector is null
                    ? 0.0
                    : FaceDetector.FaceScore(detector.Detect(frame, FaceFrameWidth, FaceFrameHeight), FaceFrameHeight));
                framesRead++;
                var cur = Math.Min(totalRecSec, srcBaseDone + Math.Min(srcDur, framesRead * srcIntervalSec));
                progress?.Report(new AnalysisProgress(stepIndex, totalSteps, recordingName,
                    cur / totalRecSec * 100.0, cur, totalRecSec));
            }, ct);
            var raw = thumbs.ToArray();

            doneRecSec += srcDur;
            progress?.Report(new AnalysisProgress(stepIndex, totalSteps, recordingName,
                Math.Min(100.0, doneRecSec / totalRecSec * 100.0), Math.Min(totalRecSec, doneRecSec), totalRecSec));

            ExtractVideoSamplesFromRaw(raw, faceScores, src, report.Fps, srcIntervalSec, samples);
        }

        return samples.OrderBy(s => s.Frame).ToList();
    }

    internal static void ExtractVideoSamplesFromRaw(
        byte[] raw, IReadOnlyList<double> faceScores, SyncSourceReport src, int fps, double sampleIntervalSec, List<VideoSample> samples)
    {
        var frameSize = ThumbWidth * ThumbHeight;
        var count = raw.Length / frameSize;
        if (count == 0 || src.Video is null) return;

        var rate = src.Rate > 0 ? src.Rate : 1.0;
        byte[]? previous = null;
        byte[]? anchor = null;
        var samplesSinceAnchor = 0;
        var rawSharpness = new double[count];
        var stabilities = new double[count];
        var exposures = new double[count];
        var sceneDeltas = new double[count];
        var frames = new int[count];

        for (var i = 0; i < count; i++)
        {
            var offset = i * frameSize;
            var current = raw.AsSpan(offset, frameSize);
            var sourceSec = Math.Min((i + 0.5) * sampleIntervalSec, Math.Max(0.0, src.Duration - 0.5 / fps));
            var projectSec = src.OffsetSeconds + rate * sourceSec;
            var f = (int)Math.Round(projectSec * fps);
            frames[i] = i * sampleIntervalSec < src.Duration + 0.05 && src.Video.StartFrame < src.Video.EndFrame
                ? Math.Clamp(f, src.Video.StartFrame, src.Video.EndFrame - 1)
                : f;

            rawSharpness[i] = ComputeSharpness(current, ThumbWidth, ThumbHeight);
            exposures[i] = ComputeExposureScore(current);
            stabilities[i] = previous is null ? 0.85 : ComputeStability(previous, current);
            var stepDelta = previous is null ? 0.0 : ComputeSceneDelta(previous, current);
            if (anchor is not null && samplesSinceAnchor >= 3)
            {
                var driftDelta = ComputeSceneDelta(anchor, current);
                if (driftDelta >= 0.45 && driftDelta > stepDelta)
                    stepDelta = driftDelta;
            }
            sceneDeltas[i] = stepDelta;

            previous ??= new byte[frameSize];
            current.CopyTo(previous);
            if (anchor is null || stepDelta >= 0.36)
            {
                anchor ??= new byte[frameSize];
                current.CopyTo(anchor);
                samplesSinceAnchor = 0;
            }
            else
            {
                samplesSinceAnchor++;
            }
        }

        var sortedSharp = rawSharpness.OrderBy(v => v).ToArray();
        var sharpRef = Math.Max(4.0, sortedSharp[(int)(sortedSharp.Length * 0.90)]);

        for (var i = 0; i < count; i++)
        {
            var s = Math.Clamp(rawSharpness[i] / sharpRef, 0.0, 1.0);
            var st = stabilities[i];
            var ex = exposures[i];
            var score = Math.Clamp(0.40 * s + 0.40 * st + 0.20 * ex, 0.0, 1.0);
            if (frames[i] >= src.Video.StartFrame && frames[i] < src.Video.EndFrame)
            {
                samples.Add(new VideoSample(frames[i], s, st, ex, score, sceneDeltas[i], i < faceScores.Count ? faceScores[i] : 0.0));
            }
        }
    }

    public static double ComputeSharpness(ReadOnlySpan<byte> gray, int width, int height)
    {
        if (gray.Length < width * height || width < 3 || height < 3) return 0;
        long sum = 0;
        var count = 0;
        for (var y = 1; y < height - 1; y += 2)
        {
            var row = y * width;
            for (var x = 1; x < width - 1; x += 2)
            {
                var idx = row + x;
                var lap = Math.Abs(4 * gray[idx] - gray[idx - 1] - gray[idx + 1] - gray[idx - width] - gray[idx + width]);
                sum += lap;
                count++;
            }
        }
        return count > 0 ? sum / (double)count : 0.0;
    }

    public static double ComputeExposureScore(ReadOnlySpan<byte> gray)
    {
        if (gray.Length == 0) return 0;
        double sum = 0, sumSq = 0;
        for (var i = 0; i < gray.Length; i += 4)
        {
            var v = gray[i];
            sum += v;
            sumSq += v * v;
        }
        var n = (gray.Length + 3) / 4;
        var mean = sum / n;
        var variance = Math.Max(0, sumSq / n - mean * mean);
        var std = Math.Sqrt(variance);
        if (mean < 12 || mean > 242 || std < 8) return 0.05;
        var brightnessPenalty = 1.0 - Math.Clamp(Math.Abs(mean - 115.0) / 115.0, 0.0, 0.8);
        var contrastScore = Math.Clamp(std / 48.0, 0.0, 1.0);
        return Math.Clamp(0.55 * brightnessPenalty + 0.45 * contrastScore, 0.0, 1.0);
    }

    public static double ComputeStability(ReadOnlySpan<byte> prev, ReadOnlySpan<byte> curr)
    {
        var len = Math.Min(prev.Length, curr.Length);
        if (len == 0) return 1.0;
        long diff = 0;
        var count = 0;
        for (var i = 0; i < len; i += 4)
        {
            diff += Math.Abs(curr[i] - prev[i]);
            count++;
        }
        var mad = count > 0 ? diff / (double)count : 0.0;
        return Math.Clamp(1.0 - Math.Max(0, mad - 4.0) / 36.0, 0.0, 1.0);
    }

    public static double ComputeSceneDelta(ReadOnlySpan<byte> prev, ReadOnlySpan<byte> curr)
    {
        var len = Math.Min(prev.Length, curr.Length);
        if (len == 0) return 0.0;

        // First compute global mean brightness so exposure/backlight shifts do not cause false cuts.
        long sumA = 0, sumB = 0;
        var count = 0;
        for (var i = 0; i < len; i += 2)
        {
            sumA += prev[i];
            sumB += curr[i];
            count++;
        }
        if (count == 0) return 0.0;
        var meanA = sumA / (double)count;
        var meanB = sumB / (double)count;
        var rawShift = meanB - meanA;
        // Compensate moderate exposure/backlight shifts (e.g. clouds, sun), but keep extreme black<->white fades/cuts.
        var shift = Math.Abs(rawShift) <= 80.0 ? rawShift : 0.0;

        Span<int> histA = stackalloc int[16];
        Span<int> histB = stackalloc int[16];
        double pixelDiff = 0;
        for (var i = 0; i < len; i += 2)
        {
            var a = prev[i];
            var bNorm = Math.Clamp(curr[i] - shift, 0.0, 255.0);
            var bInt = (int)Math.Round(bNorm);
            histA[a >> 4]++;
            histB[bInt >> 4]++;
            pixelDiff += Math.Abs(a - bNorm);
        }

        // L1 histogram distance (0..2 -> normalized to 0..1) + normalized mean pixel diff.
        long histDiff = 0;
        for (var bin = 0; bin < 16; bin++)
            histDiff += Math.Abs(histA[bin] - histB[bin]);
        var histScore = Math.Clamp(histDiff / (2.0 * count), 0.0, 1.0);
        var madScore = Math.Clamp((pixelDiff / count) / 64.0, 0.0, 1.0);
        return Math.Clamp(0.60 * histScore + 0.40 * madScore, 0.0, 1.0);
    }

    private static Task<byte[]> ReadAudioPcmStreamingAsync(
        string path, int streamIndex, double seek, double duration, Action<long> onBytes, CancellationToken ct) =>
        RunFfmpegStreamingAsync([
            "-nostdin", "-protocol_whitelist", "file",
            "-ss", seek.ToString("0.000", CultureInfo.InvariantCulture),
            "-t", duration.ToString("0.000", CultureInfo.InvariantCulture),
            "-i", path,
            "-map", $"0:{streamIndex}",
            "-vn", "-ac", "1", "-ar", AudioSampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "-"
        ], onBytes, ct);

    /// <summary>
    /// Reads sampled frames as BGR24 at 640x360 (aspect kept, padded) one at a time, so long files do not fill
    /// memory. One decode serves the thumbnails and the face detection.
    /// </summary>
    private static async Task ReadColorFramesAsync(
        string path, int streamIndex, double sampleFps, Action<byte[]> onFrame, CancellationToken ct)
    {
        var fpsStr = sampleFps.ToString("0.####", CultureInfo.InvariantCulture);
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[]
        {
            "-v", "error", "-nostdin", "-protocol_whitelist", "file",
            "-i", path,
            "-map", $"0:{streamIndex}",
            "-an",
            "-vf", $"fps={fpsStr},scale={FaceFrameWidth}:{FaceFrameHeight}:force_original_aspect_ratio=decrease,pad={FaceFrameWidth}:{FaceFrameHeight}:(ow-iw)/2:(oh-ih)/2",
            "-pix_fmt", "bgr24", "-f", "rawvideo", "-",
        })
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("ffmpeg konnte nicht gestartet werden.");
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        var frame = new byte[FaceFrameWidth * FaceFrameHeight * 3];
        var stream = proc.StandardOutput.BaseStream;
        while (true)
        {
            var filled = 0;
            while (filled < frame.Length)
            {
                var read = await stream.ReadAsync(frame.AsMemory(filled), ct);
                if (read == 0) break;
                filled += read;
            }
            if (filled < frame.Length) break;
            onFrame(frame);
        }
        await errTask;
        await proc.WaitForExitAsync(ct);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Box-averages a 640x360 BGR frame to the 128x72 gray thumbnail (BT.601 luma).</summary>
    internal static void DownscaleToGrayThumb(ReadOnlySpan<byte> bgr, Span<byte> thumb)
    {
        const int f = 5;
        for (var ty = 0; ty < ThumbHeight; ty++)
        {
            for (var tx = 0; tx < ThumbWidth; tx++)
            {
                var sum = 0;
                for (var dy = 0; dy < f; dy++)
                {
                    var row = ((ty * f + dy) * FaceFrameWidth + tx * f) * 3;
                    for (var dx = 0; dx < f; dx++)
                    {
                        var p = row + dx * 3;
                        sum += 29 * bgr[p] + 150 * bgr[p + 1] + 77 * bgr[p + 2];
                    }
                }
                thumb[ty * ThumbWidth + tx] = (byte)(sum / (256 * f * f));
            }
        }
    }

    private static async Task<byte[]> RunFfmpegStreamingAsync(string[] args, Action<long> onBytes, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("ffmpeg konnte nicht gestartet werden.");
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

        var errTask = proc.StandardError.ReadToEndAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[65536];
        var sw = Stopwatch.StartNew();
        long lastReportMs = -500;
        int read;
        while ((read = await proc.StandardOutput.BaseStream.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (sw.ElapsedMilliseconds - lastReportMs >= 200)
            {
                lastReportMs = sw.ElapsedMilliseconds;
                onBytes(ms.Length);
            }
        }
        await errTask;
        await proc.WaitForExitAsync(ct);
        ct.ThrowIfCancellationRequested();
        return proc.ExitCode == 0 ? ms.ToArray() : [];
    }
}
