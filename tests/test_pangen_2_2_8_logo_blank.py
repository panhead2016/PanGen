"""PanGen 2.2.8: Cut out a logo's blank stage 1 detects and retries.

Reported 2026-12-21 from a real second-user machine (12 GB
profile): Cut out a logo on a pinball backglass photo failed with
"The background removal left nothing visible" -- but stage 2 was
innocent.  Stage 1 had painted the plain key screen and no logo
on it, twice, two seeds in a row (both kept intermediates were
pure green rectangles), so keying removed the only colour
present.  2.2.8 measures every stage-1 picture before stage 2
(logo_blank_check): a blank retries with the other engine, then
with a fresh seed on the first engine, and only a candidate no
try could fill fails -- with a message that blames stage 1.

The engines are fakes here (run_comfy returns drawn pictures);
the detection, the chain, the records and the failure are the
real code.  No GPU claim: the real models' behaviour on the
backglass photo is the second user's rerun, not this file.
"""
import base64
import io
import json
import sys
import tempfile
import threading
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw  # noqa: E402
import wallpaper_app as w  # noqa: E402

SIZE = (200, 120)
GREEN = (10, 220, 30)
PURE_GREEN = (0, 255, 0)
RED = (215, 12, 16)


def _b64(image):
    buffer = io.BytesIO(); image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def _source():
    """A dark backglass-style photo with one logo block on it."""
    image = Image.new("RGB", SIZE, (24, 22, 30))
    ImageDraw.Draw(image).rectangle((60, 30, 139, 89), fill=RED)
    return image


def _blank(colour=PURE_GREEN):
    """Stage 1's failure: the screen, and nothing on it."""
    return Image.new("RGB", SIZE, colour)


def _on_screen():
    """Stage 1 done right: the logo, a counter, one flat screen."""
    image = Image.new("RGB", SIZE, GREEN)
    draw = ImageDraw.Draw(image)
    draw.rectangle((60, 30, 139, 89), fill=RED)
    draw.rectangle((90, 50, 109, 69), fill=GREEN)  # enclosed counter
    return image


def _engine_of(workflow):
    types = {node.get("class_type") for node in workflow.values()}
    return "qwen_edit" if "TextEncodeQwenImage21" in types else "klein_edit"


def _seed_of(workflow):
    for node in workflow.values():
        inputs = node.get("inputs", {})
        if "noise_seed" in inputs:
            return inputs["noise_seed"]
        if node.get("class_type") == "KSampler":
            return inputs["seed"]
    raise AssertionError("no seed in workflow")


def _prompt_of(workflow):
    for node in workflow.values():
        inputs = node.get("inputs", {})
        if node.get("class_type") == "TextEncodeQwenImage21":
            return inputs["prompt"]
        if "text" in inputs and isinstance(inputs["text"], str):
            return inputs["text"]
    raise AssertionError("no prompt in workflow")


class BlankCheckTests(unittest.TestCase):
    def test_pure_screen_is_blank(self):
        check = w.logo_blank_check(_blank(), "green")
        self.assertEqual(check["non_key_fraction"], 0.0)
        self.assertTrue(check["blank"])

    def test_off_key_screen_colour_still_blank(self):
        # The green the 1.3 fakes paint is not the exact hex; the
        # dominance/channel test is what "approximately" means.
        check = w.logo_blank_check(_blank(GREEN), "green")
        self.assertEqual(check["non_key_fraction"], 0.0)
        self.assertTrue(check["blank"])

    def test_drawn_logo_is_not_blank(self):
        check = w.logo_blank_check(_on_screen(), "green")
        self.assertGreater(check["non_key_fraction"], 0.15)
        self.assertFalse(check["blank"])

    def test_limit_boundary(self):
        # 200x120 = 24,000 px.  A 10x10 mark is 0.42% of the frame
        # (under the 0.5% limit: effectively no logo); a 12x12 mark
        # is 0.6% (over it: something was drawn, stage 2 decides).
        tiny = _blank()
        ImageDraw.Draw(tiny).rectangle((0, 0, 9, 9), fill=RED)
        self.assertTrue(w.logo_blank_check(tiny, "green")["blank"])
        small = _blank()
        ImageDraw.Draw(small).rectangle((0, 0, 11, 11), fill=RED)
        self.assertFalse(w.logo_blank_check(small, "green")["blank"])

    def test_other_colour_screen_is_not_a_blank(self):
        # A solid screen in a colour that was not chosen is not
        # this check's call: stage 2's own key detection handles
        # it, exactly as it did before 2.2.8.
        check = w.logo_blank_check(_blank((255, 0, 255)), "green")
        self.assertEqual(check["non_key_fraction"], 1.0)
        self.assertFalse(check["blank"])


class BlankFallbackTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE",
                "require_klein", "require_qwen_edit_nodes", "upload_image",
                "run_comfy", "_installed_background_model", "install_config")
        self.old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v)
                                 for k, v in self.old.items()])
        w.OUTPUT_DIR = self.root / "output"
        w.APP_DATA_DIR = self.root / "app-data"
        w.ACTIVE_PROFILE = "12gb"  # the profile the report came from
        w.install_config = lambda: {}
        w.require_klein = lambda cfg=None: True
        w.require_qwen_edit_nodes = lambda: True
        w.upload_image = lambda image, name: name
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
                "source_name": "backglass.png", "seed": 7,
                "logo_model": "qwen_edit"}
        base.update(extra)
        return base

    def fake(self, *pictures):
        """run_comfy returning the queued pictures in call order."""
        self.workflows = []
        queue = list(pictures)

        def run(workflow, progress, on_step=None, cancel_event=None,
                on_feed=None):
            self.workflows.append(workflow)
            if on_step:
                on_step(2, 4)
            picture = queue.pop(0) if len(queue) > 1 else queue[0]
            if isinstance(picture, Exception):
                raise picture
            return picture.copy()
        w.run_comfy = run

    def test_blank_qwen_then_klein_produces(self):
        self.fake(_blank(), _on_screen())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        self.assertEqual([_engine_of(g) for g in self.workflows],
                         ["qwen_edit", "klein_edit"])
        # Each engine got its own extraction wording.
        self.assertIn("same position, same size",
                      _prompt_of(self.workflows[0]))
        self.assertIn("centred, with a clear margin",
                      _prompt_of(self.workflows[1]))
        info = job["results"][0]
        self.assertEqual(info["stage1_model_key"], "klein_edit")
        self.assertEqual(info["logo_model_key"], "klein_edit")
        self.assertEqual(info["stage1_model_requested"], "qwen_edit")
        self.assertEqual(info["seed"], 7)
        retries = info["stage1_blank_retries"]
        self.assertEqual(len(retries), 1)
        self.assertEqual(retries[0]["model_key"], "qwen_edit")
        self.assertEqual(retries[0]["non_key_fraction"], 0.0)
        self.assertTrue((w.OUTPUT_DIR
                         / retries[0]["intermediate_file"]).is_file())
        self.assertIn("drew a blank screen first", info["caveat"])
        self.assertIn("blank screen", job["message"])
        history = json.loads((w.APP_DATA_DIR / "history.json").read_text())
        self.assertEqual(history[0]["settings"]["logo_model"], "klein_edit")
        self.assertEqual(history[0]["stage1_model_key"], "klein_edit")

    def test_blank_both_engines_then_fresh_seed_produces(self):
        self.fake(_blank(), _blank(), _on_screen())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        self.assertEqual([_engine_of(g) for g in self.workflows],
                         ["qwen_edit", "klein_edit", "qwen_edit"])
        self.assertEqual([_seed_of(g) for g in self.workflows], [7, 7, 8])
        info = job["results"][0]
        self.assertEqual(info["stage1_model_key"], "qwen_edit")
        self.assertEqual(info["seed"], 8)  # the fresh seed produced it
        self.assertEqual(len(info["stage1_blank_retries"]), 2)

    def test_all_blank_fails_truthfully(self):
        self.fake(_blank())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "error", job)
        self.assertEqual(job["results"], [])
        message = job["message"]
        self.assertIn("could not get a logo out of this photo", message)
        self.assertIn("Qwen and Klein", message)
        self.assertIn("drew nothing but the plain bright green screen",
                      message)
        # The old, wrong blame is never reached for a blank stage 1.
        self.assertNotIn("background removal left nothing visible",
                         message)
        self.assertIn("crop the photo tighter", message)
        # Three tries ran (Qwen, Klein, Qwen fresh seed), each kept
        # its blank intermediate, and the message names the last.
        self.assertEqual([_engine_of(g) for g in self.workflows],
                         ["qwen_edit", "klein_edit", "qwen_edit"])
        self.assertEqual([_seed_of(g) for g in self.workflows], [7, 7, 8])
        files = sorted(p.name for p in w.OUTPUT_DIR.iterdir())
        self.assertEqual(len(files), 3)
        self.assertTrue(all(f.endswith("-intermediate.png") for f in files))
        self.assertIn(files[-1], message)
        self.assertEqual(w.load_history(), [])

    def test_missing_other_engine_skips_to_fresh_seed(self):
        w.require_klein = lambda cfg=None: (_ for _ in ()).throw(
            ValueError("Klein is not installed"))
        self.fake(_blank(), _on_screen())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        # No Klein workflow was ever sent; the fresh-seed Qwen retry
        # produced the logo, and the job did not fail over the
        # missing fallback.
        self.assertEqual([_engine_of(g) for g in self.workflows],
                         ["qwen_edit", "qwen_edit"])
        self.assertEqual([_seed_of(g) for g in self.workflows], [7, 8])
        info = job["results"][0]
        self.assertEqual(info["stage1_model_key"], "qwen_edit")
        self.assertEqual(info["seed"], 8)
        self.assertEqual(len(info["stage1_blank_retries"]), 1)

    def test_normal_stage1_takes_the_original_path(self):
        self.fake(_on_screen())
        w._logo_worker(self.job(), self.payload(logo_model="klein_edit"))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        self.assertEqual(len(self.workflows), 1)  # no extra engine calls
        info = job["results"][0]
        self.assertEqual(info["stage1_blank_retries"], [])
        self.assertEqual(info["stage1_model_requested"], "klein_edit")
        self.assertEqual(info["stage1_model_key"], "klein_edit")
        self.assertNotIn("blank screen", job["message"])

    def test_worker_measures_before_stage2(self):
        source = (Path(__file__).resolve().parents[1]
                  / "app" / "wallpaper_app.py").read_text()
        worker = source[source.index("def _logo_worker"):]
        worker = worker[:worker.index("def _unified_worker")]
        self.assertIn("logo_blank_check(image", worker)
        self.assertLess(worker.index("logo_blank_check(image"),
                        worker.index("cut = _cut_out_background"))


