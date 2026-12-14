import hashlib
import json
from math import isfinite
import re

from .media import source_identity
from .preview import FPS


SECTION_KINDS = {"protected", "music", "announcement", "applause", "break"}
TRIMMABLE = {"announcement", "applause", "break"}
SAFE_SYNC = {"reference", "aligned", "manual"}
DEFAULT_SHOT_SECONDS = 8
BRIGHTNESS_MIN = -50
BRIGHTNESS_MAX = 100


def digest_for(value):
    body = json.dumps(value, ensure_ascii=True, sort_keys=True, separators=(",", ":"), allow_nan=False)
    return hashlib.sha256(body.encode("utf-8")).hexdigest()


def span(start, end):
    return {"start_frame": start, "end_frame": end}


def interval(entry):
    return entry["start_frame"], entry["end_frame"]


def reference(entry):
    return entry["recording"], entry["source_index"], entry["stream_index"]


def media_span(start, end, choice=None):
    if choice is None:
        return {**span(start, end), "recording": None, "source_index": None, "stream_index": None}
    recording, source_index, stream_index = reference(choice)
    return {**span(start, end), "recording": recording, "source_index": source_index, "stream_index": stream_index}


def timeline(project):
    report = project.get("synchronization")
    if report is None:
        raise ValueError("Berechne zuerst die Synchronisation.")
    if not report["master_timeline_complete"] or report["duration_frames"] < 1:
        raise ValueError("Für den Schnittentwurf muss die Dauer der bevorzugten Aufnahme vollständig bekannt sein.")
    if "start_frame" not in report:
        raise ValueError("Berechne die Synchronisation für den vollständigen Schnittentwurf erneut.")
    if report["fps"] != FPS:
        raise ValueError("Die Synchronisation verwendet eine unbekannte Zeitbasis.")
    return report


def synchronized_sources(project):
    report = timeline(project)
    resolved = {}
    identities = {}
    registered = {recording["id"]: recording["sources"] for recording in project["recordings"]}
    if registered.keys() != report["recordings"].keys():
        raise ValueError("Die Synchronisation gehört nicht zu den vorhandenen Aufnahmen.")
    for recording, paths in registered.items():
        sources = report["recordings"][recording]
        if [source["path"] for source in sources] != paths:
            raise ValueError("Die Synchronisation gehört nicht zu den registrierten Quelldateien.")
        for index, source in enumerate(sources):
            if source["source_index"] != index or "identity" not in source:
                raise ValueError("Berechne die Synchronisation für den Schnittentwurf erneut.")
            path = source["path"]
            if path not in identities:
                try:
                    identities[path] = source_identity(path)
                except OSError:
                    identities[path] = None
            if identities[path] != source["identity"]:
                raise ValueError(f"Quelldatei geändert oder nicht verfügbar. Synchronisiere erneut: {path}")
            if source["status"] in SAFE_SYNC:
                if identities[path] is None:
                    raise ValueError(f"Die synchronisierte Quelldatei ist nicht verfügbar: {path}")
                resolved[recording, index] = source
    return resolved


def coverage(sources, kind):
    return [dict(track, recording=recording, source_index=index)
            for (recording, index), source in sources.items() if (track := source[kind]) is not None]


def covers(clip, start, end):
    return clip["start_frame"] <= start < end <= clip["end_frame"]


