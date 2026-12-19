"""Plain-background repetition check, on synthetic fixtures only.

The real failure was a square studio photo bottom-anchored on
iPhone: two stages keeping about 68% each, inside the LoRA's
training range, and the photo's one soft light band repeated into
soft stripes and fake panes above the head.  No real photo is used
here.  These tests pin the triple gate -- near-plain photo beside
the side, soft generated side, at least two prominent median-profile
bands -- against the scenes it must never second-guess (windows,
siding, doors, carpet, clean and S-shaped gradients, one soft band,
a continued subject), and the retry bookkeeping around it: bounded,
deterministic, disclosed, cancel-safe, and byte-for-byte the old
path when nothing trips.
"""

import base64
import io
import json
import math
import random
import sys
import tempfile
import threading
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw, ImageFilter  # noqa: E402
import wallpaper_app as w  # noqa: E402

PLACEMENT = w.Placement(0, 600, 800, 800)


def _gradient(size=(800, 600), top=(150, 140, 175), bottom=(225, 185, 168),
              bands=(), curve=None):
    image = Image.new("RGB", size)
    draw = ImageDraw.Draw(image)
    for y in range(size[1]):
        t = y / max(1, size[1] - 1)
        if curve:
            t = curve(t)
        colour = [top[c] + (bottom[c] - top[c]) * t for c in range(3)]
        for centre, amplitude, width in bands:
            glow = amplitude * math.exp(-((y - centre) / width) ** 2)
            colour[0] += glow
            colour[1] += glow * 0.25
            colour[2] -= glow * 0.20
        draw.line([(0, y), (size[0], y)],
                  fill=tuple(max(0, min(255, round(v))) for v in colour))
    return image


def _plain_photo():
    photo = _gradient((800, 800), top=(185, 155, 170),
                      bottom=(238, 192, 168))
    draw = ImageDraw.Draw(photo)
    draw.ellipse([300, 30, 500, 300], fill=(74, 54, 44))    # head and hair
    draw.rectangle([280, 280, 530, 800], fill=(60, 58, 66))
    return photo


def _windows(size=(800, 600)):
    image = Image.new("RGB", size, (172, 166, 160))
    draw = ImageDraw.Draw(image)
    for row in range(0, size[1], 190):
        for col in range(0, size[0], 195):
            x, y = col + 35, row + 35
            draw.rectangle([x, y, x + 150, y + 140], fill=(88, 118, 150),
                           outline=(38, 38, 44), width=8)
            draw.line([(x + 75, y), (x + 75, y + 140)],
                      fill=(38, 38, 44), width=6)
            draw.line([(x, y + 70), (x + 150, y + 70)],
                      fill=(38, 38, 44), width=6)
    return image


def _siding(size=(800, 600)):
    image = Image.new("RGB", size, (192, 186, 176))
    draw = ImageDraw.Draw(image)
    for y in range(0, size[1], 48):
        draw.rectangle([0, y, size[0], y + 10], fill=(128, 122, 115))
    return image


def _doors(size=(800, 600)):
    image = Image.new("RGB", size, (202, 196, 186))
    draw = ImageDraw.Draw(image)
    for x in range(0, size[0], 160):
        draw.rectangle([x + 18, 60, x + 132, size[1]],
                       outline=(70, 64, 58), width=9)
        draw.rectangle([x + 38, 100, x + 112, 300],
                       outline=(96, 88, 80), width=6)
        draw.rectangle([x + 38, 340, x + 112, size[1] - 30],
                       outline=(96, 88, 80), width=6)
    draw.rectangle([0, 0, size[0], 42], fill=(232, 230, 222))
    return image


