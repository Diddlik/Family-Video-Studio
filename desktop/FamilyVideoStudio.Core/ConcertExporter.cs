using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FamilyVideoStudio.Core;

public static class ConcertExporter
{
    private const int SampleRate = 48000;

    public static Task<FinalExportInfo> ExportMp4Async(
        ProjectDocument project,
        string projectsDirectory,
        int width = 1920,
        int height = 1080,
        CancellationToken cancellationToken = default) =>
        ExportMp4Async(project, projectsDirectory, ExportSettings.Legacy(width, height), null, null, cancellationToken);

    public static Task<FinalExportInfo> ExportMp4Async(
        ProjectDocument project,
        string projectsDirectory,
        ExportSettings settings,
        IProgress<ExportProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ExportMp4Async(project, projectsDirectory, settings, progress, null, cancellationToken);

    /// <summary>Default file in the project's export folder, used when the settings name no path.</summary>
    public static string DefaultOutputPath(ProjectDocument project, string projectsDirectory) =>
        Path.Combine(projectsDirectory, "Exporte", project.Id, $"Konzert-{Guid.NewGuid():N}.mp4");

    /// <param name="afterRender">Test seam: runs after rendering, before the result is checked again and published.</param>
    internal static async Task<FinalExportInfo> ExportMp4Async(
        ProjectDocument project,
        string projectsDirectory,
        ExportSettings settings,
        IProgress<ExportProgress>? progress,
        Func<CancellationToken, Task>? afterRender,
        CancellationToken cancellationToken)
    {
        settings.Validate();
        var (approval, draft, report) = RequireReviewedExport(project);

        var finalPath = Path.GetFullPath(settings.OutputPath ?? DefaultOutputPath(project, projectsDirectory));
        if (!finalPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Der Export wird als MP4-Datei gespeichert; der Dateiname muss auf .mp4 enden.");
        var exportDir = Path.GetDirectoryName(finalPath)!;
        Directory.CreateDirectory(exportDir);
        // Next to the result, so the finished file is moved, not copied, even on another drive.
        var workspace = Path.Combine(exportDir, $".concert-render-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        var cards = new List<(TitleCard Card, bool Intro)>();
        if (draft.Intro is { } introCard) cards.Add((introCard, true));
        if (draft.Outro is { } outroCard) cards.Add((outroCard, false));
        var steps = new ExportSteps(progress, draft.Video.Count + draft.Audio.Count + 1 + cards.Count);

        try
        {
            var timing = CardTiming.Of(draft, report.Fps);
            var layers = new List<CardLayer>();
            foreach (var (card, intro) in cards)
            {
                steps.Report(intro ? "Titelkarte wird gestaltet …" : "Abspann wird gestaltet …");
                var path = Path.Combine(workspace, intro ? "card-intro.mkv" : "card-outro.mkv");
                await TitleCardRenderer.RenderLayerAsync(project, card, intro, settings.Width, settings.Height, path, cancellationToken);
                layers.Add(new CardLayer(card, intro, path, intro ? timing.IntroStart : timing.OutroStart));
                steps.Done();
            }
            var videoConcat = await RenderVideoClipsAsync(workspace, report, draft, settings, steps, cancellationToken, layers);
            var audioConcat = await RenderAudioClipsAsync(workspace, report, draft.Audio, steps, cancellationToken, layers);
            // The title card is the picture of the file in Explorer and in players; without one, the closing card.
            string? cover = null;
            if (layers.FirstOrDefault() is { } coverLayer)
            {
                cover = Path.Combine(workspace, "cover.jpg");
                var coverWidth = Math.Min(settings.Width, 1920);
                var coverHeight = (int)Math.Round(coverWidth * settings.Height / (double)settings.Width / 2) * 2;
                await TitleCardRenderer.RenderCoverAsync(coverLayer.Path, coverLayer.Card, coverWidth, coverHeight, cover, cancellationToken);
            }
            var provisional = Path.Combine(workspace, "concert.mp4");

            steps.Report("Fertige Datei wird zusammengesetzt …");
            List<string> mux = [
                "-nostdin", "-xerror", "-n",
                "-f", "concat", "-safe", "1", "-protocol_whitelist", "file", "-i", videoConcat,
                "-f", "concat", "-safe", "1", "-protocol_whitelist", "file", "-i", audioConcat,
            ];
            if (cover is not null)
                mux.AddRange(["-i", cover]);
            mux.AddRange(["-map", "0:v:0", "-map", "1:a:0"]);
            if (cover is not null)
                mux.AddRange(["-map", "2:v:0", "-c:v:1", "mjpeg", "-disposition:v:1", "attached_pic"]);
            mux.AddRange(["-c:v:0", "copy", "-c:a", "aac", "-b:a", $"{settings.AudioBitrateKbps}k", "-movflags", "+faststart"]);
            if (settings.Codec == ExportCodec.Hevc)
                mux.AddRange(["-tag:v:0", "hvc1"]);
            mux.Add(provisional);
            await RunFfmpegAsync(mux, cancellationToken);
            steps.Done();

            // The originals or the approval may have changed while rendering, as in the predecessor
            // (studio.py: approved_export after render_concert). The provisional file is deleted with the workspace.
            if (afterRender is not null)
                await afterRender(cancellationToken);
            var recheck = RequireReviewedExport(project);
            if (!ReferenceEquals(recheck.Draft, draft) || recheck.Approval.Digest != approval.Digest || recheck.Approval.Mode != approval.Mode)
                throw new InvalidOperationException("Gib zuerst die aktuelle Schnittfassung frei.");

            File.Move(provisional, finalPath, overwrite: true);

            var gaps = ComputeExportGaps(draft, report, (int)Math.Round(timing.FilmOffset * report.Fps));
            var info = new FinalExportInfo
            {
                Digest = draft.Digest,
                Mode = approval.Mode,
                Path = finalPath,
                Width = settings.Width,
                Height = settings.Height,
                Fps = report.Fps,
                Encoder = settings.EncoderName,
                Gaps = gaps,
            };
            project.FinalExport = info;
            return info;
        }
        finally
        {
            if (Directory.Exists(workspace))
            {
                try { Directory.Delete(workspace, recursive: true); } catch { }
            }
        }
    }

    /// <summary>
    /// The full validator first (it also rejects projects of the predecessor), then the approval of exactly this draft,
    /// in the order of the predecessor (studio.py: reviewed_draft, then the approval).
    /// </summary>
    private static (ExportApproval Approval, DraftDocument Draft, SyncReport Report) RequireReviewedExport(ProjectDocument project)
    {
        ConcertDraftValidator.Validate(project);
        var approval = ConcertDraftEngine.RequireApprovedExport(project);
        return (approval, project.Draft!, project.Synchronization!);
    }

    /// <summary>A rendered card: where it starts in the concert film, or that it stands alone before or after it.</summary>
    private sealed record CardLayer(TitleCard Card, bool Intro, string Path, double FilmStart)
    {
        public bool Alone => Card.Audio == TitleCard.AudioSilence;
    }

    private static async Task<string> RenderVideoClipsAsync(
        string workspace, SyncReport report, DraftDocument draft, ExportSettings settings, ExportSteps steps, CancellationToken ct,
        IReadOnlyList<CardLayer> cards)
    {
        var inv = CultureInfo.InvariantCulture;
        var overFilm = cards.Where(c => !c.Alone).ToList();
        var (clips, brightness) = (draft.Video, draft.Brightness);
        var (width, height) = (settings.Width, settings.Height);
        // Titles are burnt in while each clip is encoded anyway, so they cost no extra pass.
        var titleEvents = draft.Titles is { Count: > 0 } titles
            ? TitleRenderer.Events(titles, TitleRenderer.FilmSegments(clips, report.Fps), report.Fps)
            : [];
        if (TitleRenderer.BuildAss(titleEvents) is { } ass)
            await File.WriteAllTextAsync(Path.Combine(workspace, "titles.ass"), ass, new UTF8Encoding(false), ct);
        var clipStartSec = 0.0;
        var manifest = new StringBuilder("ffconcat version 1.0\n");
        foreach (var card in cards.Where(c => c.Alone && c.Intro))
            manifest.Append($"file {await RenderAloneCardAsync(card)}\n");
        for (var i = 0; i < clips.Count; i++)
        {
            steps.Report($"Bild: Clip {i + 1} von {clips.Count} ({settings.EncoderName}) …");
            var clip = clips[i];
            var frames = clip.EndFrame - clip.StartFrame;
            var args = new List<string> { "-nostdin", "-xerror", "-n", "-filter_threads", "1" };
            double rate = 1.0;
            string mapping;
            string adjust = "";

            if (clip.Recording is null || clip.SourceIndex is null || clip.StreamIndex is null)
            {
                args.AddRange(["-f", "lavfi", "-i", $"color=black:s={width}x{height}:r={report.Fps}"]);
                mapping = "0:v:0";
            }
            else
            {
                var source = report.Recordings[clip.Recording][clip.SourceIndex.Value];
                rate = source.Rate > 0 ? source.Rate : 1.0;
                var seek = Math.Max(0.0, (clip.StartFrame / (double)report.Fps - source.OffsetSeconds) / rate);
                var dur = frames / (double)report.Fps / rate;
                args.AddRange([
                    "-protocol_whitelist", "file",
                    "-ss", seek.ToString("0.000000000", CultureInfo.InvariantCulture),
                    "-t", (dur + 0.12).ToString("0.000000000", CultureInfo.InvariantCulture),
                    "-i", source.Path
                ]);
                mapping = $"0:{clip.StreamIndex.Value}";
                if (brightness.TryGetValue(clip.Recording, out var level) && level != 0)
                {
                    var factor = (1.0 + level / 100.0).ToString("0.0000", CultureInfo.InvariantCulture);
                    adjust = $"colorchannelmixer=rr={factor}:gg={factor}:bb={factor},";
                }
            }

            var clipEndSec = clipStartSec + frames / (double)report.Fps;
            // The ass filter reads film time: shift the clip to its place in the film and back afterwards.
            var titleFilter = titleEvents.Any(t => t.StartSec < clipEndSec && clipStartSec < t.EndSec)
                ? $"setpts=PTS+{clipStartSec.ToString("0.000000", CultureInfo.InvariantCulture)}/TB,ass=titles.ass,setpts=PTS-STARTPTS,"
                : "";
            clipStartSec = clipEndSec;
            var rateStr = rate.ToString("0.000000000", CultureInfo.InvariantCulture);
            var tpadDur = (1.0 / report.Fps).ToString("0.000000", CultureInfo.InvariantCulture);
            var picture =
                $"setpts=(PTS-STARTPTS)*{rateStr},fps={report.Fps}," +
                $"scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2," +
                $"{adjust}pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1";
            var finish = $"{titleFilter}format=yuv420p,tpad=stop_mode=clone:stop_duration={tpadDur}";
            var clipFilmStart = clipEndSec - frames / (double)report.Fps;
            // A card over the film is laid onto every clip it touches, at its place in the film; titles stay on top.
            var card = overFilm.FirstOrDefault(c =>
                c.FilmStart < clipEndSec && clipFilmStart < c.FilmStart + CardTiming.CardFrames(c.Card, report.Fps) / (double)report.Fps);
            if (card is not null)
            {
                var skip = Math.Max(0, clipFilmStart - card.FilmStart);
                var lead = Math.Max(0, card.FilmStart - clipFilmStart);
                args.AddRange(["-ss", skip.ToString("0.000000", inv), "-i", card.Path]);
                args.AddRange(["-filter_complex",
                    $"[{mapping}]{picture}[film];[1:v]setpts=PTS-STARTPTS+{lead.ToString("0.000000", inv)}/TB[card];" +
                    $"[film][card]overlay=eof_action=pass:repeatlast=0,{finish}[out]",
                    "-map", "[out]"]);
            }
            else
            {
                args.AddRange(["-map", mapping, "-vf", $"{picture},{finish}"]);
            }

            var clipOut = Path.Combine(workspace, $"video-{i}.mp4");
            args.AddRange([
                "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
                .. settings.VideoEncoderArguments(),
                "-video_track_timescale", (report.Fps * 1000).ToString(CultureInfo.InvariantCulture),
                clipOut
            ]);
            await RunFfmpegAsync(args, ct, workingDirectory: workspace);
            manifest.Append($"file video-{i}.mp4\n");
            steps.Done();
        }
        foreach (var card in cards.Where(c => c.Alone && !c.Intro))
            manifest.Append($"file {await RenderAloneCardAsync(card)}\n");
        var manifestPath = Path.Combine(workspace, "video.ffconcat");
        await File.WriteAllTextAsync(manifestPath, manifest.ToString(), Encoding.ASCII, ct);
        return manifestPath;

        // A card that stands alone: over black, encoded like the clips so the concat can copy it.
        async Task<string> RenderAloneCardAsync(CardLayer card)
        {
            var name = card.Intro ? "video-card-intro.mp4" : "video-card-outro.mp4";
            var frames = CardTiming.CardFrames(card.Card, report.Fps);
            await RunFfmpegAsync([
                "-nostdin", "-xerror", "-n", "-filter_threads", "1",
                "-f", "lavfi", "-i", $"color=black:s={width}x{height}:r={report.Fps}",
                "-i", card.Path,
                "-filter_complex", "[0:v][1:v]overlay=eof_action=pass:repeatlast=0,setsar=1,format=yuv420p[out]", "-map", "[out]",
                "-frames:v", frames.ToString(inv),
                .. settings.VideoEncoderArguments(),
                "-video_track_timescale", (report.Fps * 1000).ToString(inv),
                Path.Combine(workspace, name),
            ], ct, workingDirectory: workspace);
            return name;
        }
    }

    private static async Task<string> RenderAudioClipsAsync(
        string workspace, SyncReport report, List<MediaSpan> clips, ExportSteps steps, CancellationToken ct,
        IReadOnlyList<CardLayer> cards)
    {
        var manifest = new StringBuilder("ffconcat version 1.0\n");
        // Cards that stand alone get silence of exactly their length, so picture and sound stay together.
        async Task Silence(CardLayer card)
        {
            var name = card.Intro ? "audio-card-intro.wav" : "audio-card-outro.wav";
            var samples = CardTiming.CardFrames(card.Card, report.Fps) * (SampleRate / report.Fps);
            await RunFfmpegAsync([
                "-nostdin", "-xerror", "-n", "-f", "lavfi", "-i", $"anullsrc=r={SampleRate}:cl=stereo",
                "-af", $"atrim=end_sample={samples}", "-c:a", "pcm_s16le", Path.Combine(workspace, name),
            ], ct);
            manifest.Append($"file {name}\n");
        }
        foreach (var card in cards.Where(c => c.Alone && c.Intro)) await Silence(card);
        for (var i = 0; i < clips.Count; i++)
        {
            steps.Report($"Ton: Abschnitt {i + 1} von {clips.Count} …");
            var clip = clips[i];
            var frames = clip.EndFrame - clip.StartFrame;
            var samples = frames * (SampleRate / report.Fps);
            var args = new List<string> { "-nostdin", "-xerror", "-n", "-filter_threads", "1" };
            double rate = 1.0;
            string mapping;

            if (clip.Recording is null || clip.SourceIndex is null || clip.StreamIndex is null)
            {
                args.AddRange(["-f", "lavfi", "-i", $"anullsrc=r={SampleRate}:cl=stereo"]);
                mapping = "0:a:0";
            }
            else
            {
                var source = report.Recordings[clip.Recording][clip.SourceIndex.Value];
                rate = source.Rate > 0 ? source.Rate : 1.0;
                var seek = Math.Max(0.0, (clip.StartFrame / (double)report.Fps - source.OffsetSeconds) / rate);
                var dur = frames / (double)report.Fps / rate;
                args.AddRange([
                    "-protocol_whitelist", "file",
                    "-ss", seek.ToString("0.000000000", CultureInfo.InvariantCulture),
                    "-t", (dur + 0.12).ToString("0.000000000", CultureInfo.InvariantCulture),
                    "-i", source.Path
                ]);
                mapping = $"0:{clip.StreamIndex.Value}";
            }

            var filters = $"aformat=sample_rates={SampleRate}:channel_layouts=stereo";
            if (Math.Abs(rate - 1.0) > 1e-9)
                filters += $",atempo={(1.0 / rate).ToString("0.000000000", CultureInfo.InvariantCulture)}";
            filters += $",apad=pad_len={2 * SampleRate / report.Fps},atrim=end_sample={samples}";

            var clipOut = Path.Combine(workspace, $"audio-{i}.wav");
            args.AddRange(["-map", mapping, "-af", filters, "-c:a", "pcm_s16le", "-rf64", "auto", clipOut]);
            await RunFfmpegAsync(args, ct);
            manifest.Append($"file audio-{i}.wav\n");
            steps.Done();
        }
        foreach (var card in cards.Where(c => c.Alone && !c.Intro)) await Silence(card);
        var manifestPath = Path.Combine(workspace, "audio.ffconcat");
        await File.WriteAllTextAsync(manifestPath, manifest.ToString(), Encoding.ASCII, ct);
        return manifestPath;
    }

    private static List<ExportGapInfo> ComputeExportGaps(DraftDocument draft, SyncReport report, int introFrames)
    {
        var gaps = new List<ExportGapInfo>();
        foreach (var w in draft.Warnings)
        {
            var removed = draft.Cuts
                .Where(c => c.EndFrame <= w.StartFrame)
                .Sum(c => c.EndFrame - c.StartFrame);
            gaps.Add(new ExportGapInfo
            {
                Kind = w.Kind,
                StartFrame = w.StartFrame,
                EndFrame = w.EndFrame,
                ExportStartFrame = w.StartFrame - report.StartFrame - removed + introFrames,
                ExportEndFrame = w.EndFrame - report.StartFrame - removed + introFrames,
            });
        }
        return gaps;
    }

    private static async Task RunFfmpegAsync(List<string> args, CancellationToken ct, string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            WorkingDirectory = workingDirectory ?? "",
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("ffmpeg konnte nicht gestartet werden.");
        // Cancelling must stop the encoder, not only stop waiting for it.
        using var kill = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });
        var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await proc.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        var stderr = await stderrTask;
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg-Fehler: {(string.IsNullOrWhiteSpace(stderr) ? $"Exitcode {proc.ExitCode}" : stderr.Trim())}");
    }

    /// <summary>Counts finished steps and reports them; one step per clip and one for the final file.</summary>
    private sealed class ExportSteps(IProgress<ExportProgress>? progress, int total)
    {
        private int _done;
        public void Report(string text) => progress?.Report(new ExportProgress(_done, total, text));
        public void Done() => _done++;
    }
}
