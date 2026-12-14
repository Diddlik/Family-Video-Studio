using System.Diagnostics;
using System.Globalization;

namespace FamilyVideoStudio.Core;

/// <summary>
/// Automatic audio sync as in the Python predecessor (sync.py, project_sync.py): log levels in eight frequency bands,
/// up to nine short anchors spread over the source file, and a robust time mapping from the anchors that agree.
/// </summary>
internal static class AudioBandMatcher
{
    public const int SampleRate = 4000;
    public const int BlocksPerSecond = 50;
    private const int SamplesPerBlock = SampleRate / BlocksPerSecond;
    private const int WindowSamples = 256;
    private static readonly int[] FrequencyEdges = [62, 125, 250, 375, 500, 750, 1000, 1500, 2001];
    public static readonly int Bands = FrequencyEdges.Length - 1;

    private const int MinAnchorBlocks = 2 * BlocksPerSecond;
    private const int MaxAnchorBlocks = 12 * BlocksPerSecond;
    private const int WindowBlocks = 3 * BlocksPerSecond;
    private const int AnchorCount = 9;
    private const double MinPeakMargin = 0.08;
    private const int PeakRadius = BlocksPerSecond / 5;
    private const double AnchorTolerance = 0.04; // seconds an anchor may deviate from the common time mapping
    private const double MinRate = 0.97, MaxRate = 1.03;

    /// <summary>One audio anchor: <c>Local</c> seconds in the source play at <c>Project</c> seconds.</summary>
    public sealed record Match(double Local, double Project, double Score);

    public sealed record Mapping(bool Matched, double Offset, double Rate, IReadOnlyList<Match> Anchors, string? Reason);

    /// <summary>A file of the preferred audio source, prepared for fast correlation against all its positions.</summary>
    public sealed class Reference
    {
        private readonly Fft _fft;
        private readonly double[][] _spectrumRe, _spectrumIm, _totals, _squares;

        public Reference(double startSeconds, float[][] levels)
        {
            StartSeconds = startSeconds;
            Size = levels[0].Length;
            var n = 1;
            while (n < Size + MaxAnchorBlocks) n <<= 1;
            _fft = Fft.Of(n);
            _spectrumRe = new double[Bands][];
            _spectrumIm = new double[Bands][];
            _totals = new double[Bands][];
            _squares = new double[Bands][];
            for (var b = 0; b < Bands; b++)
            {
                var re = new double[n];
                var im = new double[n];
                var totals = new double[Size + 1];
                var squares = new double[Size + 1];
                for (var i = 0; i < Size; i++)
                {
                    double v = levels[b][i];
                    re[i] = v;
                    totals[i + 1] = totals[i] + v;
                    squares[i + 1] = squares[i] + v * v;
                }
                _fft.Transform(re, im, inverse: false);
                (_spectrumRe[b], _spectrumIm[b], _totals[b], _squares[b]) = (re, im, totals, squares);
            }
        }

        public double StartSeconds { get; }
        public int Size { get; }

