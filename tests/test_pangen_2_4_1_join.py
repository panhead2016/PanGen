"""PanGen 2.1.1: staged-pass join banding on fine grain.

The previous Qwen stage is generated at the same megapixels on a
smaller rectangle and resized down into the final frame, so its
grain lands finer/weaker than the new stage's native grain outside
the join.  The boundary texture match only ever added texture when
the outside was softer; excess grain was untreated and read as a
vertical band on sand (2026-12-19 beach ultrawides: ~4.6 texture
energy inside the known region, ~6.0 outside).  Stage-join
composites now match symmetrically.
"""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402
from PIL import Image, ImageChops  # noqa: E402


def _grain(size, sigma, tone=(180, 170, 150)):
    base = Image.new("RGB", size, tone)
    return ImageChops.add(base, Image.effect_noise(size, sigma).convert("RGB"),
                          1.0, -128)


def _join_frame():
    frame = _grain((2400, 1056), 14)
    known = _grain((1200, 1056), 6)
    frame.paste(known, (600, 0))
    return frame, known, w.Placement(600, 0, 1200, 1056)


class JoinTextureTests(unittest.TestCase):
    def test_excess_grain_at_stage_join_is_matched_down(self):
        frame, known, placement = _join_frame()
        out, seam = w.composite_photo_back(
            frame, known, placement, interior_redrawn=True,
            join_texture=True)
        inside = w._texture_energy(out.crop((700, 200, 900, 800)))
        outside = w._texture_energy(out.crop((400, 200, 590, 800)))
        self.assertLess(abs(outside - inside), 1.0,
                        f"join step {inside:.2f} -> {outside:.2f}")
        self.assertGreater(seam["boundary_texture"]["left"]["soften_share"], 0)

    def test_photo_boundary_path_unchanged_without_join_flag(self):
        frame, known, placement = _join_frame()
        out, seam = w.composite_photo_back(
            frame, known, placement, interior_redrawn=True)
        self.assertEqual(
            seam["boundary_texture"]["left"]["soften_share"], 0.0)

    def test_known_interior_stays_byte_identical(self):
        frame, known, placement = _join_frame()
        out, _ = w.composite_photo_back(
            frame, known, placement, interior_redrawn=True,
            join_texture=True)
        self.assertEqual(out.crop((900, 200, 1500, 800)).tobytes(),
                         known.crop((300, 200, 900, 800)).tobytes())

    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.10")


if __name__ == "__main__":
    unittest.main()
