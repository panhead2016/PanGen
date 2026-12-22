"""PanGen 2.2.11: Cut out a logo keeps the whole title and the
fine outlines.

Two defects, both proven on the real run that made 2.2.10 worth
shipping: the Qwen route ran on a clean straight-on
1200x1084 reproduction of the Harlem Globetrotters backglass art
and got the first full-lockup success of the whole effort -- both
wordmark lines and the stars, pixel-real.  What was still missing
was the title's subsidiary line (the smaller lettering below the
wordmark that completes the game's name, sitting across a gap
between other elements) and the fine detail: some letters and
several small stars had lost their outlines, the 1-2px strokes
the redraw's silhouette runs thin on.

2.2.11 answers both, and answers them generally -- the brief
was explicit that this has to work on all logos, not just
that one:

- ONE lockup definition, shared verbatim by the locate request
  and Qwen's stage-1 extraction prompt (LOGO_LOCKUP_SCOPE):
  the lockup is the main lettering, the title's own subsidiary
  line(s) completing it directly above or below -- even across
  a gap or intervening picture elements -- and decoration
  integral to the logo.  The same paragraph draws the other
  line: words that merely sit nearby (a caption, a sign,
  lettering on an object, a different name) are NOT annexed;
  a subsidiary line counts only when it reads as part of the
  same name, set with the main lettering as one designed unit.
  Nothing in the definition names a title, a lettering style,
  a decoration or a colour.

- Thin-feature recovery in the pixel-real swap: after a verified
  swap, the cutout's alpha grows back over source pixels the
  redraw's silhouette lost, judged on the source alone through
  the measured shift -- a pixel joins only when its source
  colour matches a colour the logo itself wears under the kept
  alpha AND does not match a colour the source frame's own
  border wears.  Fixture-pinned both ways below: an offset,
  eroded redraw gets its source outline ring and its small
  star's ring back exactly, and background/scene pixels sitting
  exactly as close to the alpha stay out.

The engines and the vision model are fakes here (canned text,
drawn pictures); the prompts, the routing, the crop arithmetic,
the swap, the recovery and the records are the real code.  No
GPU claim: whether the real editor now keeps a real subsidiary
line, and whether real outlines survive the real pipeline, is
the user's rerun on the same backglass file, not this file.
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
PURE_GREEN = (0, 255, 0)
RED = (215, 12, 16)
REDRAWN_RED = (198, 40, 28)
WHITE = (245, 244, 238)
REDRAWN_WHITE = (232, 230, 222)
NAVY = (20, 40, 160)
GOLD = (230, 180, 40)
DARK = (24, 22, 30)
SCENE = (60, 90, 50)
WINDOW = (40, 60, 90)


def _b64(image):
    buffer = io.BytesIO()
    image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def _diamond(draw, cx, cy, r, colour):
    draw.polygon([(cx, cy - r), (cx + r, cy), (cx, cy + r),
                  (cx - r, cy)], fill=colour)


# ---------------------------------------------------------------------------
# The one lockup definition, in both prompts that decide what the
# logo is -- and nowhere it does not belong.
# ---------------------------------------------------------------------------

class ScopeDefinitionTests(unittest.TestCase):
    def test_scope_is_verbatim_in_both_qwen_prompts(self):
        self.assertIn(w.LOGO_LOCKUP_SCOPE, w.LOCATE_INSTRUCTION)
        prompt = w.qwen_logo_extraction_prompt("green", "extra words")
        self.assertIn(w.LOGO_LOCKUP_SCOPE, prompt)

    def test_scope_is_structural_only(self):
        scope = w.LOGO_LOCKUP_SCOPE
        for phrase in ("subsidiary",
                       "sitting directly above or below the main "
                       "lettering",
                       "even when a gap, or other elements of the "
                       "picture, sit between",
                       "one designed unit",
                       "merely sit nearby",
                       "a caption, a sign, lettering on an object, "
                       "a different name",
                       "are not part of the logo"):
            self.assertIn(phrase, scope)
        # No keying on the photo that proved the defect: no title,
        # no lettering style, no decoration, no colour.
        for banned in ("tour", "varsity", "star", "red", "blue"):
            self.assertNotIn(banned, scope.lower())

    def test_locate_definition_kept_its_2_2_10_lines(self):
        for phrase in ("the complete logo",
                       "covers the WHOLE lockup as one unit",
                       "every line of its",
                       "topmost element to the bottommost",
                       "never just the largest line",
                       "stars are the common case",
                       "immediately around or flanking",
                       "part of the lockup too and go inside the box",
                       "the scene around the logo (players, objects, "
                       "score displays, the surrounding picture)"):
            self.assertIn(phrase, w.LOCATE_INSTRUCTION)

    def test_qwen_fidelity_pins_kept(self):
        prompt = w.qwen_logo_extraction_prompt("green", "keep it")
        for phrase in ("same position, same size", "exact spelling",
                       "Do not redesign", "chroma key",
                       "Additional instructions: keep it"):
            self.assertIn(phrase, prompt)
        self.assertNotIn("centred", prompt)

    def test_klein_prompt_carries_no_scope(self):
        # Klein is the centred redraw route; its prompt is
        # golden-pinned by the 1.6 suite and stays untouched.
        self.assertNotIn(w.LOGO_LOCKUP_SCOPE,
                         w.logo_extraction_prompt("green"))


# ---------------------------------------------------------------------------
# Generality at the routing level: canned locate replies for
# logo shapes that are NOT the backglass.
# ---------------------------------------------------------------------------

class RoutingGeneralityTests(unittest.TestCase):
    def crop_for(self, reply, size):
        box, status = w.parse_logo_locate_box(reply, size)
        self.assertEqual(status, "located", reply)
        return box, w.logo_crop_rect(box, size)

    def test_badge_logo_box_crops_the_whole_badge(self):
        # (b) An emblem: text curved around a central mark reads
        # to the locator as one round badge; the crop must hold
        # all of it, with the standard margins.
        size = (400, 400)
        box, crop = self.crop_for(
            '{"x_min": 300, "y_min": 250, "x_max": 700, '
            '"y_max": 650}', size)
        self.assertEqual(box, (120, 100, 280, 260))
        self.assertEqual(crop, w.logo_crop_rect(box, size))
        self.assertLessEqual(crop[0], box[0])
        self.assertLessEqual(crop[1], box[1])
        self.assertGreaterEqual(crop[2], box[2])
        self.assertGreaterEqual(crop[3], box[3])

    def test_plain_single_word_crop_matches_2_2_10_arithmetic(self):
        # (c) A plain single-word logo: nothing about 2.2.11 may
        # move its crop.  The expected rect restates 2.2.10's
        # arithmetic directly -- 15% of the box's width per side,
        # one full box height above and below, clamped.
        size = (480, 360)
        box, crop = self.crop_for(
            '{"x_min": 250, "y_min": 400, "x_max": 750, '
            '"y_max": 600}', size)
        self.assertEqual(box, (120, 144, 360, 216))
        bw, bh = box[2] - box[0], box[3] - box[1]
        expected = (max(0, box[0] - round(0.15 * bw)),
                    max(0, box[1] - bh),
                    min(size[0], box[2] + round(0.15 * bw)),
                    min(size[1], box[3] + bh))
        self.assertEqual(crop, expected)

    def test_unrelated_scene_text_stays_outside_the_crop(self):
        # The negative pin: a caption block sitting well below
        # the logo is scene text, not a subsidiary line.  The
        # canned box covers the logo alone, and even the crop's
        # full box-height of vertical margin cannot reach the
        # caption -- the definition's narrower reading, enforced
        # by the same arithmetic as ever.
        size = (480, 640)
        box, crop = self.crop_for(
            '{"x_min": 250, "y_min": 100, "x_max": 750, '
            '"y_max": 250}', size)
        self.assertEqual(box, (120, 64, 360, 160))
        caption = (150, 400, 330, 440)
        self.assertLess(crop[3], caption[1],
                        "the crop reached the unrelated caption")
        # And the words that draw the line are in both prompts.
        self.assertIn("merely sit nearby", w.LOCATE_INSTRUCTION)
        self.assertIn("merely sit nearby",
                      w.qwen_logo_extraction_prompt("green", ""))


# ---------------------------------------------------------------------------
# The worker harness, same shape as the 2.2.9/2.2.10 suites.
# ---------------------------------------------------------------------------

class WorkerBase(unittest.TestCase):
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


# ---------------------------------------------------------------------------
# (a) A script-style single-line logo with a smaller tagline
# beneath it: the tagline is the title's own subsidiary line and
# the extraction keeps it, pixel-real.
# ---------------------------------------------------------------------------

SCRIPT_SIZE = (480, 360)
SCRIPT_BOX = (120, 96, 360, 181)          # script line + tagline
SCRIPT_CROP = (84, 11, 396, 266)
SCRIPT_CROP_SIZE = (312, 255)


def _script_source():
    image = Image.new("RGB", SCRIPT_SIZE, DARK)
    draw = ImageDraw.Draw(image)
    draw.rectangle((30, 260, 140, 320), fill=(70, 60, 90))
    draw.rectangle((360, 250, 460, 330), fill=(40, 80, 60))
    draw.rectangle((120, 96, 359, 143), fill=RED)      # script line
    draw.rectangle((200, 108, 207, 115), fill=GOLD)    # its swash dot
    draw.rectangle((168, 156, 311, 181), fill=RED)     # the tagline
    return image


def _script_stage1():
    image = Image.new("RGB", SCRIPT_CROP_SIZE, GREEN)
    draw = ImageDraw.Draw(image)
    ox, oy = SCRIPT_CROP[0], SCRIPT_CROP[1]
    draw.rectangle((120 - ox, 96 - oy, 359 - ox, 143 - oy),
                   fill=REDRAWN_RED)
    draw.rectangle((168 - ox, 156 - oy, 311 - ox, 181 - oy),
                   fill=REDRAWN_RED)
    return image


class ScriptTaglineTests(WorkerBase):
    def test_tagline_line_routes_and_extracts_whole(self):
        self.locate_reply = ('{"x_min": 250, "y_min": 267, '
                             '"x_max": 750, "y_max": 503}')
        self.fake(_script_stage1())
        w._logo_worker(self.job(), self.payload(_script_source()))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "crop")
        self.assertEqual(info["locate_box_px"], list(SCRIPT_BOX))
        self.assertEqual(info["locate_crop_px"], list(SCRIPT_CROP))
        self.assertEqual(info["colour_source"], "original")
        final = Image.open(w.OUTPUT_DIR /
                           info["file"]).convert("RGBA")
        self.assertEqual(final.size, SCRIPT_CROP_SIZE)
        px = final.load()
        ox, oy = SCRIPT_CROP[0], SCRIPT_CROP[1]
        # The script line and the tagline beneath it, both the
        # photo's own red; the tagline is the assertion 2.2.10
        # could not have passed.
        self.assertEqual(px[240 - ox, 120 - oy][:3], RED)
        self.assertEqual(px[240 - ox, 168 - oy][:3], RED)
        self.assertGreater(px[240 - ox, 168 - oy][3], 250)
        self.assertEqual(px[203 - ox, 111 - oy][:3], GOLD)


# ---------------------------------------------------------------------------
# The two-part title in the backglass's structural shape -- main
# line, second line, and a smaller subsidiary line across a gap,
# flanked by scene windows -- end to end.  Shapes and positions
# only; nothing here is the real backglass.
# ---------------------------------------------------------------------------

TITLE_SIZE = (400, 300)
TITLE_BOX = (120, 60, 280, 174)
TITLE_CROP = (96, 0, 304, 288)
TITLE_CROP_SIZE = (208, 288)


def _title_source():
    image = Image.new("RGB", TITLE_SIZE, DARK)
    draw = ImageDraw.Draw(image)
    draw.rectangle((120, 148, 180, 182), fill=WINDOW)   # scene window
    draw.rectangle((220, 148, 280, 182), fill=WINDOW)   # scene window
    draw.rectangle((120, 60, 279, 99), fill=RED)        # main line
    draw.rectangle((150, 70, 155, 75), fill=NAVY)       # detail
    draw.rectangle((140, 110, 259, 139), fill=RED)      # second line
    draw.rectangle((188, 156, 211, 174), fill=RED)      # subsidiary
    draw.rectangle((196, 162, 199, 165), fill=GOLD)     # its detail
    return image


def _title_stage1():
    image = Image.new("RGB", TITLE_CROP_SIZE, GREEN)
    draw = ImageDraw.Draw(image)
    ox, oy = TITLE_CROP[0], TITLE_CROP[1]
    for rect in ((120, 60, 279, 99), (140, 110, 259, 139),
                 (188, 156, 211, 174)):
        draw.rectangle((rect[0] - ox, rect[1] - oy,
                        rect[2] - ox, rect[3] - oy), fill=REDRAWN_RED)
    return image


class TwoPartTitleTests(WorkerBase):
    def test_subsidiary_line_across_the_gap_extracts_whole(self):
        self.locate_reply = ('{"x_min": 300, "y_min": 200, '
                             '"x_max": 700, "y_max": 580}')
        self.fake(_title_stage1())
        w._logo_worker(self.job(), self.payload(_title_source()))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "crop")
        self.assertEqual(info["locate_box_px"], list(TITLE_BOX))
        self.assertEqual(info["locate_crop_px"], list(TITLE_CROP))
        self.assertEqual(info["colour_source"], "original")
        final = Image.open(w.OUTPUT_DIR /
                           info["file"]).convert("RGBA")
        self.assertEqual(final.size, TITLE_CROP_SIZE)
        px = final.load()
        ox, oy = TITLE_CROP[0], TITLE_CROP[1]
        self.assertEqual(px[200 - ox, 80 - oy][:3], RED)    # main
        self.assertEqual(px[152 - ox, 72 - oy][:3], NAVY)   # detail
        self.assertEqual(px[200 - ox, 125 - oy][:3], RED)   # second
        # The subsidiary line, across the gap, between the
        # windows -- present, and the photo's own pixels,
        # including the detail mark the redraw never drew.
        self.assertEqual(px[200 - ox, 165 - oy][:3], RED)
        self.assertGreater(px[200 - ox, 165 - oy][3], 250)
        self.assertEqual(px[197 - ox, 163 - oy][:3], GOLD)
        # The windows the line sits between are scene: out.
        self.assertLess(px[150 - ox, 165 - oy][3], 10)
        self.assertLess(px[250 - ox, 165 - oy][3], 10)


# ---------------------------------------------------------------------------
# Thin-feature recovery, unit level: hand-built alphas through
# the real swap.  Pinned both ways -- the source's outline pixels
# come back; background and scene pixels equally close stay out.
# ---------------------------------------------------------------------------

REC_SIZE = (200, 120)


def _recovery_source():
    image = Image.new("RGB", REC_SIZE, DARK)
    draw = ImageDraw.Draw(image)
    draw.rectangle((60, 30, 139, 89), fill=RED)        # outline
    draw.rectangle((62, 32, 137, 87), fill=WHITE)      # fill
    _diamond(draw, 170, 60, 7, RED)                    # star outline
    _diamond(draw, 170, 60, 4, WHITE)                  # star fill
    draw.rectangle((141, 30, 145, 89), fill=SCENE)     # scene stripe
    return image


def _cutout(stage1, alpha):
    image = stage1.convert("RGBA")
    image.putalpha(alpha)
    return image


class ThinFeatureRecoveryTests(unittest.TestCase):
    def test_offset_eroded_redraw_gets_its_source_outline_back(self):
        source = _recovery_source()
        # The redraw, offset by (2, 1) and eroded by a pixel: a
        # 1px outline ring where the photo has 2px, and the star
        # redrawn as fill only, its ring gone entirely.
        stage1 = Image.new("RGB", REC_SIZE, PURE_GREEN)
        draw = ImageDraw.Draw(stage1)
        draw.rectangle((63, 32, 140, 89), fill=REDRAWN_RED)
        draw.rectangle((64, 33, 139, 88), fill=REDRAWN_WHITE)
        _diamond(draw, 172, 61, 4, REDRAWN_WHITE)
        alpha = Image.new("L", REC_SIZE, 0)
        draw = ImageDraw.Draw(alpha)
        draw.rectangle((63, 32, 140, 89), fill=255)
        _diamond(draw, 172, 61, 4, 255)
        out, record = w.pixel_real_logo_colour(
            _cutout(stage1, alpha), stage1, source)
        self.assertEqual(record["source"], "original")
        self.assertEqual(record["shift"], [2, 1])
        # The final silhouette is exactly the source's own,
        # translated by the measured shift: block plus star.
        def expected(x, y):
            if 62 <= x <= 141 and 31 <= y <= 90:
                return True
            return abs(x - 172) + abs(y - 61) <= 7
        opx, spx = out.load(), source.load()
        silhouette = alpha_count = 0
        for y in range(REC_SIZE[1]):
            for x in range(REC_SIZE[0]):
                if expected(x, y):
                    silhouette += 1
                    self.assertGreaterEqual(
                        opx[x, y][3], 250, (x, y))
                    self.assertEqual(opx[x, y][:3],
                                     spx[x - 2, y - 1], (x, y))
                else:
                    self.assertLess(opx[x, y][3], 250, (x, y))
                if alpha.getpixel((x, y)) >= 250:
                    alpha_count += 1
        self.assertEqual(record["recovered"],
                         silhouette - alpha_count)
        self.assertGreater(record["recovered"], 0)
        # The scene stripe, 1px from the source's outline in the
        # photo and so just as close to the kept alpha as the
        # lost ring was, contributed nothing.
        for y in range(30, 92):
            for x in range(142, 150):
                self.assertLess(opx[x, y][3], 250, (x, y))

    def test_in_place_erosion_recovers_the_ring(self):
        source = _recovery_source()
        stage1 = Image.new("RGB", REC_SIZE, PURE_GREEN)
        draw = ImageDraw.Draw(stage1)
        draw.rectangle((61, 31, 138, 88), fill=REDRAWN_RED)
        draw.rectangle((62, 32, 137, 87), fill=REDRAWN_WHITE)
        _diamond(draw, 170, 60, 5, REDRAWN_WHITE)
        alpha = Image.new("L", REC_SIZE, 0)
        draw = ImageDraw.Draw(alpha)
        draw.rectangle((61, 31, 138, 88), fill=255)
        _diamond(draw, 170, 60, 5, 255)
        out, record = w.pixel_real_logo_colour(
            _cutout(stage1, alpha), stage1, source)
        self.assertEqual(record["source"], "original")
        self.assertEqual(record["shift"], [0, 0])
        self.assertGreater(record["recovered"], 0)
        opx = out.load()
        # The ring the erosion took, back at full alpha in the
        # source's own red: the block's outer edge and the
        # star's missing tip.
        self.assertEqual(opx[60, 60][:3], RED)
        self.assertGreaterEqual(opx[60, 60][3], 250)
        self.assertEqual(opx[177, 60][:3], RED)
        self.assertGreaterEqual(opx[177, 60][3], 250)
        # One pixel further out is background, and stays out.
        self.assertLess(opx[59, 60][3], 250)
        self.assertLess(opx[178, 60][3], 250)

    def test_nothing_missing_recovers_nothing(self):
        # 2.2.10's behaviour, unchanged: a redraw whose silhouette
        # already covers the source's detail recovers zero pixels.
        source = _recovery_source()
        stage1 = Image.new("RGB", REC_SIZE, PURE_GREEN)
        draw = ImageDraw.Draw(stage1)
        draw.rectangle((60, 30, 139, 89), fill=REDRAWN_RED)
        draw.rectangle((62, 32, 137, 87), fill=REDRAWN_WHITE)
        _diamond(draw, 170, 60, 7, REDRAWN_RED)
        _diamond(draw, 170, 60, 4, REDRAWN_WHITE)
        alpha = Image.new("L", REC_SIZE, 0)
        draw = ImageDraw.Draw(alpha)
        draw.rectangle((60, 30, 139, 89), fill=255)
        _diamond(draw, 170, 60, 7, 255)
        out, record = w.pixel_real_logo_colour(
            _cutout(stage1, alpha), stage1, source)
        self.assertEqual(record["source"], "original")
        self.assertEqual(record["recovered"], 0)


# ---------------------------------------------------------------------------
# Recovery end to end, full-frame route: the stubbed stage 1
# draws the logo offset and eroded; the finished cutout carries
# the source's outline, and the record says how much came back.
# ---------------------------------------------------------------------------

WORKER_SIZE = (240, 160)


def _worker_source():
    image = Image.new("RGB", WORKER_SIZE, DARK)
    draw = ImageDraw.Draw(image)
    draw.rectangle((70, 50, 169, 109), fill=RED)
    draw.rectangle((72, 52, 167, 107), fill=WHITE)
    _diamond(draw, 200, 80, 8, RED)
    _diamond(draw, 200, 80, 5, WHITE)
    return image


def _worker_stage1():
    image = Image.new("RGB", WORKER_SIZE, GREEN)
    draw = ImageDraw.Draw(image)
    draw.rectangle((73, 52, 170, 109), fill=REDRAWN_RED)
    draw.rectangle((74, 53, 169, 108), fill=REDRAWN_WHITE)
    _diamond(draw, 202, 81, 5, REDRAWN_WHITE)
    return image


class WorkerRecoveryTests(WorkerBase):
    def test_worker_cutout_carries_the_source_outline(self):
        self.locate_reply = RuntimeError("no vision model")
        self.fake(_worker_stage1())
        w._logo_worker(self.job(), self.payload(_worker_source()))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "failed")
        self.assertEqual(info["colour_source"], "original")
        self.assertGreater(info["colour_recovered_px"], 0)
        history = self.history()
        self.assertEqual(history[0]["colour_recovered_px"],
                         info["colour_recovered_px"])
        final = Image.open(w.OUTPUT_DIR /
                           info["file"]).convert("RGBA")
        px = final.load()
        # The outline column the offset redraw clipped: opaque,
        # in the photo's own red (source pixel (70, 79)).
        self.assertEqual(px[72, 80][:3], RED)
        self.assertGreater(px[72, 80][3], 250)
        # The small star's missing tip, recovered.
        self.assertEqual(px[210, 81][:3], RED)
        self.assertGreater(px[210, 81][3], 250)
        # Two pixels outside the translated silhouette the
        # background begins, and it stays background.
        self.assertLess(px[70, 80][3], 10)
        self.assertLess(px[200, 40][3], 10)


class VersionTests(unittest.TestCase):
    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.12")

    def test_readme_names_the_version(self):
        readme = (Path(__file__).resolve().parents[1] /
                  "README.md").read_text()
        self.assertIn("PanGen 2.2.12", readme)


if __name__ == "__main__":
    unittest.main()
