"""The photo-boundary seam in Extend, on synthetic fixtures only.

A real Qwen ultrawide on 2026-12-14 had a clear vertical line through
white bedding at the photo's edge, sharpened by the later AI upscale.
Qwen redraws the whole frame at a slightly different tone, so a hard
paste of the real photo draws its rectangle; FLUX's generated strips
can drift in tone from the original they sit against.  These fixtures
are that shape -- pale striped bedding, a wall, a dark block crossing
one seam and a subject the model redrew differently -- never a real
photo.

V2 (the real retest the same night): tones and stripes mostly aligned,
but a thin dark vertical line remained exactly at the boundary.  Two
causes tone work cannot fix -- the final rectangle was fitted
independently of the native one, exposing about two final pixels of
redrawn photo, and the model/Lanczos line in the first generated
pixels.  The v2 fixtures measure the line itself (column/row anomaly),
not just mean tone.
V3 (2026-12-15): the line was gone and the straight rectangle was
still awful -- sharp grainy photo against soft sized-up Qwen.  Local
blurred gain map, correction both sides, texture match, wide
subject-protected feather; fixtures measure tone, line and texture
energy across the seam.
V4 (2026-12-15, "It's CLOSE"): the bedding seam was gone but cut-off
fingertips ended flat.  General fix only -- the prompt asks the model
to complete anything cut off, the boundary repair keeps the model's
pixels where the sides differ, and subject protection hands over
across a narrow transition.  Fixtures cover every edge, a corner,
varied scenes and colours, FLUX, and the no-continuation limit.
"""

import math
import random
import re
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageChops, ImageDraw, ImageFilter  # noqa: E402
import wallpaper_app as w  # noqa: E402