def interpret_direction(prompt, project):
    if not isinstance(prompt, str) or len(prompt) > 1000:
        raise ValueError("Der Regiewunsch muss aus höchstens 1000 Zeichen bestehen.")
    text = prompt.strip().casefold()
    directions = []
    # Mask camera names while retaining their positions for constrained lists.
    for recording in sorted(project["recordings"], key=lambda entry: -len(entry["name"])):
        pattern = rf'(?<!\w){re.escape(recording["name"].casefold())}(?!\w)'
        for match in re.finditer(pattern, text):
            directions.append((match.start(), recording["id"]))
        text = re.sub(pattern, lambda found: "\0" + " " * (len(found[0]) - 1), text)
    restriction = re.search(r"\b(?:nur|ausschließlich)\s+(?:zwischen\s+)?\x00"
                            r"(?:\s*(?:,\s*(?:und\s+)?|(?:und|oder)\s+)\x00)*", text)
    if restriction:
        directions = [(position, recording) for position, recording in directions
                      if restriction.start() <= position < restriction.end()]
        text = text[:restriction.start()] + " " + text[restriction.end():]
    text = re.sub(r"\bnur\s+(?=(?:selten|seltener|häufig|häufiger|alle)\b)", "", text)
    if re.search(r"\b(?:kürz\w*|entfern\w*|überspring\w*|auslass\w*|weglass\w*|wegschneid\w*|"
                 r"stummschalt\w*|stumm|sortier\w*|vertausch\w*|tausch\w*|umstell\w*|"
                 r"ersetz\w*|lösch\w*|halbier\w*|rückwärts|kein\w*|nicht|niemals|nur|ausschließlich|ohne)\b"
                 r"|\b(?:lass\w*|schneid\w*)\b.*\b(?:weg|aus)\b", text):
        raise ValueError("Der Regiewunsch kollidiert mit dem Konzertprofil. Er darf Perspektiven und Wechsel beschreiben.")
    unit = r"(sekunden?|sek|s|minuten?|min|m)\b"
    multiplier = {"m": 60, "s": 1}
    seconds = {float(amount.replace(",", ".")) * multiplier[name[0]] for amount, name in re.findall(
        rf"\balle\s+(\d+(?:[,.]\d+)?)\s*{unit}", text
    )}
    seconds.update(multiplier[name[0]] for name in re.findall(
        rf"\b(?:jede|einmal\s+(?:pro|je|in der))\s+{unit}", text
    ))
    if len(seconds) > 1:
        raise ValueError("Gib einen Wechselabstand an.")
    if seconds:
        shot = seconds.pop()
        if not 1 <= shot <= 60:
            raise ValueError("Der Wechselabstand muss zwischen 1 und 60 Sekunden liegen.")
    elif re.search(r"\b(?:schnell\w*|häufig\w*|öfter)\b", text):
        shot = 4
    elif re.search(r"\b(?:langsam\w*|ruhig\w*|selten\w*|seltener)\b", text):
        shot = 15
    elif prompt.strip() and not directions:
        raise ValueError("Der Regiewunsch enthält keinen erkannten Aufnahmenamen oder Wechselabstand. "
                         "Das Studio analysiert keine Bildinhalte. Versuche z. B. „Wechsle alle 12 Sekunden“.")
    else:
        shot = DEFAULT_SHOT_SECONDS
    return {"prompt": prompt.strip(), "preferred": list(dict.fromkeys(recording for _, recording in sorted(directions))),
            "restricted": bool(restriction), "shot_frames": round(shot * FPS)}


def append_span(clips, clip, barrier=False):
    if (clips and not barrier and clips[-1]["end_frame"] == clip["start_frame"]
            and {key: value for key, value in clips[-1].items() if key not in ("start_frame", "end_frame")}
            == {key: value for key, value in clip.items() if key not in ("start_frame", "end_frame")}):
        clips[-1]["end_frame"] = clip["end_frame"]
    else:
        clips.append(clip)


def plan_video(project, sources, direction, bounds):
    master = timeline(project)["master"]
    preferred = direction["preferred"]
    order = list(dict.fromkeys([*preferred, master, *(entry["id"] for entry in project["recordings"])]))
    rotation = len(preferred) if direction.get("restricted") and preferred else len(order)
    video = coverage(sources, "video")
    by_order = {recording: index for index, recording in enumerate(order)}
    preferred_video = [clip for clip in video if by_order[clip["recording"]] < rotation]
    clips = []
    position, end_frame = bounds
    next_choice = 0
    while position < end_frame:
        shot_end = min(position + direction["shot_frames"], end_frame)
        candidates = [clip for clip in video if covers(clip, position, position + 1)]
        if candidates:
            ordered = order[next_choice:rotation] + order[:next_choice] + order[rotation:]
            priority = {recording: index for index, recording in enumerate(ordered)}
            selected = min(candidates, key=lambda clip: (
                priority[clip["recording"]], -clip["end_frame"], clip["source_index"],
            ))
            end = min(shot_end, selected["end_frame"])
            if by_order[selected["recording"]] < rotation:
                next_choice = (by_order[selected["recording"]] + 1) % rotation
            else:
                end = min((clip["start_frame"] for clip in preferred_video
                           if position < clip["start_frame"] < end), default=end)
        else:
            selected = None
            end = min(end_frame, min((clip["start_frame"] for clip in video if clip["start_frame"] > position),
                                     default=end_frame))
        append_span(clips, media_span(position, end, selected))
        position = end
    return clips


