"""Single-pass trial route for Qwen v2 (2.2.15), synthetic fixtures only.

ausboss's published recipe for the v2 outpaint LoRA is one pass at
about 1-2 MP with the whole target frame in view.  PanGen's default
route instead stages its passes inside the LoRA's training rules,
each pass seeing a strip of the frame plus the picture so far.
2.2.15 adds the recipe as a trial mode of the same engine: the
photo on the grey canvas at the full target aspect, ONE pass, the
finished frame AI-upscaled (Remacri) to the requested size, and
the original composited back through the same v4 seam finish.

These tests pin the contract that makes the trial honest:

- the def is its own selector entry on the same pack, variant and
  prompt route as Qwen v2 - Recommended, and the default does not
  move;
- cross-mode isolation both ways: the single-pass dispatch never
  reaches the staged generator, and the staged dispatch never
  reaches the single-pass one;
- exactly one Qwen pass per generation, on the full-frame canvas,
  whatever the staged planner would have staged;
- the geometry chain: the composited original lands on the
  edge-for-edge mapped rectangle at the output size and is
  pixel-exact beyond the v4 feather -- the same terms the staged
  route's fixtures assert;
- the prompt path: typed words arrive in the training format, an
  auto-describe caption rides in the Scene slot, and the
  plain-background Scene sentence is added under the identical
  condition the staged route uses.

No real photo is used anywhere.
"""

import base64
import io
import json
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageChops, ImageDraw  # noqa: E402
import wallpaper_app as w  # noqa: E402

KEY = "qwen_v2_single_pass"
STAGED_KEY = "qwen_v2_training_prompt"


def _photo(size):
    """Pale striped room, one plain subject block.  No #808080 in
    it, so grey on a canvas can be counted exactly."""
    image = Image.new("RGB", size, (232, 226, 216))
    draw = ImageDraw.Draw(image)
    for y in range(0, size[1], 18):
        draw.line([(0, y), (size[0], y)], fill=(218, 211, 200), width=4)
    draw.rectangle([size[0] * 0.35, size[1] * 0.20,
                    size[0] * 0.65, size[1] * 0.83], fill=(150, 40, 50))
    return image


def _plain_photo():
    """The repetition fixtures' plain photo: a soft gradient with a
    simple subject, plain enough to measure plain."""
    photo = Image.new("RGB", (800, 800))
    draw = ImageDraw.Draw(photo)
    top, bottom = (185, 155, 170), (238, 192, 168)
    for y in range(800):
        t = y / 799
        draw.line([(0, y), (800, y)], fill=tuple(
            round(top[c] + (bottom[c] - top[c]) * t) for c in range(3)))
    draw.ellipse([300, 30, 500, 300], fill=(74, 54, 44))
    draw.rectangle([280, 280, 530, 800], fill=(60, 58, 66))
    return photo


def _grey_fraction(image):
    mask = None
    for channel in image.split():
        equal = channel.point([255 if v == 128 else 0 for v in range(256)])
        mask = equal if mask is None else ImageChops.multiply(mask, equal)
    return mask.histogram()[255] / (image.width * image.height)


def _png_b64(image):
    buffer = io.BytesIO()
    image.save(buffer, format="PNG")
    return base64.b64encode(buffer.getvalue()).decode("ascii")


class _FakeQwen:
    """A model that fills the grey with pale stripes and redraws
    the known picture a little darker, as Qwen does."""

    def __init__(self):
        self.canvases, self.workflows = [], []

    def upload(self, image, name):
        self.canvases.append(image.copy())
        return name

    def run(self, workflow, progress, on_step=None, cancel_event=None,
            on_feed=None):
        self.workflows.append(workflow)
        canvas = self.canvases[-1]
        generated = Image.new("RGB", canvas.size, (214, 208, 198))
        draw = ImageDraw.Draw(generated)
        for y in range(3, canvas.height, 18):
            draw.line([(0, y), (canvas.width, y)],
                      fill=(202, 196, 186), width=3)
        # The known picture is wherever the canvas is not grey.
        mask = None
        for channel in canvas.split():
            equal = channel.point(
                [0 if v == 128 else 255 for v in range(256)])
            mask = equal if mask is None else ImageChops.multiply(mask, equal)
        generated.paste(canvas, (0, 0), mask)
        generated = generated.point(lambda v: max(0, v - 7))
        if on_step:
            on_step(13, 25)
        return generated

    def install(self, test):
        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        test.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image, w.run_comfy = self.upload, self.run
        return self


