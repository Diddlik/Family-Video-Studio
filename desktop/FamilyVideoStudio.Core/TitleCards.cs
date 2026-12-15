using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

/// <summary>
/// A title card at the start of the film or a closing card at its end (ticket 25): a background (colour, gradient,
/// own picture or a still from the video), optionally moving slowly (Ken Burns), with text on top.
/// </summary>
public sealed class TitleCard
{
    public const string BackgroundColor = "color";
    public const string BackgroundGradient = "gradient";
    public const string BackgroundImage = "image";
    public const string BackgroundStill = "still";

    /// <summary>The card lies over the film; the concert sound goes on and the film keeps its length.</summary>
    public const string AudioOver = "over";
    /// <summary>The card stands before or after the film, with silence; the film becomes longer.</summary>
    public const string AudioSilence = "silence";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("style")]
    public TitleStyle Style { get; set; } = TitleStyle.Default;

    [JsonPropertyName("duration_ms")]
    public int DurationMs { get; set; } = 4000;

    /// <summary>How long the card blends into the film (or out of black, when it stands alone).</summary>
    [JsonPropertyName("fade_ms")]
    public int FadeMs { get; set; } = 800;

    [JsonPropertyName("audio")]
    public string Audio { get; set; } = AudioOver;

    [JsonPropertyName("background")]
    public string Background { get; set; } = BackgroundGradient;

    [JsonPropertyName("color")]
    public string Color { get; set; } = "#101820";

    [JsonPropertyName("color2")]
    public string Color2 { get; set; } = "#3A2A5C";

    /// <summary>Own picture: only read, never changed.</summary>
    [JsonPropertyName("image_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImagePath { get; set; }

    /// <summary>Still from the video: concert frame and the camera showing it.</summary>
    [JsonPropertyName("still_frame")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StillFrame { get; set; }

    [JsonPropertyName("still_recording")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StillRecording { get; set; }

    [JsonPropertyName("still_source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StillSource { get; set; }

    [JsonPropertyName("still_stream")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StillStream { get; set; }

    /// <summary>Slow zoom and pan over a picture background: the view at the start and at the end of the card.</summary>
    [JsonPropertyName("ken_burns")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KenBurns? KenBurns { get; set; }

    [JsonIgnore]
    public bool HasPicture => Background is BackgroundImage or BackgroundStill;

    public TitleCard Clone()
    {
        var c = (TitleCard)MemberwiseClone();
        c.KenBurns = KenBurns is null ? null : KenBurns with { };
        return c;
    }

    /// <summary>A card with sensible values, for the intro or the outro.</summary>
    public static TitleCard Create(bool intro) => new()
    {
        Text = intro ? "Konzert" : "Danke fürs Zuschauen",
        Style = (intro ? TitleStyle.Default : TitleStyle.Default with { Size = 80 }) with { Y = 0.5 },
    };
}

/// <summary>The view on the picture: zoom (1 = whole picture) and the centre of the view (0–1).</summary>
public sealed record KenBurnsView(
    [property: JsonPropertyName("zoom")] double Zoom = 1,
    [property: JsonPropertyName("x")] double X = 0.5,
    [property: JsonPropertyName("y")] double Y = 0.5);

public sealed record KenBurns
{
    [JsonPropertyName("from")]
    public KenBurnsView From { get; init; } = new();

    [JsonPropertyName("to")]
    public KenBurnsView To { get; init; } = new(1.25);

    [JsonPropertyName("easing")]
    public string Easing { get; init; } = TitleKeyframe.Smooth;
}

/// <summary>Where the cards lie in the film, in seconds of the exported film.</summary>
public sealed record CardTiming(double FilmSeconds, double IntroStart, double IntroSeconds, double OutroStart, double OutroSeconds,
    bool IntroAlone, bool OutroAlone)
{
    /// <summary>Length of the exported film with the cards that stand alone.</summary>
    public double TotalSeconds => FilmSeconds + (IntroAlone ? IntroSeconds : 0) + (OutroAlone ? OutroSeconds : 0);

    /// <summary>Where the concert film starts in the exported film.</summary>
    public double FilmOffset => IntroAlone ? IntroSeconds : 0;

    public static CardTiming Of(DraftDocument draft, int fps)
    {
        var film = draft.Video.Sum(c => c.EndFrame - c.StartFrame) / (double)fps;
        var intro = draft.Intro is { } i ? CardFrames(i, fps) / (double)fps : 0;
        var outro = draft.Outro is { } o ? CardFrames(o, fps) / (double)fps : 0;
        var introAlone = draft.Intro?.Audio == TitleCard.AudioSilence;
        var outroAlone = draft.Outro?.Audio == TitleCard.AudioSilence;
        return new CardTiming(film, 0, intro, outroAlone ? film : film - outro, outro, introAlone, outroAlone);
    }

    /// <summary>The card length in whole frames, so cards that stand alone keep picture and sound in step.</summary>
    public static int CardFrames(TitleCard card, int fps) => Math.Max(1, (int)Math.Round(card.DurationMs * fps / 1000.0));
}

/// <summary>Renders a card with ffmpeg: background, Ken Burns, text (libass) and the blend as transparency.</summary>
public static class TitleCardRenderer
{
    /// <summary>
    /// Writes the card as a short video with transparency (FFV1, yuva420p). Laid over the film or over black,
    /// it gives the same picture in the export, in the live preview and in the MP4 cover.
    /// </summary>
    public static async Task RenderLayerAsync(
        ProjectDocument project, TitleCard card, bool intro, int width, int height, string outputPath, CancellationToken ct)
    {
        var report = project.Synchronization ?? throw new InvalidOperationException("Das Projekt hat keine Synchronisation.");
        var fps = report.Fps;
        var frames = CardTiming.CardFrames(card, fps);
        var seconds = frames / (double)fps;
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        var inv = CultureInfo.InvariantCulture;
        var args = new List<string> { "-nostdin", "-y", "-filter_threads", "1" };
        var chain = new StringBuilder();

        string? picture = card.Background switch
        {
            TitleCard.BackgroundImage when card.ImagePath is { } p && File.Exists(p) => p,
            TitleCard.BackgroundStill => await GrabStillAsync(project, card, Path.Combine(dir, stem + "-still.png"), ct),
            _ => null,
        };
        if (picture is not null)
        {
            args.AddRange(["-protocol_whitelist", "file", "-loop", "1", "-framerate", fps.ToString(inv), "-t", seconds.ToString("0.000", inv), "-i", picture]);
            if (card.KenBurns is { } kb)
            {
                // Twice the output size, so the slow movement does not judder in whole pixels.
                var (w2, h2) = (width * 2, height * 2);
                chain.Append($"scale={w2}:{h2}:force_original_aspect_ratio=increase,crop={w2}:{h2},setsar=1,")
                     .Append($"zoompan=z='{KenBurnsExpr(kb, frames, v => v.Zoom)}'")
                     .Append($":x='clip(({KenBurnsExpr(kb, frames, v => v.X)})*iw-iw/zoom/2,0,iw-iw/zoom)'")
                     .Append($":y='clip(({KenBurnsExpr(kb, frames, v => v.Y)})*ih-ih/zoom/2,0,ih-ih/zoom)'")
                     .Append($":d=1:s={width}x{height}:fps={fps},");
            }
            else
            {
                chain.Append($"scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},setsar=1,fps={fps},");
            }
        }
        else if (card.Background == TitleCard.BackgroundGradient)
        {
            args.AddRange(["-f", "lavfi", "-i",
                $"gradients=s={width}x{height}:c0={Hex(card.Color)}:c1={Hex(card.Color2)}:x0=0:y0=0:x1={width / 3}:y1={height}:n=2:speed=0.00001:r={fps}:d={seconds.ToString("0.000", inv)}"]);
        }
        else
        {
            args.AddRange(["-f", "lavfi", "-i", $"color=c={Hex(card.Color)}:s={width}x{height}:r={fps}:d={seconds.ToString("0.000", inv)}"]);
        }

        if (BuildAss(card, fps) is { } ass)
        {
            var assName = stem + ".ass";
            await File.WriteAllTextAsync(Path.Combine(dir, assName), ass, new UTF8Encoding(false), ct);
            chain.Append($"ass={assName},");
        }
        chain.Append("format=yuva420p");
        var fade = Math.Min(card.FadeMs / 1000.0, seconds / 2);
        if (fade > 0)
        {
            var f = fade.ToString("0.000", inv);
            // Over the film: the intro hands over to the film, the outro takes over from it.
            // Alone: the card comes out of black and goes back to black.
            if (card.Audio == TitleCard.AudioSilence || !intro) chain.Append($",fade=t=in:st=0:d={f}:alpha=1");
            if (card.Audio == TitleCard.AudioSilence || intro) chain.Append($",fade=t=out:st={(seconds - fade).ToString("0.000", inv)}:d={f}:alpha=1");
        }
        args.AddRange(["-vf", chain.ToString(), "-frames:v", frames.ToString(inv), "-c:v", "ffv1", "-pix_fmt", "yuva420p", outputPath]);
        await RunFfmpegAsync(args, dir, ct);
    }

    /// <summary>One JPEG of the card at its fullest moment, over black: the MP4 cover and the picture in the card window.</summary>
    public static async Task RenderCoverAsync(string layerPath, TitleCard card, int width, int height, string outputPath, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        // After the text has faded in, before the card blends out.
        var at = Math.Max(0, Math.Min(card.DurationMs - card.FadeMs - 100, Math.Max(card.Style.FadeInMs + 100, card.DurationMs / 2))) / 1000.0;
        await RunFfmpegAsync([
            "-nostdin", "-y", "-f", "lavfi", "-i", $"color=black:s={width}x{height}",
            "-ss", at.ToString("0.000", inv), "-i", layerPath,
            "-filter_complex", "[0:v][1:v]overlay=shortest=1,format=yuvj420p", "-frames:v", "1", "-q:v", "3", outputPath,
        ], Path.GetDirectoryName(Path.GetFullPath(outputPath))!, ct);
    }

    /// <summary>The card text as ASS, timed from 0 to the card end.</summary>
    public static string? BuildAss(TitleCard card, int fps)
    {
        if (string.IsNullOrWhiteSpace(card.Text)) return null;
        var frames = CardTiming.CardFrames(card, fps);
        var span = new TitleSpan { Id = "card", Text = card.Text, StartFrame = 0, EndFrame = frames, Style = card.Style };
        return TitleRenderer.BuildAss(TitleRenderer.Events([span], [(0.0, 0, frames)], fps));
    }

    /// <summary>The ffmpeg expression for one value of the Ken Burns view at output frame <c>on</c>.</summary>
    internal static string KenBurnsExpr(KenBurns kb, int frames, Func<KenBurnsView, double> value)
    {
        string N(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
        var a = value(kb.From);
        var b = value(kb.To);
        var p = $"min(1,on/{Math.Max(1, frames - 1)})";
        var eased = kb.Easing == TitleKeyframe.Linear ? p : $"({p})*({p})*(3-2*({p}))";
        return Math.Abs(a - b) < 1e-9 ? N(a) : $"{N(a)}+({N(b - a)})*{eased}";
    }

    private static async Task<string?> GrabStillAsync(ProjectDocument project, TitleCard card, string path, CancellationToken ct)
    {
        if (card.StillFrame is not { } frame) return null;
        var level = card.StillRecording is { } rec ? project.Draft?.Brightness.GetValueOrDefault(rec) ?? 0 : 0;
        var jpeg = await FrameGrabber.GrabRecordingFrameJpegAsync(
            project, card.StillRecording, card.StillSource, card.StillStream, frame, level, width: 3840, cancellationToken: ct);
        if (jpeg is null) return null;
        var jpgPath = Path.ChangeExtension(path, ".jpg");
        await File.WriteAllBytesAsync(jpgPath, jpeg, ct);
        return jpgPath;
    }

    private static string Hex(string colour)
    {
        var h = colour.TrimStart('#');
        return h.Length == 6 && int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ? "0x" + h : "0x000000";
    }

    internal static async Task RunFfmpegAsync(List<string> args, string workingDirectory, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg konnte nicht gestartet werden.");
        using var kill = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });
        var stderr = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        _ = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await proc.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg-Fehler (Titelkarte): {(await stderr).Trim()}");
    }
}

/// <summary>Small previews of the cards for the live monitor, cached by everything that changes their picture.</summary>
public static class CardPreviewRenderer
{
    public const int Width = 640;
    public const int Height = 360;

    /// <summary>The cached file for a card; its name changes whenever the card or (over the film) the film under it changes.</summary>
    public static string FileFor(ProjectDocument project, TitleCard card, bool intro, string directory)
    {
        var report = project.Synchronization!;
        var key = new StringBuilder(System.Text.Json.JsonSerializer.Serialize(card)).Append(intro).Append(report.Fps);
        if (card.Audio == TitleCard.AudioOver)
            foreach (var (clip, _, _) in FilmPieces(project, intro, card))
                key.Append($"|{clip.Recording}:{clip.SourceIndex}:{clip.StreamIndex}:{clip.StartFrame}-{clip.EndFrame}");
        if (card.ImagePath is { } image && File.Exists(image))
            key.Append(File.GetLastWriteTimeUtc(image).Ticks);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString())))[..16].ToLowerInvariant();
        return Path.Combine(directory, $"{project.Id}_card_{(intro ? "intro" : "outro")}_{hash}.mp4");
    }

    /// <summary>Renders the preview unless it is cached. Over the film it shows the film under the card.</summary>
    public static async Task<string> RenderAsync(ProjectDocument project, TitleCard card, bool intro, string directory, CancellationToken ct)
    {
        var path = FileFor(project, card, intro, directory);
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(directory);
        var report = project.Synchronization!;
        var inv = CultureInfo.InvariantCulture;
        var stem = Path.GetFileNameWithoutExtension(path);
        var layer = Path.Combine(directory, stem + "-layer.mkv");
        var partial = Path.Combine(directory, stem + ".part.mp4");
        try
        {
            await TitleCardRenderer.RenderLayerAsync(project, card, intro, Width, Height, layer, ct);
            var frames = CardTiming.CardFrames(card, report.Fps);
            var args = new List<string> { "-nostdin", "-y", "-filter_threads", "1" };
            var graph = new StringBuilder();
            if (card.Audio == TitleCard.AudioSilence)
            {
                args.AddRange(["-f", "lavfi", "-i", $"color=black:s={Width}x{Height}:r={report.Fps}"]);
                graph.Append("[0:v]null[film];");
            }
            else
            {
                var pieces = FilmPieces(project, intro, card);
                for (var i = 0; i < pieces.Count; i++)
                {
                    var (clip, skipFrames, count) = pieces[i];
                    var source = clip.Recording is { } rec && clip.SourceIndex is { } si && report.Recordings.TryGetValue(rec, out var list) && si < list.Count
                        ? list[si] : null;
                    if (source is null || clip.StreamIndex is null || !File.Exists(source.Path))
                    {
                        args.AddRange(["-f", "lavfi", "-i", $"color=black:s={Width}x{Height}:r={report.Fps}"]);
                        graph.Append($"[{i}:v]trim=end_frame={count}[p{i}];");
                        continue;
                    }
                    var rate = source.Rate > 0 ? source.Rate : 1.0;
                    var seek = Math.Max(0.0, ((clip.StartFrame + skipFrames) / (double)report.Fps - source.OffsetSeconds) / rate);
                    args.AddRange(["-protocol_whitelist", "file", "-ss", seek.ToString("0.000000", inv),
                        "-t", (count / (double)report.Fps / rate + 0.2).ToString("0.000000", inv), "-i", source.Path]);
                    graph.Append($"[{i}:{clip.StreamIndex}]setpts=(PTS-STARTPTS)*{rate.ToString("0.000000000", inv)},fps={report.Fps},")
                         .Append($"scale={Width}:{Height}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={Width}:{Height}:(ow-iw)/2:(oh-ih)/2,setsar=1,")
                         .Append($"tpad=stop_mode=clone:stop_duration=0.2,trim=end_frame={count},setpts=PTS-STARTPTS[p{i}];");
                }
                graph.Append(string.Concat(Enumerable.Range(0, pieces.Count).Select(i => $"[p{i}]")))
                     .Append($"concat=n={pieces.Count}:v=1:a=0[film];");
            }
            var layerInput = args.Count(a => a == "-i");
            args.AddRange(["-i", layer]);
            graph.Append($"[{layerInput}:v]setpts=PTS-STARTPTS[card];[film][card]overlay=eof_action=pass:repeatlast=0,format=yuv420p[out]");
            args.AddRange(["-filter_complex", graph.ToString(), "-map", "[out]", "-frames:v", frames.ToString(inv),
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-g", report.Fps.ToString(inv), "-an", partial]);
            await TitleCardRenderer.RunFfmpegAsync(args, directory, ct);
            File.Move(partial, path, overwrite: true);
            return path;
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(directory, stem + "-*").Append(partial))
                try { File.Delete(f); } catch { }
        }
    }

    /// <summary>The film clips under a card over the film: clip, frames skipped at its start, frames used.</summary>
    internal static List<(MediaSpan Clip, int Skip, int Count)> FilmPieces(ProjectDocument project, bool intro, TitleCard card)
    {
        var report = project.Synchronization!;
        var clips = project.Draft!.Video;
        var film = clips.Sum(c => c.EndFrame - c.StartFrame);
        var length = Math.Min(film, CardTiming.CardFrames(card, report.Fps));
        var from = intro ? 0 : film - length;
        var pieces = new List<(MediaSpan, int, int)>();
        var cursor = 0;
        foreach (var clip in clips)
        {
            var frames = clip.EndFrame - clip.StartFrame;
            var a = Math.Max(from, cursor);
            var b = Math.Min(from + length, cursor + frames);
            if (a < b) pieces.Add((clip, a - cursor, b - a));
            cursor += frames;
        }
        return pieces;
    }
}
