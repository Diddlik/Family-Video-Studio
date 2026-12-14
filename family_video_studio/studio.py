from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
import re
import stat
from pathlib import Path
from string import ascii_uppercase
from urllib.parse import urlsplit
from uuid import uuid4

from .media import MediaError, probe, publish_output
from .projects import PROJECT_ID, ProjectConflict, ProjectStore, recordings_from


DIGEST = re.compile(r"[0-9a-f]{64}")
FRAME_INDEX = re.compile(r"-?\d{1,9}")
PROJECT_ACTION = re.compile(
    rf"/api/projects/({PROJECT_ID.pattern})/"
    r"(draft|draft-edits|draft-preview|draft-excerpt|timeline-proxy|timeline-clip|"
    r"export-approval|export|synchronization|audio-replacements)"
)
FINAL_WIDTH, FINAL_HEIGHT = 1920, 1080


def frame_seconds(frame, fps):
    return f"{frame / fps:.2f}".replace(".", ",")


def export_gaps(draft):
    gaps = []
    start = draft["sections"][0]["start_frame"]
    for warning in draft["warnings"]:
        removed = sum(cut["end_frame"] - cut["start_frame"] for cut in draft["cuts"]
                      if cut["end_frame"] <= warning["start_frame"])
        gaps.append({**warning, "export_start_frame": warning["start_frame"] - start - removed,
                     "export_end_frame": warning["end_frame"] - start - removed})
    return gaps


ASSETS = Path(__file__).with_name("web")
ASSET_TYPES = {
    "/": ("index.html", "text/html"),
    "/studio.css": ("studio.css", "text/css"),
    "/studio.js": ("studio.js", "text/javascript"),
    "/brightness.js": ("brightness.js", "text/javascript"),
    "/timeline.js": ("timeline.js", "text/javascript"),
}


def default_projects_dir():
    app_data = Path(os.environ.get("LOCALAPPDATA", Path.home() / ".local" / "share"))
    return app_data / "Family Video Studio" / "Projekte"


