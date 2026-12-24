namespace FamilyVideoStudio.Core;

public sealed record DetectedScene(
    int StartFrame,
    int EndFrame,
    string AudioType,
    string BoundaryReason);

public static class SceneDetector
{
    private const double VisualSceneThreshold = 0.36;
    private const double MinSceneSeconds = 2.5;
    private const double MaxSceneSeconds = 45.0;

    public static IReadOnlyList<DetectedScene> DetectScenes(ProjectDocument project, MediaSignalAnalysis analysis, int? maxScenes = null)
    {
        var report = project.Synchronization
            ?? throw new InvalidOperationException("Das Projekt ist noch nicht synchronisiert.");

        var fps = report.Fps;
        var startFrame = report.StartFrame;
        var endFrame = report.EndFrame;
        if (endFrame <= startFrame) return [];

        var minFrames = Math.Max(fps, (int)Math.Round(MinSceneSeconds * fps));
        var maxFrames = Math.Max(minFrames * 2, (int)Math.Round(MaxSceneSeconds * fps));
        var isConcert = !string.Equals(project.Profile, "urlaub", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(project.Profile, "familie", StringComparison.OrdinalIgnoreCase);

        // Map frame -> highest-priority boundary reason.
        var boundaries = new SortedDictionary<int, string>
        {
            [startFrame] = "Start",
            [endFrame] = "Ende",
        };

        void AddBoundary(int frame, string reason, int mergeRadius)
        {
            if (frame <= startFrame || frame >= endFrame) return;
            // Snap to an existing nearby boundary instead of creating micro-scenes.
            foreach (var existing in boundaries.Keys)
            {
                if (Math.Abs(existing - frame) < mergeRadius)
                    return;
            }
            boundaries[frame] = reason;
        }

        // 1. Source / Clip File Boundaries (essential for vacation videos with many separate clips!).
        var masterRec = report.Master ?? project.Recordings.FirstOrDefault()?.Id;
        if (masterRec is not null && report.Recordings.TryGetValue(masterRec, out var masterSources))
        {
            foreach (var src in masterSources)
            {
                if (src.Video is null) continue;
                AddBoundary(src.Video.StartFrame, "Clip-Grenze", fps);
                AddBoundary(src.Video.EndFrame, "Clip-Grenze", fps);
            }
        }

        // 2. Audio State Transitions (speech / music / applause / quiet) with rolling smoothing + hysteresis!
        if (analysis.AudioBins.Count > 0)
        {
            var windowBins = Math.Max(3, (int)Math.Round(2.0 * fps / 5.0)); // ~2.0 s smoothing window
            var binStates = new string[analysis.AudioBins.Count];
            for (var i = 0; i < analysis.AudioBins.Count; i++)
            {
                var lo = Math.Max(0, i - windowBins / 2);
                var hi = Math.Min(analysis.AudioBins.Count - 1, i + windowBins / 2);
                binStates[i] = AiSceneCatalogBuilder.ClassifyAudioType(
                    analysis, analysis.AudioBins[lo].StartFrame, analysis.AudioBins[hi].EndFrame, isConcert);
            }

            // Unsmoothed state of every bin, to place a detected change precisely.
            var rawStates = analysis.AudioBins.Select(b => AiSceneCatalogBuilder.ClassifyAudioType(analysis, b.StartFrame, b.EndFrame, isConcert)).ToArray();
            var currentState = binStates[0];
            var runState = currentState;
            var runStartIdx = 0;
            var minPersistBins = Math.Max(2, (int)Math.Round(MinSceneSeconds * fps / 5.0));

            for (var i = 1; i < binStates.Length; i++)
            {
                if (binStates[i] != runState)
                {
                    runState = binStates[i];
                    runStartIdx = i;
                }
                if (runState != currentState && (i - runStartIdx + 1) >= minPersistBins)
                {
                    var prevState = currentState;
                    var split = RefineSplit(rawStates, runStartIdx, windowBins, prevState, runState);
                    currentState = runState;
                    // In non-concert single-camera footage, ignore ambient/wind/quiet jitter mid-clip.
                    if (!isConcert && project.Recordings.Count <= 1 && prevState != "speech" && currentState != "speech")
                        continue;
                    var transitionFrame = analysis.AudioBins[split].StartFrame;
                    AddBoundary(transitionFrame, $"Audio-Wechsel ({currentState})", minFrames);
                }
            }
        }

        // 3. Visual Scene-Change Detection (histogram + pixel jumps on primary or active recordings).
        var primarySamples = masterRec is not null && analysis.VideoByRecording.TryGetValue(masterRec, out var ms) && ms.Count > 0
            ? ms
            : analysis.VideoByRecording.Values.OrderByDescending(v => v.Count).FirstOrDefault();

        if (primarySamples is { Count: > 1 })
        {
            var accumulatedDelta = 0.0;
            var lastVisualBoundary = startFrame;
            for (var i = 1; i < primarySamples.Count; i++)
            {
                var sample = primarySamples[i];
                accumulatedDelta += sample.SceneDelta;
                if (sample.SceneDelta >= VisualSceneThreshold)
                {
                    // Local peak check so a 2-second pan doesn't emit consecutive boundaries.
                    var prevDelta = primarySamples[i - 1].SceneDelta;
                    var nextDelta = i + 1 < primarySamples.Count ? primarySamples[i + 1].SceneDelta : 0.0;
                    if (sample.SceneDelta >= prevDelta && sample.SceneDelta >= nextDelta)
                    {
                        AddBoundary(sample.Frame, "Visueller Szenenwechsel", minFrames);
                        accumulatedDelta = 0.0;
                        lastVisualBoundary = sample.Frame;
                    }
                }
                else if (!isConcert && accumulatedDelta >= 1.15 && (sample.Frame - lastVisualBoundary) >= 5 * fps)
                {
                    AddBoundary(sample.Frame, "Kameraschwenk / Motivwechsel", minFrames);
                    accumulatedDelta = 0.0;
                    lastVisualBoundary = sample.Frame;
                }
            }
        }

        // 4. Build scenes and gently subdivide overly long homogeneous spans (> MaxSceneSeconds).
        var rawPoints = boundaries.ToList();
        var scenes = new List<DetectedScene>();
        for (var i = 0; i + 1 < rawPoints.Count; i++)
        {
            var segStart = rawPoints[i].Key;
            var segEnd = rawPoints[i + 1].Key;
            var reason = rawPoints[i].Value;
            if (segEnd <= segStart) continue;

            var length = segEnd - segStart;
            if (length <= maxFrames)
            {
                scenes.Add(new DetectedScene(
                    segStart, segEnd,
                    AiSceneCatalogBuilder.ClassifyAudioType(analysis, segStart, segEnd, isConcert),
                    reason));
            }
            else
            {
                var chunks = (int)Math.Ceiling(length / (double)maxFrames);
                var chunkLen = length / chunks;
                for (var c = 0; c < chunks; c++)
                {
                    var f0 = segStart + c * chunkLen;
                    var f1 = c == chunks - 1 ? segEnd : segStart + (c + 1) * chunkLen;
                    scenes.Add(new DetectedScene(
                        f0, f1,
                        AiSceneCatalogBuilder.ClassifyAudioType(analysis, f0, f1, isConcert),
                        c == 0 ? reason : "Abschnitt"));
                }
            }
        }

        // Cap total Vision calls for multi-hour footage when requested, merging internal boundaries before clip boundaries.
        if (maxScenes is int cap)
        {
            while (scenes.Count > cap)
            {
                int leftIdx;
                int rightIdx;

                var bestNonClipIdx = -1;
                var bestNonClipLen = int.MaxValue;
                for (var i = 1; i < scenes.Count; i++)
                {
                    if (scenes[i].BoundaryReason == SceneTrackEngine.FileBoundaryReason) continue;
                    var combinedLen = (scenes[i - 1].EndFrame - scenes[i - 1].StartFrame)
                        + (scenes[i].EndFrame - scenes[i].StartFrame);
                    if (combinedLen < bestNonClipLen)
                    {
                        bestNonClipLen = combinedLen;
                        bestNonClipIdx = i;
                    }
                }

                if (bestNonClipIdx >= 1)
                {
                    leftIdx = bestNonClipIdx - 1;
                    rightIdx = bestNonClipIdx;
                }
                else
                {
                    var shortestIdx = 0;
                    var shortestLen = int.MaxValue;
                    for (var i = 0; i < scenes.Count; i++)
                    {
                        var len = scenes[i].EndFrame - scenes[i].StartFrame;
                        if (len < shortestLen)
                        {
                            shortestLen = len;
                            shortestIdx = i;
                        }
                    }
                    var mergeTarget = shortestIdx == 0 ? 1
                        : (shortestIdx == scenes.Count - 1 ? shortestIdx - 1
                            : (scenes[shortestIdx - 1].AudioType == scenes[shortestIdx].AudioType ? shortestIdx - 1 : shortestIdx + 1));

                    leftIdx = Math.Min(shortestIdx, mergeTarget);
                    rightIdx = Math.Max(shortestIdx, mergeTarget);
                }

                var merged = new DetectedScene(
                    scenes[leftIdx].StartFrame,
                    scenes[rightIdx].EndFrame,
                    AiSceneCatalogBuilder.ClassifyAudioType(analysis, scenes[leftIdx].StartFrame, scenes[rightIdx].EndFrame, isConcert),
                    scenes[leftIdx].BoundaryReason);
                scenes[leftIdx] = merged;
                scenes.RemoveAt(rightIdx);
            }
        }

        return scenes;
    }

    /// <summary>
    /// The smoothing shifts a change by up to a second. Around it, the boundary goes where the unsmoothed bins before it
    /// best match the old state and those after it the new one.
    /// </summary>
    private static int RefineSplit(string[] raw, int around, int radius, string before, string after)
    {
        var lo = Math.Max(1, around - radius);
        var hi = Math.Min(raw.Length - 1, around + radius);
        var best = around;
        var bestScore = int.MinValue;
        for (var k = lo; k <= hi; k++)
        {
            var score = 0;
            for (var i = lo - 1; i <= hi; i++)
                score += i < k ? (raw[i] == before ? 1 : raw[i] == after ? -1 : 0) : (raw[i] == after ? 1 : raw[i] == before ? -1 : 0);
            if (score > bestScore || (score == bestScore && Math.Abs(k - around) < Math.Abs(best - around)))
                (best, bestScore) = (k, score);
        }
        return best;
    }

    public static int PickBestFrame(MediaSignalAnalysis analysis, string recordingId, int startFrame, int endFrame)
    {
        var mid = (startFrame + endFrame) / 2;
        if (!analysis.VideoByRecording.TryGetValue(recordingId, out var samples) || samples.Count == 0)
            return mid;

        VideoSample? best = null;
        foreach (var s in samples)
        {
            if (s.Frame < startFrame || s.Frame >= endFrame) continue;
            if (best is null || s.Score > best.Score)
                best = s;
        }
        return best?.Frame ?? mid;
    }
}