def kept_intervals(cuts, bounds):
    position, end_frame = bounds
    for cut in cuts:
        start, end = interval(cut)
        if start > position:
            yield position, start
        position = end
    if position < end_frame:
        yield position, end_frame


def inside(clips, intervals):
    for start, end in intervals:
        for clip in clips:
            first, last = max(start, clip["start_frame"]), min(end, clip["end_frame"])
            if first < last:
                yield {**clip, **span(first, last)}


def valid_media(clip, kind, sources):
    recording, index, stream = reference(clip)
    if not isinstance(recording, str) or type(index) is not int or type(stream) is not int:
        return False
    source = sources.get((recording, index))
    if source is None or (track := source[kind]) is None or track["stream_index"] != stream:
        return False
    first, last = interval(clip)
    offset, rate = source["offset_seconds"], source["rate"]
    if not isfinite(offset) or not isfinite(rate) or not 0.5 <= rate <= 2:
        return False
    start, end = (frame / FPS - offset for frame in (first, last))
    return (-1e-6 <= start / rate and end / rate <= source["duration"] + 1e-6
            and covers(track, first, last))


def master_audio(report, sources):
    plan = report["master_audio"]
    clips = []
    position, end_frame = interval(report)
    for clip in plan["segments"]:
        first, last = interval(clip)
        if clip["kind"] == "reference":
            trusted = clip["recording"] == report["master"]
        else:
            trusted = any(gap["id"] == clip.get("gap") and interval(gap) == (first, last)
                          and any(candidate["id"] == gap["approved_candidate"]
                                  and {**candidate, "gap": gap["id"]} == clip for candidate in gap["candidates"])
                          for gap in plan["gaps"])
        if not trusted or not position <= first < last <= end_frame or not valid_media(clip, "audio", sources):
            raise ValueError("Der gewählte Master-Ton stimmt nicht mit der bestätigten Synchronisation überein.")
        if first > position:
            clips.append(media_span(position, first))
        append_span(clips, media_span(first, last, clip))
        position = last
    if position < end_frame:
        clips.append(media_span(position, end_frame))
    return clips


def missing_media(draft):
    return [{"kind": kind, **span(*interval(clip))} for kind in ("video", "audio")
            for clip in draft[kind] if clip["recording"] is None]


def checked_span(entry, bounds):
    first, last = entry.get("start_frame"), entry.get("end_frame")
    start_frame, end_frame = bounds
    if type(first) is not int or type(last) is not int or not start_frame <= first < last <= end_frame:
        raise ValueError("Wähle einen gültigen Zeitbereich innerhalb des Konzerts.")
    return first, last


def validate_timeline(draft, bounds):
    position, end_frame = bounds
    for section in draft["sections"]:
        first, last = checked_span(section, bounds)
        if first != position or section["kind"] not in SECTION_KINDS:
            raise ValueError("Die Abschnittsmarkierungen müssen das Konzert lückenlos und in Originalreihenfolge erfassen.")
        position = last
    if position != end_frame:
        raise ValueError("Die Abschnittsmarkierungen müssen die volle Konzertdauer erfassen.")
    position = bounds[0]
    for cut in draft["cuts"]:
        first, last = checked_span(cut, bounds)
        trimmable = sum(
            max(0, min(last, section["end_frame"]) - max(first, section["start_frame"]))
            for section in draft["sections"] if section["kind"] in TRIMMABLE
        )
        if first < position or trimmable != last - first:
            raise ValueError("Nur ausdrücklich als Ansage, Applaus oder Pause markierte Zeit darf gekürzt werden.")
        position = last
    keep = list(kept_intervals(draft["cuts"], bounds))
    if not keep:
        raise ValueError("Der Schnittentwurf muss mindestens einen Frame enthalten.")
    return keep


