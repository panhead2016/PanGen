"""PanGen 1.6.3: the repetition check learns the shape it missed.

1.6.2 required two bands of one kind.  A real retest came back
pink plateau at the frame edge, one deep lavender trough
(prominence 60) and one pink peak (35) with a vertical pane
shadow: two pink bands, one qualifying band of either kind, a
higher score than the flagged original -- and no flag.  These
fixtures encode that measured profile shape synthetically (no
real photo) plus the controls that must still not flag: one soft
band, one band with a subject continuing from the seam, clean
sky, sunset strata in the photo itself, and sharp architecture.
"""

import math
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw, ImageFilter  # noqa: E402
import wallpaper_app as w  # noqa: E402

PLACEMENT = w.Placement(0, 600, 800, 800)


def _gradient(size=(800, 600), top=(150, 140, 175), bottom=(225, 185, 168),
              bands=()):
    image = Image.new("RGB", size)
    draw = ImageDraw.Draw(image)
    for y in range(size[1]):
        t = y / max(1, size[1] - 1)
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
    draw.ellipse([300, 30, 500, 300], fill=(74, 54, 44))
    draw.rectangle([280, 280, 530, 800], fill=(60, 58, 66))
    return photo


def _assess(generated, photo=None):
    photo = photo or _plain_photo()
    frame = Image.new("RGB", (800, 1400))
    frame.paste(generated, (0, 0))
    frame.paste(photo, (0, 600))
    return w._qwen_repetition_assessment(frame, photo, PLACEMENT)


def _missed_shape(pane=True):
    """Pink plateau, lavender trough, pink peak: the 1.6.2 miss."""
    # Measured shape: flat pink plateau at the far edge, deep
    # lavender trough, pink peak, fade to the seam.
    keys = [(0, (238, 175, 188)), (170, (238, 175, 188)),
            (330, (168, 152, 190)), (470, (242, 182, 186)),
            (600, (212, 186, 186))]
    image = Image.new("RGB", (800, 600))
    draw = ImageDraw.Draw(image)
    for y in range(600):
        for (y0, c0), (y1, c1) in zip(keys, keys[1:]):
            if y0 <= y <= y1:
                t = (y - y0) / max(1, y1 - y0)
                t = t * t * (3 - 2 * t)
                colour = tuple(round(c0[c] + (c1[c] - c0[c]) * t)
                               for c in range(3))
                break
        draw.line([(0, y), (800, y)], fill=colour)
    if pane:
        draw = ImageDraw.Draw(image)
        draw.rectangle([300, 0, 400, 600], fill=(150, 140, 185))
        image = image.filter(ImageFilter.GaussianBlur(16))
    return image


class MissedShapeTests(unittest.TestCase):
    def test_pink_lavender_pink_with_pane_shadow_flagged(self):
        reading = _assess(_missed_shape())
        self.assertTrue(reading["flagged"], reading)
        bands = reading["sides"]["top"]["bands"]
        self.assertIn(bands["reason"],
                      ("strong oscillation", "edge band repeated",
                       "band with pane shadow"))

    def test_pink_lavender_pink_without_pane_still_flagged(self):
        self.assertTrue(_assess(_missed_shape(pane=False))["flagged"])

    def test_one_strong_band_with_pane_shadow_flagged(self):
        image = _gradient(bands=((300, 52, 60),))
        ImageDraw.Draw(image).rectangle([300, 0, 400, 600],
                                        fill=(140, 132, 178))
        image = image.filter(ImageFilter.GaussianBlur(16))
        self.assertTrue(_assess(image)["flagged"])

    def test_missed_shape_scores_above_one_band(self):
        missed = _assess(_missed_shape())["score"]
        one = _assess(_gradient(bands=((300, 48, 55),)))["score"]
        self.assertGreater(missed, one)


class ControlsStillCleanTests(unittest.TestCase):
    def test_one_soft_band_alone_not_flagged(self):
        self.assertFalse(
            _assess(_gradient(bands=((300, 48, 55),)))["flagged"])

    def test_one_band_with_subject_from_seam_not_flagged(self):
        # A subject continuing up from the seam occupies only the
        # near half; it is not a pane shadow and must not testify.
        image = _gradient(bands=((300, 48, 55),))
        ImageDraw.Draw(image).rectangle([330, 330, 470, 600],
                                        fill=(74, 54, 44))
        self.assertFalse(_assess(image)["flagged"])

    def test_edge_plateau_alone_not_flagged(self):
        # Flat pink at the edge fading once to the seam: one band.
        image = _gradient(top=(232, 170, 185), bottom=(205, 180, 190),
                          bands=((60, 26, 120),))
        self.assertFalse(_assess(image)["flagged"])

    def test_clean_sky_not_flagged(self):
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

    def test_sunset_strata_in_photo_switch_check_off(self):
        # Strata tight enough that the photo strip beside the seam
        # itself shows the repetition: the check switches off.
        # (Wider-spaced strata can still false-retry; disclosed.)
        strata = ((60, 34, 30), (170, -28, 30), (280, 34, 30),
                  (390, -24, 30), (500, 30, 30))
        generated = _gradient(top=(240, 170, 120),
                              bottom=(200, 130, 110), bands=strata)
        photo = _gradient((800, 800), top=(240, 170, 120),
                          bottom=(120, 100, 100),
                          bands=tuple((y // 4, a, wd)
                                      for y, a, wd in strata))
        reading = _assess(generated, photo)
        self.assertFalse(reading["flagged"], reading)
        self.assertFalse(reading["sides"]["top"]["photo_plain"], reading)

    def test_sharp_windows_over_plain_photo_not_flagged(self):
        image = Image.new("RGB", (800, 600), (172, 166, 160))
        draw = ImageDraw.Draw(image)
        for row in range(0, 600, 190):
            for col in range(0, 800, 195):
                x, y = col + 35, row + 35
                draw.rectangle([x, y, x + 150, y + 140],
                               fill=(88, 118, 150),
                               outline=(38, 38, 44), width=8)
                draw.line([(x + 75, y), (x + 75, y + 140)],
                          fill=(38, 38, 44), width=6)
        reading = _assess(image)
        self.assertFalse(reading["flagged"], reading)
        self.assertFalse(reading["sides"]["top"]["generated_soft"])


if __name__ == "__main__":
    unittest.main()
