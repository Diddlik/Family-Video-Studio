from array import array
from hashlib import sha256
import json
from math import cos, sin, sqrt, tau
from pathlib import Path
from random import Random
import shutil
import subprocess
import sys
import unittest
from uuid import uuid4
import wave


ROOT = Path(__file__).resolve().parents[1]


def ffmpeg(*args):
    return subprocess.run(
        ["ffmpeg", "-hide_banner", "-loglevel", "error", "-nostdin", *args],
        capture_output=True,
        check=True,
    ).stdout


class KonzertCliTest(unittest.TestCase):
    def setUp(self):
        self.directory = ROOT / f".test-media-{uuid4().hex}"
        self.directory.mkdir()
        self.addCleanup(shutil.rmtree, self.directory)
        self.manifest = self.directory / "konzert.json"

    def configure(self, recordings):
        self.manifest.write_text(
            json.dumps({"master": "buehne", "recordings": recordings}),
            encoding="utf-8",
        )

    def cli(self, *args):
        return subprocess.run(
            [sys.executable, "-B", "-m", "family_video_studio", args[0],
             str(self.manifest), *args[1:]],
            cwd=ROOT,
            capture_output=True,
            text=True,
            encoding="utf-8",
        )

    def report(self, *args, exit_code=0):
        result = self.cli(*args)
        self.assertEqual(result.returncode, exit_code, result.stderr)
        return json.loads(result.stdout)

    def make_audio(self, name, duration, seed):
        rng = Random(seed)
        path = self.directory / name
        samples = array("h")
        for _ in range(duration * 25):
            level = rng.randrange(300, 24000)
            samples.extend(rng.randrange(-level, level) for _ in range(320))
        with wave.open(str(path), "wb") as audio:
            audio.setparams((1, 2, 8000, 0, "NONE", "not compressed"))
            audio.writeframes(samples.tobytes())
        return path

    def make_video(self, name, color, audio, start, duration, *, invert_audio=False):
        ffmpeg(
            "-f", "lavfi", "-i", f"color={color}:s=64x48:r=25",
            "-ss", str(start), "-i", str(audio), "-t", str(duration),
            "-c:v", "mpeg4", "-af", "volume=-1" if invert_audio else "anull",
            "-c:a", "pcm_s16le", str(self.directory / name),
        )

    def test_inventory_preserves_recording_order_and_reports_unreadable_sources(self):
        source = self.directory / "Bühne 2.mov"
        ffmpeg("-f", "lavfi", "-i", "color=red:s=64x48:r=25",
               "-f", "lavfi", "-i", "sine=440:r=8000", "-t", "1",
               "-c:v", "mpeg4", "-c:a", "pcm_s16le", str(source))
        self.configure({"buehne": ["Bühne 2.mov", "fehlt.mov"]})

        report = self.report("inventory", exit_code=1)
        valid, unreadable = report["recordings"]["buehne"]
        self.assertEqual(valid["path"], str(source))
        self.assertAlmostEqual(valid["duration"], 1.0, delta=0.04)
        self.assertEqual(valid["time_base"], "1/12800")
        self.assertEqual(
            [(stream["codec_type"], stream["time_base"]) for stream in valid["streams"]],
            [("video", "1/12800"), ("audio", "1/8000")],
        )
        self.assertEqual(unreadable["path"], str(self.directory / "fehlt.mov"))
        self.assertIn("fehlt.mov", unreadable["error"])

    def test_help_can_be_read_when_stdout_is_redirected_on_windows(self):
        result = subprocess.run(
            [sys.executable, "-B", "-m", "family_video_studio", "--help"],
            cwd=ROOT, capture_output=True, encoding="utf-8",
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("Quelldateien und Streams prüfen", result.stdout)

    def test_alignment_finds_offsets_per_source_and_flags_unrelated_audio(self):
        concert = self.make_audio("konzert.wav", 9, seed=41)
        unrelated = self.make_audio("andere-aufnahme.wav", 4, seed=9)
        self.make_video("master-a.mov", "red", concert, 0, 4)
        self.make_video("master-b.mov", "yellow", concert, 4, 5)
        self.make_video("seite-a.mov", "blue", concert, 1, 3)
        self.make_video("seite-b.mov", "green", concert, 5, 3)
        self.make_video("andere.mov", "white", unrelated, 0, 4)
        self.configure({
            "buehne": ["master-a.mov", "master-b.mov"],
            "seite": ["seite-a.mov", "seite-b.mov"],
            "publikum": ["andere.mov"],
        })

        report = self.report("sync")
        recordings = report["recordings"]
        self.assertAlmostEqual(recordings["buehne"][1]["offset_seconds"], 4, delta=0.04)
        for source, expected_offset in zip(recordings["seite"], [1, 5], strict=True):
            self.assertEqual(source["status"], "aligned")
            self.assertAlmostEqual(source["offset_seconds"], expected_offset, delta=0.04)
        self.assertEqual(recordings["publikum"][0]["status"], "uncertain")
        self.assertTrue(recordings["publikum"][0]["reason"])

    def test_alignment_distinguishes_passages_with_the_same_overall_volume(self):
        rng = Random(82)
        volumes = [rng.randrange(3000, 17000) for _ in range(6 * 25)]
        concert = self.directory / "konzert.wav"
        low_tone = [sin(tau * sample * 250 / 8000) for sample in range(320)]
        high_tone = [sin(tau * sample * 750 / 8000) for sample in range(320)]
        with wave.open(str(concert), "wb") as audio:
            audio.setparams((1, 2, 8000, 0, "NONE", "not compressed"))
            for volume in volumes * 2:
                mix = rng.uniform(0.1, 1.4)
                samples = array("h", (
                    round(volume * (cos(mix) * low + sin(mix) * high))
                    for low, high in zip(low_tone, high_tone, strict=True)
                ))
                audio.writeframesraw(samples.tobytes())
        self.make_video("master.mov", "red", concert, 0, 12)
        self.make_video("seite.mov", "blue", concert, 6, 6)
        self.configure({"buehne": ["master.mov"], "seite": ["seite.mov"]})

        source = self.report("sync")["recordings"]["seite"][0]
        self.assertEqual(source["status"], "aligned")
        self.assertAlmostEqual(source["offset_seconds"], 6, delta=0.04)

    def test_preview_cuts_images_across_a_file_boundary_and_keeps_master_audio(self):
        concert = self.make_audio("konzert.wav", 9, seed=41)
        self.make_video("master-a.mov", "red", concert, 0, 4)
        self.make_video("master-b.mov", "yellow", concert, 4, 5)
        self.make_video("seite-a.mov", "blue", concert, 1, 2.2, invert_audio=True)
        self.make_video("seite-b.mov", "lime", concert, 3.2, 4.8, invert_audio=True)
        cameras = {
            "buehne": ["master-a.mov", "master-b.mov"],
            "seite": ["seite-a.mov", "seite-b.mov"],
        }
        self.configure(cameras)
        sources = [self.directory / name for files in cameras.values() for name in files]
        original_hashes = [sha256(path.read_bytes()).digest() for path in sources]
        output = self.directory / "Vorschau.mp4"
        report = self.report("preview", str(output), "--duration", "6", "--shot-seconds", "2")
        self.assertEqual(
            [Path(clip["path"]).name for clip in report["video_clips"]],
            ["master-a.mov", "seite-a.mov", "seite-b.mov", "master-b.mov"],
        )

        for timestamp, expected_color in [
            ("1", (255, 0, 0)), ("2.5", (0, 0, 255)),
            ("3.5", (0, 255, 0)), ("4.5", (255, 255, 0)),
        ]:
            with self.subTest(timestamp=timestamp):
                pixel = ffmpeg(
                    "-ss", timestamp, "-i", str(output), "-frames:v", "1",
                    "-vf", "crop=2:2,scale=1:1", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1",
                )
                self.assertEqual(len(pixel), 3)
                self.assertTrue(all(abs(a - b) < 20 for a, b in zip(pixel, expected_color)))

        audio = array("h", ffmpeg(
            "-i", str(output), "-map", "0:a:0", "-ar", "8000",
            "-ac", "1", "-f", "s16le", "pipe:1",
        ))
        with wave.open(str(concert), "rb") as source:
            expected = array("h", source.readframes(6 * 8000))
        self.assertAlmostEqual(len(audio) / 8000, 6, delta=0.03)
        for time in (1, 2, 3.2, 4, 5):
            with self.subTest(master_tone_at=time):
                center = round(time * 8000)
                left, right = audio[center - 400:center + 400], expected[center - 400:center + 400]
                similarity = sum(a * b for a, b in zip(left, right, strict=True))
                similarity /= sqrt(sum(a * a for a in left) * sum(b * b for b in right))
                self.assertGreater(similarity, 0.85)
        self.assertEqual(original_hashes, [sha256(path.read_bytes()).digest() for path in sources])

    def test_preview_refuses_to_replace_an_original(self):
        original = self.directory / "original.mp4"
        original.write_bytes(b"synthetic stand-in for an existing original")
        self.configure({"buehne": ["original.mp4"]})

        rejected = self.cli("preview", str(original))

        self.assertEqual(rejected.returncode, 2)
        self.assertIn("neue Datei", rejected.stderr)
        self.assertEqual(original.read_bytes(), b"synthetic stand-in for an existing original")
