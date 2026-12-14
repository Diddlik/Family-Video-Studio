namespace FamilyVideoStudio.Core;

/// <summary>
/// Tells spoken words (a poem, an announcement) from music. Speech has a syllable rhythm of about 3–6 per second
/// and many short pauses; piano and singing are continuous. Loudness alone does not work: a poem read without a
/// microphone is much quieter than the songs and was taken for silence.
/// Checked on a real concert (poem and song alternating): songs score 0.00–0.11, poems 0.58–0.81.
/// </summary>
internal static class SpeechFeature
{
    public const int SampleRate = 8000;
    public const int FramesPerSecond = 100;
    public const int FramesPerBin = 20; // one AudioBin = 0.2 s
    private const int SamplesPerFrame = SampleRate / FramesPerSecond;
    private const int FrameFft = 128;
    private const int HalfWindowFrames = 200; // the feature looks at 4 s around each bin
    private const int ModulationFft = 512;

    /// <summary>Adds the 300–3400 Hz power of each 10 ms frame of 16-bit mono PCM at <see cref="SampleRate"/>.</summary>
    public static void AddBandEnvelope(byte[] pcm, double rate, double[] envelope, int firstFrame)
    {
        var fft = Fft.Of(FrameFft);
        var re = new double[FrameFft];
        var im = new double[FrameFft];
        var hann = Hann(SamplesPerFrame);
        var lowBin = (int)Math.Ceiling(300.0 * FrameFft / SampleRate);
        var highBin = (int)Math.Floor(3400.0 * FrameFft / SampleRate);
        var frames = pcm.Length / 2 / SamplesPerFrame;
        for (var k = 0; k < frames; k++)
        {
            Array.Clear(re);
            Array.Clear(im);
            for (var j = 0; j < SamplesPerFrame; j++)
                re[j] = BitConverter.ToInt16(pcm, (k * SamplesPerFrame + j) * 2) / 32768.0 * hann[j];
            fft.Transform(re, im, inverse: false);
            double power = 0;
            for (var b = lowBin; b <= highBin; b++)
                power += re[b] * re[b] + im[b] * im[b];
            var target = firstFrame + (int)Math.Round(k * rate);
            if (target >= 0 && target < envelope.Length) envelope[target] = power;
        }
    }

    /// <summary>Speech likelihood 0..1 around one envelope frame: many pauses and a syllable rhythm.</summary>
    public static double Score(double[] envelope, int center)
    {
        var start = Math.Max(0, center - HalfWindowFrames);
        var end = Math.Min(envelope.Length, center + HalfWindowFrames);
        var count = end - start;
        if (count < FramesPerSecond) return 0;

        var mean = 0.0;
        for (var i = start; i < end; i++) mean += envelope[i];
        mean /= count;
        if (mean < 1e-9) return 0;

        // Share of frames more than 15 dB below the loud frames of the window.
        var levels = new double[count];
        for (var i = 0; i < count; i++) levels[i] = 10 * Math.Log10(envelope[start + i] + 1e-12);
        var sorted = (double[])levels.Clone();
        Array.Sort(sorted);
        var loud = sorted[(int)(0.9 * (count - 1))];
        var pauses = levels.Count(l => l < loud - 15) / (double)count;

        // Share of envelope modulation at 3–6 Hz (syllables) within 0.5–20 Hz.
        var fft = Fft.Of(ModulationFft);
        var re = new double[ModulationFft];
        var im = new double[ModulationFft];
        var hann = Hann(count);
        for (var i = 0; i < count; i++) re[i] = (envelope[start + i] / mean - 1) * hann[i];
        fft.Transform(re, im, inverse: false);
        double syllable = 0, all = 0;
        for (var b = 1; b <= ModulationFft / 2; b++)
        {
            var hz = b * (double)FramesPerSecond / ModulationFft;
            var p = re[b] * re[b] + im[b] * im[b];
            if (hz >= 0.5 && hz <= 20) all += p;
            if (hz >= 3 && hz <= 6) syllable += p;
        }
        var rhythm = all > 0 ? syllable / all : 0;

        return Ramp(pauses, 0.15, 0.30) * Ramp(rhythm, 0.15, 0.25);
    }

    private static double Ramp(double x, double from, double to) => Math.Clamp((x - from) / (to - from), 0, 1);

    private static double[] Hann(int n)
    {
        var w = new double[n];
        for (var i = 0; i < n; i++) w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Math.Max(1, n - 1));
        return w;
    }
}
