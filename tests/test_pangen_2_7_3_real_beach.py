"""PanGen 2.2.3: the beach, on the real file.

2.2.1's whole-field grain match passed its synthetic rig
(texture step ~4.9 -> ~0.70) and then failed on the real
beach photo for BOTH compositing routes he tried:

* Qwen staged (2026-12-19, seed 539820846): the dotted
  stage-join bands still read through the sand.  Measured on
  the delivered file, each of the four vertical boundaries
  (two stage joins, two photo edges) carries a ~12px strip
  whose vertical/horizontal gradient ratio -- the zipper
  signature of the seam repair's alternating flat and textured
  scanlines -- runs 4.3-5.2x the local background.  The
  Full-frame run of the same photo (no composite at all)
  measures clean, so the strips are PanGen's own repair, not
  the model.  The synthetic case passed because its "known"
  layer was a Lanczos round-trip of the same master: perfectly
  registered, so a rebuilt row's ramp sat within a whisker of
  the kept rows and added grain buried the difference.  A real
  model redraw is misregistered by pixels, a rebuilt row's
  ramp differs from its kept neighbours by the full texture
  amplitude, and no amount of added grain hides an alternating
  base.  The repair itself had to carry texture.
* MOSS (2026-12-19, seed 750686952, "horrible still"): the
  composite rectangle's grain step fully visible.  Measured
  on the delivered file, the generated field's grain signature
  is fine sigma ~1.5 against the photo's ~7.4, with a
  coarse/fine ratio of ~2.0 -- over the structure gate's 1.6
  limit, so ``_match_field_grain`` classified the field as
  scene structure and skipped it entirely.  But the field's
  coarse energy is only ~0.21x the photo's own: it is not a
  drawn pattern, it is a soft (upscaled) generation, and blur
  eats the fine scale first, so a coarse/fine ratio alone
  cannot tell "blurred noise" from "drawn structure".  The
  gate now also requires the field's coarse energy to rival
  the photo's before it may call a field structure (the real
  MOSS field sits at 0.21x the photo's coarse sigma; a
  faithful redraw of striped bedding sits at 0.67x and stays
  skipped).

These tests rebuild both failing composites from the REAL
files: the source is the real photo (his 2026-12-18
edit-standard output, the file every beach run started
from), the MOSS field is the delivered 2.2.1 MOSS file
verbatim, and the staged test's master scene is his
Full-frame run of the same photo (2026-12-19, seed
1025062641) -- the one run with no composite in it, which
measures clean (zipper ratio 1.1-1.3 at the same columns),
so any strip the staged composite leaves is the composite's
own.  The specimens live in the workspace, not the repo
(they are personal photos), so the tests skip when the
files are absent; PANGEN_BEACH_DIR can point at the
workspace root.  Geometry is read off the delivered Qwen
file itself: the zipper strips sit exactly on the stage-join
and photo-edge columns, which fixes the placements used
here (the dropped source was a 0.75-aspect save; the
workspace copy is 0.802, so the fixture centre-crops it to
the delivered aspect -- the texture, which is what is being
measured, is the same).  On this construction the pre-fix
repair measures 4.1-5.2 at the four boundaries, matching
the delivered file; the texture-preserving repair
measures 1.5-1.8.
"""
import os
import sys
import unittest
from pathlib import Path

import numpy as np
from PIL import Image, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402

WS = Path(os.environ.get("PANGEN_BEACH_DIR", ROOT.parent))
IMG = WS / "user" / "media_library" / "image"
QWEN_OUT = IMG / ("16gb-16gb-16gb-16gb-16gb-2021-08-01-CSC1qVCsuO7"
                  "-s01-e-ultrawide-qwen-training-prompt-full"
                  "-20261219-172925-seed539820846.png")
FULLFRAME_OUT = IMG / ("16gb-16gb-16gb-16gb-16gb-2021-08-01-CSC1qVCsuO7"
                       "-s01-e-ultrawide-full-frame-full"
                       "-20261219-172000-seed1025062641.png")
MOSS_OUT = IMG / ("16gb-16gb-16gb-16gb-16gb-2021-08-01-CSC1qVCsuO7"
                  "-s01-e-ultrawide-full-20261219-173020"
                  "-seed750686952.png")
SOURCE = IMG / ("16gb-16gb-16gb-2021-08-01-CSC1qVCsuO7-s01-edit-standa"
                "-edit-standard-20261218-160323-seed2122130135.jpg")
PRESENT = (FULLFRAME_OUT.exists() and MOSS_OUT.exists()
           and SOURCE.exists())
SKIP = "real beach specimens not in this workspace"


def _zipper_ratio(image, xc, y0f=0.62, y1f=0.93):
    """Vertical/horizontal gradient ratio at column ``xc``,
    against the local background: the seam repair's rebuilt
    rows are smooth ramps (low horizontal gradient) whose tone
    alternates against the textured kept rows (high vertical
    gradient), so a repaired strip on grain reads ~4-5x while
    ordinary texture sits at ~1.0-1.5."""
    grey = np.asarray(image.convert("L"), float)
    y0, y1 = int(image.height * y0f), int(image.height * y1f)
    band = grey[y0:y1]
    vg = np.abs(np.diff(band, axis=0)).mean(axis=0)
    hg = np.abs(np.diff(band, axis=1)).mean(axis=0)
    hg = np.concatenate([hg, hg[-1:]])
    ratio = vg / np.maximum(hg, 0.5)
    best = 0.0
    for x in range(xc - 3, xc + 4):
        ctrl = np.median(np.concatenate(
            [ratio[x - 120:x - 60], ratio[x + 60:x + 120]]))
        best = max(best, ratio[x] / ctrl if ctrl else 0.0)
    return best