def _scene(size, stripe_shift=0, subject=(150, 40, 50)):
    """One continuous room: wall, striped bedding with folds and grain,
    a dark block and a subject.  Cropping the photo out of it means the
    generated side has a true continuation to be measured against."""
    width, height = size
    image = Image.new("RGB", size, (216, 212, 205))
    draw = ImageDraw.Draw(image)
    wall = height // 3
    for x in range(width):
        shade = 116 + 32 * x // width
        draw.line([(x, 0), (x, wall)], fill=(shade, shade + 5, shade + 16))
    for y in range(wall, height):
        base = 238 if ((y + stripe_shift) // 14) % 2 else 215
        draw.line([(0, y), (width, y)], fill=(base, base - 4, base - 11))
    folds = Image.new("L", (width, 1))
    folds.putdata([round(128 + 8 * math.sin(x / 90.0)
                         + 5 * math.sin(x / 31.0)) for x in range(width)])
    image = ImageChops.add(image, folds.resize(size).convert("RGB"),
                           1.0, -128)
    draw = ImageDraw.Draw(image)
    draw.rectangle([width * 0.28, height * 0.34, width * 0.40, height * 0.62],
                   fill=(54, 57, 70))                    # crosses a seam
    draw.rectangle([width * 0.43, height * 0.16, width * 0.57, height * 0.90],
                   fill=subject)
    draw.rectangle([width * 0.59, height * 0.42, width * 0.64, height * 0.58],
                   fill=subject)                         # inside a tone band
    rng = random.Random(7)
    grain = Image.new("L", (256, 256))
    grain.putdata([128 + rng.randint(-4, 4) for _ in range(256 * 256)])
    tiled = Image.new("L", size)
    for x in range(0, width, 256):
        for y in range(0, height, 256):
            tiled.paste(grain, (x, y))
    return ImageChops.add(image, tiled.convert("RGB"), 1.0, -128)


def _tone(image, gains, offsets):
    lut = []
    for gain, offset in zip(gains, offsets):
        lut += [max(0, min(255, round(gain * v + offset))) for v in range(256)]
    return image.point(lut)


def _redrawn(size):
    """What a whole-frame model hands back: contrast compressed, colour
    shifted, stripes a few pixels out of register, softer, and the
    subject redrawn a different shade."""
    scene = _scene(size, stripe_shift=3, subject=(178, 72, 62))
    return _tone(scene, (0.90, 0.88, 0.86), (8, 10, 14)).filter(
        ImageFilter.GaussianBlur(1.6))


def _low_step(image, at, vertical=True):
    """Mean low-frequency tone step across a seam: a few pixels each
    side, smoothed hard along it, so stripes and grain cancel and the
    line a viewer actually sees is what is measured."""
    if vertical:
        sides = [image.crop((at - 6, 0, at, image.height)),
                 image.crop((at, 0, at + 6, image.height))]
        profiles = [w._rgb_pixels(s.resize((1, image.height), Image.BOX)
                                  .filter(ImageFilter.GaussianBlur(12)))
                    for s in sides]
    else:
        sides = [image.crop((0, at - 6, image.width, at)),
                 image.crop((0, at, image.width, at + 6))]
        profiles = [w._rgb_pixels(s.resize((image.width, 1), Image.BOX)
                                  .filter(ImageFilter.GaussianBlur(12)))
                    for s in sides]
    return (sum(sum(abs(b[c] - a[c]) for c in range(3)) / 3
                for a, b in zip(*profiles)) / len(profiles[0]))


def _raw_step(image, x):
    return (sum(sum(abs(image.getpixel((x, y))[c]
                        - image.getpixel((x - 1, y))[c]) for c in range(3)) / 3
                for y in range(image.height)) / image.height)



def _darken_line(image, edge, at, amounts=(30, 34, 26, 10)):
    """A model boundary line: strongest at the rectangle, dying out
    over the first generated pixels (and one redrawn pixel inside)."""
    if edge in ("right", "bottom"):
        offsets = range(-1, len(amounts) - 1)
    else:
        offsets = range(1, -len(amounts) + 1, -1)
    for offset, amount in zip(offsets, amounts):
        for i in range(image.height if edge in ("left", "right")
                       else image.width):
            x, y = ((at + offset, i) if edge in ("left", "right")
                    else (i, at + offset))
            if 0 <= x < image.width and 0 <= y < image.height:
                image.putpixel((x, y), tuple(
                    max(0, c - amount) for c in image.getpixel((x, y))))
    return image


def _line_anomaly(image, at, lo, hi, vertical=True, width=6, clean=9):
    """Worst mean-luminance deviation of the first generated columns
    (or rows) from the straight line between the photo edge and clean
    background beyond the repair -- the thin line a viewer sees, which
    a low-frequency tone metric averages away."""
    def mean(k):
        return (sum(sum(image.getpixel((k, i) if vertical else (i, k))) / 3
                    for i in range(lo, hi)) / (hi - lo))
    edge, beyond = mean(at - 1), mean(at + clean)
    return max(abs(mean(at + d) - (edge + (beyond - edge) * (d + 1)
                                   / (clean + 1)))
               for d in range(width))

def _exact_beyond_feather(test, image, photo, p, feather, edges=("left", "right")):
    """The photo is pixel-exact everywhere the feather does not reach."""
    x0 = feather if "left" in edges else 0
    x1 = p.width - feather if "right" in edges else p.width
    y0 = feather if "top" in edges else 0
    y1 = p.height - feather if "bottom" in edges else p.height
    test.assertEqual(
        image.crop((p.x + x0, p.y + y0, p.x + x1, p.y + y1)).tobytes(),
        photo.crop((x0, y0, x1, y1)).tobytes())


class QwenSeamTests(unittest.TestCase):
    SIZE = (1600, 600)
    PLACEMENT = w.Placement(550, 0, 500, 600)   # touches top and bottom

    def _fixture(self):
        scene = _scene(self.SIZE)
        p = self.PLACEMENT
        photo = scene.crop((p.x, p.y, p.right, p.bottom))
        return scene, photo, _redrawn(self.SIZE)

    def test_striped_bedding_tone_line_gone_photo_pixel_exact(self):
        scene, photo, generated = self._fixture()
        p = self.PLACEMENT
        hard = generated.copy()
        hard.paste(photo, (p.x, p.y))
        fixed, seam = w.composite_photo_back(generated, photo, p,
                                             interior_redrawn=True)

        before = (_low_step(hard, p.right), _low_step(hard, p.x))
        after = (_low_step(fixed, p.right), _low_step(fixed, p.x))
        self.assertGreater(min(before), 6.0, before)   # a real line first
        for was, now in zip(before, after):
            # Production grain is deliberately unseeded; it moves this
            # six-pixel mean by a few hundredths between runs/Pillow
            # versions.  The relative bound below is the seam proof.
            self.assertLess(now, 1.15, (before, after))
            self.assertLess(now, was * 0.15, (before, after))
        # The stripes are still three pixels out of register -- no tone
        # treatment can re-draw them -- but the step a viewer picks out
        # as a straight line is the low-frequency one above.
        self.assertLess(_raw_step(fixed, p.right), _raw_step(hard, p.right))

        # Whole uncropped photo; pixel-exact beyond the v3 feather.
        self.assertGreater(seam["interior_feather_px"], 30)
        _exact_beyond_feather(self, fixed, photo, p,
                              seam["interior_feather_px"])
        self.assertEqual(seam["generated_edges"], ["left", "right"])
        self.assertTrue(seam["tone_match"]["applied"], seam)
        # The redraw was 0.90/0.88/0.86 gain; the fit finds its inverse
        # from the edge bands alone, redrawn subject and all.
        for gain, wanted in zip(seam["tone_match"]["gain"],
                                (1 / 0.90, 1 / 0.88, 1 / 0.86)):
            self.assertAlmostEqual(gain, wanted, delta=0.05, msg=seam)
        # And the background far from the seam is the photo's tone now,
        # not the model's, so the correction has nothing to fade back to.
        def far_error(image):
            box = (1400, 350, 1580, 560)
            return (sum(abs(a - b) for a, b in zip(
                image.crop(box).tobytes(), scene.crop(box).tobytes()))
                / len(scene.crop(box).tobytes()))
        self.assertLess(far_error(fixed), far_error(hard) * 0.5)

    def test_wildly_different_redraw_is_refused_not_wrecked(self):
        # Nothing corresponds, so no tone match, and a residual that big
        # is not a tone step either: the background comes through as it
        # was generated rather than being dragged toward the photo.
        photo = Image.new("RGB", (500, 600), (10, 200, 60))
        generated = Image.new("RGB", self.SIZE, (0, 0, 255))
        fixed, seam = w.composite_photo_back(generated, photo, self.PLACEMENT,
                                             interior_redrawn=True)
        self.assertFalse(seam["tone_match"]["applied"], seam)
        self.assertEqual(fixed.getpixel((100, 300)), (0, 0, 255))
        self.assertEqual(fixed.getpixel((1052, 300)), (0, 0, 255))  # at the seam
        self.assertEqual(fixed.crop((550, 0, 1050, 600)).tobytes(),
                         photo.tobytes())

    def test_extreme_but_corresponding_tone_is_clamped(self):
        scene, photo, _ = self._fixture()
        generated = _tone(scene, (0.65, 0.65, 0.65), (45, 45, 45))
        fixed, seam = w.composite_photo_back(generated, photo, self.PLACEMENT,
                                             interior_redrawn=True)
        self.assertTrue(seam["tone_match"]["applied"], seam)
        for gain in seam["tone_match"]["gain"]:   # true inverse is 1.54
            self.assertLessEqual(gain, w.SEAM_TONE_GAIN[1])
        for offset in seam["tone_match"]["offset"]:
            self.assertLessEqual(abs(offset), w.SEAM_TONE_OFFSET)
        # Far background: no value moved further than the cap, whatever
        # the fit wanted.
        box = (1400, 0, 1600, 600)
        moves = [abs(a - b) for a, b in zip(fixed.crop(box).tobytes(),
                                            generated.crop(box).tobytes())]
        self.assertLessEqual(max(moves), w.SEAM_TONE_MAX_MOVE)
        _exact_beyond_feather(self, fixed, photo, self.PLACEMENT,
                              seam["interior_feather_px"])

    def test_qwen_one_pass_end_to_end(self):
        # The real path: grey canvas out, a tone-shifted whole-frame
        # redraw back, sized to the ultrawide file, real photo restored.
        # The photo is cropped out of the room the model then redraws
        # whole, so its background really is a continuation of it.
        # Pinned to one stage: this geometry stages automatically
        # now, and what is under test here is the one-pass seam.
        native = w.QWEN_SIZES["ultrawide"]["full"]
        placed = w.fit_whole_photo((563, 704), native, "center")
        source = _scene(native).crop((placed.x, placed.y,
                                      placed.right, placed.bottom))
        seen = {}

        def fake_comfy(workflow, progress, **kw):
            return _redrawn(seen["canvas"].size)

        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image = lambda image, name: (seen.update(canvas=image), name)[1]
        w.run_comfy = fake_comfy
        image, info = w.generate_qwen_one(
            source, "ultrawide", "full", "quiet room", 7, 25, False,
            lambda message, state=None: None, stages=1)
        self.assertEqual(image.size, (3754, 1056))
        p = info["source_placement"]
        real = source.resize((p["width"], p["height"]), Image.LANCZOS)
        seam = info["seam_treatment"]
        _exact_beyond_feather(
            self, image, real,
            w.Placement(p["x"], p["y"], p["width"], p["height"]),
            seam["interior_feather_px"])
        self.assertEqual(seam["generated_edges"], ["left", "right"])
        self.assertTrue(seam["tone_match"]["applied"], seam)
        self.assertEqual(seam["correction_depth_px"], 293)  # long v3 decay
        # 2.0.4: the feather follows the frame's width as well as its
        # short side -- a 3754-wide seam blends over 146px, not 82.
        self.assertEqual(seam["interior_feather_px"], 146)
        self.assertLess(_low_step(image, p["x"] + p["width"]), 1.5)


class FluxAndGeometryTests(unittest.TestCase):
    def test_flux_strips_corrected_without_an_overlap_fit(self):
        # FLUX's frame holds the original pixels inside the rectangle,
        # so there is no redraw to measure a tone match from; the strip
        # tone step is taken out at the boundary, and the background
        # beyond every boundary treatment (correction, and the 2.0.4
        # boundary texture band) is left exactly as generated.
        size, p = (1600, 600), w.Placement(550, 0, 500, 600)
        scene = _scene(size)
        photo = scene.crop((p.x, p.y, p.right, p.bottom))
        generated = _redrawn(size)
        generated.paste(photo, (p.x, p.y))          # as generate_one builds it
        fixed, seam = w.composite_photo_back(generated, photo, p)
        self.assertIsNone(seam["tone_match"])
        self.assertGreater(_low_step(generated, p.right), 6.0)
        self.assertLess(_low_step(fixed, p.right), 1.0)
        self.assertLess(_low_step(fixed, p.x), 1.0)
        self.assertEqual(fixed.crop((p.x, p.y, p.right, p.bottom)).tobytes(),
                         photo.tobytes())
        treated = max(seam["correction_depth_px"],
                      seam["boundary_texture"]["right"]["depth_px"])
        beyond = (p.right + treated + 4, 0, 1600, 600)
        self.assertEqual(fixed.crop(beyond).tobytes(),
                         generated.crop(beyond).tobytes())

    def test_finish_result_top_only_iphone(self):
        # Bottom-anchored, photo touching three frame edges: only the
        # generated top is treated, and only near the seam.
        source = Image.new("RGB", (660, 880), (228, 222, 212))
        ImageDraw.Draw(source).rectangle([200, 300, 460, 800],
                                         fill=(150, 40, 50))
        generated = Image.new("RGB", (1328, 2864), (206, 201, 193))
        generated.paste(source.resize((1320, 1760), Image.LANCZOS), (0, 1100))
        out, info = w.finish_result(generated, source, "iphone", "full",
                                    profile="16gb")
        self.assertEqual(out.size, (1320, 2860))
        self.assertEqual(info["seam_treatment"]["generated_edges"], ["top"])
        self.assertEqual(out.crop((0, 1100, 1320, 2860)).tobytes(),
                         source.resize((1320, 1760), Image.LANCZOS).tobytes())
        near = out.getpixel((660, 1097))
        self.assertGreater(near[0], 220, near)      # met the photo's tone
        self.assertEqual(out.getpixel((660, 100)), (206, 201, 193))  # far: untouched

    def test_top_and_bottom_and_narrow_extension(self):
        scene = _scene((600, 1200))
        p = w.Placement(0, 250, 600, 700)
        photo = scene.crop((0, 250, 600, 950))
        generated = _redrawn((600, 1200))
        fixed, seam = w.composite_photo_back(generated, photo, p,
                                             interior_redrawn=True)
        self.assertEqual(seam["generated_edges"], ["top", "bottom"])
        hard = generated.copy()
        hard.paste(photo, (0, 250))
        # Background columns: the subject crossing the bottom edge is
        # protected opaque on purpose, so its own tone step is semantic,
        # not the rectangle line being measured.
        for at in (250, 950):
            self.assertLess(
                _low_step(fixed.crop((0, 0, 150, 1200)), at, vertical=False),
                _low_step(hard.crop((0, 0, 150, 1200)), at,
                          vertical=False) * 0.35, at)
        _exact_beyond_feather(self, fixed, photo, p,
                              seam["interior_feather_px"],
                              edges=("top", "bottom"))

        # Twelve generated pixels: the correction is truncated by the
        # frame, not tapered back to the model's tone inside them.
        photo = Image.new("RGB", (788, 400), (232, 226, 216))
        generated = Image.new("RGB", (800, 400), (208, 203, 195))
        fixed, seam = w.composite_photo_back(generated, photo,
                                             w.Placement(0, 0, 788, 400))
        self.assertEqual(seam["generated_edges"], ["right"])
        self.assertGreater(fixed.getpixel((789, 200))[0], 226)
        self.assertGreater(fixed.getpixel((799, 200))[0], 214)

    def test_photo_fills_frame_and_transparent_source(self):
        photo = _scene((800, 500))
        fixed, seam = w.composite_photo_back(
            Image.new("RGB", (800, 500), (0, 0, 255)), photo,
            w.Placement(0, 0, 800, 500), interior_redrawn=True)
        self.assertEqual(fixed.tobytes(), photo.tobytes())
        self.assertEqual((seam["generated_edges"], seam["correction_depth_px"],
                          seam["tone_match"]), ([], 0, None))

        # Transparency was flattened on white before generation, and the
        # composite agrees: hidden RGB under alpha never reaches a seam.
        rgba = Image.new("RGBA", (400, 400), (255, 0, 255, 0))
        ImageDraw.Draw(rgba).rectangle([100, 100, 300, 300],
                                       fill=(150, 40, 50, 255))
        fixed, _ = w.composite_photo_back(
            Image.new("RGB", (900, 400), (230, 225, 218)), rgba,
            w.Placement(250, 0, 400, 400), interior_redrawn=True)
        self.assertEqual(fixed.getpixel((260, 20)), (255, 255, 255))
        self.assertEqual(fixed.getpixel((450, 200)), (150, 40, 50))

    def test_subject_at_the_crop_gets_no_halo(self):
        # A dark subject ending at the crop with pale bedding generated
        # beyond it is a semantic edge, not a tone step: subject
        # scanlines are masked out of the residual, so the bedding in
        # front of it is harmonised like the rest and never painted
        # with the subject or smudged at its corners.
        photo = Image.new("RGB", (400, 500), (236, 230, 220))
        ImageDraw.Draw(photo).rectangle([260, 150, 400, 350],
                                         fill=(150, 30, 40))
        generated = Image.new("RGB", (1000, 500), (218, 213, 204))
        fixed, _ = w.composite_photo_back(generated, photo,
                                          w.Placement(300, 0, 400, 500))
        front = fixed.getpixel((704, 250))
        self.assertGreater(front[0], 228, front)       # bedding tone, no red
        self.assertLess(front[0] - front[2], 25, front)
        self.assertGreater(fixed.getpixel((704, 60))[0], 228)   # bedding met
        for y in (146, 154, 346, 354):                 # corners: no smudge
            self.assertGreater(fixed.getpixel((710, y))[0], 220, y)
        self.assertEqual(fixed.crop((300, 0, 700, 500)).tobytes(),
                         photo.tobytes())

    def test_correction_depth_follows_the_final_file(self):
        depths = {}
        for size in ((3754, 1056), (7680, 2160), (1320, 2860), (1920, 1080)):
            p = w.fit_whole_photo((800, 1000), size, "center")
            _, seam = w.composite_photo_back(
                Image.new("RGB", size, (220, 220, 220)),
                Image.new("RGB", (p.width, p.height), (220, 220, 220)), p)
            depths[size] = seam["correction_depth_px"]
        self.assertEqual(depths, {(3754, 1056): 78, (7680, 2160): 160,
                                  (1320, 2860): 98, (1920, 1080): 80})



class SeamLineV2Tests(unittest.TestCase):
    def test_native_rectangle_alignment_covers_the_redraw(self):
        # The exact retest arithmetic: 1440x1799 on the Qwen ultrawide
        # canvas.  A fresh final fit (x 1454, width 845) left the native
        # right edge, mapped to 2301.1, exposed beyond it.
        native = w.fit_whole_photo((1440, 1799), (2496, 704), "center")
        self.assertEqual((native.x, native.width), (966, 564))
        placed = w.aligned_placement(native, (2496, 704), (3754, 1056))
        self.assertEqual((placed.x, placed.y, placed.width, placed.height),
                         (1452, 0, 850, 1056))
        self.assertLessEqual(placed.x, 966 * 3754 / 2496)
        self.assertGreaterEqual(placed.right, 1530 * 3754 / 2496)
        # Every Qwen and FLUX canvas, every profile: the final rectangle
        # always covers the mapped generation rectangle, touching edges
        # stay exact, and the aspect price is the canvas sizing's own
        # anisotropy (up to about 1.3% on a Safe canvas), never a crop.
        sources = [(1440, 1799), (800, 1200), (3000, 2000), (1000, 1000),
                   (4032, 3024), (900, 1600)]
        canvases = []
        for key, sizes in w.QWEN_SIZES.items():
            for size in sizes.values():
                canvases.append((size, w.PRESETS_16GB[key]["final"],
                                 w.PRESETS_16GB[key]["anchor"], None))
                if key == "ultrawide":
                    canvases.append((size, (7680, 2160), "center", None))
        for presets in (w.PRESETS_16GB, w.PRESETS_12GB, w.PRESETS_8GB):
            for key, preset in presets.items():
                for mode in preset["modes"].values():
                    canvases.append((mode["generation"], preset["final"],
                                     preset["anchor"], mode["kind"]))
                    if key == "ultrawide":
                        canvases.append((mode["generation"], (7680, 2160),
                                         "center", mode["kind"]))
        for gen_size, out_size, anchor, kind in canvases:
            for source in sources:
                if kind is None:                    # Qwen: native fit
                    rect, rect_size = (w.fit_whole_photo(source, gen_size,
                                                         anchor), gen_size)
                else:                               # FLUX: as generate_one
                    final = (3754, 1056) if out_size == (7680, 2160) else out_size
                    rect = w.generation_placement(
                        w.fit_whole_photo(source, final, anchor), final,
                        gen_size, kind)
                    rect_size = final if kind == "padded-full" else gen_size
                placed = w.aligned_placement(rect, rect_size, out_size)
                sx, sy = out_size[0] / rect_size[0], out_size[1] / rect_size[1]
                self.assertLessEqual(placed.x, rect.x * sx + 1e-6)
                self.assertLessEqual(placed.y, rect.y * sy + 1e-6)
                self.assertGreaterEqual(placed.right, rect.right * sx - 1e-6)
                self.assertGreaterEqual(placed.bottom, rect.bottom * sy - 1e-6)
                if rect.x == 0:
                    self.assertEqual(placed.x, 0)
                if rect.right == rect_size[0]:
                    self.assertEqual(placed.right, out_size[0])
                if rect.y == 0:
                    self.assertEqual(placed.y, 0)
                if rect.bottom == rect_size[1]:
                    self.assertEqual(placed.bottom, out_size[1])
                true = source[0] / source[1]
                self.assertLess(abs(placed.width / placed.height / true - 1),
                                0.02, (gen_size, out_size, source, placed))

    def test_dark_boundary_line_removed_from_striped_bedding(self):
        size, p = (1600, 600), w.Placement(550, 0, 500, 600)
        scene = _scene(size)
        photo = scene.crop((p.x, p.y, p.right, p.bottom))
        generated = _darken_line(_darken_line(_redrawn(size), "right",
                                              p.right),
                                 "left", p.x)
        hard = generated.copy()
        hard.paste(photo, (p.x, p.y))
        fixed, seam = w.composite_photo_back(generated, photo, p,
                                             interior_redrawn=True,
                                             repair_px=6)
        self.assertEqual(seam["boundary_repair_px"], 6)
        self.assertGreater(_line_anomaly(hard, p.right, 380, 570), 15.0)
        self.assertLess(_line_anomaly(fixed, p.right, 380, 570), 2.0)
        _exact_beyond_feather(self, fixed, photo, p,
                              seam["interior_feather_px"])
        # Beyond the repair and correction, the generated scene is the
        # model's (tone-matched) pixels, not a smeared fill.
        self.assertLess(_low_step(fixed, p.right), 1.0)

    def test_qwen_retest_shape_end_to_end(self):
        # Native canvas, redrawn whole with a dark line at both native
        # edges, sized up (Lanczos spreads the line), real photo back at
        # the aligned rectangle.  Pinned to one stage: this is the
        # historical one-pass retest shape, which the automatic plan
        # now reaches in two stages (test_qwen_staged.py).
        native = w.QWEN_SIZES["ultrawide"]["full"]
        placed = w.fit_whole_photo((1440, 1799), native, "center")
        source = _scene(native).crop(
            (placed.x, placed.y, placed.right, placed.bottom)
        ).resize((1440, 1799), Image.LANCZOS)
        seen = {}

        def fake_comfy(workflow, progress, **kw):
            redrawn = _redrawn(native)
            return _darken_line(_darken_line(redrawn, "right", placed.right),
                                "left", placed.x)

        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image = lambda image, name: (seen.update(canvas=image), name)[1]
        w.run_comfy = fake_comfy
        image, info = w.generate_qwen_one(
            source, "ultrawide", "full", "quiet room", 7, 25, False,
            lambda message, state=None: None, stages=1)
        p = info["source_placement"]
        self.assertEqual((p["x"], p["width"]), (1452, 850))   # not 1454/845
        real = source.resize((p["width"], p["height"]), Image.LANCZOS)
        _exact_beyond_feather(
            self, image, real,
            w.Placement(p["x"], p["y"], p["width"], p["height"]),
            info["seam_treatment"]["interior_feather_px"])
        self.assertEqual(info["seam_treatment"]["boundary_repair_px"], 6)
        self.assertLess(_line_anomaly(image, p["x"] + p["width"], 700, 1000),
                        2.5)

    def test_hand_at_crop_no_halo_and_line_gone_beside_it(self):
        photo = Image.new("RGB", (400, 500), (238, 232, 222))
        draw = ImageDraw.Draw(photo)
        for y in range(0, 500, 7):                  # bedding stripes
            draw.line([(0, y), (400, y)], fill=(218, 210, 198))
        draw.rectangle([300, 200, 400, 320], fill=(188, 128, 96))   # hand
        draw.rectangle([330, 60, 400, 150], fill=(52, 38, 34))      # hair
        generated = Image.new("RGB", (1000, 500), (226, 220, 211))
        draw = ImageDraw.Draw(generated)
        for y in range(3, 500, 7):                  # stripes 3px out
            draw.line([(0, y), (1000, y)], fill=(207, 200, 189))
        generated = _darken_line(generated, "right", 700)
        fixed, _ = w.composite_photo_back(generated, photo,
                                          w.Placement(300, 0, 400, 500),
                                          repair_px=6)
        self.assertLess(_line_anomaly(fixed, 700, 360, 480), 2.5)
        for y in (260, 100):        # bedding in front of hand/hair: no halo
            for x in range(700, 708):
                red, green, blue = fixed.getpixel((x, y))
                self.assertGreater(red, 205, (x, y, (red, green, blue)))
                self.assertLess(red - blue, 30, (x, y, (red, green, blue)))
        self.assertEqual(fixed.crop((300, 0, 700, 500)).tobytes(),
                         photo.tobytes())

    def test_plain_wall_vertical_architecture_and_flux_scaled(self):
        # Plain wall with a real vertical door frame clear of the seam:
        # the line at the rectangle goes, the frame stays.
        size, p = (1200, 500), w.Placement(400, 0, 400, 500)
        scene = Image.new("RGB", size, (222, 218, 210))
        draw = ImageDraw.Draw(scene)
        draw.rectangle([880, 40, 896, 500], fill=(90, 78, 66))
        draw.rectangle([0, 430, 1200, 500], fill=(150, 138, 122))
        photo = scene.crop((p.x, 0, p.right, 500))
        generated = _darken_line(_tone(scene, (0.94,) * 3, (4,) * 3),
                                 "right", p.right)
        fixed, _ = w.composite_photo_back(generated, photo, p,
                                          interior_redrawn=True, repair_px=6)
        self.assertLess(_line_anomaly(fixed, p.right, 60, 400), 2.0)
        self.assertLess(fixed.getpixel((888, 250))[0], 130)   # frame intact

        # FLUX scaled finish: strips around the generation rectangle, a
        # line at its edge, sized to the ultrawide file.
        source = _scene((720, 900))
        preset = w.PRESETS_16GB["ultrawide"]
        mode = preset["modes"]["safe"]
        gen_p = w.generation_placement(
            w.fit_whole_photo(source.size, preset["final"], "center"),
            preset["final"], mode["generation"], mode["kind"])
        generated = _redrawn(mode["generation"])
        generated.paste(source.resize((gen_p.width, gen_p.height),
                                      Image.LANCZOS), (gen_p.x, gen_p.y))
        generated = _darken_line(generated, "right", gen_p.right)
        out, info = w.finish_result(generated, source, "ultrawide", "safe",
                                    profile="16gb")
        p = info["source_placement"]
        self.assertEqual(info["native_source_placement"]["x"], gen_p.x)
        self.assertGreaterEqual(p["x"] + p["width"],
                                gen_p.right * 3754 / mode["generation"][0])
        self.assertLess(_line_anomaly(out, p["x"] + p["width"], 720, 1000),
                        3.0)
        self.assertEqual(
            out.crop((p["x"], p["y"], p["x"] + p["width"],
                      p["y"] + p["height"])).tobytes(),
            source.resize((p["width"], p["height"]), Image.LANCZOS).tobytes())

    def test_top_only_iphone_line_and_narrow_extension(self):
        source = Image.new("RGB", (660, 880), (230, 224, 214))
        ImageDraw.Draw(source).rectangle([200, 300, 460, 800],
                                         fill=(150, 40, 50))
        generated = Image.new("RGB", (1328, 2864), (214, 209, 200))
        generated.paste(source.resize((1320, 1760), Image.LANCZOS), (0, 1100))
        # Dark line in the generated sky just above the photo.
        for y, amount in ((1099, 34), (1098, 26), (1097, 12)):
            for x in range(1328):
                generated.putpixel((x, y), tuple(
                    max(0, c - amount) for c in generated.getpixel((x, y))))
        out, info = w.finish_result(generated, source, "iphone", "full",
                                    profile="16gb")
        self.assertEqual(info["seam_treatment"]["generated_edges"], ["top"])
        # Rows above the seam now ramp cleanly into the photo tone.
        rows = [sum(sum(out.getpixel((x, y))) / 3 for x in range(60, 300))
                / 240 for y in range(1092, 1102)]
        self.assertLess(max(abs(a - b) for a, b in zip(rows, rows[1:])), 6.0,
                        rows)
        self.assertEqual(out.crop((0, 1100, 1320, 2860)).tobytes(),
                         source.resize((1320, 1760), Image.LANCZOS).tobytes())

        # Three generated pixels: repair truncates, never crashes or
        # touches the photo.
        photo = Image.new("RGB", (397, 300), (235, 230, 220))
        generated = _darken_line(Image.new("RGB", (400, 300), (220, 215, 206)),
                                 "right", 397)
        fixed, _ = w.composite_photo_back(generated, photo,
                                          w.Placement(0, 0, 397, 300),
                                          repair_px=6)
        self.assertEqual(fixed.crop((0, 0, 397, 300)).tobytes(),
                         photo.tobytes())
        self.assertGreater(fixed.getpixel((397, 150))[0], 218)

def _bedroom(size=(1800, 1000), shift=0, hand_dx=0,
             hand=(196, 132, 98), grain=6, stripe_amp=13):
    """The real v3 failure shape: dark headboard, pillow, fine striped
    bedding with folds, hair/dress, and a hand crossing the crop."""
    width, height = size
    image = Image.new("RGB", size, (225, 210, 198))
    draw = ImageDraw.Draw(image)
    draw.rectangle([0, 0, width, 230], fill=(92, 66, 52))
    draw.ellipse([350, -80, 1500, 330], fill=(120, 88, 66))
    draw.rectangle([0, 0, 300, height], fill=(70, 62, 58))
    draw.rectangle([1550, 0, width, height], fill=(58, 54, 54))
    draw.rounded_rectangle([620, 190, 1330, 430], 60,
                           fill=(238, 228, 218))
    pixels = image.load()
    for y in range(400, height):
        period = 6 + (y - 400) / 90
        for x in range(width):
            fold = 7 * math.sin(x / 130 + y / 300) + 4 * math.sin(x / 47)
            stripe = stripe_amp * (0.5 + 0.5 * math.sin(
                2 * math.pi * (y + shift + x * 0.012) / period))
            base = 232 - stripe + fold - (y - 400) * 0.008
            pixels[x, y] = (int(base), int(base - 13), int(base - 20))
    draw = ImageDraw.Draw(image)
    for i in range(8):
        draw.line([(650 + i * 70, 410), (760 + i * 65, 260)],
                  fill=(214, 200, 188), width=3)
    draw.rounded_rectangle([620, 190, 1330, 430], 60,
                           outline=(205, 192, 180), width=4)
    draw.ellipse([760, 120, 1010, 520], fill=(62, 42, 36))
    draw.polygon([(700, 1000), (760, 420), (980, 380), (1060, 1000)],
                 fill=(158, 32, 42))
    draw.line([(980, 760), (1120 + hand_dx, 820)], fill=hand, width=46)
    for i, dy in enumerate((-28, -8, 14, 34)):
        draw.line([(1100 + hand_dx, 815 + dy // 2),
                   (1215 + hand_dx - i * 12, 800 + dy)],
                  fill=hand, width=17)
    if grain:
        image = ImageChops.add(
            image, Image.effect_noise(size, grain).convert("RGB"),
            1.0, -128)
    return image


def _soft_redraw():
    """Qwen sized up: stripes shifted and fainter, pale offset hand,
    no grain, down/up resampled, blurred, lighter and pinker, with
    the boundary line at both rectangle edges."""
    redrawn = _bedroom(shift=2, hand_dx=10, hand=(214, 170, 140),
                       grain=0, stripe_amp=9)
    redrawn = redrawn.resize((1200, 667), Image.LANCZOS).resize(
        (1800, 1000), Image.LANCZOS).filter(ImageFilter.GaussianBlur(1.3))
    redrawn = _tone(redrawn, (1.03, 0.99, 0.97), (7, 9, 10))
    return _darken_line(_darken_line(redrawn, "right", 1150),
                        "left", 600)


class SeamV3Tests(unittest.TestCase):
    PLACEMENT = w.Placement(600, 0, 550, 1000)

    def test_sharp_photo_soft_redraw_no_rectangle(self):
        # panhead2016's 2026-12-15 retest in miniature: grainy sharp photo,
        # smooth lighter Qwen with fainter stripes.  V2 matched tone
        # and removed the thin line and the rectangle was still awful.
        p = self.PLACEMENT
        photo = _bedroom().crop((p.x, 0, p.right, 1000))
        generated = _soft_redraw()
        hard = generated.copy()
        hard.paste(photo, (p.x, p.y))
        fixed, seam = w.composite_photo_back(
            generated, photo, p, interior_redrawn=True, repair_px=6)

        self.assertEqual(seam["interior_feather_px"], 78)
        self.assertIsNotNone(seam["local_gain"], seam)
        self.assertGreater(seam["texture_match"]["grain_sigma"], 2.0, seam)
        self.assertGreater(seam["texture_match"]["unsharp_percent"], 0, seam)
        # Tone step, thin-line anomaly and texture-energy step all go.
        self.assertGreater(_low_step(hard.crop((0, 450, 1800, 750)),
                                     p.right), 3.0)
        self.assertLess(_low_step(fixed.crop((0, 450, 1800, 750)),
                                  p.right), 1.5)
        self.assertLess(_line_anomaly(fixed, p.right, 500, 700), 2.5)
        def detail(image, box):
            return w._texture_energy(image.crop(box))
        # The step that reads as a seam is between the photo's own
        # texture (inside, beyond the feather) and the generated
        # surface just outside the edge: 2.0.4's boundary texture
        # match is what closes it, so the windows sit there, not in
        # the feather blend itself.
        feather = seam["interior_feather_px"]
        left = (p.right - feather - 69, 500, p.right - feather - 4, 700)
        right = (1155, 500, 1220, 700)
        self.assertGreater(detail(hard, left) - detail(hard, right), 2.5)
        self.assertLess(abs(detail(fixed, left) - detail(fixed, right)),
                        1.0, (detail(fixed, left), detail(fixed, right)))
        _exact_beyond_feather(self, fixed, photo, p,
                              seam["interior_feather_px"])
        # The hand crossing the crop: real fingers stay saturated and
        # single, bedding beside them carries no skin halo.
        finger = fixed.getpixel((1135, 800))
        self.assertGreater(finger[0] - finger[2], 45, finger)
        beside = fixed.getpixel((1170, 720))
        self.assertLess(beside[0] - beside[2], 35, beside)

    def test_subject_protection_keeps_mismatched_subject_opaque(self):
        # A dark subject the model redrew as bedding: the feather must
        # not dissolve it, while the bedding around it still feathers.
        photo = Image.new("RGB", (500, 600), (236, 230, 220))
        draw = ImageDraw.Draw(photo)
        for y in range(0, 600, 7):
            draw.line([(0, y), (500, y)], fill=(216, 208, 196))
        draw.rectangle([380, 200, 500, 400], fill=(70, 40, 36))
        generated = Image.new("RGB", (1600, 600), (228, 222, 213))
        draw = ImageDraw.Draw(generated)
        for y in range(3, 600, 7):
            draw.line([(0, y), (1600, y)], fill=(212, 205, 194))
        p = w.Placement(550, 0, 500, 600)
        fixed, seam = w.composite_photo_back(
            generated, photo, p, interior_redrawn=True, repair_px=6)
        self.assertGreater(seam["interior_feather_px"], 0, seam)
        subject = fixed.getpixel((1044, 300))   # 6px inside the edge
        self.assertLess(subject[0], 110, subject)
        self.assertLess(_low_step(fixed.crop((0, 440, 1600, 600)),
                                  p.right), 2.0)

    def test_plain_sky_and_architecture(self):
        size, p = (1600, 700), w.Placement(550, 0, 500, 700)
        scene = Image.new("RGB", size, (196, 214, 228))
        draw = ImageDraw.Draw(scene)
        for y in range(350):
            draw.line([(0, y), (1600, y)],
                      fill=(170 + y // 8, 196 + y // 12, 220))
        draw.rectangle([0, 500, 1600, 700], fill=(128, 116, 100))
        draw.rectangle([1240, 180, 1262, 700], fill=(80, 70, 60))
        draw.rectangle([760, 260, 900, 700], fill=(150, 40, 50))
        scene = ImageChops.add(
            scene, Image.effect_noise(size, 5).convert("RGB"), 1.0, -128)
        photo = scene.crop((p.x, 0, p.right, 700))
        generated = _tone(scene.resize((1067, 467), Image.LANCZOS).resize(
            size, Image.LANCZOS).filter(ImageFilter.GaussianBlur(1.4)),
            (1.02, 1.0, 0.98), (6, 6, 6))
        generated = _darken_line(generated, "right", p.right)
        fixed, seam = w.composite_photo_back(
            generated, photo, p, interior_redrawn=True, repair_px=6)
        self.assertLess(_low_step(fixed.crop((0, 40, 1600, 300)),
                                  p.right), 1.5)
        self.assertLess(_line_anomaly(fixed, p.right, 60, 280), 2.5)
        self.assertLess(fixed.getpixel((1251, 400))[0], 130)  # frame intact
        _exact_beyond_feather(self, fixed, photo, p,
                              seam["interior_feather_px"])

    def test_sharp_redraw_gets_no_grain_or_unsharp(self):
        scene, p = _scene((1600, 600)), w.Placement(550, 0, 500, 600)
        photo = scene.crop((p.x, 0, p.right, 600))
        _, seam = w.composite_photo_back(
            _tone(scene, (0.96,) * 3, (5,) * 3), photo, p,
            interior_redrawn=True, repair_px=6)
        self.assertEqual(seam["texture_match"]["grain_sigma"], 0.0, seam)
        self.assertEqual(seam["texture_match"]["unsharp_percent"], 0, seam)


def _darken_span(image, edge, p, amounts=(30, 34, 26, 10)):
    """A boundary line on the rectangle's own span only."""
    offsets = (range(-1, len(amounts) - 1) if edge in ("right", "bottom")
               else range(1, -len(amounts) + 1, -1))
    for offset, amount in zip(offsets, amounts):
        span = (range(p.y, p.bottom) if edge in ("left", "right")
                else range(p.x, p.right))
        for i in span:
            x, y = {"right": (p.right + offset, i),
                    "left": (p.x + offset, i),
                    "bottom": (i, p.bottom + offset),
                    "top": (i, p.y + offset)}[edge]
            image.putpixel((x, y), tuple(
                max(0, c - amount) for c in image.getpixel((x, y))))
    return image


def _distance(a, b):
    return sum((x - y) ** 2 for x, y in zip(a, b)) ** 0.5


def _every_edge_scene(redraw=False):
    """Anything cut off, on every edge at once: tapered fingers ending
    just past the right edge and well past it, hair and a sleeve on
    the left, a trunk and a roof on top, legs below, and a diagonal
    branch through a corner.  The redraw is the same scene softer,
    paler, a couple of pixels out of register, with no grain."""
    size, p = (1400, 1000), w.Placement(450, 250, 500, 500)
    image = Image.new("RGB", size, (226, 220, 210))
    pixels = image.load()
    for y in range(1000):
        for x in range(1400):
            shade = (8 * math.sin(2 * math.pi * (y + (2 if redraw else 0)) / 9)
                     + 5 * math.sin(x / 140))
            base = 228 - shade - y * 0.018
            pixels[x, y] = (int(base), int(base - 7), int(base - 15))
    draw = ImageDraw.Draw(image)
    sh = 2 if redraw else 0
    skin = (202, 144, 110) if redraw else (188, 126, 92)
    dark = (72, 56, 52) if redraw else (56, 40, 38)
    teal = (58, 130, 132) if redraw else (38, 112, 116)
    wood = (148, 104, 68) if redraw else (128, 84, 50)
    red = (174, 58, 62) if redraw else (158, 36, 44)
    draw.ellipse([610, 330, 800, 560], fill=dark)
    draw.polygon([(580, 750), (630, 500), (800, 500), (850, 750)], fill=red)
    draw.line([(780, 430), (905, 400 + sh)], fill=skin, width=42)
    draw.ellipse([845, 345 + sh, 925, 465 + sh], fill=skin)
    for y, tip in [(368, 954), (402, 982), (436, 954)]:
        draw.line([(880, y + sh), (tip - 9, y + sh)], fill=skin, width=20)
        draw.ellipse([tip - 18, y - 10 + sh, tip, y + 10 + sh], fill=skin)
    for y in range(340, 430, 12):
        draw.line([(620, y), (447, y - 18 + sh)], fill=dark, width=6)
    draw.rectangle([420, 560 + sh, 640, 620 + sh], fill=teal)
    draw.rectangle([560, 247, 610, 430], fill=wood)
    draw.polygon([(700, 430), (760, 205 + sh), (820, 430)], fill=teal)
    draw.rectangle([560, 600, 596, 753], fill=wood)
    draw.rectangle([800, 600, 836, 792], fill=dark)
    draw.line([(850, 340), (1010, 180 + sh)], fill=wood, width=16)
    if not redraw:
        image = ImageChops.add(
            image, Image.effect_noise(size, 6).convert("RGB"), 1.0, -128)
    return image, p


def _cutoff_case(background, lower, colours, redraw=False):
    """One right-edge scene in any palette: a tapered shape ending 4px
    past the crop, a beam well past it, thin strands, and a diagonal."""
    size, p = (1050, 600), w.Placement(350, 0, 350, 600)
    lift = 16 if redraw else 0
    def shifted(colour):
        return tuple(min(255, c + lift) for c in colour)
    image = Image.new("RGB", size, shifted(background))
    draw = ImageDraw.Draw(image)
    draw.rectangle([0, 430, 1050, 600], fill=shifted(lower))
    for y in range(3 if redraw else 0, 600, 8):
        draw.line([(0, y), (1050, y)],
                   fill=tuple(max(0, c - 12) for c in shifted(background)))
    sh = 2 if redraw else 0
    first, second, third = (shifted(c) for c in colours)
    draw.rectangle([430, 180, 560, 520], fill=second)
    draw.line([(540, 150 + sh), (695, 150 + sh)], fill=first, width=24)
    draw.ellipse([686, 138 + sh, 704, 162 + sh], fill=first)
    draw.rectangle([540, 260 + sh, 748, 312 + sh], fill=third)
    for y in range(368, 424, 11):
        draw.line([(540, y), (722, y - 14 + sh)], fill=second, width=6)
    draw.line([(540, 540), (762, 452 + sh)], fill=first, width=18)
    if not redraw:
        image = ImageChops.add(
            image, Image.effect_noise(size, 6).convert("RGB"), 1.0, -128)
    return image, p


def _soften(image):
    soft = image.resize((image.width * 2 // 3, image.height * 2 // 3),
                        Image.LANCZOS).resize(image.size, Image.LANCZOS)
    return _tone(soft.filter(ImageFilter.GaussianBlur(1.3)),
                 (1.03, 0.99, 0.97), (7, 9, 10))


class SeamV4Tests(unittest.TestCase):
    """Cut-off content, generally.  No fixture here is a real photo,
    and none of the code under test knows what any of it depicts."""

    def test_prompt_completes_anything_cut_off(self):
        scene = ("the same empty background continuing naturally, "
                 "no unrelated objects")
        prompt = w.qwen_prompt(scene)
        self.assertTrue(prompt.startswith(w.QWEN_TRIGGER))
        self.assertIn(scene, prompt)              # user's words verbatim
        self.assertGreater(prompt.index("Continue anything cut off"),
                           prompt.index(scene))
        for word in ("body parts", "hair", "clothing", "animals",
                     "furniture", "plants", "buildings",
                     "landscape", "flat cut", "no new",
                     "correct anatomy", "separate limbs",
                     "only as far as it would really go",
                     "never stretch or enlarge a subject",
                     "complete when", "leave it naturally",
                     "no accessories", "merge nothing into"):
            self.assertIn(word, prompt)
        self.assertIn("Continue anything cut off", w.qwen_prompt(""))
        self.assertIn("continued", w.wallpaper_prompt("a room"))
        self.assertIn("continued at the same scale", w.wallpaper_prompt(""))
        self.assertIn("correct anatomy", w.wallpaper_prompt("a room"))
        self.assertIn("correct anatomy", w.wallpaper_prompt(""))
        # Concise on purpose: a long anatomy lecture makes the model
        # dwell on bodies and invent people in plain scenes.
        self.assertLess(len(w.EDGE_COMPLETION), 900)
        # Exact pre-v6 prefill from History/batch maps to the current
        # one; an edited copy or any other words are never rewritten.
        self.assertIn(w.BACKGROUND_PROMPT, w.qwen_prompt(w.OLD_BACKGROUND_PROMPT))
        self.assertNotIn("empty background", w.qwen_prompt(w.OLD_BACKGROUND_PROMPT))
        self.assertIn(w.BACKGROUND_PROMPT, w.wallpaper_prompt(w.OLD_BACKGROUND_PROMPT))
        edited = w.OLD_BACKGROUND_PROMPT + " edited"
        self.assertIn(edited, w.qwen_prompt(edited))
        self.assertEqual(w.upgrade_background_prompt("  my words  "), "my words")

    def test_cut_off_content_survives_every_edge_and_corner(self):
        scene, p = _every_edge_scene()
        photo = scene.crop((p.x, p.y, p.right, p.bottom))
        generated = _soften(_every_edge_scene(redraw=True)[0])
        for edge in ("left", "right", "top", "bottom"):
            generated = _darken_span(generated, edge, p)
        fixed, seam = w.composite_photo_back(
            generated, photo, p, interior_redrawn=True, repair_px=6)
        self.assertEqual(seam["generated_edges"],
                         ["left", "right", "top", "bottom"])
        self.assertGreater(seam["subject_protection"]["edge_transition_px"], 4)
        background = (220, 212, 202)
        # Continuations a few pixels past each edge are still the thing
        # that was cut off -- including tips ending inside the repair
        # strip, which v3 flat-filled with background.
        for name, point, colour in (
                ("fingertip +4", (952, 370), (188, 126, 92)),
                ("finger +20", (970, 404), (188, 126, 92)),
                ("sleeve left", (435, 590), (38, 112, 116)),
                ("trunk top", (585, 248), (128, 84, 50)),
                ("roof top", (760, 230), (38, 112, 116)),
                ("leg +3", (578, 751), (128, 84, 50)),
                ("leg bottom", (818, 780), (56, 40, 38)),
                ("corner branch", (965, 225), (128, 84, 50))):
            pixel = fixed.getpixel(point)
            self.assertLess(_distance(pixel, colour),
                            _distance(pixel, background), (name, pixel))
        # And a tip still ends: background beyond it, no smear or halo,
        # and the v3 background seam beside it stays gone.
        beyond = fixed.getpixel((978, 370))
        self.assertLess(_distance(beyond, background), 45, beyond)
        self.assertLess(_line_anomaly(fixed, p.right, 620, 730), 3.0)
        _exact_beyond_feather(self, fixed, photo, p,
                              seam["interior_feather_px"],
                              edges=("left", "right", "top", "bottom"))

    def test_varied_scenes_colours_and_content(self):
        cases = (
            ("bedding", (232, 222, 210), (220, 206, 192),
             ((188, 126, 92), (56, 40, 38), (158, 36, 44))),
            ("landscape", (168, 198, 220), (92, 128, 74),
             ((110, 76, 46), (42, 82, 48), (170, 60, 44))),
            ("night architecture", (50, 58, 78), (38, 42, 56),
             ((216, 172, 108), (64, 150, 150), (226, 226, 220))),
            ("studio clothing", (202, 192, 208), (176, 164, 184),
             ((104, 52, 140), (44, 34, 40), (198, 150, 62))),
        )
        for name, background, lower, colours in cases:
            with self.subTest(name=name):
                scene, p = _cutoff_case(background, lower, colours)
                photo = scene.crop((p.x, p.y, p.right, p.bottom))
                generated = _darken_span(
                    _soften(_cutoff_case(background, lower, colours,
                                         redraw=True)[0]), "right", p)
                fixed, seam = w.composite_photo_back(
                    generated, photo, p, interior_redrawn=True, repair_px=6)
                self.assertGreater(seam["interior_feather_px"], 0, seam)
                for point, colour in (((702, 152), colours[0]),
                                      ((730, 288), colours[2]),
                                      ((740, 462), colours[0])):
                    pixel = fixed.getpixel(point)
                    self.assertLess(_distance(pixel, colour),
                                    _distance(pixel, background),
                                    (name, point, pixel))
                beyond = fixed.getpixel((726, 152))
                self.assertLess(_distance(beyond, background),
                                _distance(beyond, colours[0]),
                                (name, beyond))

    def test_near_the_edge_and_no_continuation(self):
        # A subject that stops short of the crop keeps its own edge; one
        # the model failed to continue is softened at the very edge
        # only -- never dissolved, and no halo painted beyond it.  The
        # prompt is the real fix for that case; no composite can invent
        # a fingertip the model did not paint.
        p = w.Placement(350, 0, 350, 600)
        photo = Image.new("RGB", (350, 600), (236, 230, 220))
        draw = ImageDraw.Draw(photo)
        for y in range(0, 600, 7):
            draw.line([(0, y), (350, y)], fill=(216, 208, 196))
        draw.rectangle([180, 90, 318, 210], fill=(70, 40, 36))   # 32px short
        draw.rectangle([180, 330, 350, 470], fill=(70, 40, 36))  # cut off
        generated = Image.new("RGB", (1050, 600), (228, 222, 213))
        draw = ImageDraw.Draw(generated)
        for y in range(3, 600, 7):
            draw.line([(0, y), (1050, y)], fill=(212, 205, 194))
        fixed, _ = w.composite_photo_back(
            _darken_span(generated, "right", p), photo, p,
            interior_redrawn=True, repair_px=6)
        self.assertLess(fixed.getpixel((660, 150))[0], 110)   # own edge kept
        self.assertGreater(fixed.getpixel((690, 150))[0], 190)
        self.assertLess(fixed.getpixel((682, 400))[0], 110)   # not dissolved
        edge = fixed.getpixel((699, 400))
        self.assertGreater(edge[0], 120, edge)                # no razor cut
        front = fixed.getpixel((706, 400))
        self.assertGreater(front[0], 190, front)              # no halo
        self.assertLess(front[0] - front[2], 30, front)

    def test_flux_continuation_is_not_erased_either(self):
        scene, p = _cutoff_case((232, 222, 210), (220, 206, 192),
                                ((188, 126, 92), (56, 40, 38), (158, 36, 44)))
        photo = scene.crop((p.x, p.y, p.right, p.bottom))
        generated = _soften(_cutoff_case(
            (232, 222, 210), (220, 206, 192),
            ((188, 126, 92), (56, 40, 38), (158, 36, 44)), redraw=True)[0])
        generated.paste(photo, (p.x, p.y))       # FLUX: original inside
        fixed, _ = w.composite_photo_back(
            _darken_span(generated, "right", p), photo, p, repair_px=6)
        tip = fixed.getpixel((702, 152))
        self.assertLess(_distance(tip, (188, 126, 92)),
                        _distance(tip, (232, 222, 210)), tip)
        self.assertEqual(fixed.crop((p.x, p.y, p.right, p.bottom)).tobytes(),
                         photo.tobytes())
        self.assertLess(_line_anomaly(fixed, p.right, 30, 110), 3.0)

    def test_subject_transition_scales_with_every_preset(self):
        for size, expected in (((3754, 1056), 10), ((7680, 2160), 20),
                               ((1320, 2860), 12), ((3024, 1964), 18),
                               ((1920, 1080), 10)):
            scale = w._seam_scale(size)
            photo = Image.new("RGB", (500, 500), (220, 220, 220))
            frame = Image.new("RGB", (900, 900), (220, 220, 220))
            _, transition = w._seam_mask(
                frame, photo, w.Placement(200, 200, 500, 500),
                ("left", "right", "top", "bottom"), 84, scale)
            self.assertEqual(transition, expected, size)


class CurrentPillowTests(unittest.TestCase):
    def test_backend_has_no_removed_or_deprecated_pillow_calls(self):
        # panhead2016's real Windows crash, 2026-12-15: the installer gets
        # current Pillow, where the old expression evaluator is gone.
        # Keep both that API and the deprecated pixel accessor out.
        source = (Path(w.__file__).read_text(encoding="utf-8"))
        self.assertIsNone(re.search(r"\bImageMath\s*\.\s*eval\s*\(", source))
        self.assertIsNone(re.search(r"\.getdata\s*\(", source))
        self.assertIsNone(re.search(
            r"\bImage\s*\.\s*(?:ANTIALIAS|LINEAR|CUBIC)\b", source))

    def test_gain_map_lookups_are_exact_for_every_channel_pair(self):
        first = Image.frombytes(
            "L", (256, 256),
            bytes(x for _ in range(256) for x in range(256)))
        second = Image.frombytes(
            "L", (256, 256),
            bytes(y for y in range(256) for _ in range(256)))
        gain_table, apply_table = w._gain_map_tables(100, 164)
        self.assertEqual(
            w._lookup_channel_pair(first, second, gain_table).tobytes(),
            bytes(max(100, min(164, ((x + 10) * 128) // (y + 10)))
                  for y in range(256) for x in range(256)))
        self.assertEqual(
            w._lookup_channel_pair(first, second, apply_table).tobytes(),
            bytes(min(255, (x * y) // 128)
                  for y in range(256) for x in range(256)))


if __name__ == "__main__":
    unittest.main()
