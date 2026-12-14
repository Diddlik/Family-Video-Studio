from contextlib import contextmanager
import errno
import json
from math import isfinite
import os
import re
from pathlib import Path
from tempfile import NamedTemporaryFile
from threading import RLock
from uuid import uuid4


PROJECT_ID = re.compile(r"[0-9a-f]{32}")


class ProjectConflict(Exception):
    pass


def recordings_from(data):
    recordings = data.get("recordings")
    if not isinstance(recordings, list):
        raise ValueError("Eine Liste von Aufnahmen ist erforderlich.")
    seen_ids, seen_names = set(), set()
    valid = []
    for recording in recordings:
        if not isinstance(recording, dict):
            raise ValueError("Ungültige Aufnahme.")
        recording_id = recording.get("id")
        name = recording.get("name")
        sources = recording.get("sources")
        if (not isinstance(recording_id, str) or not PROJECT_ID.fullmatch(recording_id)
                or recording_id in seen_ids):
            raise ValueError("Die Kennung einer Aufnahme ist ungültig oder doppelt.")
        if (not isinstance(name, str) or not name.strip() or len(name) > 200
                or name.strip().casefold() in seen_names):
            raise ValueError("Jede Aufnahme braucht einen eindeutigen Namen mit bis zu 200 Zeichen.")
        if not isinstance(sources, list) or not all(is_absolute_source(source) for source in sources):
            raise ValueError(f"Aufnahme {name!r} braucht vollständige Dateipfade.")
        seen_ids.add(recording_id)
        seen_names.add(name.strip().casefold())
        valid.append({"id": recording_id, "name": name.strip(), "sources": sources})
    return valid


def is_absolute_source(source):
    return (isinstance(source, str) and "\0" not in source and Path(source).is_absolute()
            and not source.startswith(("\\\\.\\", "//./")))


def sync_settings_from(settings, recordings):
    if not isinstance(settings, list):
        raise ValueError("Synchronisationseinstellungen müssen eine Liste sein.")
    paths = {(recording["id"], path) for recording in recordings for path in recording["sources"]}
    seen = set()
    valid = []
    for setting in settings:
        if not isinstance(setting, dict):
            raise ValueError("Ungültige Synchronisationseinstellung.")
        recording, path = setting.get("recording"), setting.get("path")
        if not isinstance(recording, str) or not isinstance(path, str):
            raise ValueError("Eine Synchronisationseinstellung braucht eine Quelldatei.")
        key = (recording, path)
        if key not in paths or key in seen:
            raise ValueError("Die Quelldatei fehlt oder hat doppelte Synchronisationseinstellungen.")
        seen.add(key)
        anchors = setting.get("anchors", [])
        if not isinstance(anchors, list) or len(anchors) > 2:
            raise ValueError("Eine Quelldatei kann höchstens zwei manuelle Synchronpunkte haben.")
        points = []
        for anchor in anchors:
            if not isinstance(anchor, dict):
                raise ValueError("Ungültiger Synchronpunkt.")
            point = {field: anchor.get(field) for field in ("source_seconds", "project_seconds")}
            if any(type(value) not in (int, float) or not 0 <= value <= 1e9 or not isfinite(value)
                   for value in point.values()):
                raise ValueError("Synchronpunkte brauchen gültige, nichtnegative Sekundenwerte.")
            points.append(point)
        points.sort(key=lambda point: point["source_seconds"])
        if len(points) == 2:
            span = points[1]["source_seconds"] - points[0]["source_seconds"]
            project_span = points[1]["project_seconds"] - points[0]["project_seconds"]
            if span <= 0 or not 0.5 * span <= project_span <= 2 * span:
                raise ValueError("Die zwei Synchronpunkte müssen vorwärts laufen und eine gültige Drift ergeben.")
        stream = setting.get("audio_stream")
        if stream is not None and (type(stream) is not int or stream < 0):
            raise ValueError("Die gewählte Tonspur braucht eine gültige Stream-Kennung.")
        if points or stream is not None:
            valid.append({"recording": recording, "path": path, "anchors": points, "audio_stream": stream})
    return sorted(valid, key=lambda setting: (setting["recording"], setting["path"]))


