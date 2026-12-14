namespace FamilyVideoStudio.Core;

/// <summary>
/// How much a visible face counts when choosing a camera, shared by the smart cut and the AI direction. Works for
/// any event: values are measured per camera and moment, so a moving camera or a turning speaker is followed.
/// </summary>
public static class FaceWeighting
{
    /// <summary>A camera counts as showing the face in a spoken scene from this average face score on.</summary>
    public const double SpeechFaceThreshold = 0.35;

    /// <summary>Weight of the face score next to image quality: dominant while someone speaks, a bonus otherwise.</summary>
    public static double Weight(string audioType) => audioType == "speech" ? 1.0 : 0.3;

    /// <summary>
    /// The first frame after which another camera shows the face best for at least <paramref name="minFrames"/>,
    /// or null. Lets a shot end where a moving camera loses the face and another camera gains it.
    /// </summary>
    public static int? FirstFaceSwitch(
        MediaSignalAnalysis analysis, IReadOnlyList<string> recordingIds, int startFrame, int endFrame, int minFrames, int stepFrames)
    {
        string? Best(int f)
        {
            string? best = null;
            var bestFace = SpeechFaceThreshold;
            foreach (var rec in recordingIds)
            {
                var face = Average(analysis, rec, f, f + stepFrames);
                if (face >= bestFace) (best, bestFace) = (rec, face);
            }
            return best;
        }

        var first = Best(startFrame);
        if (first is null) return null;
        for (var f = startFrame + minFrames; f + minFrames <= endFrame; f += stepFrames)
        {
            var now = Best(f);
            if (now is null || now == first) continue;
            var persists = true;
            for (var g = f + stepFrames; g < f + minFrames; g += stepFrames)
                persists &= Best(g) == now;
            if (persists) return f;
        }
        return null;
    }

    /// <summary>Mean face score of a camera in a frame range (nearest sample for short ranges, 0 without samples).</summary>
    public static double Average(MediaSignalAnalysis analysis, string recordingId, int startFrame, int endFrame)
    {
        if (!analysis.VideoByRecording.TryGetValue(recordingId, out var samples) || samples.Count == 0) return 0;
        double sum = 0;
        var count = 0;
        foreach (var s in samples)
        {
            if (s.Frame < startFrame || s.Frame >= endFrame) continue;
            sum += s.FaceScore;
            count++;
        }
        if (count > 0) return sum / count;
        var mid = (startFrame + endFrame) / 2;
        return samples.MinBy(s => Math.Abs(s.Frame - mid))!.FaceScore;
    }
}
