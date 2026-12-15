using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

public static class ExportCodec
{
    public const string H264 = "h264";
    public const string Hevc = "hevc";
}

public static class ExportQuality
{
    public const string Low = "low";
    public const string Recommended = "recommended";
    public const string High = "high";
    public const string VeryHigh = "very_high";
    public static readonly string[] All = [Low, Recommended, High, VeryHigh];
}

public static class ExportSpeed
{
    public const string Fast = "fast";
    public const string Balanced = "balanced";
    public const string Best = "best";
    public static readonly string[] All = [Fast, Balanced, Best];
}

/// <summary>Graphics card encoder families; the export uses one only after <see cref="ExportEncoders"/> tried it.</summary>
public static class HardwareEncoder
{
    public const string Nvidia = "nvenc";
    public const string Intel = "qsv";
    public const string Amd = "amf";
    public static readonly string[] All = [Nvidia, Intel, Amd];

    public static string DisplayName(string family) => family switch
    {
        Nvidia => "NVIDIA NVENC",
        Intel => "Intel Quick Sync",
        Amd => "AMD AMF",
        _ => family,
    };
}

/// <summary>How the final file is encoded. Saved in the project so the next export starts from the same choice.</summary>
public sealed record ExportSettings
{
    [JsonPropertyName("width")]
    public int Width { get; init; } = 1920;

    [JsonPropertyName("height")]
    public int Height { get; init; } = 1080;

    [JsonPropertyName("codec")]
    public string Codec { get; init; } = ExportCodec.H264;

