"""PanGen 2.2.14: Cut out a logo stands faint elements back up.

The 2.2.13 rerun on the backglass photo pulled the complete
lockup in the source's own pixels with clean edges -- and
showed the chain's last flaw: the thinnest elements (the
script lettering, the subsidiary title line, the smallest
stars) came out faint and washed, some small stars hollow.
At logo working sizes those elements are nearly all edge,
and stage 2 hands its boundary ring back at partial alpha,
so an element the redraw kept small can sit at half alpha
across its whole body even though every pixel of it wears
the logo's own flat colour.  The recovery (2.2.11) cannot
start on such an element -- nothing in it is kept solidly
enough to grow from -- and the defringe (2.2.13) rightly
leaves palette-coloured pixels alone.

2.2.14 adds the alpha solidify, the last pass of the Qwen
route's swap, after the defringe (recovery -> defringe ->
solidify, each judging the cutout the previous one left):

- A kept pixel at partial alpha whose SOURCE colour is
  unambiguously one of the logo's own colours -- the support
  palette the defringe built, judged on the source photo's
  pixel like every other stage of the swap -- is raised
  toward opaque, scaled by the closeness of the match: an
  exact match restores full alpha, a looser one restores
  part.  Only the alpha moves; the pixel's colour never
  changes.
- The halo does not revive, pinned three ways: a pixel the
  defringe lowered matched no palette colour within the
  match limit, so solidify never reaches it (the fringe
  fixture below comes through the full chain byte-identical
  to the defringe-only chain, solidified count zero); a
  pixel whose source colour IS the local background is never
  raised; and a pixel explainable as a blend of the local
  background and a logo colour gets no raise at all unless
  its colour is essentially a palette colour itself, and
  then at most half the distance to opaque -- genuinely
  ambiguous evidence buys partial confidence, never full.
- Fully transparent pixels stay transparent and opaque
  pixels are untouched: solidify only raises partial-alpha
  kept pixels.

The change is recorded as colour_solidified_px alongside the
existing colour_* fields in the result record, the sidecar
and History.  The rerun on the same backglass photo is the
proof gate: the complete lockup, thin elements standing
solid, edges still clean.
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
SIZE = (240, 160)


def _star_points(cx, cy, r_out, r_in):
    import math
    points = []
    for i in range(10):
        radius = r_out if i % 2 == 0 else r_in
        angle = -math.pi / 2 + i * math.pi / 5
        points.append((cx + radius * math.cos(angle),
                       cy + radius * math.sin(angle)))
    return points


# ---------------------------------------------------------------------------
# The faint-elements fixture: a logo whose thin stroke and
# smallest star stage 2 handed back at partial alpha across
# their whole bodies, wearing the logo's own flat colour.
# ---------------------------------------------------------------------------

def _faint_source():
    source = Image.new("RGB", SIZE, BG)
    draw = ImageDraw.Draw(source)
    draw.rectangle([60, 40, 179, 119], fill=WHITE, outline=RED,
                   width=3)
    draw.polygon(_star_points(205, 80, 10, 4), fill=WHITE,
                 outline=RED)
    draw.polygon(_star_points(205, 130, 5, 2), fill=RED)
    draw.line([(30, 40), (30, 119)], fill=RED, width=2)
    return source


def _faint_stage1():
    stage1 = Image.new("RGB", SIZE, GREEN)
    draw = ImageDraw.Draw(stage1)
    draw.rectangle([60, 40, 179, 119], fill=REDRAWN_WHITE,
                   outline=REDRAWN_RED, width=3)
    draw.polygon(_star_points(205, 80, 10, 4), fill=REDRAWN_WHITE,
                 outline=REDRAWN_RED)
    draw.polygon(_star_points(205, 130, 5, 2), fill=REDRAWN_RED)
    draw.line([(30, 40), (30, 119)], fill=REDRAWN_RED, width=2)
    return stage1


def _faint_cutout():
    """The stage-2 outcome: the block and the big star solid,
    the small star and the thin stroke at partial alpha across
    their whole bodies -- too faint for the recovery to start
    from, too far from the kept alpha to grow from."""
    cutout = Image.new("RGBA", SIZE, (0, 0, 0, 0))
    draw = ImageDraw.Draw(cutout)
    draw.rectangle([60, 40, 179, 119], fill=REDRAWN_RED + (255,))
    draw.rectangle([63, 43, 176, 116], fill=REDRAWN_WHITE + (255,))
    draw.polygon(_star_points(205, 80, 10, 4),
                 fill=REDRAWN_WHITE + (255,))
    draw.polygon(_star_points(205, 130, 5, 2),
                 fill=REDRAWN_RED + (100,))
    draw.line([(30, 40), (30, 119)], fill=REDRAWN_RED + (120,),
              width=2)
    return cutout


def _defringe_only_chain(cutout, stage1, source):
    """The 2.2.13 chain by hand: swap, recovery, defringe --
    what the full chain must differ from only by solidify's
    alpha raises."""
    rgba = cutout.convert("RGBA")
    found = w.logo_colour_alignment(stage1, source,
                                    rgba.getchannel("A"))
    dx, dy = found["shift"]
    shifted = stage1.convert("RGB")
    shifted.paste(source.convert("RGB"), (dx, dy))
    swapped = shifted.convert("RGBA")
    swapped.putalpha(rgba.getchannel("A"))
    out, _recovered = w.logo_thin_feature_recovery(
        swapped, source, (dx, dy))
    out, _defringed = w.logo_defringe(out, source, (dx, dy))
    return out


class SolidifyChainTests(unittest.TestCase):
    def test_faint_elements_come_out_solid(self):
        source = _faint_source()
        out, record = w.pixel_real_logo_colour(
            _faint_cutout(), _faint_stage1(), source)
        self.assertEqual(record["source"], "original")
        self.assertGreater(record["solidified"], 0)
        # The small star stands solid, in the photo's own red,
        # centre and tip alike -- no hollow middle.
        self.assertEqual(out.getpixel((205, 130)), RED + (255,))
        self.assertEqual(out.getpixel((205, 125)), RED + (255,))
        # The thin stroke stands solid too.
        src_px = source.load()
        stroke = [(x, 80) for x in range(24, 38)
                  if src_px[x, 80] == RED]
        self.assertTrue(stroke)
        for point in stroke:
            self.assertEqual(out.getpixel(point), RED + (255,))

    def test_solidify_moves_alpha_only(self):
        source = _faint_source()
        stage1 = _faint_stage1()
        cutout = _faint_cutout()
        out, _record = w.pixel_real_logo_colour(
            cutout, stage1, source)
        chain = _defringe_only_chain(cutout, stage1, source)
        out_px, chain_px = out.load(), chain.load()
        for y in range(SIZE[1]):
            for x in range(SIZE[0]):
                # The colour is byte-identical to the chain
                # without solidify; the alpha only ever rose.
                self.assertEqual(out_px[x, y][:3],
                                 chain_px[x, y][:3], (x, y))
                self.assertGreaterEqual(out_px[x, y][3],
                                        chain_px[x, y][3], (x, y))

    def test_no_verification_no_solidify(self):
        # A stage 1 that does not align with the photo: the
        # swap refuses, the record says so, and nothing is
        # solidified.
        source = _faint_source()
        stage1 = Image.new("RGB", SIZE, GREEN)
        draw = ImageDraw.Draw(stage1)
        draw.rectangle([60, 40, 179, 119], fill=(20, 60, 200))
        out, record = w.pixel_real_logo_colour(
            _faint_cutout(), stage1, source)
        self.assertEqual(record["source"], "redrawn")
        self.assertEqual(record["solidified"], 0)
        self.assertEqual(out.getchannel("A").tobytes(),
                         _faint_cutout().getchannel("A").tobytes())


# ---------------------------------------------------------------------------
# The halo must not revive: the 2.2.13 fringe fixture through
# the full chain is byte-identical to the defringe-only chain.
# ---------------------------------------------------------------------------

def _paint_logo(image):
    draw = ImageDraw.Draw(image)
    draw.rectangle([60, 40, 179, 119], fill=WHITE, outline=RED,
                   width=3)
    draw.polygon(_star_points(205, 80, 10, 4), fill=WHITE,
                 outline=RED)
    return image


def _fringe_source(size=SIZE):
    source = _paint_logo(Image.new("RGB", size, BG))
    ring = Image.new("L", size, 0)
    ring_draw = ImageDraw.Draw(ring)
    ring_draw.rectangle([59, 39, 180, 120], outline=255, width=1)
    ring_draw.ellipse([194, 69, 216, 91], outline=255, width=1)
    painted = _paint_logo(Image.new("RGB", size, BG))
    ring_px, painted_px = ring.load(), painted.load()
    for y in range(size[1]):
        for x in range(size[0]):
            if ring_px[x, y] and painted_px[x, y] == BG:
                source.putpixel((x, y), HALO)
    return source


def _fringe_stage1(size=SIZE):
    stage1 = Image.new("RGB", size, GREEN)
    draw = ImageDraw.Draw(stage1)
    draw.rectangle([60, 40, 179, 119], fill=REDRAWN_WHITE,
                   outline=REDRAWN_RED, width=3)
    draw.polygon(_star_points(205, 80, 10, 4), fill=REDRAWN_WHITE,
                 outline=REDRAWN_RED)
    return stage1


def _fat_cutout(size=SIZE):
    cutout = Image.new("RGBA", size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(cutout)
    draw.rectangle([58, 38, 181, 121], fill=REDRAWN_RED + (255,))
    draw.rectangle([61, 41, 178, 118], fill=REDRAWN_WHITE + (255,))
    draw.ellipse([193, 68, 217, 92], fill=REDRAWN_RED + (255,))
    draw.ellipse([197, 72, 213, 88], fill=REDRAWN_WHITE + (255,))
    return cutout


class HaloNonRevivalTests(unittest.TestCase):
    def test_fringe_fixture_is_unchanged_by_solidify(self):
        source = _fringe_source()
        stage1 = _fringe_stage1()
        cutout = _fat_cutout()
        out, record = w.pixel_real_logo_colour(
            cutout, stage1, source)
        self.assertEqual(record["source"], "original")
        self.assertGreater(record["defringed"], 0)
        # Every pixel the defringe lowered wears a source
        # colour that matched no palette colour, so solidify
        # raises nothing: the full chain is the defringe-only
        # chain, byte for byte, halo pixel included.
        self.assertEqual(record["solidified"], 0)
        chain = _defringe_only_chain(cutout, stage1, source)
        self.assertEqual(out.tobytes(), chain.tobytes())
        red, green, blue, alpha = out.getpixel((100, 39))
        self.assertLess(alpha, 255)
        self.assertGreater(alpha, 0)


# ---------------------------------------------------------------------------
# Direct calls: the raise is scaled by the colour evidence,
# ambiguous evidence buys at most a partial raise, and pixels
# that are not the logo's own colours never move.
# ---------------------------------------------------------------------------

def _direct_source():
    source = Image.new("RGB", SIZE, BG)
    draw = ImageDraw.Draw(source)
    draw.rectangle([60, 40, 179, 119], fill=WHITE, outline=RED,
                   width=3)
    return source


def _direct_cutout(patches):
    """A solid block (the palette's support) plus hand-placed
    partial-alpha patches: (box, colour, alpha).  The patch
    colour is painted into the source -- it is the photo's
    own colour there, which is what solidify judges -- and
    into the cutout at the patch's alpha."""
    source = _direct_source()
    draw = ImageDraw.Draw(source)
    for box, colour, _alpha in patches:
        draw.rectangle(box, fill=colour)
    cutout = Image.new("RGBA", SIZE, (0, 0, 0, 0))
    draw = ImageDraw.Draw(cutout)
    draw.rectangle([60, 40, 179, 119], fill=REDRAWN_RED + (255,))
    draw.rectangle([63, 43, 176, 116], fill=REDRAWN_WHITE + (255,))
    for box, _colour, alpha in patches:
        draw.rectangle(box, fill=REDRAWN_RED + (alpha,))
    return cutout, source


class SolidifyDirectTests(unittest.TestCase):
    def test_raise_scales_with_closeness(self):
        # A patch wearing a colour 24 from the palette's red
        # (halfway to the match limit), explainable as no
        # background blend: raised halfway to opaque.
        near_red = (215, 36, 16)
        cutout, source = _direct_cutout(
            [([190, 130, 199, 139], near_red, 100)])
        out, raised = w.logo_solidify(cutout, source, (0, 0))
        self.assertEqual(raised, 100)
        self.assertEqual(out.getpixel((195, 135)),
                         REDRAWN_RED + (178,))

    def test_background_and_foreign_colours_never_move(self):
        foreign = (30, 200, 60)
        cutout, source = _direct_cutout(
            [([190, 130, 199, 139], BG, 100),
             ([210, 130, 219, 139], foreign, 100)])
        out, raised = w.logo_solidify(cutout, source, (0, 0))
        self.assertEqual(raised, 0)
        self.assertEqual(out.getpixel((195, 135))[3], 100)
        self.assertEqual(out.getpixel((215, 135))[3], 100)

    def test_transparent_and_opaque_pixels_are_untouched(self):
        cutout, source = _direct_cutout(
            [([190, 130, 199, 139], RED, 100)])
        before = cutout.tobytes()
        out, raised = w.logo_solidify(cutout, source, (0, 0))
        self.assertGreater(raised, 0)
        out_px, cut_px = out.load(), cutout.load()
        for y in range(SIZE[1]):
            for x in range(SIZE[0]):
                # Colour never changes, anywhere.
                self.assertEqual(out_px[x, y][:3], cut_px[x, y][:3])
                if cut_px[x, y][3] in (0, 255):
                    self.assertEqual(out_px[x, y], cut_px[x, y])
        self.assertEqual(cutout.tobytes(), before)

    def test_ambiguous_colour_raises_at_most_partially(self):
        # A mid grey that is BOTH a colour the logo wears
        # solidly (a whole panel of it) AND exactly a 50/50
        # blend of the background and the logo's near-white:
        # genuinely ambiguous evidence.  A patch of it at
        # partial alpha rises halfway to opaque, never fully,
        # while a patch of the near-white itself -- on no
        # blend segment -- rises fully.
        grey_bg = (20, 20, 20)
        near_white = (240, 240, 240)
        mid_grey = (130, 130, 130)
        size = (240, 160)
        source = Image.new("RGB", size, grey_bg)
        draw = ImageDraw.Draw(source)
        draw.rectangle([40, 30, 110, 110], fill=near_white)
        draw.rectangle([120, 30, 170, 110], fill=mid_grey)
        draw.rectangle([40, 120, 60, 130], fill=mid_grey)
        draw.rectangle([80, 120, 100, 130], fill=near_white)
        cutout = Image.new("RGBA", size, (0, 0, 0, 0))
        draw = ImageDraw.Draw(cutout)
        draw.rectangle([40, 30, 110, 110], fill=near_white + (255,))
        draw.rectangle([120, 30, 170, 110], fill=mid_grey + (255,))
        draw.rectangle([40, 120, 60, 130], fill=mid_grey + (100,))
        draw.rectangle([80, 120, 100, 130], fill=near_white + (100,))
        out, raised = w.logo_solidify(cutout, source, (0, 0))
        self.assertEqual(raised, 21 * 11 * 2)
        self.assertEqual(out.getpixel((50, 125))[3], 177)
        self.assertLess(out.getpixel((50, 125))[3], 255)
        self.assertEqual(out.getpixel((90, 125))[3], 255)
        # The raised pixels keep their exact colours.
        self.assertEqual(out.getpixel((50, 125))[:3], mid_grey)
        self.assertEqual(out.getpixel((90, 125))[:3], near_white)


# ---------------------------------------------------------------------------
# End to end: the worker's records carry the count.
# ---------------------------------------------------------------------------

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


class WorkerSolidifyTests(WorkerBase):
    def test_records_carry_the_solidified_count(self):
        size = SIZE
        source = _fringe_source(size)
        self.locate_reply = RuntimeError("no VLM")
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
        self.assertIn("colour_solidified_px", info)
        sidecar = json.loads(
            (w.APP_DATA_DIR / "result-data" / "sidecars" /
             (info["result_id"] + ".json")).read_text())
        self.assertEqual(sidecar["colour_solidified_px"],
                         info["colour_solidified_px"])
        history = self.history()
        self.assertEqual(history[0]["colour_solidified_px"],
                         info["colour_solidified_px"])
        self.assertEqual(history[0]["colour_source"], "original")


class VersionTests(unittest.TestCase):
    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.14")

    def test_version_pins(self):
        root = Path(__file__).resolve().parents[1]
        self.assertIn('Version = "2.2.14"',
                      (root / "windows/Logic.cs").read_text())
        self.assertIn("2.2.14",
                      (root / "windows/LocalGenerator.csproj").read_text())
        self.assertIn('VERSION="2.2.14"',
                      (root / "windows/build.sh").read_text())
        self.assertIn("PanGen 2.2.14",
                      (root / "README.md").read_text())


if __name__ == "__main__":
    unittest.main()
