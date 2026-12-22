"""PanGen 2.2.12: a hard stage-1 failure on the logo crop route
earns the full-frame attempt instead of dead-ending the job.

The defect, proven on the first 2.2.11 run of the clean
1200x1084 backglass reproduction (December 21, 2026, 21:44
CST): Cut out a logo (Qwen) failed outright at Stage 1 of 2 --
"ComfyUI generation failed in KSampler: [Errno 22] Invalid
argument", 35 seconds in, 0% -- where the identical file and
route had succeeded on 2.2.10 an hour earlier.

Reproduce-first, and what the reproduction actually showed:

- The size-preparation code is byte-identical between 2.2.10
  and 2.2.11 (the whole backend diff is the version string,
  the two prompt texts, and stage 2's thin-feature recovery).
  Pushing every plausible 2.2.11 locate box for this photo --
  the taller box the new lockup definition earns, the 2.2.10
  box, tighter, wider, even wrong ones -- through the real
  chain (parse, crop, plan, route input, workflow) yields a
  valid sampler shape every time: 32-grid sides, even latent
  dimensions, no 1024 side, sane token counts.  The geometry
  is innocent; it is pinned below so it stays innocent.
- The only stage-1 inputs 2.2.11 changed are the two prompt
  texts.  A prompt cannot raise an OSError inside a sampler;
  a text problem would surface in the encode node, and this
  error is ComfyUI's own, raised inside KSampler before any
  sampling progress (the run died at load-and-encode time).
  [Errno 22] in KSampler is a documented ComfyUI runtime
  fault class in ComfyUI's own tracker, not a product of
  anything PanGen sends.
- What PanGen DID get wrong is the landing.  The crop route's
  safety net caught only ValueError -- the blank chain's
  "no logo" outcome.  A hard generation failure is a
  ComfyError (a RuntimeError), and it flew straight past the
  net, dead-ending a job whose full-frame attempt existed
  for exactly this situation.

2.2.12 widens the net: a hard failure on the crop route earns
the same one full-frame attempt the blank outcome always
had; the original error stays on the fallback result's
record and History (locate_crop_error, and in the caveat's
prose); a job where both routes fail names both errors; a
hard failure on the full-frame route itself (no crop
involved) behaves exactly as before, its error intact; a
cancel still cancels; and a candidate that already finished
is never traded away -- a later hard failure propagates with
the finished results kept, as today.

The engines are fakes here (canned text, drawn pictures,
raised errors); the routing, the crop arithmetic, the size
preparation and the records are the real code.  No GPU
claim: whether the real sampler stays healthy on the user's
machine is the user's rerun on the same backglass file, not
this file.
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
NAVY = (20, 40, 160)
PALE = (238, 235, 220)
GOLD = (230, 180, 40)

CPR_FILE = (Path(__file__).resolve().parents[2] / "your_files" /
            "Harlem-Globetrotters-backglass-CPR-1200x1084.jpg")


# ---------------------------------------------------------------------------
# The reproduced geometry: every plausible 2.2.11 locate box for
# the real backglass file, through the route's real size
# preparation, yields a valid sampler shape.
# ---------------------------------------------------------------------------

def sampler_shape_problems(box_mille, image):
    """Run one candidate locate box through the real chain and
    return a list of ways the resulting sampler shape is invalid
    (empty when the shape is valid)."""
    text = json.dumps({"x_min": box_mille[0], "y_min": box_mille[1],
                       "x_max": box_mille[2], "y_max": box_mille[3]})
    box, status = w.parse_logo_locate_box(text, image.size)
    if box is None:
        return [f"no box ({status})"]
    crop_rect = w.logo_crop_rect(box, image.size)
    crop = image.crop(crop_rect)
    plan = w.edit_model_plan("qwen_edit", "logo", "16gb",
                             "standard", crop.size)
    native = tuple(plan["native_estimate"])
    upload, _scale = w.logo_route_input(crop, plan)
    workflow = w.build_qwen_edit_workflow(
        "input.png", "prompt", 7, plan["resolution"], plan["steps"],
        prefix="qwen_logo")
    problems = []
    if upload.size != native:
        problems.append(f"upload {upload.size} != native {native}")
    if workflow["6"]["inputs"]["resolution"] != plan["resolution"]:
        problems.append("node resolution != plan resolution")
    if workflow["7"]["inputs"]["steps"] != 40:
        problems.append("sampler steps != the logo plan's 40")
    for side in native:
        if side % 32:
            problems.append(f"native side {side} off the 32 grid")
        if side < 32:
            problems.append(f"native side {side} degenerate")
        if side == 1024:
            problems.append("native side exactly 1024 (the node's "
                            "own avoided size)")
    latent = (native[0] // 8, native[1] // 8)
    if latent[0] % 2 or latent[1] % 2:
        problems.append(f"latent {latent} has an odd side for the "
                        "model's patch pairing")
    if min(native) < w.EDIT_MIN_SHORT_SIDE:
        problems.append(f"native short side {min(native)} below "
                        "the plan's own floor")
    tokens = (latent[0] // 2) * (latent[1] // 2)
    if not 1000 <= tokens <= 20000:
        problems.append(f"token count {tokens} outside the sane "
                        "band every shipped route runs in")
    return problems


@unittest.skipUnless(CPR_FILE.exists(),
                     "the real backglass file is not in your_files")
class ReproducedGeometryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.image = Image.open(CPR_FILE).convert("RGB")
        assert cls.image.size == (1200, 1084), cls.image.size

    def test_every_plausible_box_yields_a_valid_sampler_shape(self):
        boxes = {
            "2.2.10-style: both lines and the stars": (55, 120, 985, 330),
            "2.2.11-style: plus the subsidiary line": (55, 120, 985, 420),
            "generous: the whole score-window row": (40, 100, 990, 480),
            "top line only": (70, 130, 970, 260),
            "tight wordmark only": (90, 150, 950, 320),
            "huge: most of the glass": (20, 60, 990, 700),
            "the subsidiary line alone (wrong)": (330, 350, 660, 420),
            "one star alone (wrong)": (100, 180, 180, 260),
        }
        for label, box in boxes.items():
            with self.subTest(box=label):
                self.assertEqual(
                    sampler_shape_problems(box, self.image), [],
                    label)

    def test_the_full_frame_shape_is_valid_too(self):
        plan = w.edit_model_plan("qwen_edit", "logo", "16gb",
                                 "standard", self.image.size)
        native = tuple(plan["native_estimate"])
        self.assertTrue(all(side % 32 == 0 for side in native),
                        native)
        self.assertNotIn(1024, native)
        self.assertGreaterEqual(min(native), w.EDIT_MIN_SHORT_SIDE)

    def test_the_prompt_is_the_only_free_variable(self):
        # For the reproduced 2.2.11 geometry, the workflow's
        # sampler inputs are exactly what the plan dictates and
        # the prompt is exactly the extraction prompt for the
        # crop's key colour: sizes, seed, steps and sampler are
        # the unchanged code's outputs, and the text is the one
        # input 2.2.11 actually changed.
        text = json.dumps({"x_min": 55, "y_min": 120,
                           "x_max": 985, "y_max": 420})
        box, status = w.parse_logo_locate_box(text, self.image.size)
        self.assertEqual(status, "located")
        crop = self.image.crop(w.logo_crop_rect(box, self.image.size))
        plan = w.edit_model_plan("qwen_edit", "logo", "16gb",
                                 "standard", crop.size)
        key = w.choose_logo_key_colour(crop)
        prompt = w.qwen_logo_extraction_prompt(key["kind"], "")
        workflow = w.build_qwen_edit_workflow(
            "input.png", prompt, 7, plan["resolution"],
            plan["steps"], prefix="qwen_logo")
        self.assertEqual(workflow["6"]["inputs"]["prompt"], prompt)
        sampler = workflow["7"]["inputs"]
        self.assertEqual(
            (sampler["seed"], sampler["steps"], sampler["cfg"],
             sampler["sampler_name"], sampler["scheduler"],
             sampler["denoise"]),
            (7, 40, 1.0, "euler", "simple", 1.0))


# ---------------------------------------------------------------------------
# The worker harness, same shape as the 2.2.9/2.2.11 suites.
# ---------------------------------------------------------------------------

SIZE = (400, 300)
LOGO_BOX = (240, 40, 359, 99)
LOCATE_REPLY = ('{"x_min": 600, "y_min": 133, "x_max": 898, '
                '"y_max": 330}')
CROP_RECT = (222, 0, 377, 158)
CROP_SIZE = (155, 158)


def _b64(image):
    buffer = io.BytesIO()
    image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def _busy_source():
    image = Image.new("RGB", SIZE, (24, 22, 30))
    draw = ImageDraw.Draw(image)
    draw.rectangle((10, 180, 120, 260), fill=(70, 60, 90))
    draw.rectangle((280, 200, 390, 280), fill=(40, 80, 60))
    draw.rectangle((20, 20, 90, 70), fill=(90, 70, 40))
    draw.rectangle(LOGO_BOX, fill=RED)
    draw.rectangle((260, 55, 265, 60), fill=NAVY)
    draw.rectangle((300, 45, 303, 94), fill=PALE)
    draw.rectangle((330, 65, 339, 74), fill=GOLD)
    return image


def _crop_stage1():
    image = Image.new("RGB", CROP_SIZE, GREEN)
    draw = ImageDraw.Draw(image)
    draw.rectangle((LOGO_BOX[0] - CROP_RECT[0], LOGO_BOX[1] - CROP_RECT[1],
                    LOGO_BOX[2] - CROP_RECT[0], LOGO_BOX[3] - CROP_RECT[1]),
                   fill=REDRAWN_RED)
    return image


def _full_stage1():
    image = Image.new("RGB", SIZE, GREEN)
    ImageDraw.Draw(image).rectangle(LOGO_BOX, fill=REDRAWN_RED)
    return image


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
        return [size for name, size in self.uploads.items()
                if name.startswith("just_the_logo_")]

    def history(self):
        return json.loads(
            (w.APP_DATA_DIR / "history.json").read_text())


# ---------------------------------------------------------------------------
# A hard stage-1 failure on the crop route: the full-frame
# attempt runs, and the original error is kept.
# ---------------------------------------------------------------------------

KSAMPLER_22 = ("ComfyUI generation failed in KSampler: "
               "[Errno 22] Invalid argument")


class HardFailureFallbackTests(WorkerBase):
    def test_crop_hard_error_falls_back_and_records_it(self):
        self.fake(w.ComfyError(KSAMPLER_22), _full_stage1())
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        # One crop attempt (which errored), then the one
        # full-frame attempt (which produced the logo).
        self.assertEqual(len(self.workflows), 2)
        sizes = self.stage1_upload_sizes()
        self.assertEqual(len(sizes), 2)
        self.assertNotEqual(sizes[0], SIZE)   # the crop, upscaled
        self.assertEqual(sizes[1], SIZE)      # the whole photo
        info = job["results"][0]
        self.assertEqual(info["locate_status"], "crop_error_full_frame")
        self.assertEqual(info["locate_box_px"], list(LOGO_BOX))
        self.assertEqual(info["locate_crop_px"], list(CROP_RECT))
        self.assertEqual(info["final_file_resolution"], list(SIZE))
        # The original error is on the result record (sidecar),
        # in the caveat's prose, and in History.
        self.assertIn("Errno 22", info["locate_crop_error"])
        self.assertIn("Errno 22", info["caveat"])
        self.assertIn("one more try on the whole photo",
                      info["caveat"])
        sidecars = list((w.APP_DATA_DIR / "result-data" /
                         "sidecars").glob("*.json"))
        self.assertEqual(len(sidecars), 1)
        sidecar = json.loads(sidecars[0].read_text())
        self.assertEqual(sidecar["locate_crop_error"],
                         info["locate_crop_error"])
        entry = self.history()[0]
        self.assertEqual(entry["locate_status"],
                         "crop_error_full_frame")
        self.assertIn("Errno 22", entry["locate_crop_error"])

    def test_both_routes_hard_fail_names_both_errors(self):
        self.fake(w.ComfyError("crop sampler died"),
                  w.ComfyError("full sampler died"))
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "error", job)
        self.assertEqual(job["results"], [])
        message = job["message"]
        self.assertIn("could not get a logo out of this photo",
                      message)
        self.assertIn("tried the crop around it first", message)
        self.assertIn("crop sampler died", message)
        self.assertIn("tried once on the whole photo", message)
        self.assertIn("full sampler died", message)
        self.assertEqual(len(self.workflows), 2)

    def test_full_frame_hard_error_behaves_as_today(self):
        # No crop involved (the locate reply is unusable): the
        # hard failure is the job's error, intact, with no
        # combined wrapper and no second attempt.
        self.locate_reply = "no box in this reply"
        self.fake(w.ComfyError("lone failure"))
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "error", job)
        self.assertEqual(job["message"], "lone failure")
        self.assertEqual(len(self.workflows), 1)

    def test_cancel_on_the_crop_route_still_cancels(self):
        self.fake(w.GenerationCancelled("Cancelled."))
        w._logo_worker(self.job(), self.payload())
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "cancelled", job)
        self.assertEqual(len(self.workflows), 1)

    def test_finished_candidate_is_never_traded_away(self):
        # Candidate 1 finished on the crop; candidate 2's stage
        # 1 dies hard.  Today's behaviour stands: the error
        # propagates and the finished result is kept -- the
        # fallback never re-runs a route that already produced.
        self.fake(_crop_stage1(), w.ComfyError("second candidate died"))
        w._logo_worker(self.job(), self.payload(attempts=2))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "error", job)
        self.assertEqual(job["message"], "second candidate died")
        self.assertEqual(len(job["results"]), 1)
        self.assertEqual(job["results"][0]["locate_status"], "crop")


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
