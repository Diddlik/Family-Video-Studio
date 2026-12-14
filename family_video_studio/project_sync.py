from math import ceil, floor
from statistics import median
from uuid import uuid4

from .media import MediaError, source_identity, stream_of, stream_start
from .preview import FPS, FRAME_SLACK
from .sync import (
    BLOCKS_PER_SECOND, MIN_ANCHOR_BLOCKS, MIN_PEAK_MARGIN, SAMPLE_RATE,
    MasterAudio, audio_levels, read_audio,
)


AUDIO_TIMEOUT = 120
WINDOW_BLOCKS = 3 * BLOCKS_PER_SECOND


def source_inventory(path, inspect_source, setting):
    try:
        identity = source_identity(path)
    except OSError:
        identity = None
    source = inspect_source(path)
    source["identity"] = identity
    if "error" in source:
        return source
    selected = setting.get("audio_stream")
    stream = next((stream for stream in source["streams"] if stream["codec_type"] == "audio"
                   and (selected is None or stream["index"] == selected)), None)
    if stream is None:
        source["audio_error"] = ("Keine Tonspur vorhanden." if selected is None
                                 else f"Die gewählte Tonspur {selected} ist nicht verfügbar.")
        return source
    try:
        pcm = read_audio(source, stream, local=True, timeout=AUDIO_TIMEOUT)
    except MediaError as error:
        source["audio_error"] = str(error)
        return source
    first = max(0.0, stream_start(source, stream))
    last = first + min(len(pcm) / (2 * SAMPLE_RATE), stream["duration"] or source["duration"])
    last = min(last, source["duration"])
    if last <= first:
        source["audio_error"] = "Die Tonspur enthält keinen gültigen Zeitabschnitt."
    else:
        pcm = pcm[:round((last - first) * SAMPLE_RATE) * 2]
        source.update(pcm=pcm, audio_stream=stream, audio_range=(first, last))
    return source


def preferred_source(recordings):
    def rank(sources):
        total, longest, run = 0.0, 0.0, 0.0
        for source in sources:
            if "audio_range" not in source:
                run = 0
                continue
            start, end = source["audio_range"]
            duration = end - start
            run = duration + (run if start <= 1 / SAMPLE_RATE else 0)
            longest = max(longest, run)
            total += duration
            if end < source["duration"] - 1 / SAMPLE_RATE:
                run = 0
        return longest, total

    ranks = {recording: rank(sources) for recording, sources in recordings.items()}
    best = max(ranks, key=ranks.get, default=None)
    return best if best is not None and ranks[best][0] > 0 else None


