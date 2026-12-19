"""PanGen 1.6.4: plain backgrounds change method, not thresholds.

The 1.6.3 real retest kept a frame with a pink band and a faint
pane shadow above the head that scored 5.6 -- under every detector
threshold, because one soft band is deliberately not repetition.
Detector-only looping was failing, so 1.6.4 aims at the first
attempt: a background measured plain beside every large extension
gets a target-describing Scene sentence up front (training captions
carried Scene on 75% of pairs), and a plain frame already inside
ausboss v2's 45-93% kept range is generated in one stage instead of
letting stage 2 repeat stage 1's invented band.  Structured scenes,
custom words, the Original route and v1 are untouched, and the
detector stays as a backstop.  Synthetic fixtures only.
"""

import json
import math
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw  # noqa: E402
import wallpaper_app as w  # noqa: E402

TRAINING = {"key": "qwen_v2_training_prompt", "qwen_variant": "training"}


def _wall(size, top=(185, 155, 185), bottom=(238, 192, 168)):
    image = Image.new("RGB", size)
    draw = ImageDraw.Draw(image)
    for y in range(size[1]):
        t = y / max(1, size[1] - 1)
        draw.line([(0, y), (size[0], y)],
                  fill=tuple(round(top[c] + (bottom[c] - top[c]) * t)
                             for c in range(3)))
    # One soft light band low in the frame, like the real failure.
    for y in range(size[1]):
        glow = 42 * math.exp(-((y - size[1] * 0.72) / (size[1] * 0.07)) ** 2)
        if glow > 1:
            draw.line([(0, y), (size[0], y)],
                      fill=tuple(min(255, round(v + glow * k))
                                 for v, k in zip(image.getpixel((0, y)),
                                                 (1.0, 0.25, -0.2))))
    # Subject low in frame; the top strip stays plain wall.
    draw.ellipse([size[0] * 0.38, size[1] * 0.34,
                  size[0] * 0.62, size[1] * 0.62], fill=(74, 54, 44))
    draw.rectangle([size[0] * 0.35, size[1] * 0.60,
                    size[0] * 0.65, size[1]], fill=(60, 58, 66))
    return image


def _room(size):
    image = Image.new("RGB", size, (202, 196, 186))
    draw = ImageDraw.Draw(image)
    for x in range(0, size[0], 160):
        draw.rectangle([x + 18, 60, x + 132, size[1]],
                       outline=(70, 64, 58), width=9)
        draw.rectangle([x + 38, 100, x + 112, 300],
                       outline=(96, 88, 80), width=6)
    draw.rectangle([0, 0, size[0], 42], fill=(232, 230, 222))
    return image


class _Once:
    def __init__(self):
        self.calls = []

    def __call__(self, source, preset, mode, prompt, seed, steps, ultra,
                 progress, model=None, cancel_event=None, stages=None,
                 state_out=None, announce_plan=True, placement_spec=None):
        self.calls.append({"prompt": prompt, "seed": seed,
                           "stages": stages})
        plan = w.qwen_outpaint_plan(source.size, preset, mode,
                                    stages=stages, variant="training")
        frame = Image.new("RGB", (800, 1400), (210, 180, 190))
        return frame, {
            "source_placement": {"x": 0, "y": 600, "width": 800,
                                 "height": 800},
            "qwen_stages": [{"stage": i + 1}
                            for i in range(plan["stage_count"])],
            "passes": plan["stage_count"],
            "outpaint_passes": plan["stage_count"],
            "prompt_sent": prompt,
            "model_key": "qwen_v2_training_prompt"}


class PlainMeasurementTests(unittest.TestCase):
    def test_square_plain_wall_iphone_is_plain_and_one_stage(self):
        reading = w._qwen_plain_background(
            _wall((1000, 1000)), "iphone", "full", "training")
        self.assertTrue(reading["plain"], reading)
        self.assertTrue(reading["one_stage_exception"], reading)
        self.assertAlmostEqual(reading["kept_fraction"], 0.459, places=3)
        self.assertEqual(reading["planned_stages"], 2)
        self.assertAlmostEqual(
            reading["sides"]["top"]["side_ratio"], 1.18, places=2)

    def test_structured_room_is_not_plain(self):
        for preset in ("iphone", "ultrawide"):
            reading = w._qwen_plain_background(
                _room((1000, 1000)), preset, "full", "training")
            self.assertFalse(reading["plain"], (preset, reading))
            self.assertFalse(reading["one_stage_exception"])

    def test_plain_square_ultrawide_still_stages(self):
        # Kept 28% is outside the training range: Scene may apply,
        # the one-stage exception must not.
        reading = w._qwen_plain_background(
            _wall((1000, 1000)), "ultrawide", "full", "training")
        self.assertTrue(reading["plain"], reading)
        self.assertFalse(reading["one_stage_exception"], reading)
        self.assertLess(reading["kept_fraction"], 0.45)

    def test_one_plain_side_beside_a_busy_side_is_not_plain(self):
        image = _wall((1000, 1000))
        draw = ImageDraw.Draw(image)
        for y in range(0, 1000, 90):      # siding on the right half
            draw.rectangle([520, y, 1000, y + 14], fill=(90, 84, 78))
        reading = w._qwen_plain_background(
            image, "ultrawide", "full", "training")
        self.assertFalse(reading["plain"], reading)

    def test_geometry_plan_itself_is_unchanged(self):
        # The exception lives in generation, not geometry: Ella's
        # ultrawide shape and the square-iPhone plan still stage.
        self.assertEqual(
            w.qwen_outpaint_plan((1440, 1799), "ultrawide", "full")
            ["stage_count"], 2)
        self.assertEqual(
            w.qwen_outpaint_plan((1000, 1000), "iphone", "full")
            ["stage_count"], 2)