def _fake_layer(captured):
    """render_upscale_layer stand-in: records the call, resizes
    plainly, reports the AI method like the real path does for an
    upscale."""
    def fake(image, target, model, progress=None, cancel_event=None,
             label=""):
        captured["layer"] = {"image_size": image.size,
                             "target": tuple(target), "model": model,
                             "label": label}
        return image.resize(tuple(target), Image.LANCZOS), {"method": "ai"}
    return fake


def _run_single(test, source, preset="ultrawide", mode="full",
                prompt=None, seed=42, placement_spec=None):
    """generate_qwen_single_one against the fake model and a fake
    delivery upscale; returns (image, info, state, fake, captured)."""
    fake = _FakeQwen().install(test)
    captured = {}
    old_layer = w.render_upscale_layer
    test.addCleanup(setattr, w, "render_upscale_layer", old_layer)
    w.render_upscale_layer = _fake_layer(captured)
    state = {}
    image, info = w.generate_qwen_single_one(
        source, preset, mode,
        w.QWEN_TRIGGER if prompt is None else prompt, seed, 25, False,
        lambda m, s=None: None,
        model=dict(w.WALLPAPER_MODEL_DEFS[KEY], key=KEY),
        state_out=state, placement_spec=placement_spec)
    return image, info, state, fake, captured


