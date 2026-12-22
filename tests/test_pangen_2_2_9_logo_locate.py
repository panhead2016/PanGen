"""PanGen 2.2.9: Cut out a logo locates the logo, then extracts.

The defect, proven on a real photo the day 2.2.8 shipped: on the
Harlem Globetrotters backglass listing photo (749x662; the
wordmark small at the top of a packed backglass, wall, frame and
caption around it) the full-frame Qwen stage 1 failed three ways
-- a solid blank key screen twice on a 12 GB machine, and a
hallucinated ZOOMED fragment (giant letterforms that exist
nowhere in the photo) on a 16 GB one.  2.2.8's pixel-real swap
works as designed, but it can only rescue an isolation that is
genuinely in place; a zoomed hallucination has no valid
alignment.

2.2.9 aims the pipeline before it fires: the Qwen3-VL already on
disk (the auto-describe machinery) locates the main logo, PanGen
crops that region with a margin, and the existing pipeline runs
on the crop -- stage 1 in place, the blank check and its chain,
stage 2, and the pixel-real swap against the crop of the
original photo, in crop space, through the exact crop transform.
Locating is advice, never a gate: an unavailable vision model, a
failed call, an unparseable reply, an implausible box (a sliver)
or a whole-frame box all route to the full-frame pipeline
unchanged, and a crop route that produces no logo earns one
full-frame attempt before the job fails.  The Klein route never
locates.

The vision model and the engines are fakes here (canned text,
drawn pictures); the routing, the parsing, the crop arithmetic,
the records and the pixel-real end-to-end are the real code.  No
GPU claim: the real Qwen3-VL's locating accuracy and the real
Qwen edit on a crop are the user's rerun on the same
Globetrotters photo, not this file.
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
PURE_GREEN = (0, 255, 0)
RED = (215, 12, 16)
REDRAWN_RED = (198, 40, 28)
NAVY = (20, 40, 160)
GOLD = (230, 180, 40)
PALE = (240, 240, 230)

# The wordmark's place in the busy scene, and where the canned
# vision reply points: relative (600, 133, 898, 330) of 1000 is
# (240, 40, 359, 99) of the 400x300 scene.
LOGO_BOX = (240, 40, 359, 99)
LOCATE_REPLY = '{"x_min": 600, "y_min": 133, "x_max": 898, "y_max": 330}'
# The crop: the box plus 15% of its width per side (18px
# across) and a full box height (59px) above and below,
# clamped to the photo (2.2.10's grown vertical margin).
CROP_RECT = (222, 0, 377, 158)
CROP_SIZE = (155, 158)


def _b64(image):
    buffer = io.BytesIO(); image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def _busy_source():
    """A busy scene with one small logo in it: clutter blocks
    everywhere, and the wordmark block up top carrying detail a
    redraw would lose (a navy dot, a pale stroke, a gold square
    inside the red block)."""
    image = Image.new("RGB", SIZE, (24, 22, 30))
    draw = ImageDraw.Draw(image)
    draw.rectangle((10, 180, 120, 260), fill=(70, 60, 90))     # clutter
    draw.rectangle((280, 200, 390, 280), fill=(40, 80, 60))    # clutter
    draw.rectangle((20, 20, 90, 70), fill=(90, 70, 40))        # clutter
    draw.rectangle(LOGO_BOX, fill=RED)                         # the logo
    draw.rectangle((260, 55, 265, 60), fill=NAVY)
    draw.rectangle((300, 45, 303, 94), fill=PALE)
    draw.rectangle((330, 65, 339, 74), fill=GOLD)
    return image


def _crop_stage1():
    """Stage 1 done right ON THE CROP: the block in place at its
    crop-relative position, simplified -- one flat redrawn red,
    the dot, stroke and square gone."""
    image = Image.new("RGB", CROP_SIZE, GREEN)
    draw = ImageDraw.Draw(image)
    draw.rectangle((LOGO_BOX[0] - CROP_RECT[0], LOGO_BOX[1] - CROP_RECT[1],
                    LOGO_BOX[2] - CROP_RECT[0], LOGO_BOX[3] - CROP_RECT[1]),
                   fill=REDRAWN_RED)
    return image


def _full_stage1():
    """Stage 1 done right on the whole scene: the block in place."""
    image = Image.new("RGB", SIZE, GREEN)
    ImageDraw.Draw(image).rectangle(LOGO_BOX, fill=REDRAWN_RED)
    return image


def _blank(size=SIZE):
    return Image.new("RGB", size, PURE_GREEN)


def _engine_of(workflow):
    types = {node.get("class_type") for node in workflow.values()}
    return "qwen_edit" if "TextEncodeQwenImage21" in types else "klein_edit"


class LocateParseTests(unittest.TestCase):
    def test_relative_json_box(self):
        box, status = w.parse_logo_locate_box(LOCATE_REPLY, SIZE)
        self.assertEqual(status, "located")
        self.assertEqual(box, LOGO_BOX)

    def test_pixel_values_over_1000_read_as_pixels(self):
        box, status = w.parse_logo_locate_box(
            '{"x_min": 100, "y_min": 100, "x_max": 1500, "y_max": 600}',
            (2000, 1000))
        self.assertEqual(status, "located")
        self.assertEqual(box, (100, 100, 1500, 600))

    def test_keyed_prose(self):
        box, status = w.parse_logo_locate_box(
            "The logo: x_min: 100, y_min: 200, x_max: 500, y_max: 600.",
            SIZE)
        self.assertEqual(status, "located")
        self.assertEqual(box, (40, 60, 200, 180))

    def test_bare_list(self):
        box, status = w.parse_logo_locate_box("[100, 200, 500, 600]",
                                              SIZE)
        self.assertEqual(status, "located")
        self.assertEqual(box, (40, 60, 200, 180))

    def test_reversed_corners_are_ordered(self):
        box, status = w.parse_logo_locate_box(
            '{"x_min": 500, "y_min": 600, "x_max": 100, "y_max": 200}',
            SIZE)
        self.assertEqual(status, "located")
        self.assertEqual(box, (40, 60, 200, 180))

    def test_whole_frame_box_is_its_own_status(self):
        box, status = w.parse_logo_locate_box(
            '{"x_min": 0, "y_min": 0, "x_max": 1000, "y_max": 1000}',
            SIZE)
        self.assertIsNone(box)
        self.assertEqual(status, "whole_frame")

    def test_sliver_is_implausible(self):
        # 320px wide but 6px tall: a ribbon, not a logo.
        box, status = w.parse_logo_locate_box(
            '{"x_min": 100, "y_min": 400, "x_max": 900, "y_max": 420}',
            SIZE)
        self.assertIsNone(box)
        self.assertEqual(status, "implausible")

    def test_prose_without_a_box_is_no_box(self):
        for reply in ("The logo is near the top, spanning most of "
                      "the width.",
                      "It covers about 90 percent of the 749 by "
                      "662 image.",
                      "", "   ", "no idea"):
            box, status = w.parse_logo_locate_box(reply, SIZE)
            self.assertIsNone(box, reply)
            self.assertEqual(status, "no_box", reply)

    def test_crop_rect_adds_margin_and_clamps(self):
        self.assertEqual(w.logo_crop_rect(LOGO_BOX, SIZE), CROP_RECT)
        self.assertEqual(w.logo_crop_rect((0, 0, 100, 50), SIZE),
                         (0, 0, 115, 100))
        self.assertEqual(w.logo_crop_rect((300, 250, 399, 299), SIZE),
                         (285, 201, 400, 300))


class LocateWorkflowTests(unittest.TestCase):
    def test_v2_graph_uses_the_autogrow_dotted_key(self):
        graph = w.build_locate_workflow("loc.png", "TextGenerateV2")
        self.assertEqual(graph["1"]["class_type"], "CLIPLoader")
        self.assertEqual(graph["1"]["inputs"]["clip_name"],
                         w.CAPTION_MODEL_FILE)
        self.assertEqual(graph["1"]["inputs"]["type"], "ideogram4")
        self.assertNotIn("LoraLoader",
                         [n["class_type"] for n in graph.values()])
        gen = graph["3"]
        self.assertEqual(gen["class_type"], "TextGenerateV2")
        self.assertNotIn("images", gen["inputs"])
        self.assertNotIn("image", gen["inputs"])
        self.assertEqual(gen["inputs"]["images.image1"], ["2", 0])
        self.assertEqual(gen["inputs"]["sampling_mode"], "off")
        self.assertIn('"x_min"', gen["inputs"]["prompt"])
        save = graph["4"]
        self.assertEqual(save["class_type"], "SaveText")
        self.assertEqual(save["inputs"]["filename_prefix"],
                         "pangen_locate")

    def test_v1_graph_uses_the_plain_image_link(self):
        graph = w.build_locate_workflow("loc.png", "TextGenerate")
        gen = graph["3"]
        self.assertEqual(gen["class_type"], "TextGenerate")
        self.assertEqual(gen["inputs"]["image"], ["2", 0])
        self.assertNotIn("images.image1", gen["inputs"])

    def test_extra_instructions_ride_into_the_locate_request(self):
        graph = w.build_locate_workflow("loc.png", "TextGenerateV2",
                                        extra="keep only logo and stars")
        prompt = graph["3"]["inputs"]["prompt"]
        self.assertIn("keep only logo and stars", prompt)
        self.assertIn("together, as the one logo", prompt)
        plain = w.build_locate_workflow("loc.png", "TextGenerateV2")
        self.assertNotIn("person asking adds",
                         plain["3"]["inputs"]["prompt"])


class RouteInputTests(unittest.TestCase):
    def test_small_crop_is_upscaled_to_the_native_estimate(self):
        crop = Image.new("RGB", CROP_SIZE, (10, 10, 10))
        plan = w.edit_model_plan("qwen_edit", "logo", "12gb",
                                 "standard", CROP_SIZE)
        image, scale = w.logo_route_input(crop, plan)
        self.assertEqual(image.size, tuple(plan["native_estimate"]))
        self.assertGreater(scale, 1.0)

    def test_working_size_crop_goes_up_as_it_is(self):
        # A picture already at (or over) the plan's native size:
        # the 992 budget's native estimate for this shape is
        # 1152x864, and a 1600x1200 crop clears it.
        plan = w.edit_model_plan("qwen_edit", "logo", "12gb",
                                 "standard", (1600, 1200))
        big = Image.new("RGB", (1600, 1200))
        image, scale = w.logo_route_input(big, plan)
        self.assertEqual(image.size, (1600, 1200))
        self.assertEqual(scale, 1.0)

    def test_no_native_estimate_no_upscale(self):
        image, scale = w.logo_route_input(Image.new("RGB", (40, 30)),
                                          {"native_estimate": None})
        self.assertEqual(image.size, (40, 30))
        self.assertEqual(scale, 1.0)


class LocateRouteTests(unittest.TestCase):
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
        # The vision model, available unless a test says otherwise.
        w._caption_model_installed = lambda: True
        w._caption_node_class = lambda: "TextGenerateV2"
        self.text_workflows = []
        self.locate_reply = LOCATE_REPLY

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

    def payload(self, **extra):
        base = {"action": "logo", "output": "auto", "prompt": "",
                "image_base64": _b64(_busy_source()),
                "source_name": "backglass.png", "seed": 7,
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

    def stage1_upload_sizes(self):
        """The stage-1 input sizes, in upload order (one per
        route the job ran)."""
        return [size for name, size in self.uploads.items()
                if name.startswith("just_the_logo_")]

    def stage1_upload_size(self):
        sizes = self.stage1_upload_sizes()
        self.assertEqual(len(sizes), 1, self.uploads)
        return sizes[0]

    # -- the crop route, end to end --------------------------------

    def test_valid_box_routes_to_the_crop(self):
        self.fake(_crop_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        self.assertEqual(len(self.workflows), 1)
        self.assertEqual(len(self.text_workflows), 1)
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "crop")
        self.assertEqual(info["locate_box_px"], list(LOGO_BOX))
        self.assertEqual(info["locate_crop_px"], list(CROP_RECT))
        self.assertEqual(info["original_size"], list(SIZE))
        self.assertEqual(info["final_file_resolution"],
                         list(CROP_SIZE))
        # The editor was handed the crop upscaled to its working
        # size, and the record says by how much.
        plan = w.edit_model_plan("qwen_edit", "logo", "12gb",
                                 "standard", CROP_SIZE)
        self.assertEqual(self.stage1_upload_size(),
                         tuple(plan["native_estimate"]))
        self.assertGreater(info["locate_input_scale"], 1.0)
        self.assertIn("worked on the crop around it",
                      info["caveat"])
        history = json.loads(
            (w.APP_DATA_DIR / "history.json").read_text())
        self.assertEqual(history[0]["locate_status"], "crop")
        self.assertEqual(history[0]["locate_crop_px"],
                         list(CROP_RECT))

    def test_crop_cutout_pixels_are_the_source_crops_own(self):
        self.fake(_crop_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(info["colour_source"], "original")
        self.assertEqual(info["colour_shift_px"], [0, 0])
        crop = _busy_source().crop(CROP_RECT)
        with Image.open(w.OUTPUT_DIR / info["file"]) as image:
            final = image.convert("RGBA").copy()
        self.assertEqual(final.size, CROP_SIZE)
        fp, cp = final.load(), crop.load()
        seen = 0
        for y in range(final.height):
            for x in range(final.width):
                if fp[x, y][3] == 255:
                    seen += 1
                    self.assertEqual(fp[x, y][:3], cp[x, y][:3],
                                     f"pixel ({x}, {y})")
        self.assertGreater(seen, 1000)
        # The detail the fake redraw dropped is back, from the
        # crop: the navy dot, at its crop-relative place.
        self.assertEqual(
            final.getpixel((260 - CROP_RECT[0],
                            57 - CROP_RECT[1]))[:3], NAVY)
        self.assertEqual(
            final.getpixel((335 - CROP_RECT[0],
                            70 - CROP_RECT[1]))[:3], GOLD)

    def test_blank_chain_runs_inside_the_crop_route(self):
        self.fake(_blank(CROP_SIZE), _crop_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        self.assertEqual([_engine_of(g) for g in self.workflows],
                         ["qwen_edit", "klein_edit"])
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "crop")
        self.assertEqual(info["stage1_model_key"], "klein_edit")
        self.assertEqual(info["colour_source"], "redrawn")

    def test_crop_route_failure_earns_one_full_frame_attempt(self):
        self.fake(_blank(), _blank(), _blank(), _full_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        # Three blank tries inside the crop route (Qwen, Klein,
        # Qwen fresh seed), then the one full-frame attempt.
        self.assertEqual(len(self.workflows), 4)
        sizes = self.stage1_upload_sizes()
        self.assertEqual(len(sizes), 2)
        self.assertNotEqual(sizes[0], CROP_SIZE)  # crop, upscaled
        self.assertEqual(sizes[1], SIZE)          # full frame, as-is
        info = job["results"][0]
        self.assertEqual(info["locate_status"],
                         "crop_failed_full_frame")
        self.assertEqual(info["locate_box_px"], list(LOGO_BOX))
        self.assertEqual(info["locate_crop_px"], list(CROP_RECT))
        self.assertEqual(info["final_file_resolution"], list(SIZE))
        self.assertIn("one more try on the whole photo",
                      info["caveat"])

    def test_both_routes_blank_fails_with_the_whole_chain(self):
        self.fake(_blank())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "error", job)
        self.assertEqual(job["results"], [])
        message = job["message"]
        self.assertIn("could not get a logo out of this photo",
                      message)
        self.assertIn("tried the crop around it first", message)
        self.assertIn("tried once on the whole photo", message)
        # Crop chain (3) + the full-frame attempt's chain (3).
        self.assertEqual(len(self.workflows), 6)

    # -- every locate outcome that is not a box routes full-frame --

    def _assert_full_frame(self, info_status):
        self.fake(_full_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        self.assertEqual(len(self.workflows), 1)
        self.assertEqual(self.stage1_upload_size(), SIZE)
        info = job["results"][0]
        self.assertEqual(info["locate_status"], info_status)
        self.assertIsNone(info["locate_crop_px"])
        self.assertEqual(info["final_file_resolution"], list(SIZE))
        self.assertEqual(info["locate_input_scale"], 1.0)

    def test_whole_frame_box_routes_full_frame(self):
        self.locate_reply = ('{"x_min": 0, "y_min": 0, '
                             '"x_max": 1000, "y_max": 1000}')
        self._assert_full_frame("whole_frame")

    def test_sliver_box_routes_full_frame(self):
        self.locate_reply = ('{"x_min": 100, "y_min": 400, '
                             '"x_max": 900, "y_max": 420}')
        self._assert_full_frame("implausible")

    def test_malformed_reply_routes_full_frame(self):
        self.locate_reply = ("The logo is near the top, spanning "
                             "most of the width.")
        self._assert_full_frame("no_box")

    def test_vlm_failure_routes_full_frame(self):
        self.locate_reply = RuntimeError("ComfyUI went away")
        self._assert_full_frame("failed")

    def test_vlm_unavailable_routes_full_frame(self):
        w._caption_model_installed = lambda: False
        self._assert_full_frame("unavailable")
        self.assertEqual(self.text_workflows, [])

    def test_klein_route_never_locates(self):
        self.fake(_full_stage1())
        w._logo_worker(self.job(),
                       self.payload(logo_model="klein_edit"))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        self.assertEqual(self.text_workflows, [])
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "not_qwen_route")
        self.assertIsNone(info["locate_box_px"])
        self.assertIsNone(info["locate_raw"])

    def test_extra_instructions_reach_the_locate_request(self):
        self.fake(_crop_stage1())
        w._logo_worker(self.job(),
                       self.payload(prompt="keep only logo and stars"))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        prompt = self.text_workflows[0]["3"]["inputs"]["prompt"]
        self.assertIn("keep only logo and stars", prompt)

    def test_worker_locates_before_it_extracts(self):
        source = (Path(__file__).resolve().parents[1]
                  / "app" / "wallpaper_app.py").read_text()
        worker = source[source.index("def _logo_worker"):]
        worker = worker[:worker.index("def _unified_worker")]
        self.assertEqual(worker.count("locate_logo("), 1)
        self.assertLess(worker.index("locate_logo("),
                        worker.index("run_route(crop_source"))


class VersionTests(unittest.TestCase):
    def test_version(self):
        root = Path(__file__).resolve().parents[1]
        self.assertEqual(w.VERSION, "2.2.11")
        self.assertIn('Version = "2.2.11"',
                      (root / "windows/Logic.cs").read_text())
        self.assertIn('VERSION="2.2.11"',
                      (root / "windows/build.sh").read_text())


if __name__ == "__main__":
    unittest.main()
