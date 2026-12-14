using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace FamilyVideoStudio.Core;

public sealed record ProbeResult(
    string Path,
    double Duration,
    int? VideoStreamIndex,
    int? AudioStreamIndex,
    string? Error,
    IReadOnlyList<int>? AudioStreams = null);

public static class MediaProbe
{
    public static async Task<ProbeResult> ProbeAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path))
            return new ProbeResult(path, 0, null, null, "Die Datei wurde nicht gefunden.");

        try
        {
            var psi = new ProcessStartInfo("ffprobe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in new[] { "-v", "error", "-show_format", "-show_streams", "-of", "json", "-protocol_whitelist", "file", "-i", path })
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("ffprobe wurde nicht gefunden.");
            using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(outTask, errTask);
            await proc.WaitForExitAsync(ct);

            if (proc.ExitCode != 0)
            {
                var err = (await errTask).Trim();
                return new ProbeResult(path, 0, null, null, string.IsNullOrEmpty(err) ? $"ffprobe Exitcode {proc.ExitCode}" : err);
            }

            using var doc = JsonDocument.Parse(await outTask);
            var root = doc.RootElement;
            double duration = 0;
            if (root.TryGetProperty("format", out var fmt)
                && fmt.TryGetProperty("duration", out var durEl)
                && double.TryParse(durEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDur)
                && double.IsFinite(parsedDur) && parsedDur > 0)
            {
                duration = parsedDur;
            }

            int? videoIdx = null;
            int? audioIdx = null;
            var audioStreams = new List<int>();
            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (!stream.TryGetProperty("codec_type", out var typeEl) || !stream.TryGetProperty("index", out var idxEl))
                        continue;
                    var type = typeEl.GetString();
                    var idx = idxEl.GetInt32();
                    if (type == "video" && videoIdx is null) videoIdx = idx;
                    else if (type == "audio")
                    {
                        audioIdx ??= idx;
                        audioStreams.Add(idx);
                    }
                }
            }

            if (duration <= 0 || (videoIdx is null && audioIdx is null))
                return new ProbeResult(path, 0, videoIdx, audioIdx, "Keine gültige Dauer oder Medienstreams gefunden.");

            return new ProbeResult(path, duration, videoIdx, audioIdx, null, audioStreams);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProbeResult(path, 0, null, null, ex.Message);
        }
    }
}
