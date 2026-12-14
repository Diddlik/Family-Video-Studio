from dataclasses import dataclass
from math import ceil, floor, isfinite
from uuid import uuid4

from .media import MediaError, publish_output, run_media, stream_of, stream_start


FPS = 25
FRAME_SLACK = 0.00001


@dataclass(frozen=True)
class Clip:
    recording: str
    source: dict
    stream: dict
    start: float
    end: float

    def report(self):
        return {
            "recording": self.recording,
            "path": self.source["path"],
            "start_seconds": self.start,
            "end_seconds": self.end,
            "source_start_seconds": round(self.start - self.source["offset_seconds"], 6),
        }


def new_output(path, recordings):
    output = path.absolute()
    if output.suffix.lower() != ".mp4":
        raise ValueError("Die Vorschau braucht einen .mp4-Ausgabepfad.")
    if output.exists() or output.is_symlink() or any(
        output.resolve() == source.resolve() for files in recordings.values() for source in files
    ):
        raise ValueError(f"Der Ausgabepfad muss eine neue Datei benennen: {output}")
    return output


def preview_frames(start, duration, shot):
    frames = (start * FPS, (start + duration) * FPS, shot * FPS)
    if not all(map(isfinite, frames)) or min(start, duration, shot) < 0:
        raise ValueError("Start, Dauer und Einstellungsdauer müssen endliche Sekundenwerte sein.")
    if min(duration, shot) < 1 / FPS:
        raise ValueError(f"Dauer und Einstellungsdauer müssen mindestens {1 / FPS} Sekunden sein.")
    return tuple(map(round, frames))


def video_coverage(recordings, names):
    coverage = {}
    for name in names:
        clips = []
        for source in recordings[name]:
            if source["status"] not in ("aligned", "reference"):
                continue
            stream = stream_of(source, "video")
            if stream is None:
                continue
            start = stream_start(source, stream)
            duration = stream["duration"]
            end = min(start + duration, source["duration"]) if duration else source["duration"]
            offset = source["offset_seconds"]
            first = ceil((start + offset) * FPS - FRAME_SLACK)
            after_last = floor((end + offset) * FPS + FRAME_SLACK)
            clips.append((first, after_last, source, stream))
        coverage[name] = clips
    return coverage


def plan_video(master, recordings, first, last, shot_frames):
    names = [master, *(name for name in recordings if name != master)]
    coverage = video_coverage(recordings, names)
    position = first
    preferred = 0
    clips = []
    while position < last:
        shot_end = min(position + shot_frames, last)
        while position < shot_end:
            ordered_names = names[preferred:] + names[:preferred]
            available = (
                (name, end, source, stream)
                for name in ordered_names
                for start, end, source, stream in coverage[name]
                if start <= position < end
            )
            match = next(available, None)
            if match is None:
                raise MediaError(f"Keine sicher zugeordnete Perspektive bei {position / FPS:.2f} s.")
            name, end, source, stream = match
            end = min(shot_end, end)
            clips.append(Clip(name, source, stream, position / FPS, end / FPS))
            position = end
            preferred = names.index(name)
        preferred = (preferred + 1) % len(names)
    if len({clip.recording for clip in clips}) < 2:
        raise MediaError("Der gewählte Zeitraum enthält keinen Wechsel zwischen zwei Perspektiven.")
    return clips


def plan_audio(master, files, start, end):
    clips = []
    for source in files:
        file_start = source["master_start_seconds"]
        file_end = file_start + source["master_duration_seconds"]
        first, last = max(start, file_start), min(end, file_end)
        if first < last:
            clips.append(Clip(master, source, stream_of(source, "audio"), first, last))
    if not clips or end - clips[-1].end > 1e-6:
        raise MediaError("Der gewählte Zeitraum reicht über das Ende des Master-Tons hinaus.")
    return clips


def encode(output, video, audio):
    inputs = []
    filters = []
    for index, clip in enumerate([*video, *audio]):
        relative = max(0.0, clip.start - clip.source["offset_seconds"])
        duration = clip.end - clip.start
        # Bound each input read. The filter trims the small extra read used by
        # the video frame-rate conversion at the end of a clip.
        inputs.extend(["-ss", f"{relative:.6f}", "-t", f"{duration + 1 / FPS:.6f}",
                       "-i", clip.source["path"]])
        stream = f"[{index}:{clip.stream['index']}]"
        if index < len(video):
            filters.append(
                f"{stream}setpts=PTS-STARTPTS,fps={FPS},"
                "scale=640:360:force_original_aspect_ratio=decrease,"
                "pad=640:360:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p,"
                f"tpad=stop_mode=clone:stop_duration={1 / FPS},"
                f"trim=end_frame={round(duration * FPS)}[v{index}]"
            )
        else:
            filters.append(
                f"{stream}aformat=sample_rates=48000:channel_layouts=stereo,"
                f"atrim=duration={duration:.6f},asetpts=PTS-STARTPTS[a{index - len(video)}]"
            )
    filters.append("".join(f"[v{i}]" for i in range(len(video))) + f"concat=n={len(video)}:v=1:a=0[v]")
    filters.append("".join(f"[a{i}]" for i in range(len(audio))) + f"concat=n={len(audio)}:v=0:a=1[a]")
    run_media(
        "ffmpeg", "-nostdin", "-xerror", "-n", *inputs,
        "-filter_complex_threads", "1", "-filter_complex", ";".join(filters),
        "-map", "[v]", "-map", "[a]", "-c:v", "libx264", "-preset", "veryfast",
        "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", output,
    )


def render_preview(output, master, recordings, frames):
    first, last, shot_frames = frames
    audio = plan_audio(master, recordings[master], first / FPS, last / FPS)
    video = plan_video(master, recordings, first, last, shot_frames)
    workspace = output.parent / f".preview-{uuid4().hex}"
    workspace.mkdir()
    provisional = workspace / "preview.mp4"
    try:
        encode(provisional, video, audio)
        publish_output(provisional, output)
    finally:
        provisional.unlink(missing_ok=True)
        workspace.rmdir()
    return {
        "output": str(output),
        "video_clips": [clip.report() for clip in video],
        "audio_clips": [clip.report() for clip in audio],
    }
