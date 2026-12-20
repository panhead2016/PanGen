"""PanGen 2.2.1: whole-field grain matching + dotted stage joins
+ the Full-frame delivery-upscale crash.

The 2.2.0 beach runs (2026-12-19): the content was right on
every engine, but the generated field's fine grain was smoother
than the photo's, so the composited original's rectangle still
read through (MOSS seed 1807931067 "VERY close" — grain step the
only flaw), and the Qwen staged route showed dotted vertical
lines at the stage joins and photo edges (seed 1567598230).

Two fixes, both in the shared composite step:

* ``_match_field_grain`` measures the photo's grain signature
  (per-channel high-frequency energy at two scales, robust MAD
  based) and imposes it across the whole generated field before
  the original is pasted back.  The photo's own pixels are never
  touched: the treatment mask is zero over the placement and the
  paste happens afterwards.
* The dotted joins were PanGen's own boundary repair: where a
  scanline's two sides correspond, the repair rebuilds the strip
  as a flat tone ramp, and on speckled texture its per-scanline
  decision flips row to row, so rebuilt (flat) and kept (textured)
  rows alternate -- a dashed "zipper" strip at every join, proven
  on the real beach file in the previous session (the strips sit
  exactly at the repair's edges and vanish with the repair off).
  The repair itself is unchanged -- the seam suite pins its
  behaviour on stripes and cut-off content -- but the strip no
  longer reads as flat: the whole-field grain match runs after
  the repair and imposes the photo's grain across the strip and
  the field alike, so rebuilt rows carry grain like everything
  around them.

Measured on the synthetic cases below (speckled photo against a
smooth generated field), the texture step across the composite
boundary drops from ~4.9 to ~0.7 on both composite paths (from
6.03 to 0.10 on the wider harness case; the residual is the
photo's sparse strong speckles, which the robust MAD-based
signature deliberately does not chase).  At the stage joins of
the two-stage synthetic below, no flat (texture-free) column
remains at either join.
"""
import sys
import unittest
from pathlib import Path
from unittest import mock

import numpy as np
from PIL import Image, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402


def _detail(image):
    """Mean |image - blur(image)| per pixel (grain energy)."""
    arr = np.asarray(image.convert("L"), dtype=float)
    blur = np.asarray(
        image.convert("L").filter(ImageFilter.GaussianBlur(1.2)),
        dtype=float)
    return np.abs(arr - blur)


def _sand(size, seed, sigma=5.0, speckle_share=0.08):
    """Uniform speckled 'sand': smooth base + fine grain +
    sparse strong speckles, channel-correlated like camera
    grain."""
    rng = np.random.default_rng(seed)
    arr = np.zeros((size[1], size[0], 3), float)
    arr += np.array((172, 158, 128))
    shared = rng.normal(0, sigma * 0.92, (size[1], size[0], 1))
    indep = rng.normal(0, sigma * 0.39, (size[1], size[0], 3))
    arr += shared + indep
    mask = rng.random((size[1], size[0])) < speckle_share
    vals = rng.normal(0, 26, (size[1], size[0], 1))
    arr = np.where(mask[..., None], arr + vals, arr)
    return Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), "RGB")


def _smooth_field(size, seed):
    """A generated-style field: the same scene, heavily smoothed
    (the model's too-clean texture)."""
    return _sand(size, seed).filter(ImageFilter.GaussianBlur(2.2))


def _boundary_step(image, placement):
    """Texture step across the placement's left edge: |inside -
    outside| grain energy sampled away from the edge itself."""
    d = _detail(image)
    rows = slice(200, image.height - 200)
    inside = d[rows, placement.x + 40:placement.x + 160].mean()
    outside = d[rows, placement.x - 160:placement.x - 40].mean()
    return abs(inside - outside)


