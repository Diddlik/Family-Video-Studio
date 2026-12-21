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
    IReadOnlyList<int>? AudioStreams = null,
    int? VideoWidth = null,
    int? VideoHeight = null,
    DateTimeOffset? RecordedAt = null);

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
            int? width = null, height = null;
            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (!stream.TryGetProperty("codec_type", out var typeEl) || !stream.TryGetProperty("index", out var idxEl))
                        continue;
                    var type = typeEl.GetString();
                    var idx = idxEl.GetInt32();
                    if (type == "video" && videoIdx is null)
                    {
                        videoIdx = idx;
                        if (stream.TryGetProperty("width", out var wEl) && stream.TryGetProperty("height", out var hEl))
                        {
                            (width, height) = (wEl.GetInt32(), hEl.GetInt32());
                            // Phones store portrait video as landscape plus a rotation.
                            if (IsQuarterTurn(stream)) (width, height) = (height, width);
                        }
                    }
                    else if (type == "audio")
                    {
                        audioIdx ??= idx;
                        audioStreams.Add(idx);
                    }
                }
            }

            if (duration <= 0 || (videoIdx is null && audioIdx is null))
                return new ProbeResult(path, 0, videoIdx, audioIdx, "Keine gültige Dauer oder Medienstreams gefunden.");

            return new ProbeResult(path, duration, videoIdx, audioIdx, null, audioStreams, width, height, TryReadRecordedAt(root));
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

    private static DateTimeOffset? TryReadRecordedAt(JsonElement root)
    {
        if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("tags", out var fmtTags)
            && TryReadTagTimestamp(fmtTags) is { } fromFormat)
        {
            return fromFormat;
        }

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                if (stream.TryGetProperty("tags", out var streamTags)
                    && TryReadTagTimestamp(streamTags) is { } fromStream)
                {
                    return fromStream;
                }
            }
        }

        return null;
    }

    private static DateTimeOffset? TryReadTagTimestamp(JsonElement tags)
    {
        if (tags.ValueKind != JsonValueKind.Object) return null;

        string? creationTime = null;
        foreach (var prop in tags.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String) continue;
            if (prop.Name.Equals("com.apple.quicktime.creationdate", StringComparison.OrdinalIgnoreCase)
                && ParseTimestamp(prop.Value.GetString()) is { } appleDate)
            {
                return appleDate;
            }
            if (prop.Name.Equals("creation_time", StringComparison.OrdinalIgnoreCase))
            {
                creationTime = prop.Value.GetString();
            }
        }

        return ParseTimestamp(creationTime);
    }

    private static DateTimeOffset? ParseTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto)
            && dto.Year >= 1990)
        {
            return dto.ToUniversalTime();
        }
        return null;
    }

    private static bool IsQuarterTurn(JsonElement stream)
    {
        double rotation = 0;
        if (stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("rotate", out var r)
            && double.TryParse(r.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var tagRotation))
            rotation = tagRotation;
        if (stream.TryGetProperty("side_data_list", out var sides) && sides.ValueKind == JsonValueKind.Array)
            foreach (var side in sides.EnumerateArray())
                if (side.TryGetProperty("rotation", out var rot) && rot.ValueKind == JsonValueKind.Number)
                    rotation = rot.GetDouble();
        return Math.Abs(Math.Round(rotation / 90.0)) % 2 == 1;
    }
}