class VersionTests(unittest.TestCase):
    def test_version(self):
        root = Path(__file__).resolve().parents[1]
        self.assertEqual(w.VERSION, "2.2.15")
        self.assertIn('Version = "2.2.15"',
                      (root / "windows/Logic.cs").read_text())
        self.assertIn('VERSION="2.2.15"',
                      (root / "windows/build.sh").read_text())


# ---------------------------------------------------------------------------
# Pixel-real colour: the Qwen route's saved lettering is the
# photo's own pixels; the redraw only decides the alpha.
# ---------------------------------------------------------------------------

NAVY = (20, 40, 160)
GOLD = (230, 180, 40)
PALE = (240, 240, 230)
REDRAWN_RED = (198, 40, 28)


def _lettered_source():
    """A photo whose logo carries detail a redraw would lose: a
    navy dot, a pale stroke and a gold square inside the red
    wordmark block."""
    image = Image.new("RGB", SIZE, (24, 22, 30))
    draw = ImageDraw.Draw(image)
    draw.rectangle((60, 30, 139, 89), fill=RED)
    draw.rectangle((80, 50, 85, 55), fill=NAVY)
    draw.rectangle((100, 38, 103, 81), fill=PALE)
    draw.rectangle((120, 60, 129, 69), fill=GOLD)
    return image