class FieldGrainTests(unittest.TestCase):
    def _case(self):
        photo = _sand((700, 800), seed=11)
        frame = _smooth_field((2100, 800), seed=12)
        return frame, photo, w.Placement(700, 0, 700, 800)

    def test_grain_step_removed_on_plain_composite(self):
        frame, photo, placement = self._case()
        before = _boundary_step(
            _paste_plain(frame, photo, placement), placement)
        out, treatment = w.composite_photo_back(
            frame.copy(), photo, placement)
        after = _boundary_step(out, placement)
        self.assertGreater(before, 2.0)      # defect reproduced
        self.assertLess(after, 1.0)          # ~0.70 measured
        self.assertLess(after, before * 0.25)
        info = treatment["field_grain"]
        self.assertTrue(any(a > 0 for a in info["added_sigma"]))

    def test_grain_step_removed_on_redrawn_composite(self):
        frame, photo, placement = self._case()
        out, treatment = w.composite_photo_back(
            frame.copy(), photo, placement, interior_redrawn=True)
        self.assertLess(_boundary_step(out, placement), 1.0)
        self.assertIn("whole generated field's grain matched",
                      treatment["method"])

    def test_photo_pixels_byte_identical(self):
        frame, photo, placement = self._case()
        for redrawn in (False, True):
            out, _ = w.composite_photo_back(
                frame.copy(), photo, placement,
                interior_redrawn=redrawn)
            # Interior of the placement, clear of the feathered
            # edge transition (~82 px at this size), must be the
            # photo byte for byte.
            inner_out = out.crop((placement.x + 100, 100,
                                  placement.right - 100,
                                  placement.bottom - 100))
            inner_src = photo.crop((100, 100, photo.width - 100,
                                    photo.height - 100))
            self.assertEqual(inner_out.tobytes(), inner_src.tobytes())

    def test_grain_applied_to_generated_side(self):
        frame, photo, placement = self._case()
        out, _ = w.composite_photo_back(frame.copy(), photo, placement)
        # Far field must have gained texture (it was smooth).
        far_before = _detail(frame)[200:300, 60:300].mean()
        far_after = _detail(out)[200:300, 60:300].mean()
        self.assertGreater(far_after, far_before + 1.0)

    def test_excess_field_grain_softened(self):
        # Field grainier than the photo: matched down, not left.
        # Speckle-free textures so the step reflects fine grain.
        photo = _sand((700, 800), seed=21, sigma=2.0,
                      speckle_share=0.0)
        frame = _sand((2100, 800), seed=22, sigma=9.0,
                      speckle_share=0.0)
        placement = w.Placement(700, 0, 700, 800)
        out, treatment = w.composite_photo_back(
            frame.copy(), photo, placement)
        self.assertLess(_boundary_step(out, placement), 0.8)
        self.assertTrue(
            any(s > 0 for s in
                treatment["field_grain"]["soften_share"]))

    def test_structured_field_is_left_alone(self):
        # A field whose texture is scene structure (coarse-scale
        # pattern, empty fine scale -- a blurred redraw of stripes
        # and folds) is not grain: matching must skip it, or the
        # injected noise is pure error over a continuing scene.
        photo = _sand((700, 800), seed=31)
        arr = np.zeros((800, 2100, 3), float)
        arr += np.array((216, 212, 205))
        for y in range(800):
            if (y // 14) % 2:
                arr[y] -= 23
        structured = Image.fromarray(
            arr.astype(np.uint8), "RGB").filter(
            ImageFilter.GaussianBlur(1.2))
        placement = w.Placement(700, 0, 700, 800)
        out, treatment = w.composite_photo_back(
            structured.copy(), photo, placement)
        info = treatment["field_grain"]
        self.assertIsNotNone(info["skipped"])
        self.assertIn("structure", info["skipped"])
        self.assertEqual(info["added_sigma"], [0.0, 0.0, 0.0])

    def test_smooth_photo_is_noop(self):
        photo = Image.new("RGB", (700, 800), (170, 160, 140))
        frame = Image.new("RGB", (2100, 800), (170, 160, 140))
        placement = w.Placement(700, 0, 700, 800)
        out, treatment = w.composite_photo_back(
            frame.copy(), photo, placement)
        info = treatment["field_grain"]
        self.assertEqual(info["added_sigma"], [0.0, 0.0, 0.0])
        self.assertEqual(out.tobytes(), frame.tobytes())


def _paste_plain(frame, photo, placement):
    out = frame.copy()
    out.paste(photo, (placement.x, placement.y))
    return out


class DottedJoinTests(unittest.TestCase):
    """The staged route at the beach geometry: a known
    region composited in (stage join), then the photo composited
    into it (photo edges).  No flat, texture-free strip may
    remain at any of the four vertical boundaries."""

    def _run_stages(self):
        W, H = 2400, 1056
        master = _sand((W, H), seed=97)
        known = master.crop((648, 0, 1752, H)).resize(
            (664, 634), Image.LANCZOS).resize((1104, H), Image.LANCZOS)
        photo = master.crop((945, 0, 1455, H))
        frame = master.copy()
        frame.paste(known, (648, 0))
        f1, _ = w.composite_photo_back(
            frame, known, w.Placement(648, 0, 1104, H),
            interior_redrawn=True, join_texture=True)
        f2, _ = w.composite_photo_back(
            f1, photo, w.Placement(945, 0, 510, H),
            interior_redrawn=True)
        return f2

    def _column_detail(self, image):
        d = _detail(image)[300:800]
        return d.mean(axis=0)

    def test_no_flat_strip_at_stage_joins(self):
        out = self._run_stages()
        prof = self._column_detail(out)
        for xc in (648, 1752):  # the two stage joins
            control = np.median(np.concatenate(
                [prof[xc - 220:xc - 160], prof[xc + 160:xc + 220]]))
            flat = [x for x in range(xc - 20, xc + 21)
                    if prof[x] < control * 0.55]
            self.assertLessEqual(
                len(flat), 3,
                f"stage join x={xc}: flat columns {flat}")
            strip = prof[xc - 7:xc + 8].mean()
            self.assertGreater(
                strip, control * 0.6,
                f"stage join x={xc}: strip {strip:.2f} vs "
                f"control {control:.2f}")

    def test_photo_edge_strip_narrowed(self):
        out = self._run_stages()
        prof = self._column_detail(out)
        for xc in (945, 1455):  # the two photo edges
            control = np.median(np.concatenate(
                [prof[xc - 220:xc - 160], prof[xc + 160:xc + 220]]))
            flat = [x for x in range(xc - 20, xc + 21)
                    if prof[x] < control * 0.55]
            # 2.2.0 smeared a 10-11 px flat strip here; the
            # texture-preserving repair leaves at most the
            # feather's own ~2 px.
            self.assertLessEqual(len(flat), 3,
                                 f"photo edge x={xc}: flat {flat}")


class FullFrameUpscaleCrashTests(unittest.TestCase):
    """The 2.2.0 Full-frame run (2026-12-19): generation
    finished all 25 steps, then the job died in the upscaling
    phase with "string indices must be integers, not 'str'".
    Cause: generate_fullframe_one handed render_upscale_layer
    the bare string "remacri" where every other caller passes
    the upscale_model_def dict, and _comfy_upscale_once indexes
    model["file"].  The prompt was not involved -- the failing
    run happened to be an empty prompt with Auto-describe on, but
    any Full-frame job whose native generation is smaller than
    the final frame (so delivery needs the AI upscale pass) hit
    it.  The 2.1.0 tests mocked render_upscale_layer outright,
    which is why it shipped.  These tests run the REAL layer
    renderer; only the ComfyUI boundary is mocked."""

    def _fake_run(self, workflow, progress, **kwargs):
        types = [n["class_type"] for n in workflow.values()]
        if "UpscaleModelLoader" in types:
            scale = next((n["inputs"] for n in workflow.values()
                          if n["class_type"] == "ImageScale"), None)
            size = ((scale["width"], scale["height"]) if scale
                    else (4224, 8960))
            return Image.new("RGB", size, (160, 150, 140))
        return Image.new("RGB", (1056, 2240), (150, 140, 130))

    def test_fullframe_delivery_upscale_completes(self):
        caption = ("a young woman with long blonde hair wearing "
                   "a white dress standing on a dirt path through "
                   "pale sand dunes under a bright sky")
        source = Image.new("RGB", (800, 1000), (170, 160, 150))
        phases = []

        def progress(message, state=None):
            phases.append((state or {}).get("phase"))

        with mock.patch.object(w, "require_qwen_edit_nodes",
                               return_value=True), \
             mock.patch.object(w, "upload_image",
                               side_effect=lambda img, name: name), \
             mock.patch.object(w, "run_comfy",
                               side_effect=self._fake_run):
            image, info = w.generate_fullframe_one(
                source, "iphone", "full", caption, 42, 25, 30.0,
                False, progress, profile="16gb",
                model=dict(w.WALLPAPER_MODEL_DEFS["qwen_full_frame"],
                           key="qwen_full_frame"),
                state_out={})
        self.assertEqual(image.size, (1320, 2860))
        self.assertIn("upscaling", phases)
        layer = info["full_frame"]["delivery_layer"]
        self.assertEqual(layer["method"], "ai")
        self.assertEqual(layer["target_size"], [1320, 2860])

    def test_layer_renderer_resolves_a_bare_model_key(self):
        # The shared renderer itself is hardened: a bare key
        # string resolves through upscale_model_def instead of
        # reaching model["file"] as a string index.
        image = Image.new("RGB", (200, 200), (150, 140, 130))
        with mock.patch.object(w, "upload_image",
                               side_effect=lambda img, name: name), \
             mock.patch.object(
                 w, "run_comfy",
                 side_effect=lambda workflow, progress, **kw:
                     Image.new("RGB", (400, 400), (150, 140, 130))):
            out, info = w.render_upscale_layer(
                image, (400, 400), "remacri")
        self.assertEqual(out.size, (400, 400))
        self.assertEqual(info["method"], "ai")


if __name__ == "__main__":
    unittest.main()
