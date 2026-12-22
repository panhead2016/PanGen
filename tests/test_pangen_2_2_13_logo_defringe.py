"""PanGen 2.2.13: Cut out a logo leaves clean edges.

The 2.2.12 rerun on the backglass photo pulled the complete
lockup in the source's own pixels -- and showed the swap's
remaining flaw: the redraw's silhouette runs FAT in places, so
the final alpha keeps a rim of the photo's own background (and
the JPEG-ringed edge pixels beside the outlines), which the
pixel-real swap faithfully copies in.  Against transparency
the rim reads as dark splotches hugging the artwork.

2.2.13 adds a source-referenced defringe to the Qwen route's
swap (logo_defringe, run inside pixel_real_logo_colour after
the thin-feature recovery):

- In the alpha's boundary band, a pixel whose source colour
  IS the local background (estimated from the transparent
  pixels just outside the alpha, per edge region) becomes
  transparent; a pixel wearing a colour the logo itself wears
  keeps its claim -- the support palette, which refuses two
  kinds of colour: one the photo's frame edge wears (the
  background itself), and one worn only in the silhouette's
  outer ring that is explainable as a blend of the background
  and a real logo colour (the JPEG halo's exact shape); a
  blend pixel between the two has its alpha re-derived by
  projecting its colour onto the background-to-logo-colour
  span, and its colour unmixed, so no background tint rides
  into the composite.
- A background pocket the fat silhouette enclosed beyond the
  band -- a star's notch is the shape that proved it -- is
  flooded away where it connects back to the outside through
  background pixels or through pixels the band pass already
  lowered; a palette colour blocks the flood, and a
  background-coloured region the artwork fully encloses is
  never reached.
- Interior pixels are byte-untouched, and a logo colour that
  merely APPROACHES the local background (beyond the
  background limit) is kept whole: the defringe degrades to
  the 2.2.12 result rather than eroding artwork.

The change is recorded as colour_defringed_px alongside the
existing colour_* fields in the result record, the sidecar
and History.  The 2.2.8-2.2.12 logo suites pin the behaviour
the defringe must not disturb (the recovery's exact recovered
silhouettes among them); this file pins the defringe itself.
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


GREEN = (10, 220, 30)
BG = (16, 30, 92)               # the photo's flat dark background
RED = (215, 12, 16)
WHITE = (245, 244, 238)
REDRAWN_RED = (198, 40, 28)     # the redraw's near-miss colours
REDRAWN_WHITE = (232, 230, 222)
HALO = (115, 21, 54)            # a JPEG blend of RED and BG


def _star_points(cx, cy, r_out, r_in):
    import math
    points = []
    for i in range(10):
        radius = r_out if i % 2 == 0 else r_in
        angle = -math.pi / 2 + i * math.pi / 5
        points.append((cx + radius * math.cos(angle),
                       cy + radius * math.sin(angle)))
    return points


def _paint_logo(image):
    draw = ImageDraw.Draw(image)
    draw.rectangle([60, 40, 179, 119], fill=WHITE, outline=RED, width=3)
    draw.polygon(_star_points(205, 80, 10, 4), fill=WHITE, outline=RED)
    return image


def _true_logo_mask(size):
    # The artwork's footprint as the source paints it, taken
    # from the painting itself: every pixel that is not the
    # background.  (A mask redrawn in one channel rasterizes
    # the star's outline a few pixels differently; the source
    # is the authority.)
    painted = _paint_logo(Image.new("RGB", size, BG))
    mask = Image.new("L", size, 0)
    src, dst = painted.load(), mask.load()
    for y in range(size[1]):
        for x in range(size[0]):
            if src[x, y] != BG:
                dst[x, y] = 255
    return mask


def _fringe_source(size=(240, 160)):
    """The photo: a bright flat logo on a dark flat background,
    with a one-pixel JPEG halo ring around the artwork."""
    source = _paint_logo(Image.new("RGB", size, BG))
    ring = Image.new("L", size, 0)
    ring_draw = ImageDraw.Draw(ring)
    ring_draw.rectangle([59, 39, 180, 120], outline=255, width=1)
    ring_draw.ellipse([194, 69, 216, 91], outline=255, width=1)
    mask = _true_logo_mask(size)
    ring_px, mask_px = ring.load(), mask.load()
    for y in range(size[1]):
        for x in range(size[0]):
            if ring_px[x, y] and not mask_px[x, y]:
                source.putpixel((x, y), HALO)
    return source


def _fringe_stage1(size=(240, 160)):
    """The redraw, in place, in its own near-miss colours."""
    stage1 = Image.new("RGB", size, GREEN)
    draw = ImageDraw.Draw(stage1)
    draw.rectangle([60, 40, 179, 119], fill=REDRAWN_WHITE,
                   outline=REDRAWN_RED, width=3)
    draw.polygon(_star_points(205, 80, 10, 4), fill=REDRAWN_WHITE,
                 outline=REDRAWN_RED)
    return stage1


def _fat_cutout(size=(240, 160)):
    """The stage-2 cutout of the redraw, its silhouette drawn
    two pixels fat: it claims the halo ring and a ring of the
    photo's background around the whole logo, star included."""
    cutout = Image.new("RGBA", size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(cutout)
    draw.rectangle([58, 38, 181, 121], fill=REDRAWN_RED + (255,))
    draw.rectangle([61, 41, 178, 118], fill=REDRAWN_WHITE + (255,))
    draw.ellipse([193, 68, 217, 92], fill=REDRAWN_RED + (255,))
    draw.ellipse([197, 72, 213, 88], fill=REDRAWN_WHITE + (255,))
    return cutout


class DefringeUnitTests(unittest.TestCase):
    def test_fat_silhouette_loses_its_background_rim(self):
        source = _fringe_source()
        out, record = w.pixel_real_logo_colour(
            _fat_cutout(), _fringe_stage1(), source)
        self.assertEqual(record["source"], "original")
        self.assertGreater(record["defringed"], 0)
        mask = _true_logo_mask(source.size)
        mask_px, out_px, src_px = mask.load(), out.load(), source.load()
        width, height = source.size
        for y in range(height):
            for x in range(width):
                red, green, blue, alpha = out_px[x, y]
                if mask_px[x, y]:
                    # The artwork itself is the photo, byte for byte.
                    self.assertEqual((red, green, blue, alpha),
                                     src_px[x, y] + (255,))
                elif alpha >= 200:
                    # Nothing outside the artwork may stand opaque
                    # in the background's colour or the halo's.
                    self.assertGreater(
                        w._channel_distance((red, green, blue), BG), 40)
                    self.assertGreater(
                        w._channel_distance((red, green, blue), HALO), 40)

    def test_halo_pixels_come_out_unmixed(self):
        source = _fringe_source()
        out, _record = w.pixel_real_logo_colour(
            _fat_cutout(), _fringe_stage1(), source)
        # The halo ring beside the block's top edge: no longer
        # opaque, and its colour pulled from the blend toward
        # the outline colour it rings.
        red, green, blue, alpha = out.getpixel((100, 39))
        self.assertLess(alpha, 255)
        self.assertGreater(alpha, 0)
        self.assertLess(w._channel_distance((red, green, blue), RED),
                        w._channel_distance(HALO, RED))

    def test_star_notch_pocket_is_background(self):
        source = _fringe_source()
        out, _record = w.pixel_real_logo_colour(
            _fat_cutout(), _fringe_stage1(), source)
        # Inside the fat ellipse but in the notch between the
        # star's top points: photo background, however deep the
        # fat silhouette buried it.
        for point in ((200, 72), (202, 73), (210, 74)):
            self.assertEqual(out.getpixel(point)[3], 0)

    def test_interior_pixels_are_byte_untouched(self):
        source = _fringe_source()
        stage1 = _fringe_stage1()
        cutout = _fat_cutout()
        rgba = cutout.convert("RGBA")
        found = w.logo_colour_alignment(stage1, source,
                                        rgba.getchannel("A"))
        dx, dy = found["shift"]
        shifted = stage1.convert("RGB")
        shifted.paste(source.convert("RGB"), (dx, dy))
        swapped = shifted.convert("RGBA")
        swapped.putalpha(rgba.getchannel("A"))
        out, changed = w.logo_defringe(swapped, source, (dx, dy))
        self.assertGreater(changed, 0)
        width, height = source.size
        depth = w._logo_depth_layers(swapped.getchannel("A").tobytes(),
                                     width, height)
        mask = _true_logo_mask(source.size)
        mask_px = mask.load()
        out_px, swapped_px = out.load(), swapped.load()
        for y in range(height):
            for x in range(width):
                # The artwork's own deep interior is never visited:
                # only the band and background pockets may change.
                if mask_px[x, y] and depth[y * width + x] >= 4:
                    self.assertEqual(out_px[x, y], swapped_px[x, y])

    def test_edge_colour_approaching_background_is_kept(self):
        # The logo's outline colour approaches the background
        # (distance 34, beyond the background limit): the whole
        # cutout must survive untouched rather than erode.
        near_bg = (30, 30, 34)
        edge = (64, 58, 66)
        fill = (238, 236, 230)
        size = (200, 140)
        source = Image.new("RGB", size, near_bg)
        draw = ImageDraw.Draw(source)
        draw.rectangle([50, 35, 149, 104], fill=fill, outline=edge,
                       width=3)
        swapped = source.convert("RGBA")
        alpha = Image.new("L", size, 0)
        alpha_draw = ImageDraw.Draw(alpha)
        alpha_draw.rectangle([50, 35, 149, 104], fill=255)
        swapped.putalpha(alpha)
        out, changed = w.logo_defringe(swapped, source, (0, 0))
        self.assertEqual(changed, 0)
        self.assertEqual(out.tobytes(), swapped.tobytes())

    def test_no_verification_no_defringe(self):
        # A stage 1 that does not align with the photo: the swap
        # refuses, the record says so, and nothing is defringed.
        source = _fringe_source()
        stage1 = Image.new("RGB", source.size, GREEN)
        draw = ImageDraw.Draw(stage1)
        draw.rectangle([60, 40, 179, 119], fill=(20, 60, 200))
        out, record = w.pixel_real_logo_colour(
            _fat_cutout(), stage1, source)
        self.assertEqual(record["source"], "redrawn")
        self.assertEqual(record["defringed"], 0)
        self.assertEqual(out.getchannel("A").tobytes(),
                         _fat_cutout().getchannel("A").tobytes())


def _b64(image):
    buffer = io.BytesIO()
    image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


class WorkerBase(unittest.TestCase):
    """The harness the 2.2.11 logo suite runs the Qwen Edit
    logo job under: ComfyUI stubbed, app-data in a temp dir."""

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
        self.uploads = {}

        def upload(image, name):
            self.uploads[name] = image.size
            return name
        w.upload_image = upload
        self.jobs = []
        self.addCleanup(lambda: [(w.JOBS.pop(j, None),
                                  w.CANCEL_EVENTS.pop(j, None))
                                 for j in self.jobs])
        w._caption_model_installed = lambda: True
        w._caption_node_class = lambda: "TextGenerateV2"
        self.text_workflows = []
        self.locate_reply = ""

        def run_text(workflow, cancel_event=None, **kwargs):
            self.text_workflows.append(workflow)
            if isinstance(self.locate_reply, Exception):
                raise self.locate_reply
            return self.locate_reply
        w.run_comfy_text = run_text

    def job(self, job_id="job"):
        w.JOBS[job_id] = {"status": "running", "message": "",
                          "results": []}
        w.CANCEL_EVENTS[job_id] = threading.Event()
        if job_id not in self.jobs:
            self.jobs.append(job_id)
        return job_id

    def payload(self, source, **extra):
        base = {"action": "logo", "output": "auto", "prompt": "",
                "image_base64": _b64(source),
                "source_name": "logo.png", "seed": 7,
                "logo_model": "qwen_edit", "trim_logo": False}
        base.update(extra)
        return base

    def fake(self, *pictures):
        self.workflows = []
        queue = list(pictures)

        def run(workflow, progress, on_step=None, cancel_event=None,
                on_feed=None):
            self.workflows.append(workflow)
            if on_step:
                on_step(2, 4)
            picture = queue.pop(0) if len(queue) > 1 else queue[0]
            if isinstance(picture, Exception):
                raise picture
            return picture.copy()
        w.run_comfy = run

    def history(self):
        return json.loads(
            (w.APP_DATA_DIR / "history.json").read_text())


class WorkerDefringeTests(WorkerBase):
    def test_fat_redraw_comes_out_clean_and_records_it(self):
        size = (240, 160)
        source = _fringe_source(size)
        # The locate step is down: the full-frame route runs.
        self.locate_reply = RuntimeError("no VLM")
        # Stage 1: the redraw on its green screen, drawn a
        # little fat the way a redraw is -- the block a couple
        # of pixels proud, the star scaled up from its centre;
        # stage 2 keys the screen locally.
        stage1 = Image.new("RGB", size, GREEN)
        draw = ImageDraw.Draw(stage1)
        draw.rectangle([58, 38, 181, 121], fill=REDRAWN_RED)
        draw.rectangle([61, 41, 178, 118], fill=REDRAWN_WHITE)
        fat_star = [(205 + (x - 205) * 1.35, 80 + (y - 80) * 1.35)
                    for (x, y) in _star_points(205, 80, 10, 4)]
        draw.polygon(fat_star, fill=REDRAWN_RED)
        draw.polygon(_star_points(205, 80, 10, 4), fill=REDRAWN_WHITE)
        self.fake(stage1)
        w._logo_worker(self.job(), self.payload(source))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["colour_source"], "original")
        self.assertGreater(info["colour_defringed_px"], 0)

        final = Image.open(w.OUTPUT_DIR /
                           info["file"]).convert("RGBA")
        self.assertEqual(final.size, size)
        # The final silhouette is the photo's own logo: every
        # fully kept pixel is the photo's pixel, and the whole
        # artwork stands exact.
        mask = _true_logo_mask(size)
        mask_px, img_px, src_px = mask.load(), final.load(), source.load()
        for y in range(size[1]):
            for x in range(size[0]):
                if img_px[x, y][3] >= 250:
                    self.assertTrue(mask_px[x, y])
                    self.assertEqual(img_px[x, y][:3], src_px[x, y])
                if mask_px[x, y]:
                    self.assertEqual(img_px[x, y], src_px[x, y] + (255,))

        sidecar = json.loads(
            (w.APP_DATA_DIR / "result-data" / "sidecars" /
             (info["result_id"] + ".json")).read_text())
        self.assertEqual(sidecar["colour_defringed_px"],
                         info["colour_defringed_px"])
        history = self.history()
        self.assertEqual(history[0]["colour_defringed_px"],
                         info["colour_defringed_px"])
        self.assertEqual(history[0]["colour_source"], "original")


class VersionTests(unittest.TestCase):
    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.13")

    def test_version_pins(self):
        root = Path(__file__).resolve().parents[1]
        self.assertIn('Version = "2.2.13"',
                      (root / "windows/Logic.cs").read_text())
        self.assertIn("2.2.13",
                      (root / "windows/LocalGenerator.csproj").read_text())
        self.assertIn('VERSION="2.2.13"',
                      (root / "windows/build.sh").read_text())
        self.assertIn("PanGen 2.2.13",
                      (root / "README.md").read_text())


if __name__ == "__main__":
    unittest.main()
