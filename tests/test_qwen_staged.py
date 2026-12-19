"""Staged Qwen v2 outpaint, on synthetic fixtures only.

ausboss's v2 rules are the whole design: training kept 45-93% of the
frame, extend at most about the picture's own size on one side in
one run, and run it again on the result for more.  A 1440x1799
portrait in the ultrawide canvas keeps 22.6% with 1.71x its width to
invent on each side, which is why one pass kept stretching the
subject toward the edges however the prompt was worded.  These tests
pin the geometry table, prove a frame already inside the rules is
still the old single pass, and run the staged path against a fake
ComfyUI that redraws, erases and tries to re-stretch known content.
No real photo is used anywhere.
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
from PIL import Image, ImageChops, ImageDraw  # noqa: E402
import wallpaper_app as w  # noqa: E402


def _photo(size):
    """Pale striped room, one plain subject block.  No #808080 in it,
    so grey on a canvas can be counted exactly."""
    image = Image.new("RGB", size, (232, 226, 216))
    draw = ImageDraw.Draw(image)
    for y in range(0, size[1], 18):
        draw.line([(0, y), (size[0], y)], fill=(218, 211, 200), width=4)
    draw.rectangle([size[0] * 0.35, size[1] * 0.20,
                    size[0] * 0.65, size[1] * 0.83], fill=(150, 40, 50))
    return image


def _grey_fraction(image):
    mask = None
    for channel in image.split():
        equal = channel.point([255 if v == 128 else 0 for v in range(256)])
        mask = equal if mask is None else ImageChops.multiply(mask, equal)
    return mask.histogram()[255] / (image.width * image.height)


class _FakeQwen:
    """A model that fills the grey, redraws the known picture a
    little darker (as Qwen does), and lets a hook misbehave."""

    def __init__(self, plan, hook=None):
        self.plan, self.hook = plan, hook
        self.canvases, self.workflows, self.step_callbacks = [], [], []

    def upload(self, image, name):
        self.canvases.append(image.copy())
        return name

    def run(self, workflow, progress, on_step=None, cancel_event=None,
            on_feed=None):
        index = len(self.workflows)
        self.workflows.append(workflow)
        self.step_callbacks.append(on_step)
        canvas = self.canvases[-1]
        known = self.plan["stages"][index]["known_placement"]
        generated = Image.new("RGB", canvas.size, (214, 208, 198))
        draw = ImageDraw.Draw(generated)
        for y in range(3, canvas.height, 18):
            draw.line([(0, y), (canvas.width, y)],
                      fill=(202, 196, 186), width=3)
        generated.paste(canvas.crop((known.x, known.y,
                                     known.right, known.bottom)),
                        (known.x, known.y))
        generated = generated.point(lambda v: max(0, v - 7))
        if self.hook:
            self.hook(generated, index, known)
        if on_step:
            on_step(13, 25)
        return generated

    def install(self, test):
        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        test.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image, w.run_comfy = self.upload, self.run
        return self


# (full, safe) stage counts.  3840/2560/1920 share a Qwen canvas, so
# they share a plan; the final file never decides the staging.
TABLE = {
    (1440, 1799): {"iphone": (1, 1), "ipad": (1, 1), "ultrawide": (2, 2),
                   "mac": (1, 1), "3840": (1, 2), "2560": (1, 2),
                   "1920": (1, 2)},
    (800, 1200): {"iphone": (1, 1), "ipad": (1, 1), "ultrawide": (3, 3),
                  "mac": (2, 2), "3840": (2, 2), "2560": (2, 2),
                  "1920": (2, 2)},
    (1920, 1080): {"iphone": (2, 2), "ipad": (2, 2), "ultrawide": (1, 1),
                   "mac": (1, 1), "3840": (1, 1), "2560": (1, 1),
                   "1920": (1, 1)},
    (1000, 1000): {"iphone": (2, 2), "ipad": (1, 1), "ultrawide": (2, 2),
                   "mac": (1, 1), "3840": (1, 1), "2560": (1, 1),
                   "1920": (1, 1)},
}


class GeometryTests(unittest.TestCase):
    def test_stage_table(self):
        for source, presets in TABLE.items():
            for preset, counts in presets.items():
                for mode, wanted in zip(("full", "safe"), counts):
                    plan = w.qwen_outpaint_plan(source, preset, mode)
                    self.assertEqual(plan["stage_count"], wanted,
                                     (source, preset, mode,
                                      plan["kept_fraction"]))
        # The shapes behind the table, said plainly.  An ordinary
        # 1440x1799 portrait is untouched on iPhone/iPad/Mac; a
        # taller 2:3 portrait keeps only 43% of the Mac frame, so
        # Mac stages for it -- the rules decide, not the preset.
        self.assertAlmostEqual(
            w.qwen_outpaint_plan((800, 1200), "mac", "full")["kept_fraction"],
            0.431, places=3)
        # Safe's slightly different canvas drops 1440x1799 on 16:9
        # from 45.1% to 44.9%, across the training floor.
        self.assertGreater(
            w.qwen_outpaint_plan((1440, 1799), "3840", "full")["kept_fraction"],
            0.45)
        self.assertLess(
            w.qwen_outpaint_plan((1440, 1799), "3840", "safe")["kept_fraction"],
            0.45)

    def test_ultrawide_retest_shape_is_two_stages_not_three(self):
        plan = w.qwen_outpaint_plan((1440, 1799), "ultrawide", "full")
        self.assertEqual(plan["placement"], w.Placement(966, 0, 564, 704))
        self.assertAlmostEqual(plan["kept_fraction"], 0.226, places=3)
        self.assertEqual(plan["stage_count"], 2)
        self.assertEqual(plan["rects"][1], w.Placement(655, 0, 1186, 704))
        self.assertEqual([s["canvas_size"] for s in plan["stages"]],
                         [(1728, 1024), (2496, 704)])
        for stage in plan["stages"]:        # about 47.5% each
            self.assertAlmostEqual(stage["rect_kept_fraction"], 0.475,
                                   delta=0.002)
            self.assertGreaterEqual(stage["kept_fraction"], 0.45)
        self.assertEqual(plan["stages"][0]["side_extensions"],
                         {"left": 311, "right": 311, "top": 0, "bottom": 0})
        self.assertEqual(plan["stages"][1]["side_extensions"],
                         {"left": 655, "right": 655, "top": 0, "bottom": 0})

    def test_single_sided_rule_catches_what_area_misses(self):
        # Square on iPhone keeps 45.9% -- inside the area floor --
        # but the top alone is 1.18x the photo's height.
        plan = w.qwen_outpaint_plan((1000, 1000), "iphone", "full")
        self.assertGreater(plan["kept_fraction"], 0.45)
        self.assertEqual(plan["stage_count"], 2)
        for stage in plan["stages"]:
            self.assertLessEqual(stage["side_extensions"]["top"],
                                 stage["known_rect"].height)
            self.assertEqual(stage["side_extensions"]["bottom"], 0)

    def test_sweep_nested_minimal_and_inside_both_rules(self):
        sources = list(TABLE) + [(900, 1600), (4032, 3024),
                                 (600, 2400), (3000, 800)]
        for source in sources:
            for preset in w.QWEN_SIZES:
                for mode in ("full", "safe"):
                    plan = w.qwen_outpaint_plan(source, preset, mode)
                    frame, photo = plan["frame_size"], plan["placement"]
                    count, rects = plan["stage_count"], plan["rects"]
                    where = (source, preset, mode)
                    self.assertEqual(rects[0], photo, where)
                    self.assertEqual(rects[-1],
                                     w.Placement(0, 0, frame[0], frame[1]),
                                     where)
                    self.assertGreaterEqual(
                        plan["kept_fraction"] ** (1.0 / count), 0.45 - 1e-9,
                        where)
                    if count > 1:   # fewest: one fewer breaks a rule
                        fewer = w._qwen_stage_rects(photo, frame, count - 1)
                        area_ok = (plan["kept_fraction"]
                                   ** (1.0 / (count - 1)) >= 0.45 - 1e-12)
                        sides_ok = all(
                            max(e["left"], e["right"]) <= known.width
                            and max(e["top"], e["bottom"]) <= known.height
                            for known, target in zip(fewer, fewer[1:])
                            for e in [w._qwen_side_extensions(known, target)])
                        self.assertFalse(area_ok and sides_ok, where)
                    for known, rect in zip(rects, rects[1:]):
                        self.assertLessEqual(rect.x, known.x, where)
                        self.assertLessEqual(rect.y, known.y, where)
                        self.assertGreaterEqual(rect.right, known.right, where)
                        self.assertGreaterEqual(rect.bottom, known.bottom,
                                                where)
                    for rect in rects:
                        if photo.width == frame[0]:     # touching axis
                            self.assertEqual((rect.x, rect.width),
                                             (0, frame[0]), where)
                        if photo.height == frame[1]:
                            self.assertEqual((rect.y, rect.height),
                                             (0, frame[1]), where)
                        if photo.bottom == frame[1]:    # bottom anchor
                            self.assertEqual(rect.bottom, frame[1], where)
                        if photo.x and frame[0] - photo.right:
                            # Pro-rata margins: centred stays centred.
                            self.assertLessEqual(
                                abs(rect.x - (frame[0] - rect.right)), 2, where)
                    for stage in plan["stages"]:
                        extensions = stage["side_extensions"]
                        known = stage["known_rect"]
                        self.assertLessEqual(
                            max(extensions["left"], extensions["right"]),
                            known.width, where)
                        self.assertLessEqual(
                            max(extensions["top"], extensions["bottom"]),
                            known.height, where)
                        # Integer rectangles can sit a pixel under the
                        # continuous 45% plan; never meaningfully under.
                        self.assertGreaterEqual(stage["rect_kept_fraction"],
                                                0.449, where)
                        canvas = stage["canvas_size"]
                        self.assertEqual((canvas[0] % 32, canvas[1] % 32),
                                         (0, 0), where)
                    self.assertEqual(plan["stages"][-1]["canvas_size"], frame,
                                     where)
                    for stage in plan["stages"][:-1]:
                        canvas, rect = stage["canvas_size"], stage["rect"]
                        self.assertLessEqual(
                            abs(canvas[0] * canvas[1]
                                / (frame[0] * frame[1]) - 1), 0.06, where)
                        self.assertLessEqual(
                            abs((canvas[0] / canvas[1])
                                / (rect.width / rect.height) - 1), 0.02, where)

    def test_no_setting_reaches_the_stage_count(self):
        self.assertNotIn("stages", w.SETTINGS_KEYS)
        self.assertNotIn("qwen_stages", w.SETTINGS_KEYS)
        with self.assertRaises(ValueError):
            w.qwen_outpaint_plan((800, 1200), "ultrawide", "full", stages=0)


class OneStageRegressionTests(unittest.TestCase):
    def test_inside_the_rules_is_the_old_single_pass(self):
        source = _photo((1000, 1000))
        plan = w.qwen_outpaint_plan(source.size, "1920", "full")
        self.assertEqual(plan["stage_count"], 1)
        fake = _FakeQwen(plan).install(self)
        events = []
        prompt = w.qwen_prompt("quiet room")
        image, info = w.generate_qwen_one(
            source, "1920", "full", prompt, 42, 25, False,
            lambda m, s=None: events.append((m, dict(s or {}))))
        self.assertEqual(len(fake.workflows), 1)
        # Bit-identical canvas to the old qwen_canvas, the old
        # workflow at the base seed, the old final rectangle.
        canvas, placement = w.qwen_canvas(source, "1920", "full")
        self.assertEqual(fake.canvases[0].tobytes(), canvas.tobytes())
        name = fake.workflows[0]["5"]["inputs"]["image"]
        self.assertEqual(fake.workflows[0],
                         w.build_qwen_workflow(name, prompt, 42, 25))
        p = w.aligned_placement(placement, canvas.size, (1920, 1080))
        self.assertEqual(info["source_placement"],
                         {"x": p.x, "y": p.y, "width": p.width,
                          "height": p.height})
        self.assertEqual(image.size, (1920, 1080))
        self.assertEqual(info["outpaint_passes"], 1)
        self.assertEqual(len(info["qwen_stages"]), 1)
        self.assertIsNone(info["qwen_stages"][0]["seam_treatment"]["known"])
        self.assertIn("one whole-scene", info["outpaint_method"])
        self.assertEqual(info["native_generation_resolution"], [1760, 992])
        self.assertIn("one stage", events[0][0])
        self.assertEqual(events[0][1]["phase"], "planned")
        self.assertIn("whole-scene pass", events[1][0])


class StagedEndToEndTests(unittest.TestCase):
    def test_two_stages_protect_known_content_and_the_photo(self):
        source = _photo((1440, 1799))
        plan = w.qwen_outpaint_plan(source.size, "ultrawide", "full")

        def hook(generated, index, known):
            draw = ImageDraw.Draw(generated)
            if index == 0:
                # Stage 1's completion: a plain teal object in the
                # new room, clear of both seams.
                draw.rectangle([120, 420, 200, 600], fill=(0, 140, 140))
            else:
                # Stage 2 misbehaves exactly as one pass did: it
                # erases that completion and stretches subject
                # colour out of the known picture's edge.
                draw.rectangle([known.x + 50, 250, known.x + 180, 450],
                               fill=(207, 201, 191))
                draw.rectangle([known.x, 300, known.x + 300, 360],
                               fill=(150, 40, 50))

        fake = _FakeQwen(plan, hook).install(self)
        events = []
        prompt = w.qwen_prompt("quiet room")
        image, info = w.generate_qwen_one(
            source, "ultrawide", "full", prompt, 42, 25, False,
            lambda m, s=None: events.append((m, dict(s or {}))))

        self.assertEqual(len(fake.workflows), 2)
        self.assertEqual([c.size for c in fake.canvases],
                         [(1728, 1024), (2496, 704)])
        self.assertEqual([x["7"]["inputs"]["seed"] for x in fake.workflows],
                         [42, 42 + 1009])
        for workflow, stage in zip(fake.workflows, plan["stages"]):
            self.assertEqual(workflow["6"]["inputs"]["prompt"], prompt)
            self.assertEqual(workflow["7"]["inputs"]["steps"], 25)
            self.assertNotIn("SetLatentNoiseMask",
                             [n["class_type"] for n in workflow.values()])
        for canvas, stage in zip(fake.canvases, plan["stages"]):
            self.assertAlmostEqual(_grey_fraction(canvas),
                                   1 - stage["kept_fraction"], delta=0.002)
        # Stage 2 was handed the real photo and stage 1's completion,
        # not a redraw of either.
        self.assertEqual(fake.canvases[1].getpixel((1248, 352)),
                         (150, 40, 50))
        marker = fake.canvases[1].getpixel((765, 350))
        self.assertGreater(marker[1] - marker[0], 80, marker)

        self.assertEqual(image.size, (3754, 1056))
        # The photo lands on the one-pass rectangle, staged or not,
        # and is pixel-exact beyond the v4 feather.
        self.assertEqual(info["source_placement"],
                         {"x": 1452, "y": 0, "width": 850, "height": 1056})
        p = w.Placement(1452, 0, 850, 1056)
        feather = info["seam_treatment"]["interior_feather_px"]
        real = source.resize((p.width, p.height), Image.LANCZOS)
        self.assertEqual(
            image.crop((p.x + feather, 0, p.right - feather, p.height)
                       ).tobytes(),
            real.crop((feather, 0, p.width - feather, p.height)).tobytes())
        # Stage 1's completion survived stage 2 erasing it.
        marker = image.getpixel((1140, 520))
        self.assertGreater(marker[1] - marker[0], 80, marker)

        self.assertEqual(info["outpaint_passes"], 2)
        self.assertAlmostEqual(info["qwen_kept_fraction"], 0.226, places=3)
        self.assertEqual(info["native_generation_resolution"], [2496, 704])
        self.assertEqual([s["canvas_resolution"] for s in info["qwen_stages"]],
                         [[1728, 1024], [2496, 704]])
        self.assertEqual([s["seed"] for s in info["qwen_stages"]],
                         [42, 1051])
        self.assertIsNone(info["qwen_stages"][0]["seam_treatment"]["known"])
        self.assertTrue(info["qwen_stages"][1]["seam_treatment"]["known"]
                        ["tone_match"]["applied"])
        json.dumps(info)                    # the sidecar, whole

        # Progress knew the total before the first sampler step.
        self.assertIn("22.6%", events[0][0])
        self.assertIn("2 stages", events[0][0])
        self.assertIn("takes longer", events[0][0])
        self.assertEqual(events[0][1], {"passes_total": 2, "pass_current": 0,
                                        "stage_current": 0, "stage_total": 2,
                                        "step": 0, "steps": 25,
                                        "phase": "planned",
                                        "model_key": "qwen_outpaint",
                                        "qwen_variant": "current",
                                        "step_progress": False})
        self.assertEqual([s["pass_completed"] for _, s in events
                          if "pass_completed" in s], [1, 2])
        self.assertTrue(all(s["passes_total"] == 2 for _, s in events))
        # A late step from stage 1 still writes stage 1's state.
        fake.step_callbacks[0](25, 25)
        self.assertEqual(events[-1][1]["pass_current"], 1)
        self.assertIn("stage 1 of 2", events[-1][0])

        # History keeps its old schema: final native size, no stages.
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        entry = w.record_history(dict(info, file="result.png",
                                      kind="extend", output="ultrawide",
                                      seed=42, prompt=prompt),
                                 {"prompt": "quiet room"},
                                 data_dir=Path(tmp.name))
        self.assertEqual(entry["native_generation_resolution"], [2496, 704])
        self.assertNotIn("qwen_stages", entry)
        self.assertNotIn("qwen_kept_fraction", entry)

    def test_three_stages_each_protect_the_last(self):
        # The seam itself is proved above at full size; here a hard
        # paste stands in for it so the three-stage loop, seeds and
        # composite order can be counted without minutes of Python.
        source = _photo((800, 1200))
        plan = w.qwen_outpaint_plan(source.size, "ultrawide", "full")
        self.assertEqual(plan["stage_count"], 3)
        fake = _FakeQwen(plan).install(self)
        composites = []
        old = w.composite_photo_back
        self.addCleanup(lambda: setattr(w, "composite_photo_back", old))

        def hard(frame, photo, placement, interior_redrawn=False,
                 repair_px=None, join_texture=False):
            composites.append((frame.size, placement, interior_redrawn))
            frame = frame.copy()
            frame.paste(photo, (placement.x, placement.y))
            return frame, {"method": "test hard paste",
                           "interior_feather_px": 0}

        w.composite_photo_back = hard
        image, info = w.generate_qwen_one(
            source, "ultrawide", "full", w.qwen_prompt("quiet room"),
            7, 25, True, lambda m, s=None: None)
        self.assertEqual(len(fake.workflows), 3)
        self.assertEqual([x["7"]["inputs"]["seed"] for x in fake.workflows],
                         [7, 1016, 2025])
        self.assertEqual(info["outpaint_passes"], 3)
        # Staged 7680 is still a Lanczos final sizing of the final
        # native stage, photo on its aligned rectangle.
        self.assertEqual(image.size, (7680, 2160))
        self.assertEqual(info["native_generation_resolution"], [2496, 704])
        self.assertFalse(info["native_7680_generation"])
        p = w.aligned_placement(plan["placement"], (2496, 704), (7680, 2160))
        self.assertEqual(info["source_placement"],
                         {"x": p.x, "y": p.y, "width": p.width,
                          "height": p.height})
        # Stage 1: original.  Stages 2 and 3: known, then original.
        self.assertEqual(len(composites), 5)
        self.assertTrue(all(redrawn for _, _, redrawn in composites))
        self.assertEqual(
            [s["seam_treatment"]["known"] is None
             for s in info["qwen_stages"]], [True, False, False])

    def test_cancel_before_and_after_a_composite(self):
        source = _photo((800, 1200))
        plan = w.qwen_outpaint_plan(source.size, "1920", "safe")
        self.assertEqual(plan["stage_count"], 2)
        fake = _FakeQwen(plan).install(self)
        cancel = threading.Event()
        cancel.set()
        with self.assertRaises(w.GenerationCancelled):
            w.generate_qwen_one(source, "1920", "safe", "x", 1, 25, False,
                                lambda m, s=None: None, cancel_event=cancel)
        self.assertEqual(fake.workflows, [])

        cancel = threading.Event()
        events = []
        real_run = fake.run

        def cancel_during(*args, **kw):
            generated = real_run(*args, **kw)
            cancel.set()        # lands while the composite runs
            return generated

        w.run_comfy = cancel_during
        with self.assertRaises(w.GenerationCancelled):
            w.generate_qwen_one(
                source, "1920", "safe", "x", 1, 25, False,
                lambda m, s=None: events.append((m, dict(s or {}))),
                cancel_event=cancel)
        self.assertEqual(len(fake.workflows), 1)   # never stage 2
        self.assertFalse(any("pass_completed" in s for _, s in events))


class ProgressTests(unittest.TestCase):
    def test_tracker_counts_candidates_times_stages(self):
        w.JOBS["staged-progress"] = {"status": "running", "message": ""}
        self.addCleanup(lambda: w.JOBS.pop("staged-progress", None))
        tracker = w.ProgressTracker("staged-progress", candidates=2)
        tracker.update("planned", {"passes_total": 2, "pass_current": 0,
                                   "step": 0, "steps": 25,
                                   "phase": "planned",
                                   "step_progress": False})
        self.assertEqual(tracker.snapshot()["passes_overall"], 4)
        self.assertEqual(tracker.snapshot()["percent"], 0.0)
        tracker.update("stage 1", {"passes_total": 2, "pass_current": 1,
                                   "step": 25, "steps": 25,
                                   "phase": "generating",
                                   "step_progress": True,
                                   "pass_completed": 1})
        self.assertEqual(tracker.snapshot()["percent"], 25.0)
        tracker.update("stage 2", {"passes_total": 2, "pass_current": 2,
                                   "step": 0, "steps": 25,
                                   "phase": "generating",
                                   "step_progress": False})
        self.assertEqual(tracker.snapshot()["pass_current"], 2)
        self.assertEqual(tracker.snapshot()["percent"], 25.0)


class OomRetryTests(unittest.TestCase):
    def test_oom_reruns_the_whole_candidate_in_safe(self):
        # The existing caller retry, with a staged plan behind it:
        # Safe is replanned from its own canvas, and a payload asking
        # for a stage count is ignored -- there is no such setting.
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE", "PRESETS",
                "resolve_wallpaper_model", "installed_modes",
                "generate_qwen_one")
        old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.OUTPUT_DIR = Path(tmp.name)
        w.APP_DATA_DIR = Path(tmp.name) / "app-data"
        w.ACTIVE_PROFILE, w.PRESETS = "16gb", w.PRESETS_16GB
        w.resolve_wallpaper_model = lambda key=None, *a, **kw: {
            "key": "qwen_outpaint", "engine": "qwen", "label": "Qwen",
            "installed": True, "installer_toggle": "Qwen 2.1 Outpaint"}
        w.installed_modes = lambda cfg=None: {"wallpaper": True}
        calls = []

        def fake_generate(source, preset, mode, prompt, seed, steps,
                          ultrawide_7680, progress, model=None,
                          cancel_event=None, **kw):
            # No stages from the payload (there is no such setting);
            # the composer's Placement choice is one, and a payload
            # without it arrives as None (whole-photo).
            self.assertEqual(set(kw), {"state_out", "placement_spec"})
            self.assertIsNone(kw["placement_spec"])
            plan = w.qwen_outpaint_plan(source.size, preset, mode)
            calls.append((mode, plan["stage_count"], plan["frame_size"]))
            if len(calls) == 1:
                raise RuntimeError("CUDA out of memory")
            return Image.new("RGB", (64, 64)), {
                "preset": preset, "mode": mode,
                "native_generation_resolution": list(plan["frame_size"]),
                "final_file_resolution": [64, 64],
                "outpaint_passes": plan["stage_count"],
                "model_key": "qwen_outpaint"}

        w.generate_qwen_one = fake_generate
        w.JOBS["staged-job"] = {"status": "running", "message": "",
                                "results": []}
        w.CANCEL_EVENTS["staged-job"] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop("staged-job", None),
                                 w.CANCEL_EVENTS.pop("staged-job", None)))
        buffer = io.BytesIO()
        _photo((1440, 1799)).save(buffer, "PNG")
        w._job_worker("staged-job", {
            "preset": "ultrawide", "prompt": "quiet room", "seed": 5,
            "stages": 1,
            "image_base64": base64.b64encode(buffer.getvalue()).decode()})
        self.assertEqual(w.JOBS["staged-job"]["status"], "done",
                         w.JOBS["staged-job"])
        self.assertEqual(calls, [("full", 2, (2496, 704)),
                                 ("safe", 2, (1920, 544))])
        self.assertEqual(w.JOBS["staged-job"]["results"][0]
                         ["oom_fallback_from"], "full")


if __name__ == "__main__":
    unittest.main()
