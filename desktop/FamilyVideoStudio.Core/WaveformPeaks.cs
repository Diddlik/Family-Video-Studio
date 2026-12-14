using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace FamilyVideoStudio.Core;

/// <summary>
/// Loudness envelope of one audio stream for the timeline waveform: the largest absolute sample per bucket,
/// stored as 0–255. 100 buckets per second keep one hour at 360 KB.
/// </summary>
public sealed class WaveformPeaks
{
    public const int DefaultBucketsPerSecond = 100;

    private const int BlockSize = 64;
    private readonly byte[] _blockMax;

    public WaveformPeaks(int bucketsPerSecond, byte[] peaks)
    {
        BucketsPerSecond = Math.Max(1, bucketsPerSecond);
        Peaks = peaks;
        // Maximum per block of 64 buckets, so a zoomed-out column does not scan thousands of buckets.
        _blockMax = new byte[(peaks.Length + BlockSize - 1) / BlockSize];
        for (var i = 0; i < peaks.Length; i++)
        {
            ref var block = ref _blockMax[i / BlockSize];
            if (peaks[i] > block) block = peaks[i];
        }
    }

    public int BucketsPerSecond { get; }
    public byte[] Peaks { get; }
    public double DurationSeconds => Peaks.Length / (double)BucketsPerSecond;

    public static WaveformPeaks FromSamples(ReadOnlySpan<short> samples, int sampleRate, int bucketsPerSecond = DefaultBucketsPerSecond)
    {
        var builder = new WaveformBuilder(sampleRate, bucketsPerSecond);
        builder.Add(samples);
        return builder.Build();
    }

    /// <summary>Largest peak (0–1) between two source times. Always looks at least at the bucket of <paramref name="startSeconds"/>.</summary>
    public double MaxBetween(double startSeconds, double endSeconds)
    {
        var first = (int)Math.Floor(startSeconds * BucketsPerSecond);
        var last = Math.Max(first + 1, (int)Math.Ceiling(endSeconds * BucketsPerSecond));
        first = Math.Max(0, first);
        last = Math.Min(Peaks.Length, last);
        var max = 0;
        var i = first;
        for (; i < last && i % BlockSize != 0; i++)
            max = Math.Max(max, (int)Peaks[i]);
        for (; i + BlockSize <= last; i += BlockSize)
            max = Math.Max(max, (int)_blockMax[i / BlockSize]);
        for (; i < last; i++)
            max = Math.Max(max, (int)Peaks[i]);
        return max / 255.0;
    }

    private static ReadOnlySpan<byte> Magic => "FVSW"u8;
    private const int FormatVersion = 1;

    public void Write(Stream stream)
    {
        Span<byte> header = stackalloc byte[16];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], FormatVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], BucketsPerSecond);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], Peaks.Length);
        stream.Write(header);
        stream.Write(Peaks);
    }

    public static WaveformPeaks? Read(Stream stream)
    {
        Span<byte> header = stackalloc byte[16];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length) return null;
        if (!header[..4].SequenceEqual(Magic) || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != FormatVersion) return null;
        var bucketsPerSecond = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        if (bucketsPerSecond <= 0 || length < 0) return null;
        var peaks = new byte[length];
        if (stream.ReadAtLeast(peaks, length, throwOnEndOfStream: false) < length) return null;
        return new WaveformPeaks(bucketsPerSecond, peaks);
    }
}

/// <summary>Builds <see cref="WaveformPeaks"/> from a 16-bit little-endian mono PCM stream in chunks of any size.</summary>
public sealed class WaveformBuilder
{
    private readonly double _samplesPerBucket;
    private readonly int _bucketsPerSecond;
    private readonly List<byte> _peaks = [];
    private long _sampleIndex;
    private int _currentMax;
    private int _pendingByte = -1;

    public WaveformBuilder(int sampleRate, int bucketsPerSecond = WaveformPeaks.DefaultBucketsPerSecond)
    {
        _bucketsPerSecond = Math.Max(1, bucketsPerSecond);
        _samplesPerBucket = Math.Max(1, sampleRate) / (double)_bucketsPerSecond;
    }

    public void Add(ReadOnlySpan<short> samples)
    {
        foreach (var sample in samples) AddSample(sample);
    }

    public void Add(ReadOnlySpan<byte> pcm)
    {
        var i = 0;
        if (_pendingByte >= 0 && pcm.Length > 0)
        {
            AddSample((short)(_pendingByte | (pcm[0] << 8)));
            _pendingByte = -1;
            i = 1;
        }
        for (; i + 1 < pcm.Length; i += 2)
            AddSample((short)(pcm[i] | (pcm[i + 1] << 8)));
        if (i < pcm.Length) _pendingByte = pcm[i];
    }

    private void AddSample(short sample)
    {
        var bucket = (long)(_sampleIndex / _samplesPerBucket);
        while (_peaks.Count < bucket)
        {
            _peaks.Add(ToByte(_currentMax));
            _currentMax = 0;
        }
        var magnitude = sample == short.MinValue ? 32768 : Math.Abs((int)sample);
        if (magnitude > _currentMax) _currentMax = magnitude;
        _sampleIndex++;
    }

    public WaveformPeaks Build()
    {
        var peaks = new List<byte>(_peaks);
        var total = (long)Math.Ceiling(_sampleIndex / _samplesPerBucket - 1e-9);
        if (peaks.Count < total) peaks.Add(ToByte(_currentMax));
        return new WaveformPeaks(_bucketsPerSecond, [.. peaks]);
    }