def _carpet(size=(800, 600), bands=()):
    rng = random.Random(11)
    image = _gradient(size, top=(138, 108, 88), bottom=(128, 100, 82),
                      bands=bands)
    pixels = image.load()
    for y in range(size[1]):
        for x in range(size[0]):
            noise = rng.randint(-38, 38)
            r, g, b = pixels[x, y]
            pixels[x, y] = (max(0, min(255, r + noise)),
                            max(0, min(255, g + noise // 2)),
                            max(0, min(255, b + noise // 3)))
    return image


def _frame(generated, photo=None):
    photo = photo or _plain_photo()
    frame = Image.new("RGB", (800, 1400))
    frame.paste(generated, (0, 0))
    frame.paste(photo, (0, 600))
    return frame, photo


def _assess(generated, photo=None):
    frame, photo = _frame(generated, photo)
    return w._qwen_repetition_assessment(frame, photo, PLACEMENT)


BANDED = ((110, 48, 48), (310, 48, 48), (500, 38, 45))


class DetectorTests(unittest.TestCase):
    def test_repeated_soft_bands_over_plain_photo_flagged(self):
        reading = _assess(_gradient(bands=BANDED))
        top = reading["sides"]["top"]
        self.assertTrue(reading["flagged"], reading)
        self.assertTrue(top["photo_plain"] and top["generated_soft"])
        self.assertGreaterEqual(top["bands"]["qualifying"], 2)
        json.dumps(reading)

    def test_repeated_dark_bands_flagged_too(self):
        bands = tuple((y, -46, 46) for y in (120, 320, 510))
        self.assertTrue(_assess(_gradient(bands=bands))["flagged"])

    def test_clean_steep_and_s_shaped_gradients_not_flagged(self):
        cases = [
            _gradient(),
            _gradient(top=(70, 68, 96), bottom=(240, 198, 170)),
            _gradient(curve=lambda t: 1 / (1 + math.exp(-(t - 0.5) * 12))),
            _gradient(curve=lambda t: t ** 2.4),
            _gradient(curve=math.sqrt),
        ]
        for image in cases:
            self.assertFalse(_assess(image)["flagged"])

    def test_one_soft_band_is_not_repetition(self):
        reading = _assess(_gradient(bands=((300, 48, 55),)))
        self.assertFalse(reading["flagged"], reading)

    def test_continued_subject_and_shadow_not_flagged(self):
        image = _gradient()
        draw = ImageDraw.Draw(image)
        draw.rectangle([340, 240, 465, 600], fill=(74, 54, 44))
        self.assertFalse(_assess(image)["flagged"])
        image = _gradient()
        ImageDraw.Draw(image).ellipse([40, 80, 300, 680],
                                      fill=(128, 122, 160))
        self.assertFalse(_assess(image.filter(
            ImageFilter.GaussianBlur(18)))["flagged"])

    def test_legitimate_windows_siding_doors_carpet_not_flagged(self):
        cases = [
            (_windows(), _windows((800, 800))),
            (_siding(), _siding((800, 800))),
            (_doors(), _doors((800, 800))),
            (_carpet(bands=BANDED), _carpet((800, 800))),
        ]
        for generated, photo in cases:
            reading = _assess(generated, photo)
            self.assertFalse(reading["flagged"], reading)
            self.assertFalse(reading["sides"]["top"]["photo_plain"], reading)

    def test_sharp_architecture_over_plain_photo_not_second_guessed(self):
        # The check is for soft invented panes, not for policing what
        # a room may contain: crisp frames switch it off.
        reading = _assess(_windows())
        self.assertFalse(reading["flagged"], reading)
        self.assertFalse(reading["sides"]["top"]["generated_soft"])

    def test_sky_doorway_hallway_and_studio_not_flagged(self):
        # Featureless sky with offset soft clouds: the vertical case
        # that already works, and must keep working untouched.
        sky = _gradient(top=(105, 135, 190), bottom=(190, 205, 225))
        draw = ImageDraw.Draw(sky)
        for x, y in ((60, 90), (420, 180), (150, 320), (520, 430)):
            draw.ellipse([x, y, x + 260, y + 55], fill=(235, 240, 248))
        photo = _gradient((800, 800), top=(150, 180, 215),
                          bottom=(120, 130, 110))
        ImageDraw.Draw(photo).rectangle([330, 250, 470, 800],
                                        fill=(70, 65, 60))
        reading = _assess(sky.filter(ImageFilter.GaussianBlur(14)), photo)
        self.assertFalse(reading["flagged"], reading)
        self.assertTrue(reading["sides"]["top"]["photo_plain"])
        # One doorway: mostly plain wall in the photo, but the drawn
        # frame and rails are sharp, so the soft gate switches off.
        photo = Image.new("RGB", (800, 800), (205, 198, 188))
        draw = ImageDraw.Draw(photo)
        draw.rectangle([300, 40, 520, 800], outline=(65, 58, 52), width=14)
        draw.rectangle([330, 80, 490, 420], outline=(95, 86, 78), width=8)
        draw.rectangle([330, 460, 490, 760], outline=(95, 86, 78), width=8)
        generated = Image.new("RGB", (800, 600), (210, 203, 193))
        draw = ImageDraw.Draw(generated)
        draw.rectangle([300, 0, 520, 600], outline=(65, 58, 52), width=14)
        for y in range(0, 600, 180):
            draw.line([(0, y), (800, y)], fill=(170, 162, 152), width=8)
        self.assertFalse(_assess(generated, photo)["flagged"])
        # A hallway photo is busy beside the seam whatever is drawn.
        photo = Image.new("RGB", (800, 800), (200, 194, 184))
        draw = ImageDraw.Draw(photo)
        for i in range(5):
            x = i * 90
            draw.line([(x, 0), (350, 350)], fill=(90, 84, 78), width=6)
            draw.line([(800 - x, 0), (450, 350)], fill=(90, 84, 78), width=6)
            draw.rectangle([x, 60 + i * 20, x + 16, 800], fill=(80, 74, 68))
            draw.rectangle([784 - x, 60 + i * 20, 800 - x, 800],
                           fill=(80, 74, 68))
        reading = _assess(_gradient(bands=BANDED), photo)
        self.assertFalse(reading["flagged"], reading)
        self.assertFalse(reading["sides"]["top"]["photo_plain"])
        # Clean studio backdrop, subject and all.
        self.assertFalse(_assess(_gradient(top=(176, 150, 176),
                                           bottom=(205, 168, 168)))["flagged"])

    def test_small_extension_is_not_eligible(self):
        photo = _plain_photo()
        frame = Image.new("RGB", (800, 950))
        frame.paste(_gradient((800, 150), bands=((40, 50, 20),
                                                  (110, 50, 20))), (0, 0))
        frame.paste(photo, (0, 150))
        reading = w._qwen_repetition_assessment(
            frame, photo, w.Placement(0, 150, 800, 800))
        self.assertFalse(reading["flagged"])
        self.assertFalse(reading["sides"]["top"]["eligible"])


class _Once:
    """Stand-in for one whole candidate, returning queued tops."""

    def __init__(self, tops, stages=2, hook=None):
        self.tops, self.stages, self.hook = list(tops), stages, hook
        self.calls = []

    def __call__(self, source, preset, mode, prompt, seed, steps, ultra,
                 progress, model=None, cancel_event=None, stages=None,
                 state_out=None, announce_plan=True, placement_spec=None):
        index = len(self.calls)
        self.calls.append({"prompt": prompt, "seed": seed,
                           "stages": stages,
                           "announce_plan": announce_plan})
        top = self.tops[min(index, len(self.tops) - 1)]
        frame, _ = _frame(top, source.resize((800, 800)))
        if state_out is not None:
            state_out.clear()
            state_out.update({"attempt": index + 1})
        if self.hook:
            self.hook(index)
        return frame, {
            "source_placement": {"x": 0, "y": 600, "width": 800,
                                 "height": 800},
            "qwen_stages": [{"stage": i + 1}
                            for i in range(stages or self.stages)],
            "passes": stages or self.stages,
            "outpaint_passes": stages or self.stages,
            "prompt_sent": prompt, "model_key": "qwen_v2_training_prompt"}


class RetryTests(unittest.TestCase):
    def run_qwen(self, once, prompt=None, seed=42, model=None,
                 cancel=None, state=None, events=None):
        old = w._generate_qwen_once
        self.addCleanup(lambda: setattr(w, "_generate_qwen_once", old))
        w._generate_qwen_once = once
        return w.generate_qwen_one(
            _plain_photo(), "iphone", "full",
            w.QWEN_TRIGGER if prompt is None else prompt, seed, 25, False,
            lambda m, s=None: (events.append((m, dict(s or {})))
                               if events is not None else None),
            model=model or {"key": "qwen_v2_training_prompt",
                            "qwen_variant": "training"},
            cancel_event=cancel, state_out=state)

    def test_clean_first_attempt_is_the_old_path_once(self):
        # 1.6.4: this plain square gets the Scene sentence and the
        # one-stage exception from the first attempt; a clean frame
        # is still exactly one generation, no retry.
        once = _Once([_gradient()])
        _, info = self.run_qwen(once)
        self.assertEqual(len(once.calls), 1)
        self.assertEqual(once.calls[0]["prompt"],
                         w.QWEN_TRIGGER + " " + w.REPETITION_QC_SCENE)
        self.assertEqual(once.calls[0]["stages"], 1)
        self.assertEqual((info["passes"], info["outpaint_passes"]), (1, 1))
        self.assertEqual(info["repetition_qc"]["retries_used"], 0)

    def test_flagged_then_clean_derived_seed_scene_and_state(self):
        once = _Once([_gradient(bands=BANDED), _gradient()])
        state, events = {}, []
        _, info = self.run_qwen(once, state=state, events=events)
        self.assertEqual([c["seed"] for c in once.calls],
                         [42, 42 + w.REPETITION_QC_SEED_STEP])
        self.assertEqual(once.calls[1]["prompt"],
                         w.QWEN_TRIGGER + " " + w.REPETITION_QC_SCENE)
        self.assertEqual([c["announce_plan"] for c in once.calls],
                         [True, False])
        qc = info["repetition_qc"]
        self.assertEqual((qc["attempts_run"], qc["chosen_attempt"],
                          qc["still_flagged"]), (2, 2, False))
        self.assertEqual(info["passes"], 2)       # one stage, twice (1.6.4)
        self.assertEqual(info["prompt_sent"], once.calls[1]["prompt"])
        self.assertEqual(state, {"attempt": 2})   # kept attempt's state
        retry = [(m, s) for m, s in events if s.get("candidate_restart")]
        self.assertEqual(len(retry), 1)
        self.assertIn("repeated soft bands", retry[0][0])
        self.assertIn("retry 1 of 2", retry[0][0])
        json.dumps(info)

    def test_bounded_at_two_retries_and_least_banded_kept(self):
        weaker = tuple((y, a * 0.62, width) for y, a, width in BANDED)
        once = _Once([_gradient(bands=BANDED), _gradient(bands=weaker),
                      _gradient(bands=BANDED), _gradient()])
        _, info = self.run_qwen(once)
        self.assertEqual(len(once.calls), 3)      # never a fourth
        qc = info["repetition_qc"]
        self.assertEqual(qc["retries_used"], 2)
        self.assertEqual(qc["chosen_attempt"], 2, qc)
        self.assertTrue(qc["still_flagged"])
        self.assertEqual(info["passes"], 3)       # one stage, three attempts

    def test_custom_and_original_words_are_never_rewritten(self):
        custom = w.QWEN_TRIGGER + " Scene: my own words"
        once = _Once([_gradient(bands=BANDED), _gradient()])
        self.run_qwen(once, prompt=custom)
        self.assertEqual([c["prompt"] for c in once.calls], [custom] * 2)
        original = w.qwen_prompt("")
        once = _Once([_gradient(bands=BANDED), _gradient()])
        self.run_qwen(once, prompt=original,
                      model={"key": "qwen_outpaint", "qwen_variant": "current"})
        self.assertEqual([c["prompt"] for c in once.calls], [original] * 2)

    def test_v1_test_route_is_not_re_rolled(self):
        once = _Once([_gradient(bands=BANDED)], stages=1)
        _, info = self.run_qwen(
            once, model={"key": "qwen_v1_zoom_out", "qwen_variant": "v1"})
        self.assertEqual(len(once.calls), 1)
        self.assertNotIn("repetition_qc", info)

    def test_explicit_seed_is_deterministic_and_batch_independent(self):
        seen = []
        for _ in range(2):
            once = _Once([_gradient(bands=BANDED), _gradient(bands=BANDED),
                          _gradient()])
            self.run_qwen(once, seed=7)
            seen.append([c["seed"] for c in once.calls])
        self.assertEqual(seen[0], seen[1])
        self.assertEqual(seen[0][0], 7)
        # The next photo of a batch starts with a full budget and its
        # own seed; a clean one is still one generation.
        once = _Once([_gradient()])
        self.run_qwen(once, seed=8)
        self.assertEqual([c["seed"] for c in once.calls], [8])

    def test_cancel_between_attempts_stops_before_the_retry(self):
        cancel = threading.Event()
        once = _Once([_gradient(bands=BANDED), _gradient()],
                     hook=lambda index: cancel.set())
        with self.assertRaises(w.GenerationCancelled):
            self.run_qwen(once, cancel=cancel)
        self.assertEqual(len(once.calls), 1)

    def test_tracker_restart_goes_back_to_this_candidate(self):
        w.JOBS["qc-progress"] = {"status": "running", "message": ""}
        self.addCleanup(lambda: w.JOBS.pop("qc-progress", None))
        tracker = w.ProgressTracker("qc-progress", candidates=2)
        for done in (1, 2):
            tracker.update("stage", {"passes_total": 2, "pass_current": done,
                                     "step": 25, "steps": 25,
                                     "step_progress": True,
                                     "pass_completed": done})
        self.assertEqual(tracker.snapshot()["percent"], 50.0)
        tracker.update("retry", {"candidate_restart": True, "passes_total": 2,
                                 "pass_current": 0, "step": 0, "steps": 25,
                                 "step_progress": False})
        self.assertEqual(tracker.snapshot()["percent"], 0.0)
        tracker.update("stage", {"passes_total": 2, "pass_current": 1,
                                 "step": 25, "steps": 25,
                                 "step_progress": True, "pass_completed": 1})
        self.assertEqual(tracker.snapshot()["percent"], 25.0)

    def test_review_sharp_side_score_never_steers_the_choice(self):
        # Crisp windows are not second-guessed, so their band score
        # must not outvote soft bands on another side either.
        reading = _assess(_windows())
        self.assertFalse(reading["sides"]["top"]["generated_soft"])
        self.assertEqual(reading["sides"]["top"]["score"], 0.0)
        self.assertEqual(reading["score"], 0.0)

    def test_review_measurement_failure_keeps_the_frame(self):
        old = w._qwen_repetition_assessment
        self.addCleanup(lambda: setattr(w, "_qwen_repetition_assessment", old))
        w._qwen_repetition_assessment = lambda *a: (_ for _ in ()).throw(
            ValueError("damaged pixels"))
        once = _Once([_gradient(bands=BANDED)])
        _, info = self.run_qwen(once)
        self.assertEqual(len(once.calls), 1)   # no retry, no failed job
        self.assertFalse(info["repetition_qc"]["checked"])
        self.assertIn("damaged pixels",
                      info["repetition_qc"]["attempts"][0]["check_error"])
        json.dumps(info)

    def test_review_seed_wraps_at_the_ceiling(self):
        once = _Once([_gradient(bands=BANDED), _gradient(bands=BANDED),
                      _gradient()])
        self.run_qwen(once, seed=w.SEED_MAX)
        self.assertEqual([c["seed"] for c in once.calls],
                         [w.SEED_MAX, w.REPETITION_QC_SEED_STEP - 1,
                          2 * w.REPETITION_QC_SEED_STEP - 1])
        self.assertTrue(all(0 <= c["seed"] <= w.SEED_MAX
                            for c in once.calls))

    def test_history_carries_the_check_only_when_it_ran(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        qc = {"checked": True, "retries_used": 1, "chosen_attempt": 2}
        entry = w.record_history(
            {"file": "a.png", "kind": "extend", "output": "iphone",
             "seed": 42, "repetition_qc": qc}, {}, data_dir=Path(tmp.name))
        self.assertEqual(entry["repetition_qc"], qc)
        entry = w.record_history(
            {"file": "b.png", "kind": "extend", "output": "iphone",
             "seed": 42}, {}, data_dir=Path(tmp.name))
        self.assertNotIn("repetition_qc", entry)


class GeometryAndPromptTests(unittest.TestCase):
    def test_vertical_stage_table_by_calling_the_plan(self):
        # All invention above a bottom-anchored photo; common
        # portraits are one stage on the tall canvas, which is the
        # honest vertical context -- not a claim that more stages
        # would fix it, since the two-stage square is what repeated.
        table = {
            (1000, 1000): (45.9, 2, [(1088, 1600), (896, 1952)]),
            (800, 1000): (57.4, 1, [(896, 1952)]),
            (750, 1000): (61.2, 1, [(896, 1952)]),
            (667, 1000): (68.8, 1, [(896, 1952)]),
            (1500, 1000): (30.6, 2, [(1216, 1472), (896, 1952)]),
            (1778, 1000): (25.8, 2, [(1248, 1376), (896, 1952)]),
        }
        for size, (kept, count, canvases) in table.items():
            plan = w.qwen_outpaint_plan(size, "iphone", "full",
                                        variant="training")
            self.assertAlmostEqual(plan["kept_fraction"] * 100, kept,
                                   places=1)
            self.assertEqual(plan["stage_count"], count, size)
            self.assertEqual([s["canvas_size"] for s in plan["stages"]],
                             canvases, size)
            self.assertEqual(plan["placement"].bottom, 1952)
            for stage in plan["stages"]:
                self.assertEqual(stage["side_extensions"]["bottom"], 0)
                self.assertGreater(stage["side_extensions"]["top"], 0)
        # The ultrawide contrast: the same square splits its invention
        # between two sides at about 53% kept a stage.
        plan = w.qwen_outpaint_plan((1000, 1000), "ultrawide", "full",
                                    variant="training")
        self.assertEqual(plan["stage_count"], 2)
        for stage in plan["stages"]:
            self.assertEqual(stage["side_extensions"]["left"],
                             stage["side_extensions"]["right"])
            self.assertEqual(stage["side_extensions"]["top"], 0)

    def test_prompt_bytes_pinned(self):
        self.assertEqual(
            w.QWEN_TRIGGER,
            "Outpaint the image: replace the solid gray areas with a "
            "seamless continuation of the scene, keeping the existing "
            "picture unchanged.")
        self.assertEqual(w.qwen_training_prompt(""), w.QWEN_TRIGGER)
        self.assertEqual(w.qwen_training_prompt(w.BACKGROUND_PROMPT),
                         w.QWEN_TRIGGER)
        self.assertEqual(
            w.REPETITION_QC_SCENE,
            "Scene: the subject against a plain, empty, unbroken "
            "background that fills the whole picture, with soft "
            "light and colour changing only gradually from edge "
            "to edge.")


class FakeComfyEndToEndTests(unittest.TestCase):
    def test_plain_iphone_one_stage_banded_then_clean(self):
        source = _plain_photo().resize((600, 600))
        plan = w.qwen_outpaint_plan(source.size, "iphone", "full",
                                    variant="training")
        canvases, workflows = [], []

        def upload(image, name):
            canvases.append(image.copy())
            return name

        def run(workflow, progress, on_step=None, cancel_event=None,
                on_feed=None):
            index = len(workflows)
            workflows.append(workflow)
            canvas = canvases[-1]
            # 1.6.4: plain square iPhone is one stage with the Scene
            # sentence from the first attempt.
            known = plan["stages"][-1]["known_placement"]
            if index < 1:      # first candidate: soft panes
                bands = tuple((int(canvas.height * f), 52, 55)
                              for f in (0.08, 0.24, 0.40))
                generated = _gradient(canvas.size, top=(145, 135, 172),
                                      bottom=(220, 182, 166), bands=bands)
            else:
                generated = _gradient(canvas.size, top=(165, 148, 178),
                                      bottom=(220, 182, 166))
            generated.paste(canvas.crop((known.x, known.y, known.right,
                                         known.bottom)), (known.x, known.y))
            return generated

        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image, w.run_comfy = upload, run
        state = {}
        image, info = w.generate_qwen_one(
            source, "iphone", "full", w.QWEN_TRIGGER, 42, 25, False,
            lambda m, s=None: None,
            model={"key": "qwen_v2_training_prompt",
                   "qwen_variant": "training"}, state_out=state)
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual([x["7"]["inputs"]["seed"] for x in workflows],
                         [42, 42 + w.REPETITION_QC_SEED_STEP])
        for workflow in workflows:
            self.assertEqual(workflow["6"]["inputs"]["prompt"],
                             w.QWEN_TRIGGER + " " + w.REPETITION_QC_SCENE)
        qc = info["repetition_qc"]
        self.assertEqual((qc["attempts_run"], qc["chosen_attempt"]), (2, 2))
        self.assertEqual(info["source_placement"],
                         {"x": 0, "y": 1547, "width": 1320, "height": 1313})
        self.assertEqual(state["frame_image"].size, (896, 1952))


class WorkerDisclosureTests(unittest.TestCase):
    def test_sidecar_names_the_kept_attempts_prompt(self):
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
            "key": "qwen_v2_training_prompt", "engine": "qwen",
            "qwen_variant": "training", "label": "Qwen v2",
            "installed": True, "installer_toggle": "Qwen 2.1 Outpaint",
            "filename_token": "qwen-training-prompt"}
        w.installed_modes = lambda cfg=None: {"wallpaper": True}
        kept = w.QWEN_TRIGGER + " " + w.REPETITION_QC_SCENE

        def fake_generate(source, preset, mode, prompt, seed, steps,
                          ultrawide_7680, progress, model=None,
                          cancel_event=None, state_out=None, placement_spec=None):
            self.assertEqual(prompt, w.QWEN_TRIGGER)
            return Image.new("RGB", (64, 64)), {
                "preset": preset, "mode": mode,
                "native_generation_resolution": [896, 1952],
                "final_file_resolution": [64, 64], "passes": 4,
                "outpaint_passes": 4, "prompt_sent": kept,
                "model_key": "qwen_v2_training_prompt",
                "repetition_qc": {"checked": True, "retries_used": 1,
                                  "chosen_attempt": 2}}

        w.generate_qwen_one = fake_generate
        w.JOBS["qc-job"] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS["qc-job"] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop("qc-job", None),
                                 w.CANCEL_EVENTS.pop("qc-job", None)))
        buffer = io.BytesIO()
        _plain_photo().save(buffer, "PNG")
        w._job_worker("qc-job", {
            "preset": "iphone", "prompt": "", "seed": 42,
            "image_base64": base64.b64encode(buffer.getvalue()).decode()})
        self.assertEqual(w.JOBS["qc-job"]["status"], "done", w.JOBS["qc-job"])
        result = w.JOBS["qc-job"]["results"][0]
        self.assertEqual(result["prompt_sent"], kept)
        sidecar = json.loads(w._sidecar_file(result["result_id"]).read_text())
        self.assertEqual(sidecar["prompt_sent"], kept)
        self.assertEqual(sidecar["repetition_qc"]["retries_used"], 1)
        self.assertEqual(sidecar["seed"], 42)     # the base seed, as named


if __name__ == "__main__":
    unittest.main()