def serve(port, directory):
    store = ProjectStore(directory)
    with store.exclusive(), ThreadingHTTPServer(("127.0.0.1", port), StudioHandler) as server:
        # The project directory remains locked until active request handlers finish.
        server.daemon_threads = False
        server.projects = store
        server.frame_cache = {}
        server.host = f"127.0.0.1:{server.server_port}"
        server.origin = f"http://{server.host}"
        print(server.origin, flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            return 0


def inspect_source(source):
    path = Path(source)
    try:
        if not stat.S_ISREG(path.stat().st_mode):
            return {"path": source, "error": "Der Pfad verweist auf keine reguläre Datei."}
        return {**probe(path, protocols="file", timeout=30), "path": source}
    except FileNotFoundError:
        return {"path": source, "error": "Die Datei wurde nicht gefunden."}
    except OSError as error:
        return {"path": source, "error": f"Die Datei konnte nicht gelesen werden: {error.strerror or error}"}


def source_roots():
    if os.name != "nt":
        return [Path.home().anchor]
    from ctypes import windll

    drives = windll.kernel32.GetLogicalDrives()
    return [f"{letter}:\\" for index, letter in enumerate(ascii_uppercase) if drives & (1 << index)]


def browse_sources(data):
    directory = data.get("directory")
    if directory is not None and (not isinstance(directory, str) or not Path(directory).is_absolute()):
        raise ValueError("Gib einen vollständigen Ordnerpfad ein.")
    folder = Path.home() if directory is None else Path(directory)
    folders, files = [], []
    try:
        with os.scandir(folder) as entries:
            for entry in entries:
                try:
                    item = {"name": entry.name, "path": str(Path(entry.path))}
                    if entry.is_dir():
                        folders.append(item)
                    elif entry.is_file():
                        files.append(item)
                except OSError:
                    continue
    except OSError as error:
        raise ValueError(f"Der Ordner konnte nicht geöffnet werden: {error.strerror or error}") from error
    return {
        "directory": str(folder), "parent": str(folder.parent) if folder.parent != folder else None,
        "roots": source_roots(), "folders": folders, "files": files,
    }


class StudioHandler(BaseHTTPRequestHandler):
    def do_GET(self):
        self.handle_request()

    def do_HEAD(self):
        self.handle_request()

    def do_POST(self):
        self.handle_request()

    def do_PUT(self):
        self.handle_request()

    def handle_request(self):
        try:
            if self.headers.get("Host") != self.server.host:
                self.fail(HTTPStatus.FORBIDDEN, "Der Server ist nur über seine lokale Adresse erreichbar.")
                return
            if self.command in ("GET", "HEAD"):
                self.get(urlsplit(self.path).path)
            elif self.headers.get("Origin") != self.server.origin:
                self.fail(HTTPStatus.FORBIDDEN, "Änderungen sind nur aus dem lokalen Studio möglich.")
            elif self.command == "POST":
                self.post(urlsplit(self.path).path)
            else:
                self.put(urlsplit(self.path).path)
        except ProjectConflict as error:
            self.fail(HTTPStatus.CONFLICT, str(error))
        except FileNotFoundError:
            self.fail(HTTPStatus.NOT_FOUND, "Das Projekt wurde nicht gefunden.")
        except ValueError as error:
            self.fail(HTTPStatus.BAD_REQUEST, str(error))
        except (BrokenPipeError, ConnectionResetError):
            pass
        except MediaError as error:
            self.fail(HTTPStatus.INTERNAL_SERVER_ERROR, f"Die MP4 konnte nicht gerendert werden: {error}")
        except OSError as error:
            self.fail(HTTPStatus.INTERNAL_SERVER_ERROR, f"Zugriff auf Projektdaten fehlgeschlagen: {error}")

    def get(self, route):
        if route in ASSET_TYPES:
            name, content_type = ASSET_TYPES[route]
            self.send_body(HTTPStatus.OK, f"{content_type}; charset=utf-8", (ASSETS / name).read_bytes())
        elif route == "/api/projects":
            self.send_json(HTTPStatus.OK, self.server.projects.list())
        elif (parts := route.split("/"))[:3] == ["", "api", "projects"] and len(parts) == 6 and (
            PROJECT_ID.fullmatch(parts[3]) and parts[4] == "draft-preview" and DIGEST.fullmatch(parts[5])
        ):
            self.get_preview(parts[3], parts[5])
        elif (parts := route.split("/"))[:3] == ["", "api", "projects"] and len(parts) == 6 and (
            PROJECT_ID.fullmatch(parts[3]) and parts[4] == "recording-frame" and PROJECT_ID.fullmatch(parts[5])
        ):
            self.get_recording_frame(parts[3], parts[5])
        elif (parts := route.split("/"))[:3] == ["", "api", "projects"] and len(parts) == 6 and (
            PROJECT_ID.fullmatch(parts[3]) and parts[4] == "timeline-frame" and FRAME_INDEX.fullmatch(parts[5])
        ):
            self.get_timeline_frame(parts[3], int(parts[5]))
        elif (parts := route.split("/"))[:3] == ["", "api", "projects"] and len(parts) == 6 and (
            PROJECT_ID.fullmatch(parts[3]) and parts[4] == "timeline-proxy" and DIGEST.fullmatch(parts[5])
        ):
            self.get_timeline_proxy(parts[3], parts[5])
        elif (route.startswith("/api/projects/")
              and PROJECT_ID.fullmatch(route.removeprefix("/api/projects/"))):
            self.send_json(HTTPStatus.OK, self.server.projects.read(route.removeprefix("/api/projects/")))
        else:
            self.fail(HTTPStatus.NOT_FOUND, "Dieser Bereich wurde nicht gefunden.")

    def post(self, route):
        if route == "/api/projects":
            self.send_json(HTTPStatus.CREATED, self.server.projects.create(self.read_json()))
        elif route == "/api/source-files":
            self.send_json(HTTPStatus.OK, browse_sources(self.read_json()))
        elif route == "/api/inventory":
            recordings = recordings_from(self.read_json())
            self.send_json(HTTPStatus.OK, {
                recording["id"]: [inspect_source(source) for source in recording["sources"]]
                for recording in recordings
            })
        elif match := PROJECT_ACTION.fullmatch(route):
            project_id, action = match.groups()
            data = self.read_json()
            if action == "draft-excerpt":
                self.draft_excerpt(project_id, data)
            elif action == "timeline-clip":
                self.timeline_clip(project_id, data)
            elif action == "timeline-proxy":
                self.send_json(HTTPStatus.OK, self.prepare_timeline_proxy(project_id, data))
            else:
                self.send_json(HTTPStatus.OK, self.post_project(project_id, action, data))
        else:
            self.fail(HTTPStatus.NOT_FOUND, "Dieser Bereich wurde nicht gefunden.")

    def post_project(self, project_id, action, data):
        store = self.server.projects
        if action == "export":
            return self.export_project(project_id, data)
        if action == "export-approval":
            with store.lock:
                project = store.at_revision(project_id, data)
                draft = self.reviewed_draft(project, data)
                project["export_approval"] = self.export_approval(project, draft, data.get("mode"))
                return store.save_revision(project)

        project = store.at_revision(project_id, data)
        if action == "draft-preview":
            return self.prepare_preview(project, data)
        if action in ("draft", "draft-edits"):
            from .concert_draft import create_draft, edit_draft

            change = create_draft if action == "draft" else edit_draft
            return store.save_draft(project_id, data, change(project, data))

        from .project_sync import analyze_project, confirm_replacement

        if action == "synchronization":
            report = analyze_project(project, inspect_source)
        else:
            report = project.get("synchronization")
            confirm_replacement(report, data)
        return store.save_synchronization(project_id, data, report)

    def preview_path(self, project_id, digest):
        return self.server.projects.directory / ".previews" / project_id / f"{digest}.mp4"

    def timeline_proxy_path(self, project_id, key):
        return self.server.projects.directory / ".previews" / project_id / f"proxy-{key}.mp4"

    def reviewed_draft(self, project, data):
        from .concert_draft import validate_draft

        report = project.get("synchronization")
        if report is not None and not report["master_timeline_complete"]:
            time = frame_seconds(report["duration_frames"], report["fps"])
            raise ValueError(f"Ab {time} s ist die weitere Konzertdauer unbekannt. Prüfe die Quellen und synchronisiere erneut.")
        draft = validate_draft(project)
        digest = draft["digest"]
        if (data.get("digest") != digest or draft.get("preview") != digest
                or not self.preview_path(project["id"], digest).is_file()):
            raise ValueError("Prüfe zuerst die Vorschau der aktuellen Schnittfassung.")
        return draft

    def export_approval(self, project, draft, mode):
        if draft["warnings"]:
            if mode != "incomplete":
                first = min(draft["warnings"], key=lambda warning: warning["start_frame"])
                fps = project["synchronization"]["fps"]
                start = frame_seconds(first["start_frame"], fps)
                end = frame_seconds(first["end_frame"], fps)
                raise ValueError(f"Quelllücke bei {start}–{end} s im Original. Gib die geprüfte Fassung ausdrücklich als unvollständig frei.")
        elif mode != "complete":
            raise ValueError("Gib zuerst die geprüfte Fassung als vollständig frei.")
        return {"digest": draft["digest"], "mode": mode}

    def approved_export(self, project, data):
        draft = self.reviewed_draft(project, data)
        approval = project.get("export_approval", {})
        if approval != self.export_approval(project, draft, approval.get("mode")):
            raise ValueError("Gib zuerst die aktuelle Schnittfassung frei.")
        return approval, draft

    def export_project(self, project_id, data):
        from .concert_render import render_concert

        store = self.server.projects
        project = store.at_revision(project_id, data)
        self.approved_export(project, data)
        directory = (store.directory / "Exporte" / project_id).absolute()
        directory.mkdir(parents=True, exist_ok=True)
        export_id = uuid4().hex
        candidate = directory / f".pending-{export_id}.mp4"
        output = directory / f"Konzert-{export_id}.mp4"
        try:
            render_concert(project, candidate, width=FINAL_WIDTH, height=FINAL_HEIGHT)
            with store.lock:
                current = store.at_revision(project_id, data)
                approval, draft = self.approved_export(current, data)
                publish_output(candidate, output)
                try:
                    current["final_export"] = {**approval, "path": str(output), "width": FINAL_WIDTH,
                                               "height": FINAL_HEIGHT, "fps": current["synchronization"]["fps"],
                                               "gaps": export_gaps(draft)}
                    return store.save_revision(current)
                except OSError:
                    output.unlink()
                    raise
        finally:
            candidate.unlink(missing_ok=True)

    def prepare_preview(self, project, data):
        from .concert_draft import validate_draft
        from .concert_render import render_concert

        store = self.server.projects
        draft = validate_draft(project)
        project_id, digest = project["id"], draft["digest"]
        output = self.preview_path(project_id, digest)
        if draft.get("preview") == digest and output.is_file():
            return store.at_revision(project_id, data)
        output.parent.mkdir(parents=True, exist_ok=True)
        candidate = output.parent / f".pending-{uuid4().hex}.mp4"
        needs_render = not output.is_file()
        try:
            if needs_render:
                render_concert(project, candidate)
            with store.lock:
                current = store.at_revision(project_id, data)
                validate_draft(current)
                if needs_render:
                    publish_output(candidate, output)
                elif not output.is_file():
                    raise ValueError("Die gespeicherte Vorschau ist nicht verfügbar. Rendere sie erneut.")
                current["draft"]["preview"] = digest
                return store.save_revision(current)
        finally:
            candidate.unlink(missing_ok=True)

    def draft_excerpt(self, project_id, data):
        from .concert_draft import interval, validate_draft
        from .concert_render import render_concert

        store = self.server.projects
        project = store.at_revision(project_id, data)
        draft = validate_draft(project)
        warning = {field: data.get(field) for field in ("kind", "start_frame", "end_frame")}
        if warning not in draft["warnings"]:
            raise ValueError("Die Quelllücke gehört nicht zur aktuellen Schnittfassung.")
        start, end = interval(warning)
        report = project["synchronization"]
        first, last = interval(report)
        padding = 5 * report["fps"]
        start, end = max(first, start - padding), min(last, end + padding)
        end = min(end, start + 30 * report["fps"])
        directory = self.preview_path(project_id, draft["digest"]).parent
        directory.mkdir(parents=True, exist_ok=True)
        candidate = directory / f".excerpt-{uuid4().hex}.mp4"
        try:
            render_concert(project, candidate, frame_window=(start, end))
            store.at_revision(project_id, data)
            with candidate.open("rb") as file:
                self.stream_mp4(file)
        finally:
            candidate.unlink(missing_ok=True)

    def get_preview(self, project_id, digest):
        from .concert_draft import validate_draft

        project = self.server.projects.read(project_id)
        draft = project.get("draft")
        if not draft or draft.get("preview") != digest or draft["digest"] != digest:
            self.fail(HTTPStatus.NOT_FOUND, "Für diese Schnittfassung liegt keine aktuelle Vorschau vor.")
            return
        validate_draft(project)
        output = self.preview_path(project_id, digest)
        with output.open("rb") as file:
            self.stream_mp4(file)

    def get_recording_frame(self, project_id, recording_id):
        from .concert_render import render_recording_frame

        project = self.server.projects.read(project_id)
        try:
            image = render_recording_frame(project, recording_id)
        except FileNotFoundError as error:
            self.fail(HTTPStatus.NOT_FOUND, str(error))
            return
        self.send_body(HTTPStatus.OK, "image/jpeg", image)

    def get_timeline_frame(self, project_id, frame):
        from .concert_draft import validate_draft
        from .concert_render import render_timeline_frame

        project = self.server.projects.read(project_id)
        draft = validate_draft(project)
        key = (project_id, draft["digest"], frame)
        cache = self.server.frame_cache
        with self.server.projects.lock:
            image = cache.get(key)
        if image is None:
            image = render_timeline_frame(project, frame)
            with self.server.projects.lock:
                if len(cache) >= 96:
                    cache.pop(next(iter(cache)))
                cache[key] = image
        self.send_body(HTTPStatus.OK, "image/jpeg", image)

    def prepare_timeline_proxy(self, project_id, data):
        from .concert_draft import timeline_proxy_plan
        from .concert_render import render_timeline_proxy

        store = self.server.projects
        project = store.at_revision(project_id, data)
        key, _, _ = timeline_proxy_plan(project)
        output = self.timeline_proxy_path(project_id, key)
        url = f"/api/projects/{project_id}/timeline-proxy/{key}"
        if data.get("check_only"):
            return {"key": key, "ready": output.is_file(), "url": url}
        if not output.is_file():
            output.parent.mkdir(parents=True, exist_ok=True)
            candidate = output.parent / f".pending-proxy-{uuid4().hex}.mp4"
            try:
                render_timeline_proxy(project, candidate)
                with store.lock:
                    if not output.is_file():
                        publish_output(candidate, output)
            finally:
                candidate.unlink(missing_ok=True)
        return {"key": key, "ready": True, "url": url}

    def get_timeline_proxy(self, project_id, key):
        from .concert_draft import timeline_proxy_plan

        project = self.server.projects.read(project_id)
        expected, _, _ = timeline_proxy_plan(project)
        output = self.timeline_proxy_path(project_id, key)
        if expected != key or not output.is_file():
            self.fail(HTTPStatus.NOT_FOUND, "Für diese Zeitleiste liegt noch kein Wiedergabe-Proxy vor.")
            return
        with output.open("rb") as file:
            self.stream_mp4(file)

    def timeline_clip(self, project_id, data):
        from .concert_render import render_timeline_clip

        store = self.server.projects
        project = store.at_revision(project_id, data)
        start_frame = data.get("start_frame")
        max_frames = data.get("max_frames", 15 * project["synchronization"]["fps"])
        skip_cuts = bool(data.get("skip_cuts", True))
        directory = self.server.projects.directory / ".previews" / project_id
        directory.mkdir(parents=True, exist_ok=True)
        candidate = directory / f".clip-{uuid4().hex}.mp4"
        try:
            spans = render_timeline_clip(project, candidate, start_frame=start_frame,
                                         max_frames=max_frames, skip_cuts=skip_cuts)
            with candidate.open("rb") as file:
                self.stream_mp4(file, extra_headers={"X-Clip-Spans": json.dumps(spans)})
        finally:
            candidate.unlink(missing_ok=True)

    def stream_mp4(self, file, *, extra_headers=None):
        size = os.fstat(file.fileno()).st_size
        start, end = 0, size - 1
        status = HTTPStatus.OK
        if value := self.headers.get("Range"):
            match = re.fullmatch(r"bytes=(\d{0,19})-(\d{0,19})", value)
            if match and any(match.groups()):
                first, last = match.groups()
                start = int(first) if first else max(0, size - int(last))
                end = min(end, int(last)) if first and last else end
            if not match or not any(match.groups()) or start > end:
                self.send_response(HTTPStatus.REQUESTED_RANGE_NOT_SATISFIABLE)
                self.send_header("Content-Range", f"bytes */{size}")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            status = HTTPStatus.PARTIAL_CONTENT
        remaining = end - start + 1
        self.send_response(status)
        self.send_header("Content-Type", "video/mp4")
        self.send_header("Content-Length", str(remaining))
        self.send_header("Accept-Ranges", "bytes")
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        for header, value in (extra_headers or {}).items():
            self.send_header(header, value)
        if status == HTTPStatus.PARTIAL_CONTENT:
            self.send_header("Content-Range", f"bytes {start}-{end}/{size}")
        self.end_headers()
        if self.command == "HEAD":
            return
        file.seek(start)
        while remaining and (block := file.read(min(remaining, 1024 * 1024))):
            self.wfile.write(block)
            remaining -= len(block)

    def put(self, route):
        project_id = route.removeprefix("/api/projects/")
        if route.startswith("/api/projects/") and PROJECT_ID.fullmatch(project_id):
            self.send_json(HTTPStatus.OK, self.server.projects.update(project_id, self.read_json()))
        else:
            self.fail(HTTPStatus.NOT_FOUND, "Dieser Bereich wurde nicht gefunden.")

    def read_json(self):
        if self.headers.get_content_type() != "application/json":
            raise ValueError("JSON-Daten sind erforderlich.")
        size = int(self.headers.get("Content-Length", 0))
        if size < 1 or size > 1_000_000:
            raise ValueError("Ungültige Größe der Projektdaten.")
        data = json.loads(self.rfile.read(size))
        if not isinstance(data, dict):
            raise ValueError("Die Projektdaten müssen ein JSON-Objekt sein.")
        return data

    def fail(self, status, message):
        self.send_json(status, {"error": message})

    def send_json(self, status, data):
        body = json.dumps(data).encode("utf-8")
        self.send_body(status, "application/json; charset=utf-8", body)

    def send_body(self, status, content_type, body):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Content-Security-Policy",
                         "default-src 'self'; media-src 'self' blob:; base-uri 'none'; frame-ancestors 'none'")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)