def _fine_sigma(image):
    sig = w._grain_signature(image)
    return sum(s[0] for s in sig) / 3.0


@unittest.skipUnless(PRESENT, SKIP)
class QwenRealBeachTests(unittest.TestCase):
    """The staged composite, rebuilt on the real scene."""

    KNOWN = None   # filled by _run
    PHOTO_P = None

    def _run(self):
        # The master scene is the Full-frame run of the same
        # photo: real model texture of the real scene, and --
        # the point -- no composite anywhere in its making, so
        # it carries no repair strips of its own (measured
        # 1.1-1.3 at the boundary columns below).
        master = Image.open(FULLFRAME_OUT).convert("RGB").resize(
            (2095, 589), Image.LANCZOS)
        known_p = w.Placement(565, 0, 963, 589)
        photo_p = w.Placement(825, 0, 443, 589)
        source = Image.open(SOURCE).convert("RGB")
        crop_w = int(source.height * photo_p.width / photo_p.height)
        left = (source.width - crop_w) // 2
        photo = source.crop((left, 0, left + crop_w, source.height)
                            ).resize((photo_p.width, photo_p.height), Image.LANCZOS)
        # The stage-1 result, as the final stage receives it:
        # the known rectangle at intermediate-canvas size.
        known_img = master.crop((known_p.x, 0, known_p.right, 589)
                                ).resize((1408, 864), Image.LANCZOS)
        frame = master.copy()
        # The final stage's redraw: the known content and the
        # photo as the model repaints them -- softer, and a few
        # pixels out of register with the real thing.
        frame.paste(known_img.resize((known_p.width, known_p.height), Image.LANCZOS),
                    (known_p.x, known_p.y))
        redraw = photo.resize((474, 589), Image.LANCZOS).resize(
            (photo_p.width, photo_p.height), Image.LANCZOS).filter(
            ImageFilter.GaussianBlur(0.5))
        frame.paste(redraw, (photo_p.x, photo_p.y))
        out, _seams = w._qwen_composite_stage(
            frame, known_img, known_p, photo, photo_p, 3)
        return out, photo, known_p, photo_p

    def test_no_zipper_strip_at_any_boundary(self):
        # Pre-fix, on this construction: ratios 4.3-5.2, the
        # same signature measured on the delivered file.
        out, _photo, _k, _p = self._run()
        for xc in (565, 825, 1268, 1528):
            self.assertLess(
                _zipper_ratio(out, xc), 1.8,
                f"zipper strip still at x={xc}: "
                f"{_zipper_ratio(out, xc):.2f}")

    def test_photo_interior_byte_identical(self):
        out, photo, _k, p = self._run()
        inner_out = out.crop((p.x + 120, 100, p.right - 120,
                              p.height - 100))
        inner_src = photo.crop((120, 100, photo.width - 120,
                                photo.height - 100))
        self.assertEqual(inner_out.tobytes(), inner_src.tobytes())


@unittest.skipUnless(PRESENT, SKIP)
class MossRealBeachTests(unittest.TestCase):
    """The plain composite over the real MOSS field."""

    def _run(self):
        delivered = Image.open(MOSS_OUT).convert("RGB")  # 2823x794
        p = w.Placement(1093, 0, 637, 794)
        photo = Image.open(SOURCE).convert("RGB").resize(
            (p.width, p.height), Image.LANCZOS)
        frame = delivered.copy()
        frame.paste(photo, (p.x, p.y))
        out, treatment = w.composite_photo_back(
            frame, photo, p, interior_redrawn=False, repair_px=5)
        return out, treatment, photo, p

    def test_structure_gate_treats_the_real_field(self):
        # Pre-fix: skipped as "scene structure" -- the gate
        # read the upscaled field's coarse/fine ratio (2.0)
        # and never looked at its absolute energy (0.21x the
        # photo's coarse sigma).
        _out, treatment, _photo, _p = self._run()
        info = treatment["field_grain"]
        self.assertIsNone(info["skipped"], info)
        self.assertTrue(info["applied"], info)

    def test_boundary_grain_step_closed(self):
        # Pre-fix: the photo's pooled fine sigma is 5.93
        # against the field's 1.48, and at the sand bands
        # below the delivered file steps 6.92 -> 3.46 across
        # the rectangle edge.
        out, _t, _photo, p = self._run()
        rows = (600, 720)
        inside = _fine_sigma(out.crop(
            (p.x + 40, rows[0], p.x + 200, rows[1])))
        outside = _fine_sigma(out.crop(
            (p.x - 200, rows[0], p.x - 40, rows[1])))
        self.assertLess(abs(inside - outside), 1.2,
                        f"grain step {inside:.2f} vs {outside:.2f}")


if __name__ == "__main__":
    unittest.main()