class FirstAttemptTests(unittest.TestCase):
    def run_qwen(self, source, preset="iphone", prompt=None, model=None,
                 stages=None):
        once = _Once()
        old = w._generate_qwen_once
        self.addCleanup(lambda: setattr(w, "_generate_qwen_once", old))
        w._generate_qwen_once = once
        _, info = w.generate_qwen_one(
            source, preset, "full",
            w.QWEN_TRIGGER if prompt is None else prompt, 42, 25, False,
            lambda m, s=None: None, model=model or TRAINING,
            stages=stages)
        return once, info

    def test_plain_square_gets_scene_and_one_stage_first(self):
        once, info = self.run_qwen(_wall((1000, 1000)))
        self.assertEqual(len(once.calls), 1)
        self.assertEqual(once.calls[0]["prompt"],
                         w.QWEN_TRIGGER + " " + w.REPETITION_QC_SCENE)
        self.assertEqual(once.calls[0]["stages"], 1)
        plain = info["repetition_qc"]["plain_background"]
        self.assertTrue(plain["scene_first_attempt"])
        self.assertTrue(plain["one_stage_exception"])
        json.dumps(info)

    def test_plain_ultrawide_gets_scene_but_keeps_stages(self):
        once, _ = self.run_qwen(_wall((1000, 1000)), preset="ultrawide")
        self.assertEqual(once.calls[0]["prompt"],
                         w.QWEN_TRIGGER + " " + w.REPETITION_QC_SCENE)
        self.assertIsNone(once.calls[0]["stages"])

    def test_room_gets_old_path_exactly(self):
        once, info = self.run_qwen(_room((1000, 1000)))
        self.assertEqual(once.calls[0]["prompt"], w.QWEN_TRIGGER)
        self.assertIsNone(once.calls[0]["stages"])
        self.assertFalse(
            info["repetition_qc"]["plain_background"]["plain"])

    def test_custom_and_original_words_never_rewritten(self):
        custom = w.QWEN_TRIGGER + " Scene: my own words"
        once, _ = self.run_qwen(_wall((1000, 1000)), prompt=custom)
        self.assertEqual(once.calls[0]["prompt"], custom)
        original = w.qwen_prompt("")
        once, _ = self.run_qwen(
            _wall((1000, 1000)), prompt=original,
            model={"key": "qwen_outpaint", "qwen_variant": "current"})
        self.assertEqual(once.calls[0]["prompt"], original)

    def test_explicit_stage_override_is_respected(self):
        once, _ = self.run_qwen(_wall((1000, 1000)), stages=2)
        self.assertEqual(once.calls[0]["stages"], 2)

    def test_scene_sentence_is_positive_and_target_describing(self):
        scene = w.REPETITION_QC_SCENE
        self.assertTrue(scene.startswith("Scene: "))
        for priming in ("window", "pane", "stripe", "band", "panel",
                        "no ", "never", "don't"):
            self.assertNotIn(priming, scene.lower())


if __name__ == "__main__":
    unittest.main()


class FalsePlainGuards(unittest.TestCase):
    """Review probes: scenes whose cells read plain but which the
    plain sentence would misdescribe must keep the old path."""

    def test_curtain_folds_not_plain(self):
        import math
        from PIL import ImageDraw
        im = Image.new("RGB", (1000, 1000))
        d = ImageDraw.Draw(im)
        for x in range(1000):
            v = int(190 + 24 * math.sin(2 * math.pi * x / 90))
            d.line([(x, 0), (x, 1000)], fill=(v, v - 10, v + 5))
        r = w._qwen_plain_background(im, "iphone", "full", "training")
        self.assertFalse(r["plain"], r)
        self.assertGreaterEqual(r["sides"]["top"]["photo_cross_bands"], 6)

    def test_sunset_strata_not_plain(self):
        import math
        from PIL import ImageDraw
        im = Image.new("RGB", (1000, 1000))
        d = ImageDraw.Draw(im)
        for y in range(1000):
            v = 25 * math.sin(2 * math.pi * y / 333)
            d.line([(0, y), (1000, y)],
                   fill=(int(210 + v), int(160 + v * .3), int(150 - v * .5)))
        for preset in ("iphone", "ultrawide"):
            r = w._qwen_plain_background(im, preset, "full", "training")
            self.assertFalse(r["plain"], (preset, r))

    def test_horizon_side_strips_not_plain(self):
        from PIL import ImageDraw
        im = Image.new("RGB", (1000, 1000), (170, 190, 215))
        ImageDraw.Draw(im).rectangle([0, 500, 1000, 1000],
                                     fill=(60, 110, 140))
        r = w._qwen_plain_background(im, "ultrawide", "full", "training")
        self.assertFalse(r["plain"], r)
        # Top strip is genuinely sky: iPhone may treat it plain.
        r = w._qwen_plain_background(im, "iphone", "full", "training")
        self.assertTrue(r["plain"], r)