        /// <summary>
        /// Best normalized correlation of the excerpt over all positions, averaged over the active bands; the position
        /// in blocks (sub-block precise); and the best score at least <see cref="PeakRadius"/> blocks away.
        /// </summary>
        public (double Score, double Position, double RunnerUp)? Peaks(float[][] levels, int start, int size)
        {
            if (size > Size) return null;
            var n = _fft.Size;
            var count = Size - size + 1;
            var scores = new double[count];
            var active = 0;
            var re = new double[n];
            var im = new double[n];
            for (var b = 0; b < Bands; b++)
            {
                var mean = 0.0;
                for (var i = 0; i < size; i++) mean += levels[b][start + i];
                mean /= size;
                Array.Clear(re);
                Array.Clear(im);
                var variance = 0.0;
                for (var i = 0; i < size; i++)
                {
                    var v = levels[b][start + i] - mean;
                    re[i] = v;
                    variance += v * v;
                }
                if (variance <= size * 0.0001) continue;
                active++;

                // Cross-correlation: IFFT(conj(A) * M).
                _fft.Transform(re, im, inverse: false);
                var (mRe, mIm) = (_spectrumRe[b], _spectrumIm[b]);
                for (var k = 0; k < n; k++)
                {
                    var (ar, ai) = (re[k], -im[k]);
                    (re[k], im[k]) = (ar * mRe[k] - ai * mIm[k], ar * mIm[k] + ai * mRe[k]);
                }
                _fft.Transform(re, im, inverse: true);

                var (totals, squares) = (_totals[b], _squares[b]);
                for (var k = 0; k < count; k++)
                {
                    var total = totals[k + size] - totals[k];
                    var energy = squares[k + size] - squares[k] - total * total / size;
                    scores[k] += re[k] / Math.Sqrt(Math.Max(energy, 0.0001) * variance);
                }
            }
            if (active == 0) return null;
            for (var k = 0; k < count; k++) scores[k] /= active;

            var best = 0;
            for (var k = 1; k < count; k++)
                if (scores[k] > scores[best]) best = k;
            var score = scores[best];
            // A short excerpt provides less evidence and needs a stronger match.
            var fraction = Math.Clamp((size - MinAnchorBlocks) / (double)(MaxAnchorBlocks - MinAnchorBlocks), 0, 1);
            if (score < 0.75 - 0.2 * fraction) return null;

            var position = (double)best;
            if (best > 0 && best < count - 1)
            {
                // Parabolic interpolation refines the peak below the 20 ms block raster.
                var (left, right) = (scores[best - 1], scores[best + 1]);
                var curvature = left - 2 * score + right;
                if (curvature < 0)
                    position += Math.Clamp(0.5 * (left - right) / curvature, -0.5, 0.5);
            }
            var runnerUp = -1.0;
            for (var k = 0; k < count; k++)
                if (Math.Abs(k - best) > PeakRadius && scores[k] > runnerUp) runnerUp = scores[k];
            return (score, position, runnerUp);
        }
    }

    /// <summary>
    /// Matches up to nine anchors of the source against the references (audio_matches in the predecessor) and
    /// derives offset and drift from the anchors that agree. Outlier anchors are discarded.
    /// </summary>
    public static Mapping Align(float[][] levels, IReadOnlyList<Reference> references)
    {
        var blocks = levels[0].Length;
        var size = Math.Min(Math.Min(blocks, references.Count == 0 ? 0 : references.Max(r => r.Size)), WindowBlocks);
        if (size < MinAnchorBlocks)
            return new(false, 0, 1, [], "Weniger als zwei Sekunden verfügbarer Ton für die Zuordnung.");

        var lastStart = blocks - size;
        var anchors = Enumerable.Range(0, AnchorCount).Select(i => (int)((long)i * lastStart / (AnchorCount - 1))).Distinct().ToList();
        var middle = (size - 1) / (2.0 * BlocksPerSecond);
        var results = new (Match? Unique, Match? Best)[anchors.Count];
        Parallel.For(0, anchors.Count, a =>
        {
            var anchor = anchors[a];
            var peaks = new List<(double Score, double Project, double RunnerUp)>();
            foreach (var reference in references)
            {
                if (reference.Peaks(levels, anchor, size) is { } peak)
                    peaks.Add((peak.Score, reference.StartSeconds + peak.Position / BlocksPerSecond, peak.RunnerUp));
            }
            if (peaks.Count == 0) return;
            peaks.Sort((x, y) => y.Score.CompareTo(x.Score));
            var (score, project, runnerUp) = peaks[0];
            var competitor = peaks.Skip(1).Select(p => p.Score).Append(runnerUp).Max();
            var match = new Match(anchor / (double)BlocksPerSecond + middle, project + middle, Math.Min(score, 1.0));
            results[a] = (score - competitor >= MinPeakMargin ? match : null, match);
        });

        var unique = results.Where(r => r.Unique is not null).Select(r => r.Unique!).ToList();
        var guess = results.Where(r => r.Best is not null).Select(r => r.Best!).OrderByDescending(m => m.Score).FirstOrDefault();
        var guessOffset = guess is null ? 0.0 : guess.Project - guess.Local;
        var total = anchors.Count;
        if (unique.Count < 2)
            return new(false, guessOffset, 1, [], $"Keine sichere gemeinsame Tonstelle: nur {unique.Count} von {total} Tonankern eindeutig.");

        var inliers = LargestAgreement(unique);
        if (inliers.Count < 2 || 2 * inliers.Count <= unique.Count)
            return new(false, guessOffset, 1, [],
                $"Die Tonanker ergeben keine gemeinsame Zeitbasis: nur {inliers.Count} von {unique.Count} eindeutigen Tonankern stimmen überein.");

        var (matched, offset, rate, reason) = Fit(inliers);
        return matched
            ? new(true, offset, rate, inliers, null)
            : new(false, guessOffset, 1, [], reason);
    }

