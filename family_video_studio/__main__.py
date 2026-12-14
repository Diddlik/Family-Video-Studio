import argparse
import json
from pathlib import Path
import sys

from .media import MediaError, inventory, load_manifest
from .studio import default_projects_dir, serve


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(
        prog="python -m family_video_studio", description="Family Video Studio",
    )
    commands = parser.add_subparsers(dest="command", required=True)
    studio = commands.add_parser("studio", help="Lokales Konzertprojekt im Browser öffnen")
    studio.add_argument("--port", type=int, default=8765)
    studio.add_argument("--projects-dir", type=Path, default=default_projects_dir())
    inspect = commands.add_parser("inventory", help="Quelldateien und Streams prüfen")
    inspect.add_argument("manifest", type=Path)
    sync = commands.add_parser("sync", help="Aufnahmen zum Master-Ton ausrichten")
    sync.add_argument("manifest", type=Path)
    preview = commands.add_parser("preview", help="Multicam-Vorschau als MP4 rendern")
    preview.add_argument("manifest", type=Path)
    preview.add_argument("output", type=Path)
    preview.add_argument("--start", type=float, default=0.0, help="Start im Master-Ton in Sekunden")
    preview.add_argument("--duration", type=float, default=12.0, help="Dauer in Sekunden")
    preview.add_argument("--shot-seconds", type=float, default=3.0, help="Sekunden je Einstellung")
    args = parser.parse_args()

    try:
        if args.command == "studio":
            return serve(args.port, args.projects_dir)

        from .preview import new_output, preview_frames, render_preview
        from .sync import synchronize

        master, recordings = load_manifest(args.manifest)
        if args.command == "preview":
            output = new_output(args.output, recordings)
            frames = preview_frames(args.start, args.duration, args.shot_seconds)
        recordings = inventory(recordings)
        ready = args.command == "inventory" or synchronize(master, recordings)
        report = {"master": master, "recordings": recordings}
        if ready and args.command == "preview":
            report.update(render_preview(output, master, recordings, frames))
        print(json.dumps(report, indent=2))
        unreadable = any("error" in source for files in recordings.values() for source in files)
        return int(not ready or unreadable)
    except (MediaError, OSError, ValueError) as error:
        print(error, file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
