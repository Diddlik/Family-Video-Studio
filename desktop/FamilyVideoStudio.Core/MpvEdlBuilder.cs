using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FamilyVideoStudio.Core;

public sealed record PlaybackSegmentMap(
    double OutputStartSec,
    double OutputEndSec,
    int OriginalStartFrame,
    int OriginalEndFrame,
    string? RecordingId);

public sealed record MpvEdlPlan(
    string VideoEdl,
    string AudioEdl,
    IReadOnlyList<PlaybackSegmentMap> Segments,
    double TotalDurationSeconds);

public static class MpvEdlBuilder
{
    public static MpvEdlPlan Build(
        ProjectDocument project,
        bool skipCuts,
        string? blackPlaceholderPath = null,
        string? silencePlaceholderPath = null)
    {
        var report = project.Synchronization
            ?? throw new InvalidOperationException("Das Projekt hat keine Synchronisation.");
        var draft = project.Draft
            ?? throw new InvalidOperationException("Das Projekt hat keinen Schnittentwurf.");
        ConcertDraftValidator.Validate(project, draft);

        var videoClips = skipCuts ? draft.Video : ConcertDraftEngine.UncutVideo(project);
        var audioClips = skipCuts ? draft.Audio : ConcertDraftEngine.BuildMasterAudio(report);

        var videoSb = new StringBuilder("# mpv EDL v0\n!delay_open,media_type=video\n");
        var segments = new List<PlaybackSegmentMap>();
        var cursorSec = 0.0;

        foreach (var clip in videoClips)
        {
            var durSec = (clip.EndFrame - clip.StartFrame) / (double)report.Fps;
            if (durSec <= 0) continue;

            if (clip.Recording is null || clip.SourceIndex is null)
            {
                if (!string.IsNullOrEmpty(blackPlaceholderPath))
                {
                    AppendRepeatedPlaceholder(videoSb, blackPlaceholderPath, durSec, 10.0);
                }
            }
            else
            {
                var source = report.Recordings[clip.Recording][clip.SourceIndex.Value];
                var rate = source.Rate > 0 ? source.Rate : 1.0;
                var seek = Math.Max(0.0, (clip.StartFrame / (double)report.Fps - source.OffsetSeconds) / rate);
                var len = durSec / rate;
                AppendEntry(videoSb, source.Path, seek, len);
            }

            segments.Add(new PlaybackSegmentMap(
                cursorSec,
                cursorSec + durSec,
                clip.StartFrame,
                clip.EndFrame,
                clip.Recording));
            cursorSec += durSec;
        }

        var audioSb = new StringBuilder("# mpv EDL v0\n!delay_open,media_type=audio\n");
        foreach (var clip in audioClips)
        {
            var durSec = (clip.EndFrame - clip.StartFrame) / (double)report.Fps;
            if (durSec <= 0) continue;

            if (clip.Recording is null || clip.SourceIndex is null)
            {
                if (!string.IsNullOrEmpty(silencePlaceholderPath))
                {
                    AppendRepeatedPlaceholder(audioSb, silencePlaceholderPath, durSec, 10.0);
                }
            }
            else
            {
                var source = report.Recordings[clip.Recording][clip.SourceIndex.Value];
                var rate = source.Rate > 0 ? source.Rate : 1.0;
                var seek = Math.Max(0.0, (clip.StartFrame / (double)report.Fps - source.OffsetSeconds) / rate);
                var len = durSec / rate;
                AppendEntry(audioSb, source.Path, seek, len);
            }
        }

        return new MpvEdlPlan(videoSb.ToString(), audioSb.ToString(), segments, cursorSec);
    }

    private static void AppendRepeatedPlaceholder(StringBuilder sb, string path, double totalSeconds, double chunkSeconds)
    {
        var remaining = totalSeconds;
        while (remaining > 1e-4)
        {
            var chunk = Math.Min(remaining, chunkSeconds);
            AppendEntry(sb, path, 0.0, chunk);
            remaining -= chunk;
        }
    }

    public static (int OriginalFrame, string? RecordingId) MapOutputTimeToOriginal(
        IReadOnlyList<PlaybackSegmentMap> segments, double outputSeconds, int fps)
    {
        if (segments.Count == 0)
            return (0, null);
        if (outputSeconds <= 0)
            return (segments[0].OriginalStartFrame, segments[0].RecordingId);

        foreach (var seg in segments)
        {
            if (outputSeconds < seg.OutputEndSec - 1e-4)
            {
                var offsetFrames = (int)Math.Floor(Math.Max(0, outputSeconds - seg.OutputStartSec) * fps);
                var frame = Math.Min(seg.OriginalEndFrame - 1, seg.OriginalStartFrame + offsetFrames);
                return (frame, seg.RecordingId);
            }
        }
        var last = segments[^1];
        return (last.OriginalEndFrame - 1, last.RecordingId);
    }

    public static double MapOriginalFrameToOutputTime(
        IReadOnlyList<PlaybackSegmentMap> segments, int originalFrame, int fps)
    {
        if (segments.Count == 0)
            return 0.0;

        foreach (var seg in segments)
        {
            if (originalFrame < seg.OriginalStartFrame)
                return seg.OutputStartSec;
            if (originalFrame < seg.OriginalEndFrame)
                return seg.OutputStartSec + (originalFrame - seg.OriginalStartFrame) / (double)fps;
        }
        return segments[^1].OutputEndSec;
    }

    public static string BuildBrightnessGlslShader(int brightnessPercent)
    {
        var factor = Math.Clamp(1.0 + brightnessPercent / 100.0, 0.5, 2.0);
        var f = factor.ToString("0.0000", CultureInfo.InvariantCulture);
        return $$"""
            //!HOOK MAIN
            //!BIND HOOKED
            //!DESC FamilyVideoStudioBrightness
            vec4 hook() {
                vec4 color = HOOKED_tex(HOOKED_pos);
                color.rgb = clamp(color.rgb * {{f}}, 0.0, 1.0);
                return color;
            }
            """;
    }

    private static void AppendEntry(StringBuilder sb, string source, double seekSec, double durationSec)
    {
        var byteLen = Encoding.UTF8.GetByteCount(source);
        sb.Append('%').Append(byteLen).Append('%').Append(source)
          .Append(',').Append(seekSec.ToString("0.000000", CultureInfo.InvariantCulture))
          .Append(',').Append(durationSec.ToString("0.000000", CultureInfo.InvariantCulture))
          .Append('\n');
    }

    public static (string BlackVideoPath, string SilenceAudioPath) EnsureGapPlaceholders(string directory, int fps = 25)
    {
        Directory.CreateDirectory(directory);
        var blackPath = Path.Combine(directory, $"black_{fps}fps.mp4");
        var silencePath = Path.Combine(directory, "silence_48k.wav");

        if (!File.Exists(blackPath))
        {
            RunFfmpegQuiet([
                "-nostdin", "-y", "-f", "lavfi", "-i", $"color=black:s=320x180:r={fps}",
                "-t", "10", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", blackPath
            ]);
        }
        if (!File.Exists(silencePath))
        {
            RunFfmpegQuiet([
                "-nostdin", "-y", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
                "-t", "10", "-c:a", "pcm_s16le", silencePath
            ]);
        }
        return (blackPath, silencePath);
    }

    private static void RunFfmpegQuiet(string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("ffmpeg konnte nicht gestartet werden.");
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Platzhalter-Medium konnte nicht erstellt werden (FFmpeg Exitcode {proc.ExitCode}).");
    }
}
