from array import array
import hashlib
import json
from math import cos, pi, sin
from pathlib import Path
from random import Random
import subprocess
import sys
import shutil
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen
from uuid import uuid4
import wave


ROOT = Path(__file__).resolve().parents[1]
LOOPBACK_STUDIO = """
import ipaddress
import runpy
import sys

def allow_loopback(event, arguments):
    if event in {"socket.connect", "socket.sendto", "socket.getaddrinfo", "socket.gethostbyname"}:
        host = arguments[-1][0] if event in {"socket.connect", "socket.sendto"} else arguments[0]
        try:
            if ipaddress.ip_address(host).is_loopback:
                return
        except ValueError:
            pass
        raise PermissionError(f"Only loopback is allowed in the studio process: {host}")

sys.addaudithook(allow_loopback)
runpy.run_module("family_video_studio", run_name="__main__")
"""


class KonzertBrowserTest(unittest.TestCase):
    def setUp(self):
        self.directory = ROOT / f".test-media-{uuid4().hex}"
        self.directory.mkdir()
        self.addCleanup(shutil.rmtree, self.directory)
        self.start_studio()

    def start_studio(self, *, loopback_only=False, projects_dir=None):
        studio = ["-c", LOOPBACK_STUDIO] if loopback_only else ["-m", "family_video_studio"]
        self.process = subprocess.Popen(
            [sys.executable, "-B", *studio, "studio", "--port", "0",
             "--projects-dir", str(projects_dir or self.directory / "Projekte")],
            cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding="utf-8",
        )
        self.addCleanup(self.stop_studio, self.process)
        self.url = self.process.stdout.readline().strip()
        if not self.url.startswith("http://127.0.0.1:"):
            self.fail(self.process.communicate(timeout=5)[1])

    @staticmethod
    def stop_studio(process):
        if process.poll() is None:
            process.terminate()
        process.communicate(timeout=5)

    def http(self, path, *, method="GET", data=None, headers=None, status=200):
        body = None if data is None else json.dumps(data).encode()
        headers = {"Content-Type": "application/json", "Origin": self.url, **(headers or {})}
        request = Request(self.url + path, data=body, headers=headers, method=method)
        try:
            response = urlopen(request, timeout=15)
        except HTTPError as error:
            response = error
        with response:
            self.assertEqual(response.status, status)
            if response.headers.get_content_type() == "application/json":
                return json.load(response)
            return response.read().decode()

    def make_audio(self, name, seconds, seed):
        source = self.directory / name
        rng = Random(seed)
        with wave.open(str(source), "wb") as audio:
            audio.setparams((1, 2, 8000, 0, "NONE", "not compressed"))
            for _ in range(seconds * 25):
                level = rng.randrange(300, 24000)
                audio.writeframesraw(array("h", (rng.randrange(-level, level) for _ in range(320))).tobytes())
        return source

    def make_video(self, name, duration, audio=None, start=0, audio_filter="anull", second_audio=None):
        source = self.directory / name
        args = ["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=red:s=64x48:r=25"]
        if audio:
            args.extend(["-ss", str(start), "-i", str(audio)])
        if second_audio:
            args.extend(["-i", str(second_audio)])
        if audio:
            args.extend(["-map", "0:v", "-map", "1:a", "-filter:a:0", audio_filter])
        if second_audio:
            args.extend(["-map", "2:a"])
        subprocess.run([*args, "-t", str(duration), "-c:v", "mpeg4",
                        "-c:a", "pcm_s16le", str(source)], check=True, capture_output=True)
        return str(source)

    def concert(self, sources, master=0):
        project = self.http("/api/projects", method="POST", data={"name": "Konzert"}, status=201)
        route = f"/api/projects/{project['id']}"
        recordings = [{"id": uuid4().hex, "name": f"Kamera {index + 1}", "sources": paths}
                      for index, paths in enumerate(sources)]
        return route, self.http(route, method="PUT", data={
            **project, "recordings": recordings, "master": recordings[master]["id"] if master is not None else None,
        })

    def analyze(self, route, project):
        return self.http(f"{route}/synchronization", method="POST", data={"revision": project["revision"]})

    def test_synchronized_overhang_stays_in_the_draft_until_replacement_is_approved(self):
        concert = self.make_audio("Konzert.wav", 8, 41)
        main = self.make_video("Bühne.mov", 4, concert, start=1)
        alternate = self.make_video("Seite.mov", 8, concert)
        route, project = self.concert([[main], [alternate]])
        side = project["recordings"][1]["id"]
        project = self.http(route, method="PUT", data={**project, "sync_settings": [
            {"recording": side, "path": alternate, "anchors": [{"source_seconds": 1, "project_seconds": 0}]},
        ]})
        project = self.analyze(route, project)
        report = project["synchronization"]
        self.assertEqual(report["recordings"][side][0]["offset_seconds"], -1)
        self.assertEqual(report["duration_frames"], 200)
        gaps = report["master_audio"]["gaps"]
        self.assertEqual([(gap["start_frame"], gap["end_frame"]) for gap in gaps], [(-25, 0), (100, 175)])

        draft = self.draft_action(route, "draft", project)
        self.assertEqual(draft["draft"]["sections"], [{"start_frame": -25, "end_frame": 175, "kind": "protected"}])
        self.assertEqual(draft["draft"]["warnings"], [
            {"kind": "audio", "start_frame": -25, "end_frame": 0},
            {"kind": "audio", "start_frame": 100, "end_frame": 175},
        ])
        preview = self.draft_action(route, "draft-preview", draft)
        digest = preview["draft"]["digest"]
        self.draft_action(route, "export-approval", preview, status=400, digest=digest, mode="complete")
        incomplete = self.draft_action(route, "export-approval", preview, digest=digest, mode="incomplete")
        exported = self.draft_action(route, "export", incomplete, digest=digest)
        self.assertEqual(exported["final_export"]["gaps"][0]["export_start_frame"], 0)
        self.assertEqual(exported["final_export"]["gaps"][1]["export_end_frame"], 200)

        for gap in gaps:
            exported = self.draft_action(route, "audio-replacements", exported, gap=gap["id"],
                                         candidate=gap["candidates"][0]["id"])
        revised = self.draft_action(route, "draft", exported)
        self.assertEqual(revised["draft"]["warnings"], [])
        preview = self.draft_action(route, "draft-preview", revised)
        digest = preview["draft"]["digest"]
        approved = self.draft_action(route, "export-approval", preview, digest=digest, mode="complete")
        final = self.draft_action(route, "export", approved, digest=digest)["final_export"]
        self.assertEqual(final["gaps"], [])
        frames = subprocess.run(
            ["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=nb_frames",
             "-of", "csv=p=0", final["path"]], check=True, capture_output=True, text=True,
        )
        self.assertEqual(int(frames.stdout), 200)

    def draft_action(self, route, operation, project, status=200, **details):
        return self.http(f"{route}/{operation}", method="POST", status=status,
                         data={"revision": project["revision"], **details})

    def test_unreadable_alternates_allow_safe_fallback_and_changes_require_resynchronization(self):
        concert = self.make_audio("Konzert.wav", 4, 41)
        main = self.make_video("Bühne.mov", 4, concert)
        corrupt = self.directory / "Defekt.mov"
        corrupt.write_bytes(b"corrupt")
        missing = self.directory / "Fehlt.mov"
        route, project = self.concert([[main], [str(corrupt), str(missing)]])
        project = self.analyze(route, project)
        project = self.draft_action(route, "draft", project)
        draft = project["draft"]
        self.assertEqual([clip["recording"] for clip in draft["video"]], [project["master"]])
        self.assertEqual(draft["warnings"], [])

        with corrupt.open("ab") as source:
            source.write(b"changed")
        error = self.draft_action(route, "draft", project, status=400)
        self.assertIn(str(corrupt), error["error"])
        project = self.analyze(route, self.http(route))
        missing.write_bytes(b"appeared")
        error = self.draft_action(route, "draft", project, status=400)
        self.assertIn(str(missing), error["error"])

    def test_export_requires_approval_of_the_current_previewed_draft(self):
        audio = self.make_audio("Konzert.wav", 2, 103)
        route, project = self.concert([[self.make_video("Bühne.mov", 2, audio)]])
        project = self.draft_action(route, "draft", self.analyze(route, project))
        digest = project["draft"]["digest"]
        approval = {"digest": digest, "mode": "complete"}
        self.draft_action(route, "export-approval", project, status=400, **approval)
        project = self.draft_action(route, "draft-preview", project)
        self.draft_action(route, "export", project, status=400, **approval)
        self.draft_action(route, "export-approval", project, status=400, **{**approval, "digest": "0" * 64})
        approved = self.draft_action(route, "export-approval", project, **approval)
        self.assertEqual(approved["export_approval"], approval)
        self.stop_studio(self.process)
        self.start_studio()
        reopened = self.http(route)
        self.assertEqual(reopened["export_approval"], approval)
        exported = self.draft_action(route, "export", reopened, digest=digest)
        self.assertTrue(Path(exported["final_export"]["path"]).is_file())
        self.assertEqual(exported["final_export"]["digest"], digest)
        self.assertEqual(exported["draft"], reopened["draft"])

    def test_export_requires_explicit_incomplete_approval_for_timed_gaps(self):
        audio = self.make_audio("Abschnitt mit Ton.wav", 2, 19)
        route, project = self.concert([[str(audio), self.make_video("Bühne ohne Ton.mov", 1)]])
        project = self.draft_action(route, "draft", self.analyze(route, project))
        project = self.draft_action(route, "draft-preview", project)
        digest = project["draft"]["digest"]
        rejected = self.draft_action(route, "export-approval", project, status=400,
                                     digest=digest, mode="complete")
        self.assertIn("0,00–2,00 s", rejected["error"])
        self.draft_action(route, "export", project, status=400, digest=digest, mode="incomplete")
        approved = self.draft_action(route, "export-approval", project, digest=digest, mode="incomplete")
        exported = self.draft_action(route, "export", approved, digest=digest)
        final = exported["final_export"]
        self.assertEqual(final["mode"], "incomplete")
        self.assertEqual(final["gaps"], [
            {"kind": "video", "start_frame": 0, "end_frame": 50, "export_start_frame": 0, "export_end_frame": 50},
            {"kind": "audio", "start_frame": 50, "end_frame": 75, "export_start_frame": 50, "export_end_frame": 75},
        ])
        pixel = subprocess.run([
            "ffmpeg", "-v", "error", "-ss", "1", "-i", final["path"], "-vf", "scale=1:1",
            "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "-",
        ], check=True, capture_output=True).stdout
        self.assertEqual(len(pixel), 3)
        self.assertLess(max(pixel), 10)
        pcm = subprocess.run([
            "ffmpeg", "-v", "error", "-ss", "2.2", "-i", final["path"], "-t", "0.5",
            "-vn", "-f", "s16le", "-",
        ], check=True, capture_output=True).stdout
        self.assertTrue(pcm)
        self.assertLess(max(map(abs, array("h", pcm))), 10)
        self.stop_studio(self.process)
        self.start_studio()
        self.assertEqual(self.http(route)["final_export"], final)

    def test_export_blocks_unknown_master_tail_even_in_incomplete_mode(self):
        audio = self.make_audio("Bühne.wav", 2, 38)
        route, project = self.concert([[self.make_video("Bühne.mov", 2, audio), str(self.directory / "fehlt.mov")]])
        synchronized = self.analyze(route, project)
        self.assertFalse(synchronized["synchronization"]["master_timeline_complete"])
        for action in ("export-approval", "export"):
            error = self.draft_action(route, action, synchronized, status=400, digest="0" * 64, mode="incomplete")
            self.assertIn("Ab 2,00 s", error["error"])
            self.assertIn("unbekannt", error["error"])

    def make_marked_video(self, name, frames, marks):
        audio = self.directory / f"{name}.wav"
        with wave.open(str(audio), "wb") as track:
            track.setparams((1, 2, 8000, 0, "NONE", "not compressed"))
            for index, (first, _, tone) in enumerate(marks):
                last = marks[index + 1][0] if index + 1 < len(marks) else frames
                track.writeframesraw(array("h", (round(12000 * sin(2 * pi * tone * n / 8000))
                                                  for n in range(first * 320, last * 320))).tobytes())
        filters = ",".join(f"drawbox=color={color}:t=fill:enable='gte(n,{start})'"
                           for start, color, _ in marks[1:])
        output = self.directory / f"{name}.mov"
        subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i",
                        f"color={marks[0][1]}:s=64x48:r=25", "-i", str(audio),
                        "-vf", filters, "-t", str(frames / 25), "-c:v", "mpeg4",
                        "-c:a", "pcm_s16le", str(output)], check=True, capture_output=True)
        return str(output)

    def test_complete_final_export_keeps_both_musical_contributions_in_sync_after_a_trim(self):
        self.stop_studio(self.process)
        self.start_studio(loopback_only=True)
        first = self.make_marked_video("Bühne 01", 75, [
            (0, "red", 400), (15, "green", 500), (35, "blue", 600), (50, "white", 300),
        ])
        second = self.make_marked_video("Bühne 02", 75, [
            (0, "blue", 700), (15, "magenta", 800), (35, "cyan", 900), (55, "red", 1000),
        ])
        side = self.make_marked_video("Seite", 150, [
            (0, "magenta", 250), (15, "red", 250), (35, "yellow", 250),
            (100, "blue", 250), (110, "green", 250), (130, "magenta", 250),
        ])
        hashes = {path: hashlib.sha256(Path(path).read_bytes()).digest() for path in (first, second, side)}
        route, project = self.concert([[first, second], [side]])
        stage, alternate = (entry["id"] for entry in project["recordings"])
        project = self.http(route, method="PUT", data={**project, "sync_settings": [{
            "recording": alternate, "path": side, "anchors": [{"source_seconds": 0, "project_seconds": 0}],
        }]})
        project = self.draft_action(route, "draft", self.analyze(route, project),
                                    prompt="Beginne mit Kamera 1 und wechsle alle 1 Sekunden.")
        def edit(action, project, start, end, **settings):
            return self.draft_action(route, "draft-edits", project, action=action,
                                     start_frame=start, end_frame=end, **settings)

        project = edit("replace", project, 75, 100, recording=stage, source_index=1)
        project = edit("label", project, 50, 75, kind="applause")
        project = edit("trim", project, 50, 75)
        project = self.draft_action(route, "draft-preview", project)
        digest = project["draft"]["digest"]
        approved = self.draft_action(route, "export-approval", project, digest=digest, mode="complete")
        exported = self.draft_action(route, "export", approved, digest=digest)
        output = exported["final_export"]["path"]
        streams = json.loads(subprocess.run([
            "ffprobe", "-v", "error", "-show_streams", "-of", "json", output,
        ], check=True, capture_output=True).stdout)["streams"]
        video, audio = streams
        self.assertEqual((video["codec_name"], video["width"], video["height"], video["nb_frames"]),
                         ("h264", 1920, 1080, "125"))
        self.assertEqual(audio["codec_name"], "aac")
        pixels = subprocess.run([
            "ffmpeg", "-v", "error", "-i", output, "-vf", "scale=1:1", "-pix_fmt", "rgb24", "-f", "rawvideo", "-",
        ], check=True, capture_output=True).stdout
        pcm = array("h", subprocess.run([
            "ffmpeg", "-v", "error", "-i", output, "-vn", "-ac", "1", "-ar", "8000", "-f", "s16le", "-",
        ], check=True, capture_output=True).stdout)
        self.assertEqual(len(pixels), 125 * 3)
        self.assertAlmostEqual(len(pcm), 125 * 320, delta=320)

        # Red, green, red, yellow, blue, magenta, cyan, green, magenta.
        markers = [(0, "100", 400), (15, "010", 500), (25, "100", 500), (35, "110", 600),
                   (50, "001", 700), (65, "101", 800), (85, "011", 900), (100, "010", 900),
                   (105, "101", 1000)]
        frequencies = {tone for _, _, tone in markers} | {250, 300}
        basis = {tone: ([cos(2 * pi * tone * n / 8000) for n in range(160)],
                        [sin(2 * pi * tone * n / 8000) for n in range(160)]) for tone in frequencies}
        for index, (first_frame, color, tone) in enumerate(markers):
            last_frame = markers[index + 1][0] if index + 1 < len(markers) else 125
            for frame in range(first_frame, last_frame):
                with self.subTest(frame=frame):
                    self.assertEqual("".join(str(int(channel > 70)) for channel in pixels[frame * 3:frame * 3 + 3]), color)
                    samples = pcm[frame * 320 + 80:frame * 320 + 240]
                    powers = {candidate: sum(sum(sample * weight for sample, weight in zip(samples, phase)) ** 2
                                             for phase in phases) for candidate, phases in basis.items()}
                    self.assertEqual(max(powers, key=powers.get), tone)
                    self.assertGreater(max(map(abs, samples)), 6000)

        self.stop_studio(self.process)
        self.start_studio(loopback_only=True)
        reopened = self.http(route)
        self.assertEqual(reopened["draft"], exported["draft"])
        self.assertEqual(reopened["final_export"], exported["final_export"])
        self.assertEqual(hashes, {path: hashlib.sha256(Path(path).read_bytes()).digest() for path in hashes})
        modified = edit("label", reopened, 0, 10, kind="music")
        self.assertNotIn("export_approval", modified)
        self.draft_action(route, "export", reopened, status=409, digest=digest)
        restored = edit("label", modified, 0, 10, kind="protected")
        self.assertEqual(restored["draft"]["digest"], digest)
        restored = self.draft_action(route, "draft-preview", restored)
        self.draft_action(route, "export", restored, status=400, digest=digest)
        approved = self.draft_action(route, "export-approval", restored, digest=digest, mode="complete")
        repeated = self.draft_action(route, "export", approved, digest=digest)
        another = self.draft_action(route, "export", repeated, digest=digest)
        self.assertEqual(another["export_approval"], repeated["export_approval"])
        self.assertNotEqual(another["final_export"]["path"], repeated["final_export"]["path"])
        self.assertTrue(Path(output).is_file())
        self.assertTrue(Path(repeated["final_export"]["path"]).is_file())
        with Path(second).open("ab") as source:
            source.write(b"changed")
        rejected = self.draft_action(route, "export", another, status=400, digest=digest)
        self.assertIn("Quelldatei geändert", rejected["error"])

    def test_draft_keeps_the_concert_and_uses_only_available_preferred_video(self):
        concert = self.make_audio("konzert.wav", 9, 41)
        route, project = self.concert([
            [self.make_video("Bühne.mov", 9, concert)],
            [self.make_video("Seite.mov", 5, concert, start=2)],
        ])
        reference, side = (entry["id"] for entry in project["recordings"])
        synchronized = self.analyze(route, project)
        revision = {"revision": synchronized["revision"]}
        self.http(f"{route}/draft", method="POST", status=400,
                  data={**revision, "prompt": "Kürze die Musik."})

        saved = self.http(f"{route}/draft", method="POST", data={
            **revision, "prompt": "Bevorzuge Kamera 2 und wechsle alle 2 Sekunden.",
        })
        draft = saved["draft"]
        self.assertEqual(draft["sections"], [{"start_frame": 0, "end_frame": 225, "kind": "protected"}])
        self.assertEqual([(clip["start_frame"], clip["end_frame"], clip["recording"]) for clip in draft["video"]],
                         [(0, 50, reference), (50, 100, side), (100, 150, reference),
                          (150, 175, side), (175, 225, reference)])
        self.assertEqual([(clip["start_frame"], clip["end_frame"], clip["recording"]) for clip in draft["audio"]],
                         [(0, 225, reference)])
        self.assertEqual(draft["warnings"], [])
        unsupported = self.draft_action(
            route, "draft", saved, status=400,
            prompt="Beim Vorlesen soll das Gesicht klar sichtbar sein.",
        )
        self.assertIn("keine Bildinhalte", unsupported["error"])
        self.assertEqual(self.http(route), saved)
        self.stop_studio(self.process)
        self.start_studio()
        self.assertEqual(self.http(route)["draft"], draft)

    def test_draft_edits_require_covering_video_and_explicit_non_music_labels(self):
        concert = self.make_audio("konzert.wav", 9, 41)
        route, project = self.concert([
            [self.make_video("Bühne.mov", 9, concert)],
            [self.make_video("Seite.mov", 5, concert, start=2)],
            [self.make_video("Ohne Ton.mov", 9)],
        ])
        reference, side, uncertain = (entry["id"] for entry in project["recordings"])
        saved = self.analyze(route, project)
        saved = self.http(f"{route}/draft", method="POST",
                          data={"revision": saved["revision"], "prompt": "Wechsle alle 2 Sekunden."})

        def edit(project, action, first, last, status=200, **settings):
            return self.http(f"{route}/draft-edits", method="POST", status=status, data={
                "revision": project["revision"], "action": action, "start_frame": first, "end_frame": last, **settings,
            })

        edit(saved, "replace", 50, 100, status=400, recording=uncertain, source_index=0)
        edit(saved, "replace", 0, 50, status=400, recording=side, source_index=0)
        edit(saved, "trim", 55, 75, status=400)
        changed = edit(saved, "replace", 50, 100, recording=reference, source_index=0)
        self.assertNotEqual(changed["draft"]["digest"], saved["draft"]["digest"])
        self.assertEqual(changed["draft"]["audio"], saved["draft"]["audio"])
        labeled = edit(changed, "label", 50, 100, kind="announcement")
        edit(labeled, "trim", 45, 70, status=400)
        trimmed = edit(labeled, "trim", 55, 75)
        self.assertEqual(trimmed["draft"]["cuts"], [{"start_frame": 55, "end_frame": 75}])
        self.assertEqual([(clip["start_frame"], clip["end_frame"], clip["recording"])
                          for clip in trimmed["draft"]["audio"]], [(0, 55, reference), (75, 225, reference)])
        edit(trimmed, "label", 50, 100, kind="music", status=400)
        restored = edit(trimmed, "restore", 55, 75)
        self.assertEqual(restored["draft"]["cuts"], [])
        changed_project = self.http(route, method="PUT", data={**restored, "master": side})
        self.assertNotIn("draft", changed_project)

    def test_direction_limits_named_cameras_preserves_fallback_and_understands_minutes(self):
        concert = self.make_audio("Konzert.wav", 6, 43)
        main = self.make_video("Saal.mov", 6, concert)
        stage_video = self.make_video("Bühne.mov", 4, concert)
        side_video = self.make_video("Seite.mov", 4, concert)
        route, project = self.concert([[main], [stage_video], [side_video]])
        for recording, name in zip(project["recordings"], ("Saal", "Bühne", "Seite"), strict=True):
            recording["name"] = name
        backup, stage, side = (recording["id"] for recording in project["recordings"])
        project = self.http(route, method="PUT", data={**project, "sync_settings": [
            {"recording": recording, "path": path, "anchors": [{"source_seconds": 0, "project_seconds": 0}]}
            for recording, path in ((stage, stage_video), (side, side_video))
        ]})
        project = self.analyze(route, project)

        result = self.draft_action(route, "draft", project, prompt="Wechsle nur zwischen Bühne und Seite, alle 1 Sekunden.")
        self.assertEqual([(clip["end_frame"], clip["recording"]) for clip in result["draft"]["video"]],
                         [(25, stage), (50, side), (75, stage), (100, side), (150, backup)])
        self.assertEqual(result["draft"]["warnings"], [])
        minute = self.draft_action(route, "draft", result, prompt="Wechsle einmal pro Minute.")
        self.assertEqual(minute["draft"]["direction"]["shot_frames"], 1500)
        half_minute = self.draft_action(route, "draft", minute, prompt="Wechsle alle 0,5 Minuten.")
        self.assertEqual(half_minute["draft"]["direction"]["shot_frames"], 750)
        self.draft_action(route, "draft", half_minute, status=400,
                          prompt="Wechsle nur zwischen Bühne und Seite und überspringe die Musik.")

        for setting in half_minute["sync_settings"]:
            setting["anchors"][0]["project_seconds"] = 1
        delayed = self.http(route, method="PUT", data=half_minute)
        delayed = self.draft_action(route, "draft", self.analyze(route, delayed),
                                    prompt="Wechsle nur zwischen Bühne und Seite, alle 2 Sekunden.")
        self.assertEqual([(clip["end_frame"], clip["recording"]) for clip in delayed["draft"]["video"]],
                         [(25, backup), (75, stage), (125, side), (150, backup)])

    def test_gap_excerpt_renders_only_context_and_does_not_change_the_draft(self):
        concert = self.make_audio("Konzert.wav", 8, 41)
        first = self.make_video("Bühne mit Ton.mov", 8, concert)
        last = self.make_video("Bühne ohne Ton.mov", 2)
        route, project = self.concert([[first, last]])
        project = self.draft_action(route, "draft", self.analyze(route, project))
        warning = next(warning for warning in project["draft"]["warnings"] if warning["kind"] == "audio")
        endpoint = f"{route}/draft-excerpt"
        request = Request(self.url + endpoint, method="POST",
                          data=json.dumps({"revision": project["revision"], **warning}).encode(),
                          headers={"Content-Type": "application/json", "Origin": self.url})
        clip = self.directory / "Ausschnitt.mp4"
        with urlopen(request, timeout=15) as result:
            self.assertEqual(result.headers.get_content_type(), "video/mp4")
            clip.write_bytes(result.read())
        probe = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                                "stream=nb_frames", "-of", "csv=p=0", str(clip)],
                               check=True, capture_output=True)
        self.assertEqual(int(probe.stdout), 175)
        self.assertEqual(self.http(route), project)
        self.http(endpoint, method="POST", data={"revision": project["revision"], **warning, "start_frame": 0},
                  status=400)

    def test_preview_serves_current_mp4_and_marks_black_and_silent_spans(self):
        concert = self.make_audio("konzert.wav", 5, 23)
        audio_only = str(concert)
        video_only = self.make_video("Bühne ohne Ton.mov", 2)
        route, project = self.concert([[audio_only, video_only]])
        source_bytes = Path(video_only).read_bytes()
        saved = self.analyze(route, project)
        saved = self.http(f"{route}/draft", method="POST", data={"revision": saved["revision"]})
        draft = saved["draft"]
        self.assertEqual(draft["warnings"], [
            {"kind": "video", "start_frame": 0, "end_frame": 125},
            {"kind": "audio", "start_frame": 125, "end_frame": 175},
        ])
        preview_route = f"{route}/draft-preview/{draft['digest']}"
        self.http(preview_route, status=404)
        rendered = self.http(f"{route}/draft-preview", method="POST", data={"revision": saved["revision"]})
        self.assertEqual(rendered["draft"]["digest"], draft["digest"])
        self.assertEqual(rendered["draft"]["preview"], draft["digest"])
        self.stop_studio(self.process)
        self.start_studio()
        with urlopen(Request(self.url + preview_route, headers={"Range": "bytes=0-31"}), timeout=15) as result:
            self.assertEqual(result.status, 206)
            self.assertEqual(result.headers.get_content_type(), "video/mp4")
            self.assertTrue(result.headers["Content-Range"].startswith("bytes 0-31/"))
            self.assertIn(b"ftyp", result.read())
        preview = self.directory / "Vorschau.mp4"
        with urlopen(self.url + preview_route, timeout=15) as result:
            preview.write_bytes(result.read())
        with_media = subprocess.run(["ffprobe", "-v", "error", "-show_streams", "-of", "json", str(preview)],
                                    check=True, capture_output=True)
        video, audio = json.loads(with_media.stdout)["streams"]
        self.assertEqual((video["codec_name"], video["nb_frames"], audio["codec_name"]), ("h264", "175", "aac"))
        self.assertAlmostEqual(float(audio["duration"]), 7, delta=0.04)
        for second, expected_black in [(1, True), (6, False)]:
            pixel = subprocess.run([
                "ffmpeg", "-v", "error", "-ss", str(second), "-i", str(preview), "-vf", "scale=1:1",
                "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "-",
            ], check=True, capture_output=True).stdout
            self.assertEqual(max(pixel) < 10, expected_black)
        silence = subprocess.run([
            "ffmpeg", "-v", "error", "-ss", "6", "-i", str(preview), "-t", "0.5",
            "-vn", "-f", "s16le", "-",
        ], check=True, capture_output=True).stdout
        self.assertTrue(silence)
        self.assertLess(max(map(abs, array("h", silence))), 10)
        self.assertEqual(Path(video_only).read_bytes(), source_bytes)
        revised = self.http(f"{route}/draft-edits", method="POST", data={
            "revision": rendered["revision"], "action": "label", "kind": "music", "start_frame": 0, "end_frame": 50,
        })
        self.assertNotEqual(revised["draft"]["digest"], draft["digest"])
        self.http(preview_route, status=404)
        self.http(f"{route}/draft-preview", method="POST", data={"revision": rendered["revision"]}, status=409)
        Path(video_only).write_bytes(source_bytes + b"changed")
        self.http(f"{route}/draft-preview", method="POST", data={"revision": revised["revision"]}, status=400)

    def test_preview_revision_preserves_a_file_registered_by_another_project(self):
        concert = self.make_audio("Konzert.wav", 2, 45)
        main = self.make_video("Bühne.mov", 2, concert)
        route, original = self.concert([[main]])
        original = self.draft_action(route, "draft", self.analyze(route, original))
        original = self.draft_action(route, "draft-preview", original)
        old_digest = original["draft"]["digest"]
        old_url = f"{route}/draft-preview/{old_digest}"
        old_preview = self.directory / "Projekte" / ".previews" / original["id"] / f"{old_digest}.mp4"
        other_route, other = self.concert([[str(old_preview)]])
        other = self.analyze(other_route, other)

        updated = self.draft_action(route, "draft-edits", original, action="label", kind="music",
                                    start_frame=0, end_frame=50)
        updated = self.draft_action(route, "draft-preview", updated)
        self.http(old_url, status=404)
        self.assertEqual(self.draft_action(other_route, "draft", other)["draft"]["warnings"], [])

        restored = self.draft_action(route, "draft-edits", updated, action="label", kind="protected",
                                     start_frame=0, end_frame=50)
        self.assertEqual(restored["draft"]["digest"], old_digest)
        self.draft_action(route, "draft-preview", restored)
        self.assertEqual(self.draft_action(other_route, "draft", self.http(other_route))["draft"]["warnings"], [])

    def test_preview_maps_manual_drift_to_video_and_confirmed_replacement_tone(self):
        concert = self.make_audio("konzert.wav", 8, 41)
        master = self.make_video("Bühne.mov", 8, concert, audio_filter="atrim=duration=2")
        alternate = str(self.directory / "Seite.mov")
        subprocess.run([
            "ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=red:s=64x48:r=25:d=6",
            "-f", "lavfi", "-i", "aevalsrc=0.6*sin(2*PI*440*t)*gte(t\\,2):s=48000:d=6",
            "-vf", "drawbox=color=blue:t=fill:enable='gte(t,2)'", "-c:v", "mpeg4", "-c:a", "pcm_s16le", alternate,
        ], check=True, capture_output=True)
        route, project = self.concert([[master], [alternate]])
        side = project["recordings"][1]["id"]
        project = self.http(route, method="PUT", data={**project, "sync_settings": [{
            "recording": side, "path": alternate, "anchors": [
                {"source_seconds": 0, "project_seconds": 2}, {"source_seconds": 5, "project_seconds": 7.5},
            ],
        }]})
        synchronized = self.analyze(route, project)
        gap, = synchronized["synchronization"]["master_audio"]["gaps"]
        candidate, = gap["candidates"]
        approved = self.http(f"{route}/audio-replacements", method="POST", data={
            "revision": synchronized["revision"], "gap": gap["id"], "candidate": candidate["id"],
        })
        saved = self.http(f"{route}/draft", method="POST", data={
            "revision": approved["revision"], "prompt": "Beginne mit Kamera 2 und wechsle alle 3 Sekunden.",
        })
        self.assertEqual(saved["draft"]["warnings"], [])
        self.http(f"{route}/draft-preview", method="POST", data={"revision": saved["revision"]})
        preview = self.directory / "Vorschau.mp4"
        with urlopen(f"{self.url}{route}/draft-preview/{saved['draft']['digest']}", timeout=15) as result:
            preview.write_bytes(result.read())
        for second, blue in [(4.08, False), (4.32, True)]:
            pixel = subprocess.run([
                "ffmpeg", "-v", "error", "-ss", str(second), "-i", str(preview), "-vf", "scale=1:1",
                "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", "-",
            ], check=True, capture_output=True).stdout
            red, _, actual_blue = pixel
            self.assertEqual(actual_blue > red, blue)
            pcm = subprocess.run([
                "ffmpeg", "-v", "error", "-ss", str(second), "-i", str(preview), "-t", "0.06",
                "-vn", "-f", "s16le", "-",
            ], check=True, capture_output=True).stdout
            self.assertEqual(max(map(abs, array("h", pcm))) > 1000, blue)

    def test_synchronization_saves_matching_frame_coverage_and_flags_unrelated_audio(self):
        concert = self.make_audio("konzert.wav", 9, 41)
        unrelated = self.make_audio("andere.wav", 5, 9)
        original = self.make_video("Bühne.mov", 9, concert)
        route, project = self.concert([
            [original], [self.make_video("Seite.mov", 5, concert, start=2)],
            [self.make_video("Andere.mov", 5, unrelated)],
        ])
        before = Path(original).read_bytes(), Path(original).stat().st_mtime_ns
        reference, side, other = (entry["id"] for entry in project["recordings"])

        synchronized = self.analyze(route, project)
        report = synchronized["synchronization"]
        aligned = report["recordings"][side][0]
        self.assertEqual(report["master"], reference)
        self.assertEqual(report["suggested_master"], reference)
        self.assertEqual(aligned["status"], "aligned")
        self.assertAlmostEqual(aligned["offset_seconds"], 2, delta=0.02)
        self.assertAlmostEqual(aligned["rate"], 1, delta=0.001)
        self.assertEqual(aligned["video"], {"stream_index": 0, "start_frame": 50, "end_frame": 175})
        uncertain = report["recordings"][other][0]
        self.assertEqual(uncertain["status"], "uncertain")
        self.assertIsNone(uncertain["video"])
        self.assertTrue(uncertain["reason"])
        self.assertEqual(self.http(route), synchronized)
        self.assertEqual((Path(original).read_bytes(), Path(original).stat().st_mtime_ns), before)

    def test_synchronization_maps_a_slow_camera_clock_at_separated_anchors(self):
        concert = self.make_audio("konzert.wav", 26, 83)
        route, project = self.concert([
            [self.make_video("Bühne.mov", 26, concert)],
            [self.make_video("Seite.mov", 22, concert, start=2, audio_filter="asetrate=7920,aresample=8000")],
        ])
        side = project["recordings"][1]["id"]

        synchronized = self.analyze(route, project)
        aligned = synchronized["synchronization"]["recordings"][side][0]
        self.assertEqual(aligned["status"], "aligned", aligned)
        self.assertGreaterEqual(len(aligned["anchors"]), 3)
        self.assertAlmostEqual(aligned["offset_seconds"], 2, delta=0.035)
        self.assertAlmostEqual(aligned["rate"], 0.99, delta=0.002)
        self.assertAlmostEqual(aligned["offset_seconds"] + aligned["rate"] * 20, 21.8, delta=0.04)

    def test_manual_anchors_override_an_uncertain_source_and_persist(self):
        concert = self.make_audio("konzert.wav", 9, 41)
        side_video = self.make_video("Seite.mov", 6)
        route, project = self.concert([[self.make_video("Bühne.mov", 9, concert)], [side_video]])
        side = project["recordings"][1]["id"]
        analyzed = self.analyze(route, project)
        self.assertEqual(analyzed["synchronization"]["recordings"][side][0]["status"], "uncertain")
        first = {"source_seconds": 1.0, "project_seconds": 2.0}
        second = {"source_seconds": 5.0, "project_seconds": 6.04}

        one = self.http(route, method="PUT", data={**analyzed, "sync_settings": [
            {"recording": side, "path": side_video, "anchors": [first]},
        ]})
        self.assertNotIn("synchronization", one)
        corrected = self.analyze(route, one)
        source = corrected["synchronization"]["recordings"][side][0]
        self.assertEqual((source["status"], source["offset_seconds"], source["rate"]), ("manual", 1.0, 1.0))

        self.http(route, method="PUT", status=400, data={**corrected, "sync_settings": [
            {"recording": side, "path": side_video, "anchors": [first, {**second, "source_seconds": 1}]},
        ]})
        two = self.http(route, method="PUT", data={**corrected, "sync_settings": [
            {"recording": side, "path": side_video, "anchors": [second, first]},
        ]})
        self.stop_studio(self.process)
        self.start_studio()
        self.assertEqual(self.http(route)["sync_settings"][0]["anchors"], [first, second])
        corrected = self.analyze(route, two)
        source = corrected["synchronization"]["recordings"][side][0]
        self.assertEqual(source["status"], "manual")
        self.assertAlmostEqual(source["offset_seconds"], 0.99)
        self.assertAlmostEqual(source["rate"], 1.01)

    def test_selected_master_track_gap_requires_confirmation_and_invalidates_on_reorder(self):
        concert = self.make_audio("konzert.wav", 16, 51)
        unrelated = self.make_audio("andere.wav", 5, 10)
        first = self.make_video("Bühne 1.mov", 5, unrelated, second_audio=concert)
        partial = self.make_video("Bühne 2.mov", 5, concert, start=5, audio_filter="atrim=duration=2")
        last = self.make_video("Bühne 3.mov", 6, concert, start=10)
        side_video = self.make_video("Seite.mov", 16, concert)
        route, project = self.concert([[first, partial, last], [side_video]])
        reference, side = (entry["id"] for entry in project["recordings"])
        project = self.http(route, method="PUT", data={**project, "sync_settings": [
            {"recording": reference, "path": first, "audio_stream": 2},
        ]})

        synchronized = self.analyze(route, project)
        report = synchronized["synchronization"]
        self.assertEqual(report["suggested_master"], side)
        self.assertEqual(report["master"], reference)
        self.assertEqual(report["duration_frames"], 400)
        self.assertEqual(report["recordings"][reference][0]["audio"]["stream_index"], 2)
        master_audio = report["master_audio"]
        self.assertEqual([(clip["start_frame"], clip["end_frame"]) for clip in master_audio["segments"]],
                         [(0, 125), (125, 175), (250, 400)])
        gap, = master_audio["gaps"]
        self.assertEqual((gap["start_frame"], gap["end_frame"]), (175, 250))
        self.assertIsNone(gap["approved_candidate"])
        candidate, = gap["candidates"]
        self.assertEqual((candidate["recording"], candidate["stream_index"]), (side, 1))

        confirm = f"{route}/audio-replacements"
        request = {"revision": synchronized["revision"], "gap": gap["id"], "candidate": candidate["id"]}
        self.http(confirm, method="POST", data={**request, "candidate": uuid4().hex}, status=400)
        approved = self.http(confirm, method="POST", data=request)
        audio = approved["synchronization"]["master_audio"]
        self.assertEqual(audio["gaps"][0]["approved_candidate"], candidate["id"])
        self.assertEqual([(clip["start_frame"], clip["end_frame"]) for clip in audio["segments"]],
                         [(0, 125), (125, 175), (175, 250), (250, 400)])
        self.assertEqual(self.http(route), approved)

        approved["recordings"][0]["sources"] = [last, partial, first]
        reordered = self.http(route, method="PUT", data=approved)
        self.assertNotIn("synchronization", reordered)
        self.http(confirm, method="POST", data={**request, "revision": reordered["revision"]}, status=400)

    def test_video_only_master_interval_stays_open_until_an_alternative_has_evidence(self):
        concert = self.make_audio("konzert.wav", 14, 63)
        middle = self.make_video("Bühne 2.mov", 4)
        alternate = self.make_video("Seite.mov", 4, concert, start=5)
        route, project = self.concert([
            [self.make_video("Bühne 1.mov", 5, concert), middle,
             self.make_video("Bühne 3.mov", 5, concert, start=9)],
            [alternate],
        ])
        reference, side = (entry["id"] for entry in project["recordings"])

        synchronized = self.analyze(route, project)
        report = synchronized["synchronization"]
        missing_audio = report["recordings"][reference][1]
        self.assertEqual(missing_audio["status"], "reference")
        self.assertIsNone(missing_audio["audio"])
        self.assertEqual(missing_audio["video"], {"stream_index": 0, "start_frame": 125, "end_frame": 225})
        gap, = report["master_audio"]["gaps"]
        self.assertEqual((gap["start_frame"], gap["end_frame"], gap["candidates"]), (125, 225, []))

        manual = self.http(route, method="PUT", data={**synchronized, "sync_settings": [
            {"recording": side, "path": alternate, "anchors": [{"source_seconds": 0, "project_seconds": 5}]},
        ]})
        replacement = self.analyze(route, manual)["synchronization"]["master_audio"]["gaps"][0]
        candidate, = replacement["candidates"]
        self.assertEqual((candidate["start_frame"], candidate["end_frame"]), (125, 225))
        self.assertIsNone(replacement["approved_candidate"])

    def test_empty_analysis_and_unavailable_master_stream_are_reported(self):
        route, project = self.concert([], master=None)
        report = self.analyze(route, project)["synchronization"]
        self.assertIsNone(report["master"])
        self.assertEqual(report["duration_frames"], 0)
        self.assertFalse(report["master_timeline_complete"])

        concert = self.make_audio("konzert.wav", 4, 44)
        original = self.make_video("Bühne.mov", 4, concert)
        route, project = self.concert([[original]])
        reference = project["master"]
        selection = self.http(route, method="PUT", data={**project, "sync_settings": [
            {"recording": reference, "path": original, "audio_stream": 4},
        ]})
        report = self.analyze(route, selection)["synchronization"]
        self.assertIsNone(report["suggested_master"])
        self.assertIn("Tonspur 4", report["recordings"][reference][0]["audio_error"])
        gap, = report["master_audio"]["gaps"]
        self.assertEqual((gap["start_frame"], gap["end_frame"], gap["candidates"]), (0, 100, []))

    def test_create_and_reopen_a_named_konzertprofil_project_after_restart(self):
        self.assertIn("Konzertprofil", self.http("/"))
        project = self.http("/api/projects", method="POST", data={"name": "Konzert in Köln"}, status=201)
        self.stop_studio(self.process)
        self.start_studio()

        self.assertEqual(self.http("/api/projects"), [{"id": project["id"], "name": "Konzert in Köln"}])
        reopened = self.http(f"/api/projects/{project['id']}")
        self.assertEqual(reopened["name"], "Konzert in Köln")
        self.assertEqual(reopened["profile"], "konzert")
        self.assertEqual(reopened["recordings"], [])

    def test_project_directory_allows_one_studio_and_reopens_after_exit(self):
        project = self.http("/api/projects", method="POST", data={"name": "Konzert"}, status=201)
        duplicate = subprocess.run(
            [sys.executable, "-B", "-m", "family_video_studio", "studio", "--port", "0",
             "--projects-dir", str(self.directory / "Projekte")],
            cwd=ROOT, timeout=3, capture_output=True, text=True, encoding="utf-8",
        )
        self.assertEqual(duplicate.returncode, 2)
        self.assertIn("bereits von einem Studio verwendet", duplicate.stderr)

        original = self.process
        self.start_studio(projects_dir=self.directory / "Andere Projekte")
        self.assertEqual(self.http("/api/projects"), [])
        self.stop_studio(self.process)
        self.stop_studio(original)
        self.start_studio()
        self.assertEqual(self.http(f"/api/projects/{project['id']}"), project)


    def test_saves_three_perspectives_corrected_order_and_master_choice(self):
        project = self.http("/api/projects", method="POST", data={"name": "Abendkonzert"}, status=201)
        project_path = f"/api/projects/{project['id']}"
        first = str(self.directory / "Bühne 2.mov")
        next_part = str(self.directory / "Bühne 10.mov")
        side = r"\\Birka\Medien\Konzert 2025\Seite 01.mpg"
        recordings = [
            {"id": uuid4().hex, "name": "Bühne", "sources": [next_part, first]},
            {"id": uuid4().hex, "name": "Seite", "sources": [side if sys.platform == "win32" else first]},
            {"id": uuid4().hex, "name": "Publikum", "sources": [str(self.directory / "Handy.mp4")]},
        ]
        self.http(project_path, method="PUT", data={
            **project, "recordings": recordings, "master": recordings[1]["id"],
        })
        self.stop_studio(self.process)
        self.start_studio()

        saved = self.http(project_path)
        self.assertEqual(saved["recordings"], recordings)
        self.assertEqual(saved["master"], recordings[1]["id"])

    def test_browse_source_files_returns_selectable_paths_for_a_recording(self):
        folder = self.directory / "Konzert 2025"
        folder.mkdir()
        nested = folder / "Weitere Aufnahmen"
        nested.mkdir()
        sources = [folder / "Bühne 2.MOV", folder / "Bühne 10.MP4"]
        for source in sources:
            source.touch()
        data = {"directory": str(folder)}
        listing = self.http("/api/source-files", method="POST", data=data)
        self.assertEqual(listing["parent"], str(self.directory))
        self.assertEqual(listing["folders"], [{"name": nested.name, "path": str(nested)}])
        selected = sorted(entry["path"] for entry in listing["files"])
        self.assertEqual(selected, sorted(map(str, sources)))
        _, project = self.concert([selected])
        self.assertEqual(project["recordings"][0]["sources"], selected)
        self.http("/api/source-files", method="POST", data={"directory": "relative"}, status=400)
        self.http("/api/source-files", method="POST", data=data,
                  headers={"Origin": "http://example.test"}, status=403)

    def test_inventory_reports_a_missing_file_next_to_a_readable_original(self):
        source = self.directory / "Bühne 2.mov"
        subprocess.run([
            "ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=red:s=64x48:r=25",
            "-t", "1", "-c:v", "mpeg4", str(source),
        ], check=True, capture_output=True)
        original = source.read_bytes()
        original_mtime = source.stat().st_mtime_ns
        missing = str(self.directory / "Bühne fehlt.mov")
        recording = {"id": uuid4().hex, "name": "Bühne", "sources": [str(source), missing]}

        report = self.http("/api/inventory", method="POST", data={"recordings": [recording]})

        valid, unreadable = report[recording["id"]]
        self.assertEqual(valid["path"], str(source))
        self.assertAlmostEqual(valid["duration"], 1, delta=0.04)
        self.assertEqual(unreadable["path"], missing)
        self.assertIn("Datei wurde nicht gefunden", unreadable["error"])
        self.assertEqual(source.read_bytes(), original)
        self.assertEqual(source.stat().st_mtime_ns, original_mtime)

    def test_project_changes_require_the_local_origin(self):
        data = {"name": "Abendkonzert"}
        self.http("/api/projects", method="POST", data=data,
                  headers={"Origin": "https://example.test"}, status=403)
        self.http("/api/projects", method="POST", data=data,
                  headers={"Host": "example.test"}, status=403)
        request = Request(self.url + "/api/projects", data=json.dumps(data).encode(),
                          headers={"Content-Type": "application/json"})
        with self.assertRaises(HTTPError) as response:
            urlopen(request, timeout=15)
        with response.exception as error:
            self.assertEqual(error.code, 403)
        self.assertEqual(self.http("/api/projects"), [])

    def test_stale_tab_cannot_overwrite_saved_recordings(self):
        project = self.http("/api/projects", method="POST", data={"name": "Konzert"}, status=201)
        project_path = f"/api/projects/{project['id']}"
        recording = {"id": uuid4().hex, "name": "Bühne", "sources": []}
        self.http(project_path, method="PUT", data={**project, "recordings": [recording]})

        self.http(project_path, method="PUT", data=project, status=409)
        self.assertEqual(self.http(project_path)["recordings"], [recording])

    def test_brightness_adjustments_apply_to_preview_and_export_without_modifying_originals(self):
        concert = self.make_audio("Konzert.wav", 2, 77)
        cam1_path = self.directory / "Bühne.mov"
        cam2_path = self.directory / "Seite.mov"
        for target in (cam1_path, cam2_path):
            subprocess.run([
                "ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=c=#646464:s=64x48:r=25",
                "-i", str(concert), "-t", "2", "-c:v", "mpeg4", "-c:a", "pcm_s16le", str(target),
            ], check=True, capture_output=True)
        hashes = {path: hashlib.sha256(path.read_bytes()).digest() for path in (cam1_path, cam2_path)}

        route, project = self.concert([[str(cam1_path)], [str(cam2_path)]])
        cam1, cam2 = (entry["id"] for entry in project["recordings"])
        project = self.http(route, method="PUT", data={**project, "sync_settings": [
            {"recording": cam2, "path": str(cam2_path), "anchors": [{"source_seconds": 0, "project_seconds": 0}]},
        ]})
        project = self.draft_action(route, "draft", self.analyze(route, project),
                                    prompt="Beginne mit Kamera 1 und wechsle alle 1 Sekunden.")
        self.assertEqual(project["draft"]["brightness"], {})
        self.assertIn("renderBrightnessPanel", self.http("/brightness.js"))

        for recording in (cam1, cam2):
            with urlopen(self.url + f"{route}/recording-frame/{recording}", timeout=15) as response:
                self.assertEqual(response.status, 200)
                self.assertEqual(response.headers.get_content_type(), "image/jpeg")
                self.assertTrue(response.read().startswith(b"\xff\xd8"))
        self.http(f"{route}/recording-frame/{uuid4().hex}", status=404)

        for bad in (
            {"recording": cam1, "brightness": -51},
            {"recording": cam1, "brightness": 101},
            {"recording": cam1, "brightness": 12.5},
            {"recording": cam1, "brightness": True},
            {"recording": uuid4().hex, "brightness": 10},
            {"values": {cam1: "20"}},
        ):
            self.draft_action(route, "draft-edits", project, status=400, action="brightness", **bad)

        original_digest = project["draft"]["digest"]
        adjusted = self.draft_action(route, "draft-edits", project, action="brightness",
                                     values={cam1: 50, cam2: -50})
        self.assertEqual(adjusted["draft"]["brightness"], {cam1: 50, cam2: -50})
        self.assertNotEqual(adjusted["draft"]["digest"], original_digest)

        previewed = self.draft_action(route, "draft-preview", adjusted)
        digest = previewed["draft"]["digest"]
        preview_file = self.directory / "Helligkeit-Vorschau.mp4"
        with urlopen(self.url + f"{route}/draft-preview/{digest}", timeout=15) as response:
            preview_file.write_bytes(response.read())

        approved = self.draft_action(route, "export-approval", previewed, digest=digest, mode="complete")
        exported = self.draft_action(route, "export", approved, digest=digest)
        export_file = Path(exported["final_export"]["path"])

        def sample_rgb(media_path, second):
            raw = subprocess.run([
                "ffmpeg", "-v", "error", "-ss", str(second), "-i", str(media_path),
                "-vf", "crop=16:16:(iw-16)/2:(ih-16)/2,scale=1:1", "-frames:v", "1",
                "-pix_fmt", "rgb24", "-f", "rawvideo", "-",
            ], check=True, capture_output=True).stdout
            return list(raw)

        for media_path in (preview_file, export_file):
            bright = sample_rgb(media_path, 0.5)
            dark = sample_rgb(media_path, 1.5)
            self.assertTrue(all(135 <= channel <= 165 for channel in bright), bright)
            self.assertTrue(all(35 <= channel <= 65 for channel in dark), dark)

        self.stop_studio(self.process)
        self.start_studio()
        reopened = self.http(route)
        self.assertEqual(reopened["draft"]["brightness"], {cam1: 50, cam2: -50})

        replanned = self.draft_action(route, "draft", reopened,
                                      prompt="Beginne mit Kamera 2 und wechsle alle 1 Sekunden.")
        self.assertEqual(replanned["draft"]["brightness"], {cam1: 50, cam2: -50})
        self.assertNotIn("export_approval", replanned)

        partial_reset = self.draft_action(route, "draft-edits", replanned, action="brightness",
                                          recording=cam1, brightness=0)
        self.assertEqual(partial_reset["draft"]["brightness"], {cam2: -50})
        self.http(f"{route}/draft-preview/{digest}", status=404)

        full_reset = self.draft_action(route, "draft-edits", partial_reset, action="brightness", values={})
        self.assertEqual(full_reset["draft"]["brightness"], {})
        self.assertEqual(hashes, {path: hashlib.sha256(path.read_bytes()).digest() for path in hashes})

    def test_visual_timeline_cuts_start_middle_and_end_protects_music_and_supports_undo(self):
        source = self.make_marked_video("Konzert-Zeitleiste", 150, [
            (0, "red", 400), (25, "green", 500), (50, "blue", 600),
            (75, "yellow", 700), (100, "cyan", 800), (125, "magenta", 900),
        ])
        original_hash = hashlib.sha256(Path(source).read_bytes()).digest()
        route, project = self.concert([[source]])
        project = self.draft_action(route, "draft", self.analyze(route, project))
        self.assertIn("renderVisualTimeline", self.http("/timeline.js"))

        for frame in (0, 75):
            with urlopen(self.url + f"{route}/timeline-frame/{frame}", timeout=15) as response:
                self.assertEqual(response.status, 200)
                self.assertEqual(response.headers.get_content_type(), "image/jpeg")
                self.assertTrue(response.read().startswith(b"\xff\xd8"))
        self.http(f"{route}/timeline-frame/150", status=400)

        # Explicitly marked music stays protected against visual timeline cuts and edge trims.
        marked = self.draft_action(route, "draft-edits", project, action="label",
                                   start_frame=25, end_frame=50, kind="music")
        music_error = self.draft_action(route, "draft-edits", marked, status=400, action="cut",
                                        start_frame=20, end_frame=40, kind="break")
        self.assertIn("Musik", music_error["error"])
        self.draft_action(route, "draft-edits", marked, status=400, action="trim-edge",
                          edge="start", frame=35, kind="break")

        # Trim start [0, 25), end [125, 150), and cut middle [75, 100).
        trimmed_start = self.draft_action(route, "draft-edits", marked, action="trim-edge",
                                          edge="start", frame=25, kind="break")
        trimmed_edges = self.draft_action(route, "draft-edits", trimmed_start, action="trim-edge",
                                          edge="end", frame=125, kind="applause")
        snapshot_before_middle = {
            "sections": trimmed_edges["draft"]["sections"],
            "cuts": trimmed_edges["draft"]["cuts"],
            "video": trimmed_edges["draft"]["video"],
        }
        snapshot_digest = trimmed_edges["draft"]["digest"]
        cut_middle = self.draft_action(route, "draft-edits", trimmed_edges, action="cut",
                                       start_frame=75, end_frame=100, kind="break")
        self.assertEqual(cut_middle["draft"]["cuts"], [
            {"start_frame": 0, "end_frame": 25},
            {"start_frame": 75, "end_frame": 100},
            {"start_frame": 125, "end_frame": 150},
        ])
        with urlopen(self.url + f"{route}/timeline-frame/80", timeout=15) as response:
            self.assertEqual(response.status, 200)
            self.assertTrue(response.read().startswith(b"\xff\xd8"))

        previewed = self.draft_action(route, "draft-preview", cut_middle)
        digest = previewed["draft"]["digest"]
        preview_file = self.directory / "Zeitleiste-Vorschau.mp4"
        with urlopen(self.url + f"{route}/draft-preview/{digest}", timeout=15) as response:
            preview_file.write_bytes(response.read())
        approved = self.draft_action(route, "export-approval", previewed, digest=digest, mode="complete")
        exported = self.draft_action(route, "export", approved, digest=digest)
        export_file = Path(exported["final_export"]["path"])

        def check_media(media_path):
            frames = int(subprocess.run([
                "ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=nb_frames",
                "-of", "csv=p=0", str(media_path),
            ], check=True, capture_output=True, text=True).stdout)
            self.assertEqual(frames, 75)
            # Expected kept order: green (0.5s), blue (1.5s), cyan (2.5s).
            for second, expected in ((0.5, "010"), (1.5, "001"), (2.5, "011")):
                rgb = subprocess.run([
                    "ffmpeg", "-v", "error", "-ss", str(second), "-i", str(media_path),
                    "-vf", "crop=16:16:(iw-16)/2:(ih-16)/2,scale=1:1", "-frames:v", "1",
                    "-pix_fmt", "rgb24", "-f", "rawvideo", "-",
                ], check=True, capture_output=True).stdout
                self.assertEqual("".join(str(int(channel > 70)) for channel in rgb), expected)

        check_media(preview_file)
        check_media(export_file)

        # Dragging the start edge back partially restores the leading cut.
        relaxed_start = self.draft_action(route, "draft-edits", exported, action="trim-edge",
                                          edge="start", frame=10, kind="break")
        self.assertEqual(relaxed_start["draft"]["cuts"][0], {"start_frame": 0, "end_frame": 10})

        # Undo restores the exact previous state cleanly.
        undone = self.draft_action(route, "draft-edits", relaxed_start, action="restore-state",
                                   **snapshot_before_middle)
        self.assertEqual(undone["draft"]["digest"], snapshot_digest)
        self.assertEqual(undone["draft"]["cuts"], snapshot_before_middle["cuts"])
        self.assertEqual(hashlib.sha256(Path(source).read_bytes()).digest(), original_hash)

    def test_timeline_playback_proxy_persists_across_cuts_and_instant_clip_skips_cuts(self):
        source = self.make_marked_video("Wiedergabe-Test", 100, [
            (0, "red", 400), (25, "green", 500), (50, "blue", 600), (75, "yellow", 700),
        ])
        route, project = self.concert([[source]])
        project = self.draft_action(route, "draft", self.analyze(route, project))

        status = self.draft_action(route, "timeline-proxy", project, check_only=True)
        self.assertFalse(status["ready"])
        built = self.draft_action(route, "timeline-proxy", project, check_only=False)
        self.assertTrue(built["ready"])
        self.assertEqual(built["key"], status["key"])

        with urlopen(Request(self.url + built["url"], headers={"Range": "bytes=0-31"}), timeout=15) as res:
            self.assertEqual(res.status, 206)
            self.assertEqual(res.headers.get_content_type(), "video/mp4")
            self.assertIn(b"ftyp", res.read())

        # Cutting [25, 50) (green) and changing brightness keeps the exact same cached base proxy key!
        cut_project = self.draft_action(route, "draft-edits", project, action="cut",
                                        start_frame=25, end_frame=50, kind="break")
        cut_project = self.draft_action(route, "draft-edits", cut_project, action="brightness",
                                        recording=project["recordings"][0]["id"], brightness=20)
        rechecked = self.draft_action(route, "timeline-proxy", cut_project, check_only=True)
        self.assertTrue(rechecked["ready"])
        self.assertEqual(rechecked["key"], built["key"])

        # Instant cut-seam clip starting at frame 0 for 50 output frames should contain [0,25) red + [50,75) blue!
        clip_req = Request(
            self.url + f"{route}/timeline-clip",
            method="POST",
            data=json.dumps({
                "revision": cut_project["revision"], "start_frame": 0, "max_frames": 50, "skip_cuts": True,
            }).encode(),
            headers={"Content-Type": "application/json", "Origin": self.url},
        )
        clip_file = self.directory / "Schnitt-Clip.mp4"
        with urlopen(clip_req, timeout=15) as res:
            self.assertEqual(res.headers.get_content_type(), "video/mp4")
            self.assertEqual(json.loads(res.headers["X-Clip-Spans"]), [[0, 25], [50, 75]])
            clip_file.write_bytes(res.read())

        frames = int(subprocess.run([
            "ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=nb_frames",
            "-of", "csv=p=0", str(clip_file),
        ], check=True, capture_output=True, text=True).stdout)
        self.assertEqual(frames, 50)
        for second, expected in ((0.5, "100"), (1.5, "001")):
            rgb = subprocess.run([
                "ffmpeg", "-v", "error", "-ss", str(second), "-i", str(clip_file),
                "-vf", "crop=16:16:(iw-16)/2:(ih-16)/2,scale=1:1", "-frames:v", "1",
                "-pix_fmt", "rgb24", "-f", "rawvideo", "-",
            ], check=True, capture_output=True).stdout
            self.assertEqual("".join(str(int(channel > 70)) for channel in rgb), expected)

        # Uncut mode includes the cut frames [25, 50) (green).
        uncut_req = Request(
            self.url + f"{route}/timeline-clip",
            method="POST",
            data=json.dumps({
                "revision": cut_project["revision"], "start_frame": 0, "max_frames": 50, "skip_cuts": False,
            }).encode(),
            headers={"Content-Type": "application/json", "Origin": self.url},
        )
        with urlopen(uncut_req, timeout=15) as res:
            self.assertEqual(json.loads(res.headers["X-Clip-Spans"]), [[0, 50]])

if __name__ == "__main__":
    unittest.main()