    /// <summary>The largest group of anchors that lie on one line with a plausible drift (a small exhaustive RANSAC).</summary>
    private static List<Match> LargestAgreement(List<Match> matches)
    {
        var candidates = matches.Select(m => (Offset: m.Project - m.Local, Rate: 1.0)).ToList();
        for (var i = 0; i < matches.Count; i++)
        {
            for (var j = i + 1; j < matches.Count; j++)
            {
                var span = matches[j].Local - matches[i].Local;
                if (span < WindowBlocks / (double)BlocksPerSecond) continue;
                var rate = (matches[j].Project - matches[i].Project) / span;
                if (rate is >= MinRate and <= MaxRate)
                    candidates.Add((matches[i].Project - rate * matches[i].Local, rate));
            }
        }
        List<Match> best = [];
        var bestError = double.MaxValue;
        foreach (var (offset, rate) in candidates)
        {
            var group = matches.Where(m => Math.Abs(m.Project - offset - rate * m.Local) <= AnchorTolerance).ToList();
            var error = group.Sum(m => Math.Abs(m.Project - offset - rate * m.Local));
            if (group.Count > best.Count || (group.Count == best.Count && error < bestError))
                (best, bestError) = (group, error);
        }
        return best.OrderBy(m => m.Local).ToList();
    }

    /// <summary>Offset and drift from agreeing anchors, as automatic_mapping in the predecessor.</summary>
    private static (bool Matched, double Offset, double Rate, string? Reason) Fit(List<Match> matches)
    {
        var offsets = matches.Select(m => m.Project - m.Local).ToList();
        var rate = 1.0;
        var separation = WindowBlocks / (double)BlocksPerSecond;
        if (offsets.Max() - offsets.Min() > 1.01 / BlocksPerSecond)
        {
            if (matches.Count < 3 || matches[^1].Local - matches[0].Local < separation)
                return (false, 0, 1, "Zu wenige verteilte Tonanker, um die Uhrdrift zu bestimmen.");
            // The median slope of separated pairs keeps nearby anchors and block quantization from dominating.
            var slopes = new List<double>();
            for (var i = 0; i < matches.Count; i++)
                for (var j = i + 1; j < matches.Count; j++)
                    if (matches[j].Local - matches[i].Local >= separation)
                        slopes.Add((matches[j].Project - matches[i].Project) / (matches[j].Local - matches[i].Local));
            rate = Median(slopes);
        }
        var offset = Median(matches.Select(m => m.Project - rate * m.Local).ToList());
        if (rate is < MinRate or > MaxRate || matches.Any(m => Math.Abs(m.Project - offset - rate * m.Local) > AnchorTolerance))
            return (false, 0, 1, "Die Tonanker ergeben keine gemeinsame Zeitbasis.");
        return (true, offset, rate, null);
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }

