"""PanGen 2.2.10: Cut out a logo's locate step asks for the
complete lockup.

The defect, proven on a real photo an hour after 2.2.9
shipped: the user reran Cut out a logo (Qwen) on the Harlem
Globetrotters backglass photo and the locate-then-extract
route WORKED -- the HARLEM wordmark came back with correct
lettering, pixel-real, on transparency.  But the wordmark is
a two-line lockup: GLOBETROTTERS sits directly beneath
HARLEM in the source, and it was not extracted.  The located
box had covered only the dominant top line.

Measured on that photo (749x662; boxes in 0-1000 relative
coordinates, read off the picture): HARLEM spans y 185-270,
GLOBETROTTERS y 270-325 -- the second line is about
two-thirds the first line's height and sits immediately
beneath it, effectively gapless.  Two changes, both in the
locate step:

- The locate request now asks for the complete logo lockup:
  every line of the lettering as one unit, from the topmost
  element to the bottommost, never just the largest line --
  and decorative elements that belong to the logo's own
  artwork and sit immediately around or flanking its
  lettering (stars are the named case; the second user's
  original instruction on the failing runs was "keep only
  logo and stars") are part of the lockup BY DEFAULT, inside
  the box with no extra instructions typed.  Scene elements
  around the logo -- players, objects, score displays, the
  surrounding picture -- stay outside it.
- The crop's vertical margin grows from 15% of the box to a
  full box height per side (sideways stays 15%): a box that
  still lands on one line of a lockup hands the editor the
  line above or below it as well.  The crop stays within
  three times the box's height, and routing -- decided on
  the box, before any margin -- does not move.

The vision model is a canned reply here; the parsing, the
crop arithmetic and the pixel-real end-to-end are the real
code.  No GPU claim: whether the real Qwen3-VL now boxes
both lines is the user's rerun on the same Globetrotters
photo, not this file.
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

SIZE = (400, 300)
GREEN = (10, 220, 30)
RED = (215, 12, 16)
REDRAWN_RED = (198, 40, 28)
NAVY = (20, 40, 160)
GOLD = (230, 180, 40)
PALE = (240, 240, 230)

# A two-line wordmark in the busy scene: two stacked lettering
# blocks with a hairline gap, read by the canned vision reply
# as one box.  Relative (600, 133, 898, 330) of 1000 is
# (240, 40, 359, 99) of the 400x300 scene.
LINE1 = (240, 40, 359, 69)
LINE2 = (240, 73, 359, 99)
LOGO_BOX = (240, 40, 359, 99)
LOCATE_REPLY = '{"x_min": 600, "y_min": 133, "x_max": 898, "y_max": 330}'
# The crop under 2.2.10's margins: 15% of the box's width per
# side (18px), a full box height (59px) above and below,
# clamped to the photo.
CROP_RECT = (222, 0, 377, 158)
CROP_SIZE = (155, 158)

# The real Globetrotters photo's geometry, measured off the
# picture (see the module docstring): photo 749x662; HARLEM
# at relative (340, 185, 680, 270), GLOBETROTTERS directly
# beneath it at (270, 270, 740, 325).
PHOTO_SIZE = (749, 662)
HARLEM_PX = (255, 122, 509, 179)
GLOB_PX = (202, 179, 554, 215)


def _b64(image):
    buffer = io.BytesIO(); image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def _contains(outer, inner):
    return (outer[0] <= inner[0] and outer[1] <= inner[1]
            and outer[2] >= inner[2] and outer[3] >= inner[3])


class InstructionTests(unittest.TestCase):
    def test_default_request_asks_for_the_whole_lockup(self):
        text = w.LOCATE_INSTRUCTION
        self.assertIn("the complete logo", text)
        self.assertIn("covers the WHOLE lockup as one unit", text)
        self.assertIn("every line of its", text)
        self.assertIn("topmost element to the bottommost", text)
        self.assertIn("never just the largest line", text)

    def test_flanking_stars_are_part_of_the_lockup_by_default(self):
        # No extra instructions typed anywhere in this test:
        # the stars language is in the standing request itself.
        text = w.LOCATE_INSTRUCTION
        self.assertIn("stars are the common case", text)
        self.assertIn("immediately around or flanking", text)
        self.assertIn("part of the lockup too and go inside "
                      "the box", text)

    def test_scene_around_the_logo_stays_outside(self):
        text = w.LOCATE_INSTRUCTION
        self.assertIn("the scene around the logo (players, "
                      "objects, score displays, the surrounding "
                      "picture)", text)

    def test_graph_carries_the_lockup_wording(self):
        graph = w.build_locate_workflow("loc.png", "TextGenerateV2")
        prompt = graph["3"]["inputs"]["prompt"]
        self.assertIn("WHOLE lockup", prompt)
        self.assertIn("stars are the common case", prompt)
        with_extra = w.build_locate_workflow(
            "loc.png", "TextGenerateV2", extra="keep only logo "
            "and stars")
        prompt = with_extra["3"]["inputs"]["prompt"]
        self.assertIn("WHOLE lockup", prompt)
        self.assertIn("keep only logo and stars", prompt)


class LockupCropTests(unittest.TestCase):
    def test_two_line_box_routes_to_a_crop_containing_both(self):
        box, status = w.parse_logo_locate_box(
            '{"x_min": 270, "y_min": 185, "x_max": 740, '
            '"y_max": 325}', PHOTO_SIZE)
        self.assertEqual(status, "located")
        self.assertEqual(box, (202, 122, 554, 215))
        crop = w.logo_crop_rect(box, PHOTO_SIZE)
        self.assertTrue(_contains(crop, HARLEM_PX), crop)
        self.assertTrue(_contains(crop, GLOB_PX), crop)

    def test_top_line_only_box_still_crops_the_line_below(self):
        # The 2.2.9 failure, as a fixture: the reply boxes
        # HARLEM alone.  The grown vertical margin -- one full
        # box height below -- puts GLOBETROTTERS' whole line
        # inside the extraction area anyway.
        box, status = w.parse_logo_locate_box(
            '{"x_min": 340, "y_min": 185, "x_max": 680, '
            '"y_max": 270}', PHOTO_SIZE)
        self.assertEqual(status, "located")
        self.assertEqual(box, HARLEM_PX)
        crop = w.logo_crop_rect(box, PHOTO_SIZE)
        self.assertLessEqual(crop[1], GLOB_PX[1])
        self.assertGreaterEqual(crop[3], GLOB_PX[3])
        # Unclamped here, so the margins read exactly: one box
        # height below, 15% of the width sideways.
        self.assertEqual(crop[3] - box[3], box[3] - box[1])
        self.assertEqual(crop[2] - box[2],
                         round((box[2] - box[0]) * 0.15))

    def test_single_line_box_crops_within_a_bounded_multiple(self):
        box = (300, 200, 500, 260)  # 200x60, mid-frame
        crop = w.logo_crop_rect(box, (800, 600))
        crop_w, crop_h = crop[2] - crop[0], crop[3] - crop[1]
        self.assertEqual(crop_h, 3 * (box[3] - box[1]))
        self.assertLessEqual(crop_h, 3 * (box[3] - box[1]))
        self.assertLessEqual(crop_w, 1.3 * (box[2] - box[0]) + 1)
        # Sideways margin is the 15% it always was.
        self.assertEqual(crop[0], box[0] - 30)
        self.assertEqual(crop[2], box[2] + 30)

    def test_lettering_plus_flanking_stars_box_crops_all_of_it(self):
        # Lettering at (150, 40)-(250, 80) of a 400x300 scene,
        # one star flanking each side at (118, 48)-(138, 72)
        # and (262, 48)-(282, 72).  The canned reply spans the
        # lettering AND both stars, as the request now asks.
        box, status = w.parse_logo_locate_box(
            '{"x_min": 295, "y_min": 133, "x_max": 705, '
            '"y_max": 267}', SIZE)
        self.assertEqual(status, "located")
        self.assertEqual(box, (118, 40, 282, 80))
        crop = w.logo_crop_rect(box, SIZE)
        self.assertTrue(_contains(crop, box), crop)
        for point in ((118, 48), (138, 72), (262, 48), (282, 72),
                      (150, 40), (250, 80)):
            self.assertTrue(crop[0] <= point[0] <= crop[2]
                            and crop[1] <= point[1] <= crop[3],
                            (point, crop))

    def test_routing_statuses_are_unchanged(self):
        # The margin grew; the decisions did not.  Whole-frame
        # and sliver replies read exactly as they did in 2.2.9.
        _, status = w.parse_logo_locate_box(
            '{"x_min": 0, "y_min": 0, "x_max": 1000, '
            '"y_max": 1000}', SIZE)
        self.assertEqual(status, "whole_frame")
        _, status = w.parse_logo_locate_box(
            '{"x_min": 100, "y_min": 400, "x_max": 900, '
            '"y_max": 420}', SIZE)
        self.assertEqual(status, "implausible")


def _busy_source():
    """The busy scene with the two-line wordmark up top: the
    lines carry detail a redraw would lose (a navy dot in the
    first line, a pale stroke and a gold square in the
    second)."""
    image = Image.new("RGB", SIZE, (24, 22, 30))
    draw = ImageDraw.Draw(image)
    draw.rectangle((10, 180, 120, 260), fill=(70, 60, 90))
    draw.rectangle((280, 200, 390, 280), fill=(40, 80, 60))
    draw.rectangle((20, 20, 90, 70), fill=(90, 70, 40))
    draw.rectangle(LINE1, fill=RED)
    draw.rectangle(LINE2, fill=RED)
    draw.rectangle((260, 50, 265, 55), fill=NAVY)
    draw.rectangle((300, 76, 303, 96), fill=PALE)
    draw.rectangle((330, 80, 339, 89), fill=GOLD)
    return image


def _crop_stage1():
    """Stage 1 done right ON THE CROP: both lines in place at
    their crop-relative positions, simplified to one flat
    redrawn red -- the details gone, as a redraw loses them."""
    image = Image.new("RGB", CROP_SIZE, GREEN)
    draw = ImageDraw.Draw(image)
    for line in (LINE1, LINE2):
        draw.rectangle((line[0] - CROP_RECT[0], line[1] - CROP_RECT[1],
                        line[2] - CROP_RECT[0], line[3] - CROP_RECT[1]),
                       fill=REDRAWN_RED)
    return image


class TwoLineRouteTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE",
                "require_klein", "require_qwen_edit_nodes",
                "upload_image", "run_comfy", "run_comfy_text",
                "_installed_background_model", "install_config",
                "_caption_model_installed", "_caption_node_class")
        self.old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v)
                                 for k, v in self.old.items()])
        w.OUTPUT_DIR = self.root / "output"
        w.APP_DATA_DIR = self.root / "app-data"
        w.ACTIVE_PROFILE = "12gb"
        w.install_config = lambda: {}
        w.require_klein = lambda cfg=None: True
        w.require_qwen_edit_nodes = lambda: True
        w._installed_background_model = lambda cfg=None: None
        w.upload_image = lambda image, name: name
        self.jobs = []
        self.addCleanup(lambda: [(w.JOBS.pop(j, None),
                                  w.CANCEL_EVENTS.pop(j, None))
                                 for j in self.jobs])
        w._caption_model_installed = lambda: True
        w._caption_node_class = lambda: "TextGenerateV2"
        w.run_comfy_text = lambda workflow, cancel_event=None, **kw: \
            LOCATE_REPLY

    def test_both_lines_come_back_pixel_real(self):
        queue = [_crop_stage1()]

        def run(workflow, progress, on_step=None, cancel_event=None,
                on_feed=None):
            if on_step:
                on_step(2, 4)
            return queue[0].copy()
        w.run_comfy = run
        w.JOBS["job"] = {"status": "running", "message": "",
                         "results": []}
        w.CANCEL_EVENTS["job"] = threading.Event()
        self.jobs.append("job")
        payload = {"action": "logo", "output": "auto", "prompt": "",
                   "image_base64": _b64(_busy_source()),
                   "source_name": "backglass.png", "seed": 7,
                   "logo_model": "qwen_edit", "trim_logo": False}
        w._logo_worker("job", payload)
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "crop")
        self.assertEqual(info["locate_box_px"], list(LOGO_BOX))
        self.assertEqual(info["locate_crop_px"], list(CROP_RECT))
        self.assertEqual(info["colour_source"], "original")
        crop = _busy_source().crop(CROP_RECT)
        with Image.open(w.OUTPUT_DIR / info["file"]) as image:
            final = image.convert("RGBA").copy()
        self.assertEqual(final.size, CROP_SIZE)
        # Both lines' pixels are the source crop's own --
        # including the second line's details, the ones 2.2.9
        # never reached: its gold square and pale stroke.
        fp, cp = final.load(), crop.load()
        seen = 0
        for y in range(final.height):
            for x in range(final.width):
                if fp[x, y][3] == 255:
                    seen += 1
                    self.assertEqual(fp[x, y][:3], cp[x, y][:3],
                                     f"pixel ({x}, {y})")
        self.assertGreater(seen, 1000)
        self.assertEqual(final.getpixel(
            (262 - CROP_RECT[0], 52 - CROP_RECT[1]))[:3], NAVY)
        self.assertEqual(final.getpixel(
            (334 - CROP_RECT[0], 84 - CROP_RECT[1]))[:3], GOLD)
        self.assertEqual(final.getpixel(
            (301 - CROP_RECT[0], 90 - CROP_RECT[1]))[:3], PALE)


class VersionTests(unittest.TestCase):
    def test_version(self):
        root = Path(__file__).resolve().parents[1]
        self.assertEqual(w.VERSION, "2.2.12")
        self.assertIn('Version = "2.2.12"',
                      (root / "windows/Logic.cs").read_text())
        self.assertIn('VERSION="2.2.12"',
                      (root / "windows/build.sh").read_text())


if __name__ == "__main__":
    unittest.main()