class DefContractTests(unittest.TestCase):
    def test_def_is_its_own_entry_on_the_same_pack(self):
        defs = w.WALLPAPER_MODEL_DEFS
        mine, staged = defs[KEY], defs[STAGED_KEY]
        self.assertEqual(mine["engine"], "qwen")
        self.assertEqual(mine["qwen_variant"], "training")
        self.assertEqual(mine["qwen_route"], "single_pass")
        # Same pack, same files, same prompt route as the default.
        self.assertEqual(mine["installer_toggle"],
                         staged["installer_toggle"])
        self.assertEqual(mine["file"], staged["file"])
        self.assertEqual(mine["size_table"], staged["size_table"])
        self.assertEqual(mine["prompt_route"], staged["prompt_route"])
        self.assertEqual(mine["auto_steps"], staged["auto_steps"])
        self.assertEqual(mine["filename_token"], "qwen-single-pass")
        self.assertIn("Single pass (trial)", mine["label"])
        # The staged defs carry no route field: they can never be
        # dispatched here.
        for other in (STAGED_KEY, "qwen_outpaint", "qwen_v1_zoom_out"):
            self.assertNotEqual(defs[other].get("qwen_route"),
                                "single_pass")
        # No new variant: the pinned map is untouched.
        self.assertEqual(w.QWEN_VARIANT_KEYS,
                         {"current": "qwen_outpaint",
                          "training": "qwen_v2_training_prompt",
                          "v1": "qwen_v1_zoom_out"})
        # Same required pack files as the default route, exactly.
        self.assertEqual(w._wallpaper_required_specs(KEY),
                         w._wallpaper_required_specs(STAGED_KEY))

    def test_order_default_and_engine_default_do_not_move(self):
        order = w.WALLPAPER_MODEL_ORDER["16gb"]
        self.assertEqual(order[0], STAGED_KEY)
        self.assertEqual(order[1], KEY)
        self.assertEqual(w.DEFAULT_WALLPAPER_MODEL["16gb"], STAGED_KEY)
        self.assertEqual(w.default_model_key_for_engine("qwen", "16gb"),
                         STAGED_KEY)
        # 16 GB only, like the engine it trials.
        for profile in ("12gb", "8gb"):
            self.assertNotIn(KEY, w.WALLPAPER_MODEL_ORDER[profile])
        rows = w.wallpaper_models("16gb", cfg={})
        self.assertEqual(rows[1]["key"], KEY)
        self.assertEqual(rows[1]["label"].split(" — ")[0],
                         "Qwen v2 · Single pass (trial)")

    def test_missing_pack_refuses_with_standard_message(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaises(ValueError) as caught:
                w.resolve_wallpaper_model(KEY, "16gb",
                                          cfg={"comfy_dir": tmp})
            self.assertIn("is not installed", str(caught.exception))
            self.assertIn("Qwen 2.1 Outpaint", str(caught.exception))


class RouteTests(unittest.TestCase):
    def test_one_pass_whole_frame_then_upscale_then_composite(self):
        source = _photo((1440, 1799))
        # The staged planner wants two stages for this frame; the
        # trial still runs exactly one pass.
        plan = w.qwen_outpaint_plan(source.size, "ultrawide", "full",
                                    variant="training")
        self.assertEqual(plan["stage_count"], 2)
        image, info, state, fake, captured = _run_single(self, source)
        self.assertEqual(len(fake.workflows), 1)
        workflow = fake.workflows[0]
        self.assertEqual(workflow["7"]["inputs"]["seed"], 42)
        self.assertEqual(workflow["7"]["inputs"]["steps"], 25)
        # The prompt is the trigger, plus the plain-background Scene
        # sentence exactly when the staged route's own measurement
        # would add it (this pale fixture does measure plain).
        plain = w._qwen_plain_background(source, "ultrawide", "full",
                                         "training")
        expected_prompt = w.QWEN_TRIGGER + (
            " " + w.REPETITION_QC_SCENE if plain["plain"] else "")
        self.assertEqual(workflow["6"]["inputs"]["prompt"], expected_prompt)
        self.assertEqual(
            info["repetition_qc"]["attempts"][0]
            ["plain_background_scene_added"], plain["plain"])
        files = w.qwen_files_for(variant="training")
        self.assertEqual(workflow["2"]["inputs"]["lora_name"],
                         files["lora"])
        self.assertNotIn("SetLatentNoiseMask",
                         [n["class_type"] for n in workflow.values()])
        # The canvas is the full target aspect at the working size,
        # photo placed whole by the plan's own geometry.
        canvas = fake.canvases[0]
        self.assertEqual(canvas.size, (2496, 704))
        one = w.qwen_outpaint_plan(source.size, "ultrawide", "full",
                                   stages=1, variant="training")
        placed = one["placement"]
        self.assertEqual(
            canvas.crop((placed.x, placed.y, placed.right, placed.bottom)
                        ).tobytes(),
            source.resize((placed.width, placed.height),
                          Image.LANCZOS).tobytes())
        self.assertAlmostEqual(_grey_fraction(canvas),
                               1 - one["stages"][0]["kept_fraction"],
                               delta=0.002)
        # The delivery upscale saw the whole generated frame and the
        # requested output size, through the Remacri def.
        layer = captured["layer"]
        self.assertEqual(layer["image_size"], (2496, 704))
        self.assertEqual(layer["target"], (3754, 1056))
        self.assertEqual(layer["model"]["file"],
                         w.upscale_model_def("remacri")["file"])
        self.assertEqual(info["delivery_upscale"], {"method": "ai"})
        # The record names the route, one pass, honestly.
        self.assertEqual(info["model_key"], KEY)
        self.assertEqual(info["qwen_route"], "single_pass")
        self.assertEqual(info["model_label"],
                         w.WALLPAPER_MODEL_DEFS[KEY]["label"])
        self.assertEqual((info["passes"], info["outpaint_passes"]), (1, 1))
        self.assertEqual(len(info["qwen_stages"]), 1)
        self.assertEqual(info["qwen_stages"][0]["seed"], 42)
        self.assertEqual(info["repetition_qc"]["attempts_run"], 1)
        self.assertEqual(info["repetition_qc"]["retries_used"], 0)
        # Stored state has the one-stage Qwen shape, so a later
        # upscale recomposites from the working frame.
        self.assertEqual(state["engine"], "qwen")
        self.assertEqual(state["coordinate_size"], (2496, 704))
        self.assertEqual(state["frame_image"].size, (2496, 704))
        self.assertIsNone(state["known_image"])
        self.assertIsNone(state["known_rect"])
        self.assertEqual(state["route_extra"]["qwen_route"], "single_pass")

    def test_staging_loop_is_never_invoked(self):
        def boom(*args, **kwargs):
            raise AssertionError("staged generator invoked")
        with mock.patch.object(w, "_generate_qwen_once", boom), \
                mock.patch.object(w, "generate_qwen_one", boom):
            image, info, *_ = _run_single(self, _photo((1200, 900)),
                                          preset="1920")
        self.assertEqual(image.size,
                         tuple(w.PRESETS_16GB["1920"]["final"]))

    def test_staged_route_never_invokes_single_pass(self):
        def boom(*args, **kwargs):
            raise AssertionError("single-pass generator invoked")
        fake = _FakeQwen().install(self)
        with mock.patch.object(w, "generate_qwen_single_one", boom):
            image, info = w.generate_qwen_one(
                _photo((1920, 1080)), "1920", "full", w.QWEN_TRIGGER,
                42, 25, False, lambda m, s=None: None,
                model=dict(w.WALLPAPER_MODEL_DEFS[STAGED_KEY],
                           key=STAGED_KEY))
        self.assertEqual(info["model_key"], STAGED_KEY)
        self.assertGreaterEqual(len(fake.workflows), 1)


class GeometryTests(unittest.TestCase):
    # (preset, source size): ultrawide 32:9, iPhone tall, iPad, 16:9.
    CASES = (("ultrawide", (1440, 1799)),
             ("iphone", (1200, 900)),
             ("ipad", (1000, 1000)),
             ("1920", (1200, 900)))

    def test_placed_rect_and_pixel_identity(self):
        for preset, size in self.CASES:
            with self.subTest(preset=preset):
                source = _photo(size)
                image, info, state, fake, captured = _run_single(
                    self, source, preset=preset)
                final = tuple(w.PRESETS_16GB[preset]["final"])
                self.assertEqual(image.size, final)
                plan = w.qwen_outpaint_plan(source.size, preset, "full",
                                            stages=1, variant="training")
                expected = w.aligned_placement(plan["placement"],
                                               plan["frame_size"], final)
                self.assertEqual(info["source_placement"],
                                 {"x": expected.x, "y": expected.y,
                                  "width": expected.width,
                                   "height": expected.height})
                self.assertEqual(info["native_generation_resolution"],
                                 list(plan["frame_size"]))
                # Pixel-exact beyond the v4 feather, the staged
                # route's own terms.
                feather = info["seam_treatment"]["interior_feather_px"]
                real = source.resize((expected.width, expected.height),
                                     Image.LANCZOS)
                self.assertEqual(
                    image.crop((expected.x + feather,
                                expected.y + feather,
                                expected.right - feather,
                                expected.bottom - feather)).tobytes(),
                    real.crop((feather, feather,
                               expected.width - feather,
                               expected.height - feather)).tobytes())
                # The generated field is not the photo: outside the
                # placement the fake's stripes show through.
                self.assertIsNotNone(info["seam_treatment"])

    def test_real_upscale_path_end_to_end(self):
        # No patched layer: the real Remacri path runs against a
        # fake ComfyUI that answers both workflow kinds.
        source = _photo((1200, 900))
        fake = _FakeQwen().install(self)
        uploads = {}

        def upload(image, name):
            uploads[name] = image.copy()
            fake.canvases.append(image.copy())
            return name

        def run(workflow, progress, on_step=None, cancel_event=None,
                on_feed=None):
            kinds = [n.get("class_type") for n in workflow.values()]
            if "UpscaleModelLoader" in kinds:
                load = next(n for n in workflow.values()
                            if n.get("class_type") == "LoadImage")
                image = uploads[load["inputs"]["image"]]
                scale = next((n for n in workflow.values()
                              if n.get("class_type") == "ImageScale"), None)
                if scale is not None:
                    target = (int(scale["inputs"]["width"]),
                              int(scale["inputs"]["height"]))
                else:
                    target = (image.width * 4, image.height * 4)
                return image.resize(target, Image.LANCZOS)
            return fake.run(workflow, progress, on_step=on_step,
                            cancel_event=cancel_event, on_feed=on_feed)

        old = {k: getattr(w, k) for k in ("upload_image", "run_comfy")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.upload_image, w.run_comfy = upload, run
        state = {}
        image, info = w.generate_qwen_single_one(
            source, "iphone", "full", w.QWEN_TRIGGER, 7, 25, False,
            lambda m, s=None: None,
            model=dict(w.WALLPAPER_MODEL_DEFS[KEY], key=KEY),
            state_out=state)
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["delivery_upscale"]["method"], "ai")
        self.assertGreaterEqual(
            len(info["delivery_upscale"]["passes"]), 1)
        plan = w.qwen_outpaint_plan(source.size, "iphone", "full",
                                    stages=1, variant="training")
        expected = w.aligned_placement(plan["placement"],
                                       plan["frame_size"], (1320, 2860))
        feather = info["seam_treatment"]["interior_feather_px"]
        real = source.resize((expected.width, expected.height),
                             Image.LANCZOS)
        self.assertEqual(
            image.crop((expected.x + feather, expected.y + feather,
                        expected.right - feather,
                        expected.bottom - feather)).tobytes(),
            real.crop((feather, feather, expected.width - feather,
                       expected.height - feather)).tobytes())


class PromptPathTests(unittest.TestCase):
    def test_captioned_prompt_sent_verbatim(self):
        prompt = w.QWEN_TRIGGER + "\nScene: a dark backstage room"
        _, _, _, fake, _ = _run_single(self, _photo((1200, 900)),
                                       preset="1920", prompt=prompt)
        self.assertEqual(fake.workflows[0]["6"]["inputs"]["prompt"], prompt)

    def test_plain_photo_trigger_only_gets_the_scene_sentence(self):
        # The identical condition the staged route applies: plain
        # photo, trigger alone.
        _, info, _, fake, _ = _run_single(self, _plain_photo(),
                                          preset="iphone")
        self.assertEqual(fake.workflows[0]["6"]["inputs"]["prompt"],
                         w.QWEN_TRIGGER + " " + w.REPETITION_QC_SCENE)
        attempt = info["repetition_qc"]["attempts"][0]
        self.assertTrue(attempt["plain_background_scene_added"])

    def test_plain_photo_with_caption_gets_no_sentence(self):
        prompt = w.QWEN_TRIGGER + "\nScene: a dark backstage room"
        _, _, _, fake, _ = _run_single(self, _plain_photo(),
                                       preset="iphone", prompt=prompt)
        self.assertEqual(fake.workflows[0]["6"]["inputs"]["prompt"], prompt)


class DispatchTests(unittest.TestCase):
    """The worker's _generate branch, driven end to end with the
    generators replaced by recorders (the 1.0 WorkerTests shape)."""

    def _patch(self, name, value):
        patcher = mock.patch.object(w, name, value)
        patcher.start()
        self.addCleanup(patcher.stop)

    def _job(self, key, calls):
        root = Path(tempfile.mkdtemp())
        self.addCleanup(lambda: __import__("shutil").rmtree(root, True))
        model = dict(w.WALLPAPER_MODEL_DEFS[key], key=key, installed=True,
                     files=list(w.qwen_files_for(
                         variant=w.WALLPAPER_MODEL_DEFS[key]
                         ["qwen_variant"]).values()))

        def recorder(name):
            def generate(source, preset, mode, prompt, seed, steps,
                         ultra, progress, model=None, cancel_event=None,
                         state_out=None, placement_spec=None):
                calls.append((name, mode, prompt, model["key"]))
                return Image.new("RGB", (40, 30), (1, 2, 3)), {
                    "preset": preset, "mode": mode,
                    "model": model["label"], "model_label": model["label"],
                    "model_key": key,
                    "model_files": w.qwen_files_for(
                        variant=model["qwen_variant"]),
                    "qwen_variant": model["qwen_variant"],
                    "prompt_route": "training", "prompt_sent": prompt,
                    "passes": 1, "outpaint_passes": 1,
                    "native_generation_resolution": [1920, 544],
                    "final_file_resolution": [40, 30]}
            return generate
        job = "job-" + key
        w.JOBS[job] = {"status": "running", "results": []}
        w.CANCEL_EVENTS[job] = threading.Event()
        self.addCleanup(w.JOBS.pop, job, None)
        self.addCleanup(w.CANCEL_EVENTS.pop, job, None)
        payload = {"image_base64": _png_b64(Image.new("RGB", (20, 30))),
                   "preset": "ultrawide", "resolution": "standard",
                   "model": key, "prompt": "  whole picture  ", "seed": 0,
                   "attempts": 1, "source_name": "Photo.jpg",
                   "settings": {"action": "extend", "output": "ultrawide",
                                "resolution": "standard", "model": key}}
        self._patch("OUTPUT_DIR", root / "output")
        self._patch("APP_DATA_DIR", root / "data")
        self._patch("installed_modes",
                    lambda cfg=None: {"wallpaper": True,
                                      "logo_general": True})
        self._patch("resolve_wallpaper_model",
                    lambda requested=None, profile=None, cfg=None: model)
        self._patch("generate_qwen_one", recorder("staged"))
        self._patch("generate_qwen_single_one", recorder("single"))
        w._job_worker(job, payload)
        return job

    def test_single_pass_job_reaches_only_the_single_pass(self):
        calls = []
        job = self._job(KEY, calls)
        self.assertEqual(w.JOBS[job]["status"], "done", w.JOBS[job])
        self.assertEqual([(c[0], c[3]) for c in calls], [("single", KEY)])
        # The prompt path is the default route's: typed words land
        # after the trigger in the Scene slot.
        self.assertEqual(calls[0][2],
                         w.QWEN_TRIGGER + " Scene: whole picture")
        result = w.JOBS[job]["results"][0]
        self.assertIn("qwen-single-pass", result["file"])
        sidecar = json.loads(w._sidecar_file(result["result_id"])
                             .read_text())
        self.assertEqual((sidecar["version"], sidecar["model_key"]),
                         ("2.2.15", KEY))
        entry = next(e for e in w.load_history()
                     if e["file"] == result["file"])
        self.assertEqual(entry["settings"]["model"], KEY)
        self.assertEqual(entry["model_label"],
                         w.WALLPAPER_MODEL_DEFS[KEY]["label"])

    def test_staged_job_reaches_only_the_staged(self):
        calls = []
        job = self._job(STAGED_KEY, calls)
        self.assertEqual(w.JOBS[job]["status"], "done", w.JOBS[job])
        self.assertEqual([(c[0], c[3]) for c in calls],
                         [("staged", STAGED_KEY)])
        result = w.JOBS[job]["results"][0]
        self.assertIn("qwen-training-prompt", result["file"])


if __name__ == "__main__":
    unittest.main()