def audio_matches(source, references):
    if "pcm" not in source:
        raise MediaError(source.get("audio_error", "Keine Tonspur für die Zuordnung vorhanden."))
    levels = audio_levels(source["pcm"])
    size = min(levels.shape[1], max((reference.size for _, reference in references), default=0), WINDOW_BLOCKS)
    if size < MIN_ANCHOR_BLOCKS:
        raise MediaError("Weniger als zwei Sekunden verfügbarer Ton für die Zuordnung.")
    last_start = levels.shape[1] - size
    matches = []
    for anchor in sorted({index * last_start // 8 for index in range(9)}):
        peaks = []
        for start, reference in references:
            match = reference.peaks(levels[:, anchor:anchor + size])
            if match:
                score, position, runner_up = match
                peaks.append((score, start + position / BLOCKS_PER_SECOND, runner_up))
        if not peaks:
            continue
        peaks.sort(reverse=True)
        score, position, runner_up = peaks[0]
        if score - max([runner_up, *(peak[0] for peak in peaks[1:])]) >= MIN_PEAK_MARGIN:
            middle = (size - 1) / (2 * BLOCKS_PER_SECOND)
            matches.append((source["audio_range"][0] + anchor / BLOCKS_PER_SECOND + middle,
                            position + middle, min(score, 1.0)))
    if len(matches) < 2:
        raise MediaError("Zu wenige eindeutige Tonanker in der bevorzugten Aufnahme.")
    return matches


def automatic_mapping(source, references):
    matches = audio_matches(source, references)
    offsets = [project - local for local, project, _ in matches]
    rate = 1.0
    if max(offsets) - min(offsets) > 1.01 / BLOCKS_PER_SECOND:
        if len(matches) < 3 or matches[-1][0] - matches[0][0] < WINDOW_BLOCKS / BLOCKS_PER_SECOND:
            raise MediaError("Zu wenige verteilte Tonanker, um die Uhrdrift zu bestimmen.")
        # Use the median slope from separated pairs so nearby anchors and
        # 20 ms quantization do not dominate the clock estimate.
        slopes = [
            (later_project - project) / (later_source - local)
            for index, (local, project, _) in enumerate(matches)
            for later_source, later_project, _ in matches[index + 1:]
            if later_source - local >= WINDOW_BLOCKS / BLOCKS_PER_SECOND
        ]
        rate = median(slopes)
    offset = median(project - rate * local for local, project, _ in matches)
    if not 0.97 <= rate <= 1.03 or any(abs(project - offset - rate * local) > 0.04
                                      for local, project, _ in matches):
        raise MediaError("Die Tonanker ergeben keine gemeinsame Zeitbasis.")
    return offset, rate, matches


def manual_mapping(source, anchors):
    first = anchors[0]
    if anchors[-1]["source_seconds"] > source["duration"]:
        raise MediaError("Ein manueller Synchronpunkt liegt außerhalb der Quelldatei.")
    rate = 1.0
    if len(anchors) == 2:
        last = anchors[1]
        rate = (last["project_seconds"] - first["project_seconds"]) / (last["source_seconds"] - first["source_seconds"])
    return first["project_seconds"] - rate * first["source_seconds"], rate


def frame_range(interval, offset, rate):
    first, last = (offset + rate * time for time in interval)
    start = ceil(first * FPS - FRAME_SLACK)
    end = floor(last * FPS + FRAME_SLACK)
    return {"start_frame": start, "end_frame": end} if end > start else None


def add_mapping(result, source, status, offset, rate):
    result.update(status=status, offset_seconds=round(offset, 9), rate=round(rate, 9))
    video = stream_of(source, "video")
    if video is not None:
        start = max(0.0, stream_start(source, video))
        end = min(start + (video["duration"] or source["duration"]), source["duration"])
        if coverage := frame_range((start, end), result["offset_seconds"], result["rate"]):
            result["video"] = {"stream_index": video["index"], **coverage}
    if "audio_range" in source:
        if coverage := frame_range(source["audio_range"], result["offset_seconds"], result["rate"]):
            result["audio"] = {"stream_index": source["audio_stream"]["index"], **coverage}


def master_audio_plan(report):
    start_frame, end_frame = report["start_frame"], report["end_frame"]
    segments, alternatives = [], []
    for recording, sources in report["recordings"].items():
        for source in sources:
            if source["audio"] is None:
                continue
            interval = {"recording": recording, "source_index": source["source_index"], **source["audio"]}
            if recording == report["master"]:
                segments.append({**interval, "kind": "reference"})
            elif source["status"] == "manual":
                alternatives.append(interval)
            elif source["status"] == "aligned":
                # Automatic evidence must bracket the proposed replacement.
                anchors = source["anchors"]
                start = max(interval["start_frame"], ceil(anchors[0]["project_seconds"] * FPS - FRAME_SLACK))
                end = min(interval["end_frame"], floor(anchors[-1]["project_seconds"] * FPS + FRAME_SLACK))
                if end > start:
                    alternatives.append({**interval, "start_frame": start, "end_frame": end})

    gaps = []
    position = start_frame
    for segment in [*segments, {"start_frame": end_frame, "end_frame": end_frame}]:
        stop = segment["start_frame"]
        if stop > position:
            gaps.extend(replacement_gaps(position, stop, alternatives))
        position = segment["end_frame"]
    return {"segments": segments, "gaps": gaps}


def replacement_gaps(start, end, alternatives):
    covering = [clip for clip in alternatives if clip["start_frame"] < end and start < clip["end_frame"]]
    complete = [clip for clip in covering if clip["start_frame"] <= start and end <= clip["end_frame"]]
    if complete:
        covering = complete
    boundaries = sorted({start, end, *(max(start, clip["start_frame"]) for clip in covering),
                         *(min(end, clip["end_frame"]) for clip in covering)})
    for first, last in zip(boundaries[:-1], boundaries[1:], strict=True):
        candidates = [
            {**clip, "id": uuid4().hex, "start_frame": first, "end_frame": last, "kind": "replacement"}
            for clip in covering if clip["start_frame"] <= first and last <= clip["end_frame"]
        ]
        yield {"id": uuid4().hex, "start_frame": first, "end_frame": last,
               "candidates": candidates, "approved_candidate": None}


def confirm_replacement(report, data):
    if report is None:
        raise ValueError("Berechne zuerst die Synchronisation.")
    audio = report["master_audio"]
    gap = next((gap for gap in audio["gaps"] if gap["id"] == data.get("gap")), None)
    if gap is None:
        raise ValueError("Der Tonabschnitt gehört nicht zur aktuellen Synchronisation.")
    candidate = next((entry for entry in gap["candidates"] if entry["id"] == data.get("candidate")), None)
    if candidate is None:
        raise ValueError("Wähle einen gültigen Ersatzabschnitt für diese Lücke.")
    gap["approved_candidate"] = candidate["id"]
    segments = [clip for clip in audio["segments"] if clip.get("gap") != gap["id"]]
    segments.append({**candidate, "gap": gap["id"]})
    audio["segments"] = sorted(segments, key=lambda clip: clip["start_frame"])


def analyze_project(project, inspect_source):
    settings = {(setting["recording"], setting["path"]): setting for setting in project.get("sync_settings", ())}
    recordings = {
        recording["id"]: [source_inventory(path, inspect_source, settings.get((recording["id"], path), {}))
                          for path in recording["sources"]]
        for recording in project["recordings"]
    }
    suggested = preferred_source(recordings)
    master = project["master"] or suggested
    references, origins = [], []
    elapsed = 0.0
    duration = 0.0
    for source in recordings.get(master, ()):
        if "error" in source:
            elapsed = None
        origins.append(elapsed)
        if elapsed is None:
            continue
        if "pcm" in source:
            references.append((elapsed + source["audio_range"][0], MasterAudio(source["pcm"])))
        elapsed += source["duration"]
        duration = elapsed

    report = {"fps": FPS, "master": master, "suggested_master": suggested, "recordings": {},
              "master_timeline_complete": bool(origins) and elapsed is not None}
    start, end = 0, floor(duration * FPS + FRAME_SLACK)
    for recording, sources in recordings.items():
        results = report["recordings"][recording] = []
        for index, source in enumerate(sources):
            result = {"source_index": index, "path": source["path"], "status": "uncertain", "video": None, "audio": None}
            results.append(result)
            result["identity"] = source.get("identity")
            try:
                if "error" in source:
                    raise MediaError(source["error"])
                if result["identity"] is None or result["identity"] != source_identity(source["path"]):
                    raise MediaError("Die Quelldatei wurde während der Synchronisation geändert.")
                result["duration"] = source["duration"]
                result["audio_streams"] = [stream["index"] for stream in source["streams"]
                                           if stream["codec_type"] == "audio"]
                if "audio_error" in source:
                    result["audio_error"] = source["audio_error"]
                anchors = settings.get((recording, source["path"]), {}).get("anchors", [])
                if recording == master:
                    if origins[index] is None:
                        raise MediaError("Die Dauer einer vorherigen Quelldatei ist unbekannt.")
                    add_mapping(result, source, "reference", origins[index], 1.0)
                elif anchors:
                    if master is None:
                        raise MediaError("Wähle die bevorzugte Tonquelle als Zeitbasis.")
                    add_mapping(result, source, "manual", *manual_mapping(source, anchors))
                    result["anchors"] = anchors
                else:
                    offset, rate, matches = automatic_mapping(source, references)
                    add_mapping(result, source, "aligned", offset, rate)
                    result["anchors"] = [{"source_seconds": round(local, 6), "project_seconds": round(project, 6),
                                          "correlation": round(score, 3)} for local, project, score in matches]
            except (MediaError, OSError) as error:
                result["reason"] = str(error)
            if report["master_timeline_complete"]:
                for track in (result["video"], result["audio"]):
                    if track is not None:
                        start = min(start, track["start_frame"])
                        end = max(end, track["end_frame"])
    report.update(start_frame=start, end_frame=end, duration_frames=end - start)
    report["master_audio"] = master_audio_plan(report)
    return report
