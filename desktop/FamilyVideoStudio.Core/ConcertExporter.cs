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
        ExportMp4Async(project, projectsDirectory, width, height, afterRender: null, cancellationToken);

    /// <param name="afterRender">Test seam: runs after rendering, before the result is checked again and published.</param>
    internal static async Task<FinalExportInfo> ExportMp4Async(
        ProjectDocument project,
        string projectsDirectory,
        int width,
        int height,
        Func<CancellationToken, Task>? afterRender,
        CancellationToken cancellationToken)
    {
        var (approval, draft, report) = RequireReviewedExport(project);

        var exportDir = Path.Combine(projectsDirectory, "Exporte", project.Id);
        Directory.CreateDirectory(exportDir);
        var exportId = Guid.NewGuid().ToString("N");
        var finalPath = Path.Combine(exportDir, $"Konzert-{exportId}.mp4");
        var workspace = Path.Combine(exportDir, $".concert-render-{exportId}");
        Directory.CreateDirectory(workspace);

        try
        {
            var videoConcat = await RenderVideoClipsAsync(workspace, report, draft.Video, draft.Brightness, width, height, cancellationToken);
            var audioConcat = await RenderAudioClipsAsync(workspace, report, draft.Audio, cancellationToken);
            var provisional = Path.Combine(workspace, "concert.mp4");

            await RunFfmpegAsync([
                "-nostdin", "-xerror", "-n",
                "-f", "concat", "-safe", "1", "-protocol_whitelist", "file", "-i", videoConcat,
                "-f", "concat", "-safe", "1", "-protocol_whitelist", "file", "-i", audioConcat,
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart",
                provisional
            ], cancellationToken);

            // The originals or the approval may have changed while rendering, as in the predecessor
            // (studio.py: approved_export after render_concert). The provisional file is deleted with the workspace.
            if (afterRender is not null)
                await afterRender(cancellationToken);
            var recheck = RequireReviewedExport(project);
            if (!ReferenceEquals(recheck.Draft, draft) || recheck.Approval.Digest != approval.Digest || recheck.Approval.Mode != approval.Mode)
                throw new InvalidOperationException("Gib zuerst die aktuelle Schnittfassung frei.");

            File.Move(provisional, finalPath);

            var gaps = ComputeExportGaps(draft, report);
            var info = new FinalExportInfo
            {
                Digest = draft.Digest,
                Mode = approval.Mode,
                Path = finalPath,
                Width = width,
                Height = height,
                Fps = report.Fps,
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

    private static async Task<string> RenderVideoClipsAsync(
        string workspace, SyncReport report, List<MediaSpan> clips,
        Dictionary<string, int> brightness, int width, int height, CancellationToken ct)
    {
        var manifest = new StringBuilder("ffconcat version 1.0\n");
        for (var i = 0; i < clips.Count; i++)
        {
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

            var rateStr = rate.ToString("0.000000000", CultureInfo.InvariantCulture);
            var tpadDur = (1.0 / report.Fps).ToString("0.000000", CultureInfo.InvariantCulture);
            var filters =
                $"setpts=(PTS-STARTPTS)*{rateStr},fps={report.Fps}," +
                $"scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2," +
                $"{adjust}pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p," +
                $"tpad=stop_mode=clone:stop_duration={tpadDur}";

            var clipOut = Path.Combine(workspace, $"video-{i}.mp4");
            args.AddRange([
                "-map", mapping, "-vf", filters, "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
                "-c:v", "libx264", "-preset", "veryfast", "-bf", "0",
                "-video_track_timescale", (report.Fps * 1000).ToString(CultureInfo.InvariantCulture),
                clipOut
            ]);
            await RunFfmpegAsync(args, ct);
            manifest.Append($"file video-{i}.mp4\n");
        }
        var manifestPath = Path.Combine(workspace, "video.ffconcat");
        await File.WriteAllTextAsync(manifestPath, manifest.ToString(), Encoding.ASCII, ct);
        return manifestPath;
    }

    private static async Task<string> RenderAudioClipsAsync(
        string workspace, SyncReport report, List<MediaSpan> clips, CancellationToken ct)
    {
        var manifest = new StringBuilder("ffconcat version 1.0\n");
        for (var i = 0; i < clips.Count; i++)
        {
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
        }
        var manifestPath = Path.Combine(workspace, "audio.ffconcat");
        await File.WriteAllTextAsync(manifestPath, manifest.ToString(), Encoding.ASCII, ct);
        return manifestPath;
    }

    private static List<ExportGapInfo> ComputeExportGaps(DraftDocument draft, SyncReport report)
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
                ExportStartFrame = w.StartFrame - report.StartFrame - removed,
                ExportEndFrame = w.EndFrame - report.StartFrame - removed,
            });
        }
        return gaps;
    }

    private static async Task RunFfmpegAsync(List<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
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
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stderr = await stderrTask;
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg-Fehler: {(string.IsNullOrWhiteSpace(stderr) ? $"Exitcode {proc.ExitCode}" : stderr.Trim())}");
    }
}