def validate_video(clips, keep, bounds, sources):
    video = coverage(sources, "video")
    remaining = iter(clips)
    for start, end in keep:
        position = start
        while position < end:
            clip = next(remaining, None)
            if clip is None:
                raise ValueError("Im Bildschnitt fehlt ein Zeitbereich.")
            first, last = checked_span(clip, bounds)
            if first != position or last > end:
                raise ValueError("Der Bildschnitt muss alle ungekürzten Zeitbereiche in Originalreihenfolge enthalten.")
            if reference(clip) == (None, None, None):
                if any(track["start_frame"] < last and first < track["end_frame"] for track in video):
                    raise ValueError("Für die markierte Bildlücke ist eine sichere Perspektive vorhanden.")
            elif not valid_media(clip, "video", sources):
                raise ValueError("Diese Perspektive deckt die ganze Einstellung nicht sicher synchronisiert ab.")
            position = last
    if next(remaining, None) is not None:
        raise ValueError("Der Bildschnitt enthält überzählige Einstellungen.")


def draft_digest(draft):
    return digest_for({key: value for key, value in draft.items() if key not in ("digest", "preview")})


def validate_brightness(values, project):
    if not isinstance(values, dict):
        raise ValueError("Helligkeitswerte müssen pro Aufnahme angegeben werden.")
    known = {recording["id"] for recording in project["recordings"]}
    normalized = {}
    for recording, level in sorted(values.items()):
        if not isinstance(recording, str) or recording not in known:
            raise ValueError("Wähle eine vorhandene Aufnahme für die Helligkeit.")
        if type(level) is not int or not BRIGHTNESS_MIN <= level <= BRIGHTNESS_MAX:
            raise ValueError(
                f"Die Helligkeit muss eine ganze Zahl zwischen {BRIGHTNESS_MIN} und {BRIGHTNESS_MAX} Prozent sein."
            )
        if level != 0:
            normalized[recording] = level
    return normalized


def validate_draft(project, draft=None):
    """Validate the persisted edit against the current registered synchronization and source identities."""
    if draft is None:
        draft = project.get("draft")
    if draft is None:
        raise ValueError("Erstelle zuerst einen Schnittentwurf.")
    report = timeline(project)
    if draft["sync_digest"] != digest_for(report) or draft["digest"] != draft_digest(draft):
        raise ValueError("Der Schnittentwurf gehört nicht zur aktuellen Projektfassung.")
    sources = synchronized_sources(project)
    bounds = interval(report)
    keep = validate_timeline(draft, bounds)
    validate_video(draft["video"], keep, bounds, sources)
    if "brightness" in draft and validate_brightness(draft["brightness"], project) != draft["brightness"]:
        raise ValueError("Die Helligkeitseinstellungen sind ungültig.")
    if draft["audio"] != list(inside(master_audio(report, sources), keep)):
        raise ValueError("Der Master-Ton muss alle ungekürzten Zeitbereiche mit bestätigtem Ton oder markierter Lücke abdecken.")
    if draft["warnings"] != missing_media(draft):
        raise ValueError("Die markierten Bild- und Tonlücken müssen zur Schnittfassung passen.")
    return draft


def finish(project, draft, sources):
    report = timeline(project)
    keep = validate_timeline(draft, interval(report))
    draft["brightness"] = validate_brightness(draft.get("brightness", {}), project)
    draft["audio"] = list(inside(master_audio(report, sources), keep))
    draft["warnings"] = missing_media(draft)
    draft["digest"] = draft_digest(draft)
    return validate_draft(project, draft)


def create_draft(project, data):
    report = timeline(project)
    sources = synchronized_sources(project)
    bounds = interval(report)
    direction = interpret_direction(data.get("prompt", ""), project)
    previous = project.get("draft")
    sections = previous["sections"] if previous else [{**span(*bounds), "kind": "protected"}]
    cuts = previous["cuts"] if previous else []
    known = {recording["id"] for recording in project["recordings"]}
    brightness = ({recording: level for recording, level in previous.get("brightness", {}).items() if recording in known}
                  if previous else {})
    return finish(project, {"sync_digest": digest_for(report), "direction": direction, "sections": sections,
                            "cuts": cuts, "brightness": brightness,
                            "video": list(inside(plan_video(project, sources, direction, bounds),
                                                 kept_intervals(cuts, bounds)))}, sources)