def _in_place_stage1():
    """The redraw, in place but simplified: same block, slightly
    different red, and the dot, stroke and square are GONE --
    the gibberish-loss case in miniature."""
    image = Image.new("RGB", SIZE, GREEN)
    ImageDraw.Draw(image).rectangle((60, 30, 139, 89), fill=REDRAWN_RED)
    return image


def _shifted_stage1(dx=5, dy=3):
    """The redraw translated: the block sits (dx, dy) away."""
    image = Image.new("RGB", SIZE, GREEN)
    ImageDraw.Draw(image).rectangle((60 + dx, 30 + dy, 139 + dx, 89 + dy),
                                    fill=REDRAWN_RED)
    return image


def _moved_stage1():
    """The redraw somewhere else entirely: no in-window shift
    can line it up with the photo."""
    image = Image.new("RGB", SIZE, GREEN)
    ImageDraw.Draw(image).rectangle((130, 70, 199, 119), fill=REDRAWN_RED)
    return image


class PixelRealTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE",
                "require_klein", "require_qwen_edit_nodes", "upload_image",
                "run_comfy", "_installed_background_model", "install_config")
        self.old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v)
                                 for k, v in self.old.items()])
        w.OUTPUT_DIR = self.root / "output"
        w.APP_DATA_DIR = self.root / "app-data"
        w.ACTIVE_PROFILE = "12gb"
        w.install_config = lambda: {}
        w.require_klein = lambda cfg=None: True
        w.require_qwen_edit_nodes = lambda: True
        w.upload_image = lambda image, name: name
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
                "image_base64": _b64(_lettered_source()),
                "source_name": "backglass.png", "seed": 7,
                "logo_model": "qwen_edit", "trim_logo": False}
        base.update(extra)
        return base

    def fake(self, *pictures):
        self.workflows = []
        queue = list(pictures)

        def run(workflow, progress, on_step=None, cancel_event=None,
                on_feed=None):
            self.workflows.append(workflow)
            if on_step:
                on_step(2, 4)
            picture = queue.pop(0) if len(queue) > 1 else queue[0]
            return picture.copy()
        w.run_comfy = run

    def final(self, info):
        with Image.open(w.OUTPUT_DIR / info["file"]) as image:
            return image.convert("RGBA").copy()

    def assert_visible_pixels_are(self, info, expected):
        """Every opaque pixel of the saved PNG is the expected
        image's pixel at the same place, byte for byte."""
        final = self.final(info)
        want = expected.convert("RGB")
        fp, wp = final.load(), want.load()
        seen = 0
        for y in range(final.height):
            for x in range(final.width):
                if fp[x, y][3] == 255:
                    seen += 1
                    self.assertEqual(fp[x, y][:3], wp[x, y],
                                     f"pixel ({x}, {y})")
        self.assertGreater(seen, 1000)
        return final

    def test_in_place_redraw_yields_the_photos_own_pixels(self):
        self.fake(_in_place_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["colour_source"], "original")
        self.assertEqual(info["colour_shift_px"], [0, 0])
        self.assertLessEqual(info["colour_align_mae"], w.LOGO_ALIGN_MAE_LIMIT)
        final = self.assert_visible_pixels_are(info, _lettered_source())
        # The detail the redraw dropped is back, from the photo:
        # the navy dot, the pale stroke, the gold square.
        self.assertEqual(final.getpixel((82, 52))[:3], NAVY)
        self.assertEqual(final.getpixel((101, 60))[:3], PALE)
        self.assertEqual(final.getpixel((124, 64))[:3], GOLD)
        # And the block carries the photo's red, not the redraw's.
        self.assertEqual(final.getpixel((70, 40))[:3], RED)
        self.assertIn("photo's own pixels", info["caveat"])
        self.assertNotIn("proofread the spelling", info["caveat"])
        history = json.loads((w.APP_DATA_DIR / "history.json").read_text())
        self.assertEqual(history[0]["colour_source"], "original")

    def test_translated_redraw_is_corrected(self):
        self.fake(_shifted_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["colour_source"], "original")
        self.assertEqual(info["colour_shift_px"], [5, 3])
        self.assertGreater(info["colour_align_mae_zero"],
                           info["colour_align_mae"])
        # The alpha sits where the redraw put the block; the
        # colour under it is the photo's, sampled at the measured
        # offset: final(x) is the source's pixel at (x - shift),
        # byte for byte, and the detail the redraw simplified
        # rides along at its shifted place.
        final = self.final(info)
        source = _lettered_source().convert("RGB")
        fp, sp = final.load(), source.load()
        seen = 0
        for y in range(final.height):
            for x in range(final.width):
                if fp[x, y][3] == 255:
                    seen += 1
                    self.assertEqual(fp[x, y][:3], sp[x - 5, y - 3],
                                     f"pixel ({x}, {y})")
        self.assertGreater(seen, 1000)
        self.assertEqual(final.getpixel((82 + 5, 52 + 3))[:3], NAVY)
        self.assertEqual(final.getpixel((124 + 5, 64 + 3))[:3], GOLD)

    def test_unverifiable_redraw_keeps_redrawn_pixels(self):
        self.fake(_moved_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["colour_source"], "redrawn")
        self.assertGreater(info["colour_align_mae"], w.LOGO_ALIGN_MAE_LIMIT)
        final = self.assert_visible_pixels_are(info, _moved_stage1())
        self.assertEqual(final.getpixel((150, 90))[:3], REDRAWN_RED)
        self.assertIn("could not be verified", info["caveat"])
        self.assertIn("proofread the spelling", info["caveat"])

    def test_klein_route_keeps_redrawn_pixels(self):
        self.fake(_on_screen())
        w._logo_worker(self.job(), self.payload(logo_model="klein_edit",
                                                image_base64=_b64(_source())))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["colour_source"], "redrawn")
        self.assertIsNone(info["colour_shift_px"])
        self.assertIsNone(info["colour_align_mae"])
        self.assertIn("not pixel-exact", info["caveat"])
        self.assertIn("proofread the spelling", info["caveat"])

    def test_alignment_recovers_a_translation(self):
        source = _lettered_source()
        stage1 = Image.new("RGB", SIZE, GREEN)
        block = source.crop((60, 30, 140, 90))
        stage1.paste(block, (63, 32))
        alpha = Image.new("L", SIZE, 0)
        ImageDraw.Draw(alpha).rectangle((63, 32, 142, 91), fill=255)
        found = w.logo_colour_alignment(stage1, source, alpha)
        self.assertEqual(found["shift"], (3, 2))
        self.assertEqual(found["mae"], 0.0)
        self.assertGreater(found["mae_zero"], 0.0)

    def test_alignment_exact_in_place(self):
        source = _lettered_source()
        alpha = Image.new("L", SIZE, 0)
        ImageDraw.Draw(alpha).rectangle((60, 30, 139, 89), fill=255)
        found = w.logo_colour_alignment(source, source, alpha)
        self.assertEqual(found["shift"], (0, 0))
        self.assertEqual(found["mae"], 0.0)

    def test_alignment_too_few_opaque_pixels(self):
        source = _lettered_source()
        alpha = Image.new("L", SIZE, 0)
        ImageDraw.Draw(alpha).rectangle((60, 30, 69, 39), fill=255)
        self.assertIsNone(w.logo_colour_alignment(source, source, alpha))

    def test_route_note_says_which_route_keeps_the_photo(self):
        qwen = w.decide_route(True, "logo", "auto", "", SIZE,
                              options={"logo_model": "qwen_edit"})
        self.assertIn("photo's own pixels", qwen["note"])
        klein = w.decide_route(True, "logo", "auto", "", SIZE,
                               options={"logo_model": "klein_edit"})
        self.assertIn("not pixel-exact", klein["note"])


if __name__ == "__main__":
    unittest.main()
