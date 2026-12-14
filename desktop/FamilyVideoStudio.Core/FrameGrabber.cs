using System.Diagnostics;
using System.Globalization;

namespace FamilyVideoStudio.Core;

public static class FrameGrabber
{
    public static async Task<byte[]?> GrabRecordingFrameJpegAsync(
        ProjectDocument project,
        string? recordingId,
        int? sourceIndex,
        int? streamIndex,
        int frame,
        int brightnessPercent = 0,
        int width = 480,
        CancellationToken cancellationToken = default)
    {
        var report = project.Synchronization;
        if (report is null) return null;

        var args = new List<string> { "-nostdin" };
        if (recordingId is null || sourceIndex is null || streamIndex is null
            || !report.Recordings.TryGetValue(recordingId, out var sources)
            || sourceIndex.Value < 0 || sourceIndex.Value >= sources.Count)
        {
            var height = Math.Max(2, (int)Math.Round(width * 9.0 / 16.0) / 2 * 2);
            args.AddRange([
                "-f", "lavfi", "-i", $"color=black:s={width}x{height}:r={report.Fps}",
                "-frames:v", "1", "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "5", "-"
            ]);
        }
        else
        {
            var source = sources[sourceIndex.Value];
            if (!File.Exists(source.Path)) return null;
            var rate = source.Rate > 0 ? source.Rate : 1.0;
            var seek = Math.Clamp((frame / (double)report.Fps - source.OffsetSeconds) / rate,
                0.0, Math.Max(0.0, source.Duration - 1.0 / report.Fps));

            var vf = $"scale={width}:-2:force_original_aspect_ratio=decrease";
            if (brightnessPercent != 0)
            {
                var factor = Math.Clamp(1.0 + brightnessPercent / 100.0, 0.5, 2.0)
                    .ToString("0.0000", CultureInfo.InvariantCulture);
                vf += $",colorchannelmixer=rr={factor}:gg={factor}:bb={factor}";
            }

            args.AddRange([
                "-protocol_whitelist", "file",
                "-ss", seek.ToString("0.000000", CultureInfo.InvariantCulture),
                "-i", source.Path,
                "-map", $"0:{streamIndex.Value}",
                "-frames:v", "1",
                "-vf", vf,
                "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "5", "-"
            ]);
        }

        return await RunJpegAsync(args, cancellationToken);
    }

    /// <summary>
    /// One preview image of a camera file at a source time, for the timeline (Ticket 13). The file is only read.
    /// Uses fast input seeking, so the image may lie up to a fraction of a second off the exact frame.
    /// </summary>
    public static Task<byte[]?> GrabSourceFrameJpegAsync(
        string path, int streamIndex, double sourceSeconds, int width, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return Task.FromResult<byte[]?>(null);
        string[] args =
        [
            "-nostdin",
            "-protocol_whitelist", "file",
            "-ss", Math.Max(0, sourceSeconds).ToString("0.000", CultureInfo.InvariantCulture),
            "-i", path,
            "-map", $"0:{streamIndex}",
            "-frames:v", "1",
            "-vf", $"scale={width}:-2",
            "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "6", "-",
        ];
        return RunJpegAsync(args, cancellationToken);
    }

    private static async Task<byte[]?> RunJpegAsync(IEnumerable<string> args, CancellationToken cancellationToken)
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

        using var proc = Process.Start(psi);
        if (proc is null) return null;
        using var reg = cancellationToken.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

        using var ms = new MemoryStream();
        var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, cancellationToken);
        var errTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(copyTask, errTask);
        await proc.WaitForExitAsync(cancellationToken);
        if (proc.ExitCode != 0) return null;
        var bytes = ms.ToArray();
        return bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? bytes : null;
    }
}