def relabel(sections, start, end, kind):
    changed = []
    for section in sections:
        first, last = interval(section)
        if last <= start or end <= first:
            append_span(changed, section.copy())
            continue
        for left, right, label in ((first, min(start, last), section["kind"]),
                                   (max(first, start), min(last, end), kind),
                                   (max(first, end), last, section["kind"])):
            if left < right:
                append_span(changed, {**span(left, right), "kind": label})
    return changed


def merge_spans(spans):
    merged = []
    for entry in sorted(spans, key=interval):
        first, last = interval(entry)
        if merged and first <= merged[-1]["end_frame"]:
            merged[-1]["end_frame"] = max(merged[-1]["end_frame"], last)
        else:
            merged.append(span(first, last))
    return merged


def subtract_span(cuts, first, last):
    remaining = []
    restored = []
    for cut in cuts:
        start, end = interval(cut)
        if end <= first or last <= start:
            remaining.append(cut.copy())
            continue
        if start < first:
            remaining.append(span(start, first))
        restored.append((max(start, first), min(end, last)))
        if end > last:
            remaining.append(span(last, end))
    return remaining, restored


def compact_video(clips):
    compacted = []
    for clip in sorted(clips, key=interval):
        append_span(compacted, clip.copy())
    return compacted


def uncut_video(project, draft, sources):
    bounds = interval(timeline(project))
    cut_intervals = [interval(cut) for cut in draft["cuts"]]
    if not cut_intervals:
        return compact_video(draft["video"])
    fill = list(inside(plan_video(project, sources, draft["direction"], bounds), cut_intervals))
    return compact_video([*draft["video"], *fill])


def timeline_proxy_plan(project, draft=None):
    draft = validate_draft(project, draft)
    sources = synchronized_sources(project)
    report = timeline(project)
    video = uncut_video(project, draft, sources)
    audio = master_audio(report, sources)
    key = digest_for({"sync": draft["sync_digest"], "video": video, "audio": audio})
    return key, video, audio


def apply_visual_cut(draft, bounds, first, last, kind):
    if kind not in TRIMMABLE:
        raise ValueError("Wähle Ansage, Applaus oder Pause als Grund für die Kürzung.")
    if any(section["kind"] == "music" and section["start_frame"] < last and first < section["end_frame"]
           for section in draft["sections"]):
        raise ValueError("Als Musik markierte Abschnitte sind geschützt. Ändere zuerst die Abschnittsmarkierung.")
    sections = []
    for section in draft["sections"]:
        s_start, s_end = interval(section)
        if s_end <= first or last <= s_start or section["kind"] != "protected":
            append_span(sections, section.copy())
            continue
        for left, right, label in ((s_start, min(first, s_end), "protected"),
                                   (max(s_start, first), min(s_end, last), kind),
                                   (max(s_start, last), s_end, "protected")):
            if left < right:
                append_span(sections, {**span(left, right), "kind": label})
    draft["sections"] = sections
    draft["cuts"] = merge_spans([*draft["cuts"], span(first, last)])
    draft["video"] = list(inside(draft["video"], kept_intervals(draft["cuts"], bounds)))


def apply_restore(draft, project, sources, bounds, first, last):
    remaining, restored = subtract_span(draft["cuts"], first, last)
    if not restored:
        raise ValueError("Wähle eine vorhandene Kürzung zum Wiederherstellen.")
    draft["cuts"] = remaining
    additions = list(inside(plan_video(project, sources, draft["direction"], bounds), restored))
    draft["video"] = compact_video([*draft["video"], *additions])


