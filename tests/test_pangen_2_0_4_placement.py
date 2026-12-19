"""Large subject placement + the v5 seam (2.0.4).

Placement: a wide photo placed whole in a tall frame fills only a
quarter of its height.  Large subject scales the photo up to about
65% of the frame height, keeps a window of it (the sides outside the
frame are trimmed), and generates only the remaining gap.  These
tests pin the geometry (scale rule, offset clamping, fallbacks), the
visible-crop pixel identity, the plan/state round-trip (a stored
Large-subject generation must recomposite at an upscale target with
the identical framing), and the payload plumbing.

Seam v5: protection measured on low-frequency content (a pattern
the model redrew a few pixels out of register feathers instead of
pinning the photo hard at the edge), per-edge boundary texture
matching (the generated band beside the seam is brought up to the
photo's grain), and a feather that follows the frame's width.
"""
import base64
import io
import json
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw, ImageFilter  # noqa: E402
import wallpaper_app as w  # noqa: E402

IPHONE_NATIVE = w.QWEN_SIZES["iphone"]["full"]     # (896, 1952)
IPHONE_FINAL = (1320, 2860)


def _photo(size, seed=0):
    """A deterministic textured photo (gradient + grain + a block)."""
    img = Image.new("RGB", size,
                    (200 + seed, 190, 170))
    draw = ImageDraw.Draw(img)
    for x in range(0, size[0], 37):
        draw.rectangle([x, 0, x + 9, size[1]], fill=(188, 176, 158))
    draw.rectangle([size[0] // 3, size[1] // 3,
                    size[0] // 2, size[1] // 2], fill=(120, 70, 60))
    noise = Image.effect_noise(size, 5)
    from PIL import ImageChops
    return ImageChops.add(img, noise.convert("RGB"), 1.0, -128)


class LargeSubjectGeometryTests(unittest.TestCase):
    def test_wide_photo_scales_to_target_height(self):
        placed, visible, fell_back = w.fit_large_subject(
            (1920, 1080), IPHONE_NATIVE, 0.5)
        self.assertFalse(fell_back)
        self.assertAlmostEqual(placed.height / IPHONE_NATIVE[1], 0.65,
                               delta=0.01)
        self.assertEqual(visible, w.Placement(0, placed.y, 896,
                                              placed.height))
        self.assertLess(placed.x, 0)          # overflows both sides
        self.assertGreater(placed.right, IPHONE_NATIVE[0])
        self.assertEqual(placed.bottom, IPHONE_NATIVE[1])  # bottom anchor

    def test_representative_aspects(self):
        # 4:3 and 1:1 also reach the target; their whole fits are
        # far under it today (34% and 46%).
        for size in ((1200, 900), (1080, 1080), (1600, 1200)):
            placed, visible, fell_back = w.fit_large_subject(
                size, IPHONE_NATIVE, 0.5)
            self.assertFalse(fell_back, size)
            self.assertAlmostEqual(placed.height / IPHONE_NATIVE[1],
                                   0.65, delta=0.01, msg=size)
            self.assertEqual(visible.width, IPHONE_NATIVE[0])
        # iPad's frame is less extreme; the rule is the same.
        placed, visible, fell_back = w.fit_large_subject(
            (1920, 1080), w.QWEN_SIZES["ipad"]["full"], 0.5)
        self.assertFalse(fell_back)
        self.assertAlmostEqual(
            placed.height / w.QWEN_SIZES["ipad"]["full"][1], 0.65,
            delta=0.01)

    def test_offset_clamps_and_slides_the_window(self):
        left, _, _ = w.fit_large_subject((1920, 1080), IPHONE_NATIVE, 0.0)
        mid, _, _ = w.fit_large_subject((1920, 1080), IPHONE_NATIVE, 0.5)
        right, _, _ = w.fit_large_subject((1920, 1080), IPHONE_NATIVE, 1.0)
        self.assertEqual(left.x, 0)                       # keeps the left
        self.assertEqual(right.right, IPHONE_NATIVE[0])   # keeps the right
        self.assertEqual(mid.x, (left.x + right.x) // 2)
        # Out-of-range offsets clamp to the same end positions: the
        # photo always covers the full frame width, never a side gap.
        low, vis_low, _ = w.fit_large_subject((1920, 1080),
                                              IPHONE_NATIVE, -3.0)
        high, vis_high, _ = w.fit_large_subject((1920, 1080),
                                                IPHONE_NATIVE, 7.5)
        self.assertEqual((low.x, vis_low), (left.x, vis_low))
        self.assertEqual(high.x, right.x)
        for placed in (low, high):
            self.assertLessEqual(placed.x, 0)
            self.assertGreaterEqual(placed.right, IPHONE_NATIVE[0])

    def test_fallbacks(self):
        # A portrait phone photo already fills 82% whole: Large has
        # nothing to add and the whole placement comes back.
        placed, visible, fell_back = w.fit_large_subject(
            (1080, 1920), IPHONE_NATIVE, 0.5)
        self.assertTrue(fell_back)
        self.assertEqual(placed, w.fit_whole_photo((1080, 1920),
                                                   IPHONE_NATIVE,
                                                   "bottom"))
        self.assertEqual(placed, visible)
        # A tall, narrow photo that cannot cover the width at the
        # target height falls back too (no generated side gaps).
        placed, visible, fell_back = w.fit_large_subject(
            (500, 2000), IPHONE_NATIVE, 0.5)
        self.assertTrue(fell_back)
        self.assertEqual(placed, visible)

    def test_resolve_placement_modes(self):
        src, frame = (1920, 1080), IPHONE_NATIVE
        whole = w.fit_whole_photo(src, frame, "bottom")
        # No spec, a whole spec, junk, and a centre anchor are all
        # the whole-photo placement exactly.
        for spec in (None, {"mode": "whole", "offset": 0.5},
                     {"mode": "huge"}, {"offset": 0.2}, "large"):
            placed, visible, info = w.resolve_placement(
                src, frame, "bottom", spec)
            self.assertEqual((placed, visible), (whole, whole), spec)
            self.assertEqual(info["mode"], "whole")
        placed, visible, info = w.resolve_placement(
            src, frame, "center", {"mode": "large", "offset": 0.5})
        self.assertEqual((placed, visible),
                         (w.fit_whole_photo(src, frame, "center"),) * 2)
        # The real thing.
        placed, visible, info = w.resolve_placement(
            src, frame, "bottom", {"mode": "large", "offset": 0.25})
        self.assertEqual(info["mode"], "large")
        self.assertFalse(info["fell_back"])
        self.assertEqual(info["placed"]["x"], placed.x)
        self.assertEqual(info["visible"]["width"], frame[0])

    def test_visible_crop_is_the_placed_window(self):
        # Coordinate-encoded source: red channel = x gradient, green
        # = y gradient, so a crop's content names its origin.
        src = Image.new("RGB", (400, 200))
        px = src.load()
        for y in range(200):
            for x in range(400):
                px[x, y] = (x * 255 // 399, y * 255 // 199, 0)
        placed, visible, fell_back = w.fit_large_subject(
            src.size, (200, 400), 0.5)
        self.assertFalse(fell_back)
        crop = w.visible_crop(src, placed, visible)
        self.assertEqual(crop.size, (visible.width, visible.height))
        expect = src.resize((placed.width, placed.height),
                            Image.LANCZOS).crop(
                                (visible.x - placed.x, visible.y - placed.y,
                                 visible.right - placed.x,
                                 visible.bottom - placed.y))
        self.assertEqual(crop.tobytes(), expect.tobytes())
        # And the window really is a window: its left edge is not the
        # photo's left edge (the crop starts partway across).
        self.assertGreater(visible.x - placed.x, 0)


class PlanAndStateTests(unittest.TestCase):
    def test_plan_uses_visible_rect_and_records_placed(self):
        spec = {"mode": "large", "offset": 0.5}
        plan = w.qwen_outpaint_plan((1920, 1080), "iphone", "full",
                                    placement_spec=spec)
        self.assertEqual(plan["placement"].width, IPHONE_NATIVE[0])
        self.assertAlmostEqual(plan["kept_fraction"], 0.65, delta=0.01)
        self.assertEqual(plan["stage_count"], 1)   # was 2 whole
        self.assertLess(plan["placed_placement"].x, 0)
        self.assertEqual(plan["placement_info"]["mode"], "large")
        # No spec: the whole-photo plan, unchanged.
        plain = w.qwen_outpaint_plan((1920, 1080), "iphone", "full")
        self.assertEqual(plain["placement"],
                         w.fit_whole_photo((1920, 1080), IPHONE_NATIVE,
                                           "bottom"))
        self.assertEqual(plain["placement_info"]["mode"], "whole")
        self.assertEqual(plain["placed_placement"], plain["placement"])

    def test_plan_source_identity_and_crop(self):
        src = _photo((640, 360))
        plain = w.qwen_outpaint_plan(src.size, "iphone", "full")
        self.assertIs(w.plan_source(plain, src), src)
        large = w.qwen_outpaint_plan(src.size, "iphone", "full",
                                     placement_spec={"mode": "large",
                                                     "offset": 0.5})
        crop = w.plan_source(large, src)
        self.assertEqual(crop.size, (large["placement"].width,
                                     large["placement"].height))

    def _fake_comfy(self, seen):
        def fake(workflow, progress, **kw):
            canvas = seen["canvas"]
            return canvas.copy()
        return fake

    def test_qwen_end_to_end_records_placement(self):
        source = _photo((960, 540))
        seen = {}
        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image = lambda image, name: (seen.update(canvas=image),
                                              name)[1]
        w.run_comfy = self._fake_comfy(seen)
        state = {}
        image, info = w.generate_qwen_one(
            source, "iphone", "full", "quiet room", 7, 25, False,
            lambda message, state=None: None, state_out=state,
            placement_spec={"mode": "large", "offset": 0.5})
        self.assertEqual(image.size, IPHONE_FINAL)
        self.assertEqual(info["placement"]["mode"], "large")
        self.assertFalse(info["placement"]["fell_back"])
        visible_final = info["source_placement"]
        self.assertEqual(visible_final["width"], IPHONE_FINAL[0])
        self.assertAlmostEqual(visible_final["height"] / IPHONE_FINAL[1],
                               0.65, delta=0.01)
        self.assertIsNotNone(state["placement"])
        self.assertEqual(state["placement"]["placed"]["x"],
                         info["placement"]["placed"]["x"])
        self.assertEqual(state["native_original"],
                         w.Placement(**info["native_source_placement"]))

    def test_state_round_trip_reproduces_framing(self):
        # Store a Large-subject generation, then state_upscale it
        # with a Lanczos stand-in for the AI pass: the original
        # layer must be the visible window of the original at the
        # placed scale, not the whole photo squeezed into the
        # visible rectangle.
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        data = Path(tmp.name) / "app-data"
        source = _photo((960, 540))
        seen = {}
        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image = lambda image, name: (seen.update(canvas=image),
                                              name)[1]
        w.run_comfy = self._fake_comfy(seen)
        state = {}
        image, info = w.generate_qwen_one(
            source, "iphone", "full", "quiet room", 7, 25, False,
            lambda message, state=None: None, state_out=state,
            placement_spec={"mode": "large", "offset": 0.25})
        raw = io.BytesIO(); source.save(raw, "PNG")
        rid = "ab" * 16    # result ids are uuid hex
        info = dict(info, file="x.png", kind="extend", output="iphone",
                    seed=7, steps=25, guidance=30, prompt="quiet room",
                    prompt_sent="quiet room", model_label="Qwen",
                    passes=1, result_id=rid)
        manifest = w._store_wallpaper_state(
            state, info, raw.getvalue(), rid, data_dir=data)
        self.assertEqual(manifest["placements"]["placement"]["mode"],
                         "large")
        loaded, problem = w._load_generation(rid, data_dir=data)
        self.assertIsNotNone(loaded, problem)

        def fake_layer(image, size, model, progress, cancel, label):
            return image.resize(size, Image.LANCZOS), ("lanczos", 0)
        with mock.patch.object(w, "render_upscale_layer", fake_layer):
            out, up = w.state_upscale(loaded, (2640, 5720), None,
                                      data_dir=data)
        self.assertEqual(out.size, (2640, 5720))
        placed_at = w.Placement(**up["target_placed"])
        visible_at = w.Placement(**up["target_original"])
        # The placed rect still overflows at the target; the visible
        # rect is its in-frame window, at twice the native geometry.
        self.assertLess(placed_at.x, 0)
        self.assertEqual(visible_at.width, 2640)
        self.assertEqual(visible_at.x, 0)
        expect = w.visible_crop(source, placed_at, visible_at)
        # Beyond the upscale seam's feather, the original layer is
        # pixel-exact: the framing (which window of the photo, at
        # what scale) is what this round-trip has to prove.
        feather = up["seams"]["original"]["interior_feather_px"]
        off = feather + 40
        got = out.crop((visible_at.x + off, visible_at.y + off,
                        visible_at.x + off + 80, visible_at.y + off + 80))
        want = expect.crop((off, off, off + 80, off + 80))
        self.assertEqual(got.tobytes(), want.tobytes())

    def test_corrupt_placement_record_invalidates_manifest(self):
        record = {"mode": "large", "offset": 0.5, "fell_back": False,
                  "placed": {"x": -10, "y": 0, "width": 100,
                             "height": 100},
                  "visible": {"x": 0, "y": 0, "width": 90, "height": 100}}
        self.assertIsNotNone(w._valid_placement_record(record, (200, 200)))
        bad = dict(record, placed={"x": -10, "y": 0, "width": 0,
                                   "height": 100})
        self.assertIsNone(w._valid_placement_record(bad, (200, 200)))
        bad = dict(record, visible={"x": -1, "y": 0, "width": 90,
                                    "height": 100})
        self.assertIsNone(w._valid_placement_record(bad, (200, 200)))
        bad = dict(record, offset=1.5)
        self.assertIsNone(w._valid_placement_record(bad, (200, 200)))


class WorkerAndSettingsTests(unittest.TestCase):
    def test_worker_passes_placement_spec(self):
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
        seen = {}

        def fake_generate(source, preset, mode, prompt, seed, steps,
                          ultrawide_7680, progress, model=None,
                          cancel_event=None, **kw):
            seen.update(kw)
            plan = w.qwen_outpaint_plan(source.size, preset, mode)
            return Image.new("RGB", (64, 64)), {
                "preset": preset, "mode": mode,
                "native_generation_resolution": list(plan["frame_size"]),
                "final_file_resolution": [64, 64], "outpaint_passes": 1,
                "model_key": "qwen_outpaint"}

        w.generate_qwen_one = fake_generate
        w.JOBS["place-job"] = {"status": "running", "message": "",
                               "results": []}
        w.CANCEL_EVENTS["place-job"] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop("place-job", None),
                                 w.CANCEL_EVENTS.pop("place-job", None)))
        buffer = io.BytesIO(); _photo((640, 360)).save(buffer, "PNG")
        w._job_worker("place-job", {
            "preset": "iphone", "prompt": "quiet room", "seed": 5,
            "placement": "large", "placement_offset": 0.25,
            "settings": {"placement": "large", "placement_offset": 0.25},
            "image_base64": base64.b64encode(buffer.getvalue()).decode()})
        self.assertEqual(w.JOBS["place-job"]["status"], "done",
                         w.JOBS["place-job"])
        self.assertEqual(seen["placement_spec"],
                         {"mode": "large", "offset": 0.25})

    def test_settings_whitelist_keeps_placement(self):
        clean = w._clean_settings({"placement": "large",
                                   "placement_offset": 0.25,
                                   "bogus": "x"})
        self.assertEqual(clean, {"placement": "large",
                                 "placement_offset": 0.25})


class SeamV5Tests(unittest.TestCase):
    def _grooves(self, size, shift=0, tone=0):
        img = Image.new("RGB", size, (233, 226, 211))
        draw = ImageDraw.Draw(img)
        x = -shift
        while x < size[0]:
            draw.rectangle([x, 0, x + 3, size[1]], fill=(206, 196, 176))
            x += 46
        if tone:
            img = img.point(lambda v: min(255, max(0, v + tone)))
        return img

    def test_feather_width_follows_frame_width(self):
        self.assertEqual(w._feather_px((3754, 1056),
                                       w._seam_scale((3754, 1056))), 146)
        self.assertEqual(w._feather_px((1320, 2860),
                                       w._seam_scale((1320, 2860))), 103)
        self.assertEqual(w._feather_px((7680, 2160), 2.0), 210)
        self.assertEqual(w._feather_px((1800, 1000),
                                       w._seam_scale((1800, 1000))), 78)

    def test_misregistered_pattern_feathers_instead_of_pinning(self):
        # Beadboard grooves the model redrew 3px out of register:
        # high-frequency mismatch everywhere, low-frequency none.
        # V4's protection pinned the photo opaque to the edge; V5
        # must actually blend inside the feather.
        p = w.Placement(500, 0, 500, 600)
        photo = self._grooves((500, 600))
        frame = self._grooves((1500, 600), tone=4)
        frame.paste(self._grooves((500, 600), shift=3, tone=4),
                    (p.x, p.y))
        fixed, seam = w.composite_photo_back(
            frame, photo, p, interior_redrawn=True, repair_px=5)
        self.assertGreater(seam["interior_feather_px"], 30)
        # Sample on a photo groove 38px inside the right edge (well
        # inside the feather): the photo has the dark groove line
        # there, the shifted redraw has plain wall.  A pinned
        # protection would return the groove colour untouched; a
        # working feather returns a blend between the two.
        y = 300
        blended = fixed.getpixel((p.right - 38, y))
        pure_photo = photo.getpixel((p.width - 38, y))
        redraw = frame.getpixel((p.right - 38, y))
        self.assertLess(pure_photo[0], redraw[0] - 15)   # groove vs wall
        self.assertNotEqual(blended, pure_photo)
        self.assertNotEqual(blended, redraw)
        self.assertTrue(pure_photo[0] < blended[0] < redraw[0],
                        (pure_photo, blended, redraw))
        # Beyond the feather (from every generated edge) the photo
        # is pixel-exact.
        feather = seam["interior_feather_px"]
        deep = fixed.crop((p.x + feather + 6, 100,
                           p.x + feather + 56, 200))
        self.assertEqual(deep.tobytes(), photo.crop(
            (feather + 6, 100, feather + 56, 200)).tobytes())

    def test_boundary_texture_closes_the_step(self):
        # Grainy photo, smooth generated continuation: the deep-in
        # vs just-outside texture step must close materially, and
        # the treatment must be recorded per edge.
        size, p = (1800, 1000), w.Placement(600, 0, 550, 1000)
        photo = _photo((550, 1000))
        frame = Image.new("RGB", size, (226, 219, 205))
        frame = frame.filter(ImageFilter.GaussianBlur(2.0))
        redraw = photo.filter(ImageFilter.GaussianBlur(1.8))
        frame.paste(redraw, (p.x, p.y))
        fixed, seam = w.composite_photo_back(
            frame, photo, p, interior_redrawn=True, repair_px=6)
        feather = seam["interior_feather_px"]
        inside = w._texture_energy(fixed.crop(
            (p.right - feather - 69, 400, p.right - feather - 4, 600)))
        outside = w._texture_energy(fixed.crop(
            (p.right + 5, 400, p.right + 70, 600)))
        self.assertLess(abs(inside - outside), 1.2,
                        (inside, outside, seam["boundary_texture"]))
        self.assertGreater(
            seam["boundary_texture"]["right"]["unsharp_percent"], 0)
        # Interior beyond the feather is the photo, byte for byte.
        deep = fixed.crop((p.x + feather + 6, 100,
                           p.x + feather + 66, 300))
        self.assertEqual(deep.tobytes(), photo.crop(
            (feather + 6, 100, feather + 66, 300)).tobytes())

    def test_boundary_texture_leaves_a_matching_band_alone(self):
        # Generated band already as textured as the photo: no
        # treatment, recorded as zeros.
        size, p = (1200, 600), w.Placement(400, 0, 400, 600)
        photo = _photo((400, 600))
        frame = _photo(size)
        frame.paste(photo.filter(ImageFilter.GaussianBlur(1.0)),
                    (p.x, p.y))
        fixed, seam = w.composite_photo_back(
            frame, photo, p, interior_redrawn=True, repair_px=5)
        for edge, entry in seam["boundary_texture"].items():
            self.assertEqual(entry["unsharp_percent"], 0, (edge, entry))
            self.assertEqual(entry["grain_sigma"], 0.0, (edge, entry))


if __name__ == "__main__":
    unittest.main()
