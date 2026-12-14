import json
import math
import os
from pathlib import Path
import stat
import subprocess


class MediaError(Exception):
    pass


def publish_output(provisional, output):
    """Publish a complete file atomically and fail if the output already exists."""
    if os.name == "nt":
        provisional.rename(output)
    else:
        os.link(provisional, output)


def load_manifest(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict):
        raise ValueError("Das Manifest muss ein JSON-Objekt sein.")
    master, recordings = data.get("master"), data.get("recordings")
    if not isinstance(master, str) or not isinstance(recordings, dict) or master not in recordings:
        raise ValueError("master muss eine Aufnahme in recordings benennen.")
    sources = {}
    for name, files in recordings.items():
        if (not name.strip() or not isinstance(files, list) or not files
                or any(not isinstance(file, str) or not file.strip() for file in files)):
            raise ValueError(f"Aufnahme {name!r} braucht eine geordnete Liste von Dateipfaden.")
        sources[name] = [path.parent.absolute() / Path(file) for file in files]
    return master, sources


def run_media(program, *args, timeout=None):
    try:
        result = subprocess.run(
            [program, "-v", "error", *map(str, args)], capture_output=True, check=False, timeout=timeout,
        )
    except FileNotFoundError as error:
        raise MediaError(f"{program} wurde im PATH nicht gefunden.") from error
    except subprocess.TimeoutExpired as error:
        raise MediaError(f"Zeitlimit für {program} überschritten.") from error
    if result.returncode:
        detail = result.stderr.decode("utf-8", errors="replace").strip()
        raise MediaError(detail or f"{program} meldet Exitcode {result.returncode}.")
    return result.stdout


def source_identity(path):
    info = Path(path).stat()
    if not stat.S_ISREG(info.st_mode):
        raise OSError("Der Pfad verweist auf keine reguläre Datei.")
    return {"device": info.st_dev, "inode": info.st_ino, "size": info.st_size,
            "modified_ns": info.st_mtime_ns, "changed_ns": info.st_ctime_ns}


def number(value):
    try:
        parsed = float(value)
    except (TypeError, ValueError):
        return None
    return parsed if math.isfinite(parsed) else None


def probe(path, *, protocols=None, timeout=None):
    options = () if protocols is None else ("-protocol_whitelist", protocols)
    try:
        data = json.loads(run_media(
            "ffprobe", "-show_format", "-show_streams", "-of", "json", *options, "-i", path,
            timeout=timeout,
        ))
        streams = [
            {
                "index": entry["index"],
                "codec_type": entry.get("codec_type"),
                "codec_name": entry.get("codec_name"),
                "time_base": entry.get("time_base"),
                "start_time": number(entry.get("start_time")),
                "duration": number(entry.get("duration")),
            }
            for entry in data.get("streams", [])
        ]
        if not streams:
            raise MediaError("Keine Streams gefunden.")
        primary = next((entry for entry in streams if entry["codec_type"] == "video"), streams[0])
        duration = number(data.get("format", {}).get("duration"))
        if duration is None or duration <= 0 or primary["time_base"] in (None, "0/0"):
            raise MediaError("Keine gültige Dauer oder Zeitbasis gefunden.")
        return {
            "path": str(path),
            "duration": duration,
            "start_time": number(data.get("format", {}).get("start_time")) or 0.0,
            "time_base": primary["time_base"],
            "streams": streams,
        }
    except MediaError as error:
        return {"path": str(path), "error": str(error)}


def inventory(recordings):
    return {name: [probe(path) for path in files] for name, files in recordings.items()}


def stream_of(source, kind):
    return next((stream for stream in source["streams"] if stream["codec_type"] == kind), None)


def stream_start(source, stream):
    start = stream["start_time"]
    return 0.0 if start is None else start - source["start_time"]