class ProjectStore:
    def __init__(self, directory):
        self.directory = directory
        self.directory.mkdir(parents=True, exist_ok=True)
        self.lock = RLock()

    @contextmanager
    def exclusive(self):
        # Keep the lock file in place and let the OS release the lock on close or exit.
        with (self.directory / ".studio.lock").open("a+b") as handle:
            try:
                if os.name == "nt":
                    import msvcrt

                    handle.seek(0)
                    msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
                else:
                    import fcntl

                    fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            except OSError as error:
                if error.errno in (errno.EACCES, errno.EAGAIN):
                    raise ValueError(f"Der Projektordner wird bereits von einem Studio verwendet: {self.directory}") from error
                raise
            yield

    def list(self):
        projects = []
        for path in self.directory.glob("*.json"):
            if PROJECT_ID.fullmatch(path.stem):
                project = self.read(path.stem)
                projects.append({"id": project["id"], "name": project["name"]})
        return sorted(projects, key=lambda project: (project["name"].casefold(), project["id"]))

    def read(self, project_id):
        path = self.directory / f"{project_id}.json"
        with self.lock:
            return json.loads(path.read_text(encoding="utf-8"))

    def create(self, data):
        name = data.get("name")
        if not isinstance(name, str) or not name.strip() or len(name) > 200:
            raise ValueError("Ein Projektname mit bis zu 200 Zeichen ist erforderlich.")
        project = {
            "schema_version": 1,
            "id": uuid4().hex,
            "name": name.strip(),
            "profile": "konzert",
            "recordings": [],
            "master": None,
            "revision": 0,
        }
        with self.lock:
            self.write(project)
        return project

    def update(self, project_id, data):
        recordings = recordings_from(data)
        master = data.get("master")
        if master is not None and not any(recording["id"] == master for recording in recordings):
            raise ValueError("Die bevorzugte Tonquelle muss eine vorhandene Aufnahme sein.")
        with self.lock:
            project = self.at_revision(project_id, data)
            previous_settings = project.get("sync_settings", [])
            if "sync_settings" in data:
                settings = sync_settings_from(data["sync_settings"], recordings)
            else:
                paths = {(recording["id"], path) for recording in recordings for path in recording["sources"]}
                settings = [setting for setting in previous_settings if (setting["recording"], setting["path"]) in paths]
            old_master_paths = next((entry["sources"] for entry in project["recordings"] if entry["id"] == project["master"]), [])
            new_master_paths = next((entry["sources"] for entry in recordings if entry["id"] == master), [])
            if (master != project["master"] or new_master_paths != old_master_paths
                    or (master is None and recordings != project["recordings"])):
                settings = [{**setting, "anchors": []} for setting in settings if setting["audio_stream"] is not None]
            if recordings != project["recordings"] or master != project["master"] or settings != previous_settings:
                project.pop("synchronization", None)
                project.pop("draft", None)
                project.pop("export_approval", None)
            project.update(recordings=recordings, master=master, sync_settings=settings)
            return self.save_revision(project)

    def at_revision(self, project_id, data):
        project = self.read(project_id)
        if type(data.get("revision")) is not int or data["revision"] != project["revision"]:
            raise ProjectConflict("Das Projekt wurde inzwischen geändert. Öffne es erneut.")
        return project

    def save_revision(self, project):
        project["revision"] += 1
        self.write(project)
        return project

    def save_synchronization(self, project_id, data, report):
        with self.lock:
            project = self.at_revision(project_id, data)
            if project.get("synchronization") != report:
                project.pop("draft", None)
                project.pop("export_approval", None)
            project["synchronization"] = report
            return self.save_revision(project)

    def save_draft(self, project_id, data, draft):
        with self.lock:
            project = self.at_revision(project_id, data)
            previous = project.get("draft")
            if previous is not None and previous["digest"] == draft["digest"]:
                return project
            project["draft"] = draft
            project.pop("export_approval", None)
            return self.save_revision(project)

    def write(self, project):
        target = self.directory / f"{project['id']}.json"
        temp = None
        try:
            with NamedTemporaryFile(mode="w", encoding="utf-8", suffix=".tmp",
                                    dir=self.directory, delete=False) as handle:
                temp = Path(handle.name)
                json.dump(project, handle, indent=2)
                handle.write("\n")
                handle.flush()
                os.fsync(handle.fileno())
            temp.replace(target)
        finally:
            if temp is not None:
                temp.unlink(missing_ok=True)
