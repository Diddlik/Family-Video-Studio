import json
from pathlib import Path
import shutil
from uuid import uuid4

from .concert_draft import (
    inside, interval, kept_intervals, master_audio, plan_video,
    synchronized_sources, timeline_proxy_plan, uncut_video, validate_draft,
)
from .media import MediaError, publish_output, run_media
from .preview import FPS, new_output


SAMPLE_RATE = 48000


def clip_input(report, clip):
    source = report["recordings"][clip["recording"]][clip["source_index"]]
    first, last = interval(clip)
    rate = source["rate"]
    seek = max(0, (first / FPS - source["offset_seconds"]) / rate)
    duration = (last - first) / FPS / rate
    # Read a few extra frames for rate conversion, then trim the output to the edit.
    return ["-protocol_whitelist", "file", "-ss", f"{seek:.9f}", "-t", f"{duration + 0.12:.9f}",
            "-i", source["path"]], f"0:{clip['stream_index']}", rate


def brightness_filter(level):
    if not level:
        return ""
    factor = 1 + level / 100
    return f"colorchannelmixer=rr={factor:.4f}:gg={factor:.4f}:bb={factor:.4f},"


def render_video(output, report, clips, width, height, brightness=None, *, fast=False):
    base = ["-nostdin", "-xerror", "-n", "-filter_threads", "1"]
    adjustments = brightness or {}
    encode = (["-preset", "ultrafast", "-crf", "28", "-g", "12"]
              if fast else ["-preset", "veryfast"])
    for index, clip in enumerate(clips):
        first, last = interval(clip)
        frames = last - first
        if clip["recording"] is None:
            args = ["-f", "lavfi", "-i", f"color=black:s={width}x{height}:r={FPS}"]
            mapping, rate, adjust = "0:v:0", 1, ""
        else:
            args, mapping, rate = clip_input(report, clip)
            adjust = brightness_filter(adjustments.get(clip["recording"], 0))
        filters = (
            f"setpts=(PTS-STARTPTS)*{rate:.9f},fps={FPS},"
            f"scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2,"
            f"{adjust}pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p,"
            f"tpad=stop_mode=clone:stop_duration={1 / FPS}"
        )
        run_media("ffmpeg", *base, *args, "-map", mapping, "-vf", filters, "-frames:v", frames,
                  "-c:v", "libx264", *encode, "-bf", "0", "-video_track_timescale", FPS * 1000,
                  output / f"video-{index}.mp4")
    return concat_list(output, "video", "mp4", len(clips))