def edit_draft(project, data):
    current = validate_draft(project)
    report = timeline(project)
    sources = synchronized_sources(project)
    bounds = interval(report)
    draft = {key: value for key, value in current.items() if key != "preview"}
    action = data.get("action")
    if action == "brightness":
        if "values" in data:
            draft["brightness"] = validate_brightness(data["values"], project)
        else:
            recording, level = data.get("recording"), data.get("brightness")
            validated = validate_brightness({recording: level}, project)
            updated = dict(current.get("brightness", {}))
            if recording in validated:
                updated[recording] = validated[recording]
            else:
                updated.pop(recording, None)
            draft["brightness"] = validate_brightness(updated, project)
        return finish(project, draft, sources)
    if action == "trim-edge":
        edge = data.get("edge")
        frame = data.get("frame")
        kind = data.get("kind", "break")
        if edge == "start":
            if type(frame) is not int or not bounds[0] <= frame < bounds[1]:
                raise ValueError("Wähle einen gültigen neuen Anfang innerhalb des Konzerts.")
            old = draft["cuts"][0]["end_frame"] if draft["cuts"] and draft["cuts"][0]["start_frame"] == bounds[0] else bounds[0]
            if frame > old:
                apply_visual_cut(draft, bounds, old, frame, kind)
            elif frame < old:
                apply_restore(draft, project, sources, bounds, frame, old)
        elif edge == "end":
            if type(frame) is not int or not bounds[0] < frame <= bounds[1]:
                raise ValueError("Wähle ein gültiges neues Ende innerhalb des Konzerts.")
            old = draft["cuts"][-1]["start_frame"] if draft["cuts"] and draft["cuts"][-1]["end_frame"] == bounds[1] else bounds[1]
            if frame < old:
                apply_visual_cut(draft, bounds, frame, old, kind)
            elif frame > old:
                apply_restore(draft, project, sources, bounds, old, frame)
        else:
            raise ValueError("Wähle Anfang oder Ende zum Kürzen.")
        return finish(project, draft, sources)
    if action == "restore-state":
        sections = data.get("sections")
        cuts = data.get("cuts")
        if (not isinstance(sections, list) or not isinstance(cuts, list)
                or not all(isinstance(entry, dict) for entry in (*sections, *cuts))):
            raise ValueError("Ungültiger Zeitleistenzustand zum Wiederherstellen.")
        draft["sections"] = [entry.copy() for entry in sections]
        draft["cuts"] = [entry.copy() for entry in cuts]
        if "video" in data:
            video = data.get("video")
            if not isinstance(video, list) or not all(isinstance(entry, dict) for entry in video):
                raise ValueError("Ungültige Einstellungen zum Wiederherstellen.")
            draft["video"] = [entry.copy() for entry in video]
        else:
            keep = validate_timeline(draft, bounds)
            existing = list(inside(current["video"], keep))
            covered = [(clip["start_frame"], clip["end_frame"]) for clip in existing]
            missing = []
            for start, end in keep:
                cursor = start
                for c_start, c_end in covered:
                    if c_end <= cursor:
                        continue
                    if c_start >= end:
                        break
                    if c_start > cursor:
                        missing.append((cursor, min(c_start, end)))
                    cursor = max(cursor, c_end)
                if cursor < end:
                    missing.append((cursor, end))
            additions = list(inside(plan_video(project, sources, draft["direction"], bounds), missing))
            draft["video"] = compact_video([*existing, *additions])
        return finish(project, draft, sources)
    first, last = checked_span(data, bounds)
    if action == "replace":
        recording, index = data.get("recording"), data.get("source_index")
        if not isinstance(recording, str) or type(index) is not int or (recording, index) not in sources:
            raise ValueError("Wähle eine sicher synchronisierte Quelldatei.")
        track = sources[recording, index]["video"]
        if track is None or not covers(track, first, last):
            raise ValueError("Diese Perspektive deckt die ganze Einstellung nicht sicher synchronisiert ab.")
        previous = next((clip for clip in current["video"] if interval(clip) == (first, last)), None)
        if previous is None or previous["recording"] == recording:
            raise ValueError("Wähle eine vorhandene Einstellung und eine andere Perspektive.")
        replacement = media_span(first, last, dict(track, recording=recording, source_index=index))
        draft["video"] = [replacement if clip is previous else clip for clip in current["video"]]
    elif action == "label":
        kind = data.get("kind")
        if not isinstance(kind, str) or kind not in SECTION_KINDS:
            raise ValueError("Wähle eine gültige Abschnittsmarkierung.")
        draft["sections"] = relabel(draft["sections"], first, last, kind)
    elif action == "trim":
        draft["cuts"] = merge_spans([*draft["cuts"], span(first, last)])
        draft["video"] = list(inside(draft["video"], kept_intervals(draft["cuts"], bounds)))
    elif action == "cut":
        apply_visual_cut(draft, bounds, first, last, data.get("kind", "break"))
    elif action == "restore":
        apply_restore(draft, project, sources, bounds, first, last)
    else:
        raise ValueError("Wähle eine gültige Schnittänderung.")
    return finish(project, draft, sources)