    private static byte ToByte(int magnitude) => (byte)Math.Clamp((int)Math.Round(magnitude / 32768.0 * 255.0), 0, 255);
}

/// <summary>
/// Local cache of waveform peaks. The key contains path, size and modification time of the media file, so a changed
/// file is decoded again. The media file is only read, never written.
/// </summary>
public static class WaveformCache
{
    private const int DecodeSampleRate = 8_000;

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FamilyVideoStudio", "cache", "waveforms");

    public static string CacheFilePath(string cacheDirectory, string mediaPath, int streamIndex)
    {
        var info = new FileInfo(mediaPath);
        var key = $"{Path.GetFullPath(mediaPath)}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{streamIndex}|{WaveformPeaks.DefaultBucketsPerSecond}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32].ToLowerInvariant();
        return Path.Combine(cacheDirectory, $"{hash}.peaks");
    }

    public static async Task<WaveformPeaks?> GetOrCreateAsync(
        string cacheDirectory,
        string mediaPath,
        int streamIndex,
        Func<string, int, CancellationToken, Task<WaveformPeaks?>>? decode = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(mediaPath)) return null;
        var cachePath = CacheFilePath(cacheDirectory, mediaPath, streamIndex);
        if (File.Exists(cachePath))
        {
            try
            {
                await using var input = File.OpenRead(cachePath);
                if (WaveformPeaks.Read(input) is { } cached) return cached;
            }
            catch (IOException)
            {
                // Unreadable cache entry: decode again below.
            }
        }

        var peaks = await (decode ?? DecodeWithFfmpegAsync)(mediaPath, streamIndex, cancellationToken);
        if (peaks is null) return null;
        Directory.CreateDirectory(cacheDirectory);
        var temp = cachePath + $".{Guid.NewGuid():N}.tmp";
        await using (var output = File.Create(temp))
            peaks.Write(output);
        File.Move(temp, cachePath, overwrite: true);
        return peaks;
    }

    /// <summary>Decodes one audio stream with ffmpeg to 8 kHz mono and reduces it to peaks while streaming.</summary>
    public static async Task<WaveformPeaks?> DecodeWithFfmpegAsync(string mediaPath, int streamIndex, CancellationToken cancellationToken)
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
                     "-v", "error", "-nostdin", "-protocol_whitelist", "file", "-i", mediaPath,
                     "-map", $"0:{streamIndex}", "-vn", "-ac", "1", "-ar", DecodeSampleRate.ToString(), "-f", "s16le", "-",
                 })
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        if (proc is null) return null;
        using var registration = cancellationToken.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        });
        var errors = proc.StandardError.ReadToEndAsync(cancellationToken);
        var builder = new WaveformBuilder(DecodeSampleRate);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await proc.StandardOutput.BaseStream.ReadAsync(buffer, cancellationToken)) > 0)
            builder.Add(buffer.AsSpan(0, read));
        await errors;
        await proc.WaitForExitAsync(cancellationToken);
        return proc.ExitCode == 0 ? builder.Build() : null;
    }
}

/// <summary>Maps the master audio segments of the draft to pixel columns of the visible timeline.</summary>
public static class TimelineWaveform
{
    /// <summary>
    /// Fills one peak (0–1) per column. Column i covers the pixels [i·w, (i+1)·w) of the track area. Segments without
    /// peaks (not yet decoded, no source) stay at 0.
    /// </summary>
    public static void FillColumns(
        Span<float> columns,
        TimelineViewport viewport,
        double columnWidthPx,
        IReadOnlyList<MediaSpan> audio,
        SyncReport sync,
        Func<MediaSpan, WaveformPeaks?> peaksFor)
    {
        columns.Clear();
        var fps = (double)Math.Max(1, sync.Fps);
        var framesPerColumn = columnWidthPx / viewport.PixelsPerFrame;
        var (first, end) = TimelineCulling.VisibleRange(audio, s => s.StartFrame, s => s.EndFrame,
            viewport.VisibleStartFrame, viewport.VisibleEndFrame);
        for (var i = first; i < end; i++)
        {
            var segment = audio[i];
            if (segment.Recording is null || segment.SourceIndex is not { } sourceIndex
                || !sync.Recordings.TryGetValue(segment.Recording, out var sources)
                || sourceIndex < 0 || sourceIndex >= sources.Count
                || peaksFor(segment) is not { } peaks)
                continue;
            var source = sources[sourceIndex];
            var rate = source.Rate > 0 ? source.Rate : 1.0;
            var c0 = Math.Max(0, (int)Math.Floor(viewport.FrameToX(segment.StartFrame) / columnWidthPx));
            var c1 = Math.Min(columns.Length, (int)Math.Ceiling(viewport.FrameToX(segment.EndFrame) / columnWidthPx));
            for (var c = c0; c < c1; c++)
            {
                var f0 = Math.Max(segment.StartFrame, viewport.OffsetFrame + c * framesPerColumn);
                var f1 = Math.Min(segment.EndFrame, f0 + framesPerColumn);
                if (f1 <= f0) continue;
                var s0 = (f0 / fps - source.OffsetSeconds) / rate;
                var s1 = (f1 / fps - source.OffsetSeconds) / rate;
                columns[c] = Math.Max(columns[c], (float)peaks.MaxBetween(s0, s1));
            }
        }
    }
}