def render_audio(output, report, clips):
    base = ["-nostdin", "-xerror", "-n", "-filter_threads", "1"]
    for index, clip in enumerate(clips):
        first, last = interval(clip)
        samples = (last - first) * (SAMPLE_RATE // FPS)
        if clip["recording"] is None:
            args = ["-f", "lavfi", "-i", f"anullsrc=r={SAMPLE_RATE}:cl=stereo"]
            mapping, rate = "0:a:0", 1
        else:
            args, mapping, rate = clip_input(report, clip)
        filters = f"aformat=sample_rates={SAMPLE_RATE}:channel_layouts=stereo"
        if rate != 1:
            filters += f",atempo={1 / rate:.9f}"
        # PCM intermediates avoid adding encoder padding at any edit or source boundary.
        filters += f",apad=pad_len={2 * SAMPLE_RATE // FPS},atrim=end_sample={samples}"
        run_media("ffmpeg", *base, *args, "-map", mapping, "-af", filters,
                  "-c:a", "pcm_s16le", "-rf64", "auto", output / f"audio-{index}.wav")
    return concat_list(output, "audio", "wav", len(clips))


def concat_list(output, track, extension, count):
    manifest = output / f"{track}.ffconcat"
    manifest.write_text("ffconcat version 1.0\n" + "".join(
        f"file {track}-{index}.{extension}\n" for index in range(count)
    ), encoding="ascii")
    return manifest


def verify_duration(output, frames):
    streams = json.loads(run_media(
        "ffprobe", "-protocol_whitelist", "file", "-show_streams", "-of", "json", "-i", output,
    ))["streams"]
    video, audio = streams
    if (int(video.get("nb_frames", 0)) != frames
            or abs(float(audio.get("duration", 0)) - frames / FPS) > 1 / FPS):
        raise MediaError("Die gerenderte Dauer stimmt nicht mit dem Schnittentwurf überein. Prüfe die Quelldateien.")


def render_clips_to_mp4(project, output, video_clips, audio_clips, *, width, height, brightness=None, fast=False):
    recordings = {entry["id"]: [Path(path) for path in entry["sources"]] for entry in project["recordings"]}
    output = new_output(Path(output), recordings)
    workspace = output.parent / f".concert-render-{uuid4().hex}"
    workspace.mkdir()
    provisional = workspace / "concert.mp4"
    try:
        report = project["synchronization"]
        video = render_video(workspace, report, video_clips, width, height, brightness=brightness, fast=fast)
        audio = render_audio(workspace, report, audio_clips)
        bitrate = "128k" if fast else "192k"
        run_media("ffmpeg", "-nostdin", "-xerror", "-n", "-f", "concat", "-safe", "1",
                  "-protocol_whitelist", "file", "-i", video, "-f", "concat", "-safe", "1",
                  "-protocol_whitelist", "file", "-i", audio, "-map", "0:v:0", "-map", "1:a:0",
                  "-c:v", "copy", "-c:a", "aac", "-b:a", bitrate, "-movflags", "+faststart", provisional)
        verify_duration(provisional, sum(last - first for first, last in map(interval, video_clips)))
        validate_draft(project)
        publish_output(provisional, output)
    finally:
        shutil.rmtree(workspace)
    return output


def render_concert(project, output, *, width=640, height=360, frame_window=None):
    """Render the validated current draft directly from the registered originals to a new MP4."""
    draft = validate_draft(project)
    video_clips, audio_clips = draft["video"], draft["audio"]
    if frame_window is not None:
        video_clips = list(inside(video_clips, [frame_window]))
        audio_clips = list(inside(audio_clips, [frame_window]))
        if not video_clips:
            raise ValueError("Der Ausschnitt enthält keinen Teil des Schnittentwurfs.")
    return render_clips_to_mp4(project, output, video_clips, audio_clips,
                               width=width, height=height, brightness=draft.get("brightness"))


def render_timeline_proxy(project, output, *, width=640, height=360):
    """Render an uncut fast-seekable playback proxy reused across cuts and brightness edits."""
    key, video_clips, audio_clips = timeline_proxy_plan(project)
    render_clips_to_mp4(project, output, video_clips, audio_clips,
                        width=width, height=height, brightness=None, fast=True)
    return key


def render_timeline_clip(project, output, *, start_frame, max_frames=15 * FPS, skip_cuts=True,
                         width=640, height=360):
    """Render a short fast playback clip from the given original frame, optionally skipping cuts."""
    draft = validate_draft(project)
    sources = synchronized_sources(project)
    report = project["synchronization"]
    bounds = interval(report)
    if type(start_frame) is not int or not bounds[0] <= start_frame < bounds[1]:
        raise ValueError("Wähle eine gültige Startposition innerhalb des Konzerts.")
    if type(max_frames) is not int or not 1 <= max_frames <= 30 * FPS:
        raise ValueError("Die Wiedergabelänge muss zwischen 1 Frame und 30 Sekunden liegen.")
    if skip_cuts:
        spans = []
        remaining = max_frames
        for first, last in kept_intervals(draft["cuts"], bounds):
            if last <= start_frame:
                continue
            begin = max(first, start_frame)
            take = min(last - begin, remaining)
            if take > 0:
                spans.append((begin, begin + take))
                remaining -= take
            if remaining <= 0:
                break
        if not spans:
            kept = list(kept_intervals(draft["cuts"], bounds))
            first, last = kept[-1]
            spans = [(max(first, last - max_frames), last)]
        video_clips = list(inside(draft["video"], spans))
        audio_clips = list(inside(draft["audio"], spans))
    else:
        spans = [(start_frame, min(bounds[1], start_frame + max_frames))]
        video_clips = list(inside(uncut_video(project, draft, sources), spans))
        audio_clips = list(inside(master_audio(report, sources), spans))
    render_clips_to_mp4(project, output, video_clips, audio_clips,
                        width=width, height=height, brightness=None, fast=True)
    return [[first, last] for first, last in spans]


def render_recording_frame(project, recording_id, *, width=480):
    """Extract one unmodified JPEG reference frame for a synchronized recording."""
    draft = validate_draft(project)
    sources = synchronized_sources(project)
    report = project["synchronization"]
    clip = next((entry for entry in draft["video"] if entry["recording"] == recording_id), None)
    if clip is not None:
        source = report["recordings"][recording_id][clip["source_index"]]
        frame = (clip["start_frame"] + clip["end_frame"]) // 2
        stream_index = clip["stream_index"]
    else:
        entry = next((src for (rec, _), src in sorted(sources.items())
                      if rec == recording_id and src["video"] is not None), None)
        if entry is None:
            raise FileNotFoundError("Für diese Aufnahme ist kein synchronisiertes Videobild verfügbar.")
        source = entry
        frame = (entry["video"]["start_frame"] + entry["video"]["end_frame"]) // 2
        stream_index = entry["video"]["stream_index"]
    seek = max(0.0, min((frame / FPS - source["offset_seconds"]) / source["rate"], max(0.0, source["duration"] - 1 / FPS)))
    image = run_media(
        "ffmpeg", "-nostdin", "-protocol_whitelist", "file", "-ss", f"{seek:.9f}", "-i", source["path"],
        "-map", f"0:{stream_index}", "-frames:v", "1",
        "-vf", f"scale={width}:-2:force_original_aspect_ratio=decrease",
        "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "4", "-",
        timeout=15,
    )
    if not image.startswith(b"\xff\xd8"):
        raise MediaError("Das Vorschaubild konnte nicht erzeugt werden.")
    return image


def render_timeline_frame(project, frame, *, width=320):
    """Extract one unmodified JPEG frame at a specific original timeline frame."""
    draft = validate_draft(project)
    sources = synchronized_sources(project)
    report = project["synchronization"]
    bounds = interval(report)
    if type(frame) is not int or not bounds[0] <= frame < bounds[1]:
        raise ValueError("Wähle einen gültigen Zeitpunkt innerhalb des Konzerts.")
    clip = next((entry for entry in draft["video"] if entry["start_frame"] <= frame < entry["end_frame"]), None)
    if clip is None:
        planned = plan_video(project, sources, draft["direction"], bounds)
        clip = next((entry for entry in planned if entry["start_frame"] <= frame < entry["end_frame"]), None)
    if clip is None or clip["recording"] is None:
        height = max(2, round(width * 9 / 16) // 2 * 2)
        image = run_media(
            "ffmpeg", "-nostdin", "-f", "lavfi", "-i", f"color=black:s={width}x{height}:r={FPS}",
            "-frames:v", "1", "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "5", "-",
            timeout=15,
        )
    else:
        source = report["recordings"][clip["recording"]][clip["source_index"]]
        seek = max(0.0, min((frame / FPS - source["offset_seconds"]) / source["rate"],
                            max(0.0, source["duration"] - 1 / FPS)))
        image = run_media(
            "ffmpeg", "-nostdin", "-protocol_whitelist", "file", "-ss", f"{seek:.9f}", "-i", source["path"],
            "-map", f"0:{clip['stream_index']}", "-frames:v", "1",
            "-vf", f"scale={width}:-2:force_original_aspect_ratio=decrease",
            "-f", "image2pipe", "-vcodec", "mjpeg", "-q:v", "5", "-",
            timeout=15,
        )
    if not image.startswith(b"\xff\xd8"):
        raise MediaError("Das Zeitleistenbild konnte nicht erzeugt werden.")
    return image