    /// <summary>Log band levels, 50 blocks per second, each block a Hann window centered on its time (audio_levels).</summary>
    public static float[][] Levels(short[] samples)
    {
        var blocks = (samples.Length + SamplesPerBlock) / SamplesPerBlock; // ceil((n + 1) / 80)
        var levels = new float[Bands][];
        for (var b = 0; b < Bands; b++) levels[b] = new float[blocks];
        var fft = Fft.Of(WindowSamples);
        var weights = new double[WindowSamples];
        for (var i = 0; i < WindowSamples; i++)
            weights[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (WindowSamples - 1));
        var weightSum = weights.Sum();
        var edges = FrequencyEdges
            .Select(f => Enumerable.Range(0, WindowSamples / 2 + 1).FirstOrDefault(k => k * (double)SampleRate / WindowSamples >= f, WindowSamples / 2 + 1))
            .ToArray();

        var re = new double[WindowSamples];
        var im = new double[WindowSamples];
        for (var block = 0; block < blocks; block++)
        {
            var first = block * SamplesPerBlock - WindowSamples / 2;
            for (var i = 0; i < WindowSamples; i++)
            {
                var index = first + i;
                re[i] = index >= 0 && index < samples.Length ? samples[index] * weights[i] : 0.0;
                im[i] = 0.0;
            }
            fft.Transform(re, im, inverse: false);
            for (var b = 0; b < Bands; b++)
            {
                var sum = 0.0;
                for (var k = edges[b]; k < edges[b + 1]; k++)
                    sum += re[k] * re[k] + im[k] * im[k];
                levels[b][block] = (float)Math.Log(1.0 + Math.Sqrt(sum / (edges[b + 1] - edges[b])) / weightSum);
            }
        }
        return levels;
    }

    /// <summary>Decodes one audio stream as mono 16-bit samples at <see cref="SampleRate"/>.</summary>
    public static async Task<short[]> ReadAudioAsync(string path, int streamIndex, CancellationToken ct)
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

        var bytes = ms.GetBuffer();
        var samples = new short[ms.Length / 2];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
        return samples;
    }
}

/// <summary>A small iterative radix-2 FFT on separate real and imaginary arrays.</summary>
internal sealed class Fft
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Fft> Cache = new();
    private readonly double[] _cos, _sin;
    private readonly int[] _reversed;

    private Fft(int size)
    {
        Size = size;
        _cos = new double[size / 2];
        _sin = new double[size / 2];
        for (var i = 0; i < size / 2; i++)
        {
            _cos[i] = Math.Cos(2 * Math.PI * i / size);
            _sin[i] = -Math.Sin(2 * Math.PI * i / size);
        }
        _reversed = new int[size];
        var bits = System.Numerics.BitOperations.Log2((uint)size);
        for (var i = 0; i < size; i++)
        {
            var r = 0;
            for (var b = 0; b < bits; b++)
                r |= ((i >> b) & 1) << (bits - 1 - b);
            _reversed[i] = r;
        }
    }

    public int Size { get; }

    public static Fft Of(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(size), "Die FFT-Größe muss eine Zweierpotenz sein.");
        return Cache.GetOrAdd(size, s => new Fft(s));
    }

    /// <summary>In-place transform; the inverse is scaled by 1/n.</summary>
    public void Transform(double[] re, double[] im, bool inverse)
    {
        var n = Size;
        for (var i = 0; i < n; i++)
        {
            var j = _reversed[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        var sign = inverse ? -1.0 : 1.0;
        for (var len = 2; len <= n; len <<= 1)
        {
            var half = len >> 1;
            var step = n / len;
            for (var start = 0; start < n; start += len)
            {
                for (var k = 0; k < half; k++)
                {
                    var (wr, wi) = (_cos[k * step], sign * _sin[k * step]);
                    var (a, b) = (start + k, start + k + half);
                    var tr = re[b] * wr - im[b] * wi;
                    var ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
            }
        }
        if (inverse)
        {
            for (var i = 0; i < n; i++)
            {
                re[i] /= n;
                im[i] /= n;
            }
        }
    }
}
