"""PanGen 1.3 "Just the logo" backend tests (fakes; no GPU claim).

Klein is a fake run_comfy returning drawn pictures (a green screen
with a counter, a flat white ground), BiRefNet is a fake session, and
the cutouts, trim, history, ZIP and Delete are the real code.
"""
import base64
import io
import json
import sys
import tempfile
import threading
import unittest
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw  # noqa: E402
import wallpaper_app as w  # noqa: E402

SIZE = (200, 120)
GREEN = (10, 220, 30)
BLUE = (15, 60, 230)
RED = (215, 12, 16)


def _b64(image):
    buffer = io.BytesIO(); image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def _source(colour=RED):
    """A dark table screenshot with one logo block on it."""
    image = Image.new("RGB", SIZE, (24, 22, 30))
    ImageDraw.Draw(image).rectangle((60, 30, 139, 89), fill=colour)
    return image


def _on_screen(screen=GREEN, size=SIZE, scale=1):
    """What Klein is asked for: the logo, a counter, one flat screen."""
    image = Image.new("RGB", size, screen)
    draw = ImageDraw.Draw(image)
    s = scale
    draw.rectangle((60 * s, 30 * s, 140 * s - 1, 90 * s - 1), fill=RED)
    draw.rectangle((90 * s, 50 * s, 110 * s - 1, 70 * s - 1), fill=screen)
    return image


def _flat_white():
    image = Image.new("RGB", SIZE, (255, 255, 255))
    draw = ImageDraw.Draw(image)
    draw.rectangle((60, 30, 139, 89), fill=RED)
    draw.rectangle((90, 50, 109, 69), fill=(255, 255, 255))  # enclosed
    return image


class LogoTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE",
                "require_klein", "upload_image", "run_comfy",
                "_installed_background_model", "_birefnet_session",
                "remove_background_ai", "remove_key_screen")
        self.old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v)
                                 for k, v in self.old.items()])
        w.OUTPUT_DIR = self.root / "output"
        w.APP_DATA_DIR = self.root / "app-data"
        w.ACTIVE_PROFILE = "12gb"  # the 3060 this was built for
        w.require_klein = lambda cfg=None: True
        self.uploads = []
        w.upload_image = lambda image, name: (
            self.uploads.append(name), name)[1]
        w._installed_background_model = lambda cfg=None: None
        self.jobs = []
        self.addCleanup(lambda: [(w.JOBS.pop(j, None),
                                  w.CANCEL_EVENTS.pop(j, None))
                                 for j in self.jobs])

    def job(self, job_id="job"):
        w.JOBS[job_id] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS[job_id] = threading.Event()
        if job_id not in self.jobs:
            self.jobs.append(job_id)
        return job_id

    def payload(self, **extra):
        base = {"action": "logo", "output": "auto", "prompt": "",
                "image_base64": _b64(_source()),
                "source_name": "pinball screenshot.png", "seed": 7}
        base.update(extra)
        return base

    def fake_klein(self, *pictures):
        """run_comfy returning drawn pictures; records every workflow."""
        self.workflows = []
        self.klein_progress = []
        queue = list(pictures) or [_on_screen()]

        def fake(workflow, progress, on_step=None, cancel_event=None,
                 on_feed=None):
            self.workflows.append(workflow)
            self.klein_progress.append(
                [(j.get("message"), dict(j.get("progress") or {}))
                 for j in w.JOBS.values() if j.get("progress")])
            if on_step:
                on_step(2, 4)
            picture = queue.pop(0) if len(queue) > 1 else queue[0]
            if isinstance(picture, Exception):
                raise picture
            return picture.copy()
        w.run_comfy = fake
        return fake

    # -- key colour and prompt -------------------------------------------
    def test_key_colour_least_saturated_deterministic(self):
        self.assertEqual(w.choose_logo_key_colour(_source())["kind"],
                         "green")  # nothing saturated: green first
        green = w.choose_logo_key_colour(_source((0, 200, 40)))
        self.assertNotEqual(green["kind"], "green")
        self.assertEqual(green["kind"], "blue")  # tie breaks in order
        self.assertGreater(green["saturated_fractions"]["green"], 0.1)
        both = _source((0, 200, 40))
        ImageDraw.Draw(both).rectangle((0, 0, 199, 29), fill=(0, 40, 220))
        self.assertEqual(w.choose_logo_key_colour(both)["kind"], "magenta")
        # Fully transparent pixels do not vote.
        ghost = Image.new("RGBA", SIZE, (0, 255, 0, 0))
        ImageDraw.Draw(ghost).rectangle((60, 30, 139, 89),
                                        fill=(215, 12, 16, 255))
        self.assertEqual(w.choose_logo_key_colour(ghost)["kind"], "green")
        again = w.choose_logo_key_colour(_source((0, 200, 40)))
        self.assertEqual(again, green)  # same image, same answer

    def test_prompt_empty_and_optional_verbatim(self):
        prompt = w.logo_extraction_prompt("green")
        for words in ("only the main logo", "exact spelling",
                      "letter shapes", "no text, watermark, mockup",
                      "complete and uncropped", "centred",
                      "plain, flat, uniform, solid bright green",
                      "#00FF00", "nowhere in the logo"):
            self.assertIn(words, prompt)
        self.assertNotIn("Additional instructions", prompt)
        extra = "keep the swoosh, drop the little TM"
        self.assertTrue(w.logo_extraction_prompt("blue", extra)
                        .endswith("Additional instructions: " + extra))
        self.assertIn("bright blue (#0000FF)",
                      w.logo_extraction_prompt("blue", extra))

    # -- routing ----------------------------------------------------------
    def test_route_explicit_only_empty_prompt_and_fallback_note(self):
        route = w.decide_route(True, "logo", "auto", "", SIZE)
        self.assertEqual((route["route"], route["output"]), ("logo", "logo"))
        self.assertIn("1 of 2", route["note"]); self.assertIn("2 of 2", route["note"])
        self.assertIn("BiRefNet is not installed", route["note"])
        self.assertIn("flood fill", route["note"])
        self.assertIn("trimmed to the logo with 8px", route["note"])
        self.assertIn("proofread", route["note"])
        self.assertIn("not pixel-exact", route["note"])
        # Its own token back from History, a batch, and trim off.
        self.assertEqual(w.decide_route(True, "logo", "logo", "", SIZE,
                                        is_batch=True)["route"], "logo")
        self.assertIn("untrimmed", w.decide_route(
            True, "logo", "auto", "", SIZE,
            options={"trim_logo": False})["note"])
        w._installed_background_model = lambda cfg=None: Path("model.onnx")
        self.assertIn("BiRefNet (CPU) cuts it out",
                      w.decide_route(True, "logo", "auto", "", SIZE)["note"])
        with self.assertRaisesRegex(ValueError, "Add an image first"):
            w.decide_route(False, "logo", "auto", "")
        with self.assertRaises(ValueError):
            w.decide_route(True, "logo", "auto", "", SIZE,
                           options={"trim_logo": "yes"})
        # Auto never hijacks an ordinary edit that mentions a logo.
        self.assertEqual(w.decide_route(
            True, "auto", "auto", "just the logo, remove everything else",
            SIZE)["route"], "edit")

    # -- the pipeline ------------------------------------------------------
    def test_green_screen_counters_trim_intermediate_and_progress(self):
        seen = {}
        real_key = w.remove_key_screen

        def spy(image, key):
            seen["stage2"] = (w.JOBS["job"]["message"],
                              dict(w.JOBS["job"]["progress"]))
            return real_key(image, key)
        w.remove_key_screen = spy
        # Klein at twice the size, so sizing back is real too.
        self.fake_klein(_on_screen(size=(400, 240), scale=2))
        w._unified_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job)
        self.assertEqual(job["route"]["route"], "logo")
        stage1 = self.klein_progress[0][0]
        self.assertIn("1 of 2 — Klein isolating", stage1[0])
        self.assertEqual((stage1[1]["pass_current"],
                          stage1[1]["passes_total"]), (1, 2))
        self.assertIn("2 of 2 — removing background", seen["stage2"][0])
        self.assertEqual(seen["stage2"][1]["passes_total"], 2)
        self.assertEqual(seen["stage2"][1]["pass_current"], 2)
        self.assertEqual(job["progress"]["passes_total"], 2)
        sent = self.workflows[0]["7"]["inputs"]["text"]
        self.assertIn("#00FF00", sent)
        self.assertEqual(self.workflows[0]["16"]["inputs"]["noise_seed"], 7)
        info = job["results"][0]
        self.assertEqual((info["kind"], info["output"], info["prompt"],
                          info["trim_logo"], info["trimmed"], info["seed"]),
                         ("logo", "logo", "", True, True, 7))
        self.assertEqual(info["stage1_key_colour"], "green")
        self.assertEqual(info["stage1_native_resolution"], [400, 240])
        self.assertEqual(info["stage1_megapixels"], 1.0)
        self.assertFalse(info["stage1_oom_fallback"])
        self.assertEqual(info["stage1_prompt_sent"], sent)
        self.assertEqual(info["stage2_method"], "green-screen-cleanup")
        self.assertEqual(info["stage2_key_screen"], "green")
        self.assertIsNone(info["stage2_model_file"])
        self.assertFalse(info["stage2_birefnet_installed"])
        self.assertEqual(info["pre_trim_size"], [200, 120])
        self.assertEqual(info["original_size"], [200, 120])
        self.assertEqual(info["trim_padding_px"], 8)
        intermediate = Image.open(w.OUTPUT_DIR / info["intermediate_file"])
        self.assertEqual((intermediate.mode, intermediate.size),
                         ("RGB", SIZE))  # opaque, untrimmed fallback
        final = Image.open(w.OUTPUT_DIR / info["file"])
        self.assertEqual(final.mode, "RGBA")
        self.assertEqual(list(final.size), info["final_file_resolution"])
        self.assertLess(final.width, 200); self.assertLess(final.height, 120)
        self.assertEqual(final.getpixel((0, 0))[3], 0)
        self.assertEqual(final.getpixel((final.width // 2,
                                         final.height // 2))[3], 0)  # counter
        self.assertIn(f"{final.width}x{final.height}", job["message"])
        sidecar = json.loads(
            (w.OUTPUT_DIR / (info["file"] + ".json")).read_text())
        self.assertEqual(sidecar["intermediate_file"],
                         info["intermediate_file"])
        self.assertFalse((w.OUTPUT_DIR
                          / (info["intermediate_file"] + ".json")).exists())

    def test_green_heavy_source_never_gets_a_green_screen(self):
        self.fake_klein(_on_screen(BLUE))
        w._logo_worker(self.job(), self.payload(
            image_base64=_b64(_source((0, 200, 40))),
            prompt="keep the swoosh"))
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        sent = self.workflows[0]["7"]["inputs"]["text"]
        self.assertIn("bright blue (#0000FF)", sent)
        self.assertTrue(sent.endswith(
            "Additional instructions: keep the swoosh"))
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["prompt"], "keep the swoosh")
        self.assertEqual(info["stage2_method"], "blue-screen-cleanup")

    def test_non_key_fake_birefnet(self):
        w._installed_background_model = lambda cfg=None: Path("model.onnx")
        w._birefnet_session = lambda path: object()

        def cut(image, session=None):
            out = Image.new("RGBA", image.size, (0, 0, 0, 0))
            ImageDraw.Draw(out).rectangle((60, 30, 139, 89),
                                          fill=RED + (255,))
            return out
        w.remove_background_ai = cut
        self.fake_klein(_flat_white())
        w._logo_worker(self.job(), self.payload())
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["stage2_method"], "birefnet")
        self.assertEqual(info["stage2_model_file"], w.BACKGROUND_MODEL_FILE)
        self.assertEqual(info["stage2_native_resolution"], [1024, 1024])
        self.assertTrue(info["stage2_birefnet_installed"])
        self.assertIsNone(info["stage2_birefnet_error"])
        self.assertEqual(Image.open(w.OUTPUT_DIR / info["file"])
                         .getpixel((0, 0))[3], 0)

    def test_birefnet_missing_and_erroring_both_flood_labelled(self):
        self.fake_klein(_flat_white())
        w._logo_worker(self.job(), self.payload(trim_logo=False))
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["stage2_method"], "solid-flood-fill-fallback")
        self.assertIn("BiRefNet is not installed", info["stage2_detail"])
        self.assertEqual(info["final_file_resolution"], [200, 120])
        self.assertFalse(info["trimmed"])
        final = Image.open(w.OUTPUT_DIR / info["file"])
        self.assertEqual(final.getpixel((0, 0))[3], 0)
        self.assertEqual(final.getpixel((100, 60))[3], 255)  # enclosed stays

        w._installed_background_model = lambda cfg=None: Path("model.onnx")
        w._birefnet_session = lambda path: (_ for _ in ()).throw(
            RuntimeError("onnxruntime is not in this app's Python"))
        self.fake_klein(_flat_white())
        w._logo_worker(self.job("job2"), self.payload(seed=8))
        self.assertEqual(w.JOBS["job2"]["status"], "done", w.JOBS["job2"])
        info = w.JOBS["job2"]["results"][0]
        self.assertEqual(info["stage2_method"], "solid-flood-fill-fallback")
        self.assertIn("onnxruntime", info["stage2_birefnet_error"])
        self.assertIn("flood fill fallback", w.JOBS["job2"]["message"])

    def test_trim_keeps_every_visible_pixel(self):
        image = Image.new("RGBA", SIZE, (0, 0, 0, 0))
        ImageDraw.Draw(image).rectangle((60, 30, 139, 89),
                                        fill=RED + (255,))
        image.putpixel((10, 10), (1, 2, 3, 1))  # faintest possible edge
        trimmed, did = w.trim_transparent_margins(image)
        self.assertTrue(did)
        self.assertEqual(trimmed.getpixel((8, 8)), (1, 2, 3, 1))
        self.assertEqual(trimmed.size, (140 + 8 - 2, 90 + 8 - 2))
        edge = Image.new("RGBA", SIZE, (0, 0, 0, 0))
        ImageDraw.Draw(edge).rectangle((0, 0, 199, 119), fill=RED + (255,))
        untrimmed, did = w.trim_transparent_margins(edge)
        self.assertEqual((untrimmed.size, did), (SIZE, False))
        with self.assertRaisesRegex(ValueError, "nothing visible"):
            w.trim_transparent_margins(Image.new("RGBA", SIZE))

    def test_all_transparent_is_an_error_with_the_intermediate_kept(self):
        w._installed_background_model = lambda cfg=None: Path("model.onnx")
        w._birefnet_session = lambda path: object()
        w.remove_background_ai = lambda image, session=None: \
            Image.new("RGBA", image.size, (0, 0, 0, 0))
        self.fake_klein(_flat_white())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "error", job)
        self.assertEqual(job["results"], [])
        self.assertIn("nothing visible", job["message"])
        files = sorted(p.name for p in w.OUTPUT_DIR.iterdir())
        self.assertEqual(len(files), 1)  # no final claimed
        self.assertTrue(files[0].endswith("-intermediate.png"))
        self.assertIn(files[0], job["message"])
        self.assertEqual(w.load_history(), [])

    def test_cancel_between_stages_saves_no_final(self):
        def fake(workflow, progress, on_step=None, cancel_event=None,
                 on_feed=None):
            cancel_event.set()  # Klein returned, the user pressed Cancel
            return _on_screen()
        w.run_comfy = fake
        w._logo_worker(self.job(), self.payload())
        self.assertEqual(w.JOBS["job"]["status"], "cancelled")
        self.assertEqual(w.JOBS["job"]["results"], [])
        self.assertFalse(w.OUTPUT_DIR.exists()
                         and list(w.OUTPUT_DIR.iterdir()))

    def test_attempts_seeds_and_oom_retry(self):
        self.fake_klein(RuntimeError("CUDA out of memory"),
                        _flat_white(), _flat_white())
        w._logo_worker(self.job(), self.payload(seed=10, attempts=2))
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        self.assertEqual([f["16"]["inputs"]["noise_seed"]
                          for f in self.workflows], [10, 10, 11])
        self.assertEqual([f["5"]["inputs"]["megapixels"]
                          for f in self.workflows], [1.0, 0.6, 0.6])
        results = w.JOBS["job"]["results"]
        self.assertEqual([r["seed"] for r in results], [10, 11])
        self.assertTrue(results[0]["stage1_oom_fallback"])
        self.assertEqual(results[0]["oom_fallback_from"], "1.0 MP")
        self.assertFalse(results[1]["stage1_oom_fallback"])
        names = [r["file"] for r in results] + \
                [r["intermediate_file"] for r in results]
        self.assertEqual(len(set(names)), 4)
        self.assertTrue(all((w.OUTPUT_DIR / n).is_file() for n in names))

    def test_validation_before_klein(self):
        self.fake_klein()
        w._logo_worker(self.job(), {"action": "logo", "prompt": ""})
        self.assertEqual(w.JOBS["job"]["status"], "error")
        self.assertIn("Add an image first", w.JOBS["job"]["message"])
        w._logo_worker(self.job("j2"), self.payload(trim_logo="yes"))
        self.assertEqual(w.JOBS["j2"]["status"], "error")
        w.require_klein = lambda cfg=None: (_ for _ in ()).throw(
            ValueError("Klein is not installed"))
        w._logo_worker(self.job("j3"), self.payload())
        self.assertIn("Klein is not installed", w.JOBS["j3"]["message"])
        self.assertEqual(self.uploads, [])  # nothing reached ComfyUI
        self.assertEqual(self.workflows, [])

    def test_batch_one_job_per_photo_failure_isolation(self):
        self.fake_klein(_flat_white())
        bad = self.payload(batch=True, image_base64=_b64(
            Image.new("RGB", (4000, 40), (0, 0, 0))))
        w._unified_worker(self.job("bad"), bad)
        self.assertEqual(w.JOBS["bad"]["status"], "error", w.JOBS["bad"])
        w._unified_worker(self.job("good"), self.payload(batch=True))
        self.assertEqual(w.JOBS["good"]["status"], "done", w.JOBS["good"])

    # -- folders, history, ZIP, Delete -------------------------------------
    def test_custom_folder_history_zip_and_delete(self):
        custom = self.root / "My logos"
        w.set_output_folder(str(custom))
        self.fake_klein(_flat_white())
        w._logo_worker(self.job(), self.payload(
            prompt="keep the swoosh", trim_logo=False,
            settings={"action": "logo", "output": "auto",
                      "resolution": "standard", "attempts": 1,
                      "trim_logo": False, "image_base64": "SECRET"}))
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        info = w.JOBS["job"]["results"][0]
        self.assertTrue((custom / info["file"]).is_file())
        self.assertTrue((custom / info["intermediate_file"]).is_file())
        entry = w.load_history()[0]
        self.assertEqual((entry["route"], entry["output"], entry["prompt"],
                          entry["seed"], entry["intermediate_file"],
                          entry["trim_logo"], entry["original_size"]),
                         ("logo", "logo", "keep the swoosh", 7,
                          info["intermediate_file"], False, [200, 120]))
        self.assertEqual(entry["settings"]["action"], "logo")
        self.assertFalse(entry["settings"]["trim_logo"])
        self.assertEqual(entry["settings"]["seed"], 7)
        self.assertEqual(entry["stage2_method"], info["stage2_method"])
        self.assertNotIn("SECRET",
                         (w.APP_DATA_DIR / "history.json").read_text())
        # The intermediate resolves to its recorded folder, and the
        # batch ZIP brings final + intermediate + sidecar.
        self.assertEqual(w.safe_output_files([info["intermediate_file"]])[0]
                         .parent, custom.resolve())
        destination = self.root / "batch.zip"
        included = w.write_batch_zip([info["file"]], destination)
        self.assertEqual(included, [info["file"],
                                    info["intermediate_file"],
                                    info["file"] + ".json"])
        with zipfile.ZipFile(destination) as archive:
            self.assertEqual(archive.namelist(), included)
        # Same names in the wrong folder survive Delete.
        w.OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
        for name in (info["file"], info["intermediate_file"]):
            Image.new("RGB", (8, 8)).save(w.OUTPUT_DIR / name)
        result = w.delete_result(info["file"], entry["id"])
        self.assertTrue(result["deleted_intermediate_file"])
        self.assertEqual(result["intermediate_file"],
                         info["intermediate_file"])
        self.assertFalse((custom / info["file"]).exists())
        self.assertFalse((custom / info["intermediate_file"]).exists())
        self.assertFalse((custom / (info["file"] + ".json")).exists())
        self.assertTrue((w.OUTPUT_DIR / info["file"]).exists())
        self.assertTrue((w.OUTPUT_DIR / info["intermediate_file"]).exists())
        self.assertEqual(w.load_history(), [])

    def test_intermediate_names_cannot_collide_or_be_reused(self):
        folder = self.root / "names"; folder.mkdir()
        first = w.unique_output_name("a.png", folder)
        self.assertEqual(first, "a.png")
        # Reserved as a family, before any file exists.
        self.assertNotEqual(w.unique_output_name("a-intermediate.png",
                                                 folder),
                            "a-intermediate.png")
        self.assertNotEqual(w.unique_output_name("a.png", folder), "a.png")
        # An intermediate History knows blocks its final in a new folder.
        self.assertEqual(w.unique_output_name(
            "b.png", folder, avoid_names=("b-intermediate.png",)), "b-2.png")
        Image.new("RGB", (8, 8)).save(folder / "c-intermediate.png")
        self.assertEqual(w.unique_output_name("c.png", folder), "c-2.png")
        # And make_output_name reads intermediates out of History.
        w.APP_DATA_DIR.mkdir(parents=True, exist_ok=True)
        stamp = "20261215-120000"
        candidate = f"12gb-just-the-logo-standard-{stamp}-seed7.png"
        (w.APP_DATA_DIR / "history.json").write_text(json.dumps(
            [{"file": "old.png",
              "intermediate_file": candidate[:-4] + "-intermediate.png"}]))
        self.assertNotEqual(w.make_output_name(
            ["just-the-logo", "standard"], 7, "", stamp=stamp,
            output_dir=folder, data_dir=w.APP_DATA_DIR), candidate)

    def test_presets_and_settings_carry_trim(self):
        preset = w.save_preset("Pinball logo", "keep the swoosh",
                               {"action": "logo", "trim_logo": False,
                                "image_base64": "no"}, w.APP_DATA_DIR)
        self.assertEqual(preset["settings"],
                         {"action": "logo", "trim_logo": False})
        self.assertNotIn("trim_logo",
                         w._clean_settings({"trim_logo": "false"}))


if __name__ == "__main__":
    unittest.main()