    /// <summary>Null: software encoder (x264/x265). Otherwise a <see cref="HardwareEncoder"/> family.</summary>
    [JsonPropertyName("hardware")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Hardware { get; init; }

    [JsonPropertyName("quality")]
    public string Quality { get; init; } = ExportQuality.Recommended;

    /// <summary>When set, the video is encoded to this average bitrate instead of a quality level.</summary>
    [JsonPropertyName("video_bitrate_kbps")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? VideoBitrateKbps { get; init; }

    [JsonPropertyName("speed")]
    public string Speed { get; init; } = ExportSpeed.Balanced;

    [JsonPropertyName("audio_bitrate_kbps")]
    public int AudioBitrateKbps { get; init; } = 192;

    /// <summary>Full path of the MP4. Null: a new file in the project's export folder.</summary>
    [JsonPropertyName("output_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OutputPath { get; init; }

    public static ExportSettings Default { get; } = new();

    /// <summary>
    /// The 16:9 size that matches the sharpest source: its short side becomes the height,
    /// so 4K gives 2160p and a 1080×1920 portrait phone video gives 1080p.
    /// </summary>
    public static (int Width, int Height)? OriginalSize(IEnumerable<(int Width, int Height)> sources)
    {
        var height = sources
            .Where(s => s.Width > 0 && s.Height > 0)
            .Select(s => Math.Min(s.Width, s.Height))
            .DefaultIfEmpty(0)
            .Max();
        height = Math.Min(height, 4320) / 2 * 2;
        if (height < 144) return null;
        var width = (int)Math.Round(height * 16 / 9.0 / 2) * 2;
        return (width, height);
    }

    /// <summary>The settings the exporter used before ticket 21, for callers that only pass a size.</summary>
    public static ExportSettings Legacy(int width, int height) =>
        new() { Width = width, Height = height, Speed = ExportSpeed.Fast };

    /// <summary>Throws a readable error for values the exporter cannot encode.</summary>
    public void Validate()
    {
        if (Width < 64 || Height < 64 || Width > 7680 || Height > 4320 || Width % 2 != 0 || Height % 2 != 0)
            throw new ArgumentException($"Die Auflösung {Width}×{Height} wird nicht unterstützt.");
        if (Codec is not (ExportCodec.H264 or ExportCodec.Hevc))
            throw new ArgumentException($"Unbekannter Codec „{Codec}“.");
        if (Hardware is not null && !HardwareEncoder.All.Contains(Hardware))
            throw new ArgumentException($"Unbekannter Hardware-Encoder „{Hardware}“.");
        if (!ExportQuality.All.Contains(Quality))
            throw new ArgumentException($"Unbekannte Qualitätsstufe „{Quality}“.");
        if (!ExportSpeed.All.Contains(Speed))
            throw new ArgumentException($"Unbekannte Geschwindigkeit „{Speed}“.");
        if (VideoBitrateKbps is < 200 or > 400_000)
            throw new ArgumentException("Die Videobitrate muss zwischen 0,2 und 400 Mbit/s liegen.");
        if (AudioBitrateKbps is < 64 or > 512)
            throw new ArgumentException("Die Tonbitrate muss zwischen 64 und 512 kbit/s liegen.");
    }

    /// <summary>The ffmpeg encoder name, e.g. libx264 or hevc_nvenc.</summary>
    public string EncoderName => (Codec, Hardware) switch
    {
        (ExportCodec.Hevc, null) => "libx265",
        (_, null) => "libx264",
        (ExportCodec.Hevc, var hw) => $"hevc_{hw}",
        (_, var hw) => $"h264_{hw}",
    };

    /// <summary>Encoder arguments for one clip (everything after -c:v).</summary>
    public IReadOnlyList<string> VideoEncoderArguments()
    {
        var args = new List<string> { "-c:v", EncoderName };
        var q = QualityValue();
        string Num(int n) => n.ToString(CultureInfo.InvariantCulture);
        var rate = VideoBitrateKbps is int kbps
            ? new[] { "-b:v", $"{kbps}k", "-maxrate", $"{kbps * 3 / 2}k", "-bufsize", $"{kbps * 2}k" }
            : null;

        switch (Hardware)
        {
            case null:
                args.AddRange(["-preset", Speed switch { ExportSpeed.Fast => "veryfast", ExportSpeed.Best => "slow", _ => "medium" }]);
                args.AddRange(rate ?? ["-crf", Num(q)]);
                if (Codec == ExportCodec.Hevc)
                    args.AddRange(["-x265-params", "log-level=error"]);
                break;
            case HardwareEncoder.Nvidia:
                args.AddRange(["-preset", Speed switch { ExportSpeed.Fast => "p2", ExportSpeed.Best => "p7", _ => "p5" }, "-tune", "hq"]);
                args.AddRange(rate is null ? ["-rc", "vbr", "-cq", Num(q), "-b:v", "0"] : ["-rc", "vbr", .. rate]);
                break;
            case HardwareEncoder.Intel:
                args.AddRange(["-preset", Speed switch { ExportSpeed.Fast => "veryfast", ExportSpeed.Best => "veryslow", _ => "medium" }]);
                args.AddRange(rate ?? ["-global_quality", Num(q)]);
                break;
            case HardwareEncoder.Amd:
                args.AddRange(["-quality", Speed switch { ExportSpeed.Fast => "speed", ExportSpeed.Best => "quality", _ => "balanced" }]);
                args.AddRange(rate is null ? ["-rc", "cqp", "-qp_i", Num(q), "-qp_p", Num(q)] : ["-rc", "vbr_peak", .. rate]);
                break;
        }

        args.AddRange(["-bf", "0", "-pix_fmt", "yuv420p"]);
        if (Codec == ExportCodec.Hevc)
            args.AddRange(["-tag:v", "hvc1"]);
        return args;
    }

    /// <summary>
    /// CRF / CQ / QP for the quality level. H.265 reaches the same look at a higher number than H.264,
    /// so its steps are shifted by about the usual 4–5.
    /// </summary>
    private int QualityValue()
    {
        var h264 = Quality switch
        {
            ExportQuality.Low => 28,
            ExportQuality.High => 19,
            ExportQuality.VeryHigh => 16,
            _ => 23,
        };
        return Codec == ExportCodec.Hevc ? h264 + 4 : h264;
    }

    /// <summary>
    /// Rough file size. Exact enough for a bitrate target; for a quality level it uses typical bits per pixel
    /// of handheld event footage, so the dialog shows it as an estimate.
    /// </summary>
    public long EstimateBytes(double seconds, int fps)
    {
        double videoBps;
        if (VideoBitrateKbps is int kbps)
            videoBps = kbps * 1000.0;
        else
        {
            var bitsPerPixel = Quality switch
            {
                ExportQuality.Low => 0.05,
                ExportQuality.High => 0.18,
                ExportQuality.VeryHigh => 0.30,
                _ => 0.10,
            };
            if (Codec == ExportCodec.Hevc) bitsPerPixel *= 0.6;
            // Graphics card encoders need more bits for the same look (measured: a 20 min concert, NVENC 1080p
            // "Empfohlen", 1058 MB against 763 MB estimated for x264).
            if (Hardware is not null) bitsPerPixel *= 1.4;
            videoBps = Width * (double)Height * fps * bitsPerPixel;
        }
        return (long)((videoBps + AudioBitrateKbps * 1000.0) / 8 * Math.Max(0, seconds));
    }
}

/// <summary>Which graphics card encoders work on this computer, found by encoding a few frames with each.</summary>
public static class ExportEncoders
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static IReadOnlyList<string>? _available;

    /// <summary>Hardware families that encode both H.264 and H.265 with the export arguments. Cached per app run.</summary>
    public static async Task<IReadOnlyList<string>> DetectHardwareAsync(CancellationToken ct = default)
    {
        if (_available is not null) return _available;
        await Gate.WaitAsync(ct);
        try
        {
            if (_available is not null) return _available;
            var found = new List<string>();
            foreach (var family in HardwareEncoder.All)
            {
                var ok = true;
                foreach (var codec in new[] { ExportCodec.H264, ExportCodec.Hevc })
                    ok &= await TryEncodeAsync(new ExportSettings { Width = 640, Height = 360, Codec = codec, Hardware = family }, ct);
                if (ok) found.Add(family);
            }
            return _available = found;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<bool> TryEncodeAsync(ExportSettings settings, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-v", "error", "-nostdin", "-f", "lavfi", "-i", $"color=black:s={settings.Width}x{settings.Height}:r=25", "-frames:v", "5" })
            psi.ArgumentList.Add(a);
        foreach (var a in settings.VideoEncoderArguments())
            psi.ArgumentList.Add(a);
        foreach (var a in new[] { "-f", "null", "-" })
            psi.ArgumentList.Add(a);
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var err = proc.StandardError.ReadToEndAsync(timeout.Token);
            var output = proc.StandardOutput.ReadToEndAsync(timeout.Token);
            try
            {
                await proc.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                ct.ThrowIfCancellationRequested();
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Export progress: <paramref name="Done"/> of <paramref name="Total"/> steps (clips, then the final file).</summary>
public sealed record ExportProgress(int Done, int Total, string Text)
{
    public double Percent => Total <= 0 ? 0 : 100.0 * Done / Total;
}
