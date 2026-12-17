"""PanGen 1.6 Qwen Edit backend tests (fakes; no GPU claim)."""
import base64
import hashlib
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

ROOT = Path(__file__).resolve().parents[1]
TRIO = [w.QWEN_FILES[k] for k in ("unet", "clip", "vae")]


def _b64(image):
    buffer = io.BytesIO(); image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def _install(root, *names, partial=()):
    """Sparse catalog files at their real minimum sizes."""
    comfy = Path(root) / "ComfyUI"
    specs = {}
    for pack in w.MODEL_PACKS.values():
        for spec in pack["files"]:
            specs.setdefault(spec["name"], spec)
    for name in names:
        spec = specs[name]
        path = comfy / "models" / spec["folder"] / name
        path.parent.mkdir(parents=True, exist_ok=True)
        with open(path, "wb") as handle:
            handle.truncate(1000 if name in partial
                            else spec["minimum_bytes"])
    comfy.mkdir(parents=True, exist_ok=True)
    return {"comfy_dir": str(comfy)}


class CatalogTests(unittest.TestCase):
    def test_version_and_12gb_pack_exact(self):
        self.assertEqual(w.VERSION, "2.0-beta.1")
        pack = w.MODEL_PACKS["qwen_edit"]
        self.assertEqual(pack["label"], "Qwen 2.1 Edit (12GB)")
        self.assertEqual(pack["profiles"], ["12gb"])
        self.assertEqual(sorted(f["name"] for f in pack["files"]),
                         sorted(TRIO))
        self.assertEqual(sum(f["approx_bytes"] for f in pack["files"]),
                         17_290_000_000)
        self.assertTrue(all(f["shared"] for f in pack["files"]))
        self.assertTrue(pack["licence"]["requires_acceptance"])
        self.assertEqual(pack["licence"]["name"], "Qwen Research License")
        for words in ("no outpaint", "no wallpaper", "32 GB",
                      "16 GB RAM untested", "not yet run in PanGen"):
            self.assertIn(words, pack["description"])
        outpaint = w.MODEL_PACKS["qwen_outpaint"]
        self.assertEqual(outpaint["label"], "Qwen 2.1 Outpaint")
        self.assertIn("Edit and Cut out a logo", outpaint["description"])
        self.assertEqual([f["shared"] for f in outpaint["files"]],
                         [True, True, True, False, False])

    def test_rows_profiles_plans_and_unknown(self):
        for profile, keys in (("16gb", ["qwen_edit", "klein_edit"]),
                              ("12gb", ["qwen_edit", "klein_edit"]),
                              ("8gb", ["klein_edit"])):
            rows = w.edit_models(profile, cfg={})
            self.assertEqual([r["key"] for r in rows], keys)
            self.assertTrue(all(r["installed"] is None for r in rows))
            self.assertEqual(rows[-1]["label"], "Klein (fast)")
        qwen = w.edit_models("16gb", cfg={})[0]
        self.assertEqual((qwen["label"], qwen["files"], qwen["pack"]),
                         ("Qwen", TRIO, "qwen_outpaint"))
        self.assertIn("once that pack is installed", qwen["note"])
        self.assertNotIn("already installed", qwen["note"])
        self.assertEqual(qwen["plans"]["edit"]["standard"]["resolution"], 1536)
        self.assertEqual(qwen["plans"]["logo"]["standard"]["steps"], 40)
        q12 = w.edit_models("12gb", cfg={})[0]
        self.assertEqual(q12["pack"], "qwen_edit")
        self.assertEqual(q12["plans"]["edit"]["safe"]["resolution"], 768)

    def test_trio_without_loras_installed_partial_and_defaults(self):
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp, *TRIO)
            rows = w.edit_models("16gb", cfg=cfg)
            self.assertTrue(rows[0]["installed"])  # LoRAs absent
            self.assertEqual(w.default_edit_model_key("edit", "16gb", cfg, rows),
                             "qwen_edit")
            self.assertEqual(w.default_edit_model_key("logo", "16gb", cfg, rows),
                             "qwen_edit")
            rows12 = w.edit_models("12gb", cfg=cfg)
            self.assertEqual(w.default_edit_model_key("edit", "12gb", cfg, rows12),
                             "klein_edit")
            self.assertEqual(w.default_edit_model_key("logo", "12gb", cfg, rows12),
                             "qwen_edit")
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp, TRIO[0], TRIO[1], partial=(TRIO[1],))
            row = w.edit_models("12gb", cfg=cfg)[0]
            self.assertFalse(row["installed"])
            self.assertEqual(row["missing_files"], [TRIO[2]])
            self.assertEqual(row["partial_files"], [TRIO[1]])
            self.assertEqual(w.default_edit_model_key("logo", "12gb", cfg),
                             "klein_edit")

    def test_resolver_explicit_missing_wrong_profile_unknown(self):
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp)
            with self.assertRaisesRegex(ValueError, "will not quietly use Klein"):
                w.resolve_edit_model("qwen_edit", "edit", "12gb", cfg)
            with self.assertRaisesRegex(ValueError, "Qwen 2.1 Edit"):
                w.resolve_edit_model("qwen_edit", "logo", "12gb", cfg)
        with self.assertRaisesRegex(ValueError, "9.35 GB"):
            w.resolve_edit_model("qwen_edit", "edit", "8gb", {})
        with self.assertRaisesRegex(ValueError, "Unknown edit model"):
            w.resolve_edit_model("qwen_outpaint", "edit", "16gb", {})

    def test_qwen_installed_klein_missing_works_create_still_klein(self):
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp, *TRIO)
            self.assertEqual(w.resolve_edit_model(None, "edit", "16gb", cfg)["key"],
                             "qwen_edit")
            with self.assertRaises(ValueError):
                w.require_klein(cfg)

    def test_missing_klein_and_qwen_notes_are_honest(self):
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp, *TRIO)
            with self.assertRaises(ValueError) as caught:
                w.require_klein(cfg)
            text = str(caught.exception)
            self.assertIn("work picked for Klein, and Create", text)
            self.assertIn("Qwen Edit, where this profile offers it, is unaffected", text)
            self.assertNotIn("so Edit and Create cannot", text)
            self.assertIn("already installed", w.edit_models("16gb", cfg=cfg)[0]["note"])
            self.assertIn("optional pack is installed",
                          w.edit_models("12gb", cfg=cfg)[0]["note"])
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp)
            for profile in ("16gb", "12gb"):
                note = w.edit_models(profile, cfg=cfg)[0]["note"]
                self.assertIn("Not installed yet", note)
                self.assertNotIn("already installed", note)
        self.assertIn("Paint an area needs FLUX.1 Fill",
                      w.MODEL_PACKS["flux2_klein_4b"]["description"])
        readme = (ROOT / "README.md").read_text()
        self.assertIn("Qwen, 40 fixed steps", readme)
        self.assertIn("FLUX.1 Fill for Paint an area", readme)
        self.assertIn("1.6-beta.1", readme)
        self.assertIn("1.7-beta", readme)

    def test_extreme_aspect_allowed_but_documented_unverified(self):
        plan = w.edit_model_plan("qwen_edit", "edit", "16gb", "standard",
                                 (5000, 500))
        self.assertEqual(plan["native_estimate"], [4864, 480])
        self.assertIn("far beyond 16:9 are unverified",
                      (ROOT / "README.md").read_text())


class GeometryGraphTests(unittest.TestCase):
    def test_plans_and_formula(self):
        plan = w.edit_model_plan("qwen_edit", "edit", "16gb", "standard",
                                 (1920, 1080))
        self.assertEqual((plan["resolution"], plan["native_estimate"],
                          plan["steps"], plan["grid"]),
                         (1536, [2048, 1152], 25, 32))
        self.assertEqual(w.edit_model_plan("qwen_edit", "logo", "12gb",
                                           "safe", (1000, 1000))["steps"], 40)
        self.assertEqual(w.edit_model_plan("klein_edit", "edit", "8gb",
                                           "safe", (1920, 1080))["megapixels"], 0.6)
        batch = w.edit_model_plan("qwen_edit", "edit", "16gb")
        self.assertIsNone(batch["native_estimate"])
        self.assertEqual(batch["megapixels"], 2.359)

    def test_1024_guard_repeated_and_aspect(self):
        seen = 0
        for width in range(200, 4001, 37):
            for height in (300, 700, 1080, 2000, 3000):
                for budget in (1536, 992, 768):
                    node, native = w._qwen_edit_native((width, height), budget)
                    self.assertNotIn(1024, native)
                    self.assertTrue(all(v % 32 == 0 for v in native))
                    seen += node != budget
        self.assertGreater(seen, 0)
        # A shape where one 32px step still lands on 1024 at 1536.
        hits = [(x, y) for x in range(400, 4000, 10) for y in (1000,)
                if w._qwen_edit_native((x, y), 1536)[0] <= 1472]
        self.assertTrue(hits, "repeated guard case exists")

    def test_extreme_floor_and_safe_retry_not_revalidated(self):
        with self.assertRaisesRegex(ValueError, "128px floor"):
            w.edit_model_plan("qwen_edit", "edit", "12gb", "standard",
                              (20000, 200))
        plan = w.edit_model_plan("qwen_edit", "edit", "12gb", "safe",
                                 (20000, 200), validate=False)
        self.assertLess(min(plan["native_estimate"]), 128)

    def test_qwen_graph_exact_no_extras_verbatim(self):
        prompt = '  Remove the sign. Keep "PAN HEAD" exactly.  '
        graph = w.build_qwen_edit_workflow("in.png", prompt, 7, 1504, 25)
        kinds = [n["class_type"] for n in graph.values()]
        self.assertEqual(kinds, ["UNETLoader", "QwenImage21Cache",
                                 "CLIPLoader", "VAELoader", "LoadImage",
                                 "TextEncodeQwenImage21", "KSampler",
                                 "VAEDecode", "SplitImageWithAlpha",
                                 "SaveImage"])
        for banned in ("LoraLoaderModelOnly", "EmptyLatentImage",
                       "ConditioningZeroOut"):
            self.assertNotIn(banned, kinds)
        self.assertEqual(graph["2"]["inputs"],
                         {"model": ["1", 0], "device": "auto",
                          "dtype": "default"})
        self.assertEqual(graph["3"]["inputs"]["device"], "default")
        encode = graph["6"]["inputs"]
        self.assertEqual(encode["prompt"], prompt)
        self.assertEqual(encode["negative_prompt"], "")
        self.assertEqual(encode["images.image_1"], ["5", 0])
        sampler = graph["7"]["inputs"]
        self.assertEqual((sampler["model"], sampler["cfg"],
                          sampler["sampler_name"], sampler["scheduler"],
                          sampler["denoise"], sampler["positive"],
                          sampler["negative"], sampler["latent_image"]),
                         (["2", 0], 1.0, "euler", "simple", 1.0,
                          ["6", 0], ["6", 1], ["6", 2]))

    def test_cache_preflight(self):
        old = w._request_json
        self.addCleanup(setattr, w, "_request_json", old)
        w._request_json = lambda url, timeout=30: {"QwenImage21Cache": {}}
        self.assertTrue(w.require_qwen_edit_nodes())
        w._request_json = lambda url, timeout=30: {}
        with self.assertRaisesRegex(ValueError, "v0.37"):
            w.require_qwen_edit_nodes()

    def test_qwen_logo_prompt_fidelity(self):
        prompt = w.qwen_logo_extraction_prompt("blue", "keep the swoosh")
        for words in ("same position, same size", "exact spelling",
                      "Do not redesign", "chroma key",
                      "Additional instructions: keep the swoosh"):
            self.assertIn(words, prompt)
        self.assertNotIn("centred", prompt)

    def test_goldens_unchanged(self):
        def digest(value):
            return hashlib.sha256(json.dumps(value).encode()).hexdigest()
        self.assertEqual(digest(w.build_klein_edit_workflow(
            "in.png", "Remove it", 7, "16gb", 1.0)),
            "b83ec5bc96977f2bad2ec384c9ffc1e7eda2150f91b3605b4655c7ddfccbefa9")
        self.assertEqual(digest(w.build_klein_edit_workflow(
            "in.png", "Remove it", 7, "12gb", 0.6)),
            "2f35ddf035960fb2d4115c3ac7d6db9539682e6f7b42209a0b9e681e5aaec8d1")
        self.assertEqual(digest(w.build_klein_workflow(
            "a barn", 3, 4, (1440, 1440), "16gb", "create")),
            "0a62640011169b07a7989790fdc8a9b0a418a0748ee60787365adf5e527f18fa")
        self.assertEqual(digest(w.build_klein_workflow(
            "a barn", 3, 4, (1248, 1248), "12gb", "create")),
            "056facb9f91cd84d6ec49f6b21719b8d55c40b45dda5756fcc108f0d26df38d0")
        self.assertEqual(digest(w.build_qwen_workflow(
            "in.png", "prompt", 7, 25, "current")),
            "c97bb5caea1989d441836a0c2e651e71191789305dc571e496732f9fd9e93cbf")
        self.assertEqual(digest(w.build_qwen_workflow(
            "in.png", "prompt", 7, 25, "v1")),
            "00291d18388e7cf2664083aad412e6a569a060c123ea3b49fed15cdf5ff1f5a5")
        self.assertEqual(hashlib.sha256(w.logo_extraction_prompt(
            "green", "keep the swoosh").encode()).hexdigest(),
            "622a6ab95e8eafcca8b1d27d016cc39a120b1ece8f69d2c7cc113e99c37b0fa1")


class RouteTests(unittest.TestCase):
    def test_structured_auto_logo_and_refusal_kind(self):
        route = w.decide_route(True, "auto", "auto", "remove the sign",
                               (1920, 1080),
                               options={"edit_model": "qwen_edit",
                                        "resolution": "safe"},
                               profile="16gb", cfg={})
        self.assertEqual((route["route"], route["edit_model_key"],
                          route["edit_model_label"]),
                         ("edit", "qwen_edit", "Qwen"))
        self.assertEqual(route["edit_plan"]["resolution"], 992)
        logo = w.decide_route(True, "logo", "auto", "", (800, 600),
                              options={"logo_model": "qwen_edit"},
                              profile="12gb", cfg={})
        self.assertEqual(logo["edit_plan"]["steps"], 40)
        self.assertIn("opaque Qwen picture", logo["note"])
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp)
            with self.assertRaises(w.RouteRefusal) as caught:
                w.decide_route(True, "auto", "auto", "remove it",
                               (800, 600),
                               options={"edit_model": "qwen_edit"},
                               profile="12gb", cfg=cfg)
            self.assertEqual((caught.exception.route,
                              caught.exception.edit_model_key),
                             ("edit", "qwen_edit"))

    def test_auto_never_logo_batch_plan_and_settings(self):
        route = w.decide_route(True, "auto", "auto",
                               "just the logo please", None, is_batch=True,
                               options={"edit_model": "qwen_edit"},
                               profile="16gb", cfg={})
        self.assertEqual(route["route"], "edit")
        self.assertIsNone(route["edit_plan"]["native_estimate"])
        clean = w._clean_settings({"edit_model": None,
                                   "logo_model": "qwen_edit",
                                   "model": "qwen_outpaint"})
        self.assertEqual(clean, {"model": "qwen_outpaint",
                                 "edit_model": None,
                                 "logo_model": "qwen_edit"})
        self.assertEqual(w._clean_settings({"edit_model": "nonsense"}), {})


class WorkerTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE",
                "require_klein", "require_qwen_edit_nodes", "upload_image",
                "run_comfy", "_installed_background_model", "install_config")
        self.old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v)
                                 for k, v in self.old.items()])
        w.OUTPUT_DIR = self.root / "output"
        w.APP_DATA_DIR = self.root / "app-data"
        w.ACTIVE_PROFILE = "16gb"
        w.install_config = lambda: {}
        w.require_klein = lambda cfg=None: True
        w.require_qwen_edit_nodes = lambda: True
        w.upload_image = lambda image, name: name
        w._installed_background_model = lambda cfg=None: None
        self.jobs = []
        self.addCleanup(lambda: [(w.JOBS.pop(j, None),
                                  w.CANCEL_EVENTS.pop(j, None))
                                 for j in self.jobs])

    def job(self, name="job"):
        w.JOBS[name] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS[name] = threading.Event()
        self.jobs.append(name)
        return name

    def fake(self, *pictures, steps=25, cancel=False):
        self.workflows = []
        queue = list(pictures)

        def run(workflow, progress, on_step=None, cancel_event=None,
                on_feed=None):
            self.workflows.append(workflow)
            if on_step:
                on_step(steps, steps)
            if cancel and cancel_event is not None:
                cancel_event.set()
            picture = queue.pop(0) if len(queue) > 1 else queue[0]
            if isinstance(picture, Exception):
                raise picture
            return picture.copy()
        w.run_comfy = run

    def source(self, size=(200, 120)):
        image = Image.new("RGB", size, (24, 22, 30))
        ImageDraw.Draw(image).rectangle((60, 30, 139, 89),
                                        fill=(215, 12, 16))
        return image

    def edit_payload(self, **extra):
        base = {"action": "edit", "prompt": "  Remove it.  ",
                "image_base64": _b64(self.source()),
                "source_name": "photo.png", "seed": 7,
                "edit_model": "qwen_edit", "steps": 60,
                "settings": {"action": "edit", "model": "qwen_outpaint",
                             "edit_model": "qwen_edit"}}
        base.update(extra)
        return base

    def test_qwen_edit_actual_native_history_sidecar_fixed_steps(self):
        self.fake(Image.new("RGB", (640, 384), (40, 50, 60)))
        w._edit_worker(self.job(), self.edit_payload(transparent=True))
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(self.workflows[0]["6"]["inputs"]["prompt"],
                         "  Remove it.  ")
        self.assertEqual(self.workflows[0]["7"]["inputs"]["steps"], 25)
        self.assertEqual(info["native_generation_resolution"], [640, 384])
        self.assertEqual(info["final_file_resolution"], [200, 120])
        self.assertEqual((info["edit_model_key"], info["model_key"]),
                         ("qwen_edit", None))
        self.assertIn("edit itself is opaque", info["transparency"])
        sidecar = json.loads(w._sidecar_file(info["result_id"]).read_text())
        self.assertEqual(sidecar["edit_plan"]["resolution"],
                         info["edit_plan"]["resolution"])
        history = json.loads((w.APP_DATA_DIR / "history.json").read_text())[0]
        self.assertEqual(history["settings"]["edit_model"], "qwen_edit")
        self.assertEqual(history["settings"]["model"], "qwen_outpaint")
        self.assertIsNone(history["model_key"])

    def test_oom_once_same_seed_remaining_safe_and_safe_no_retry(self):
        picture = Image.new("RGB", (320, 192), (1, 2, 3))
        self.fake(RuntimeError("CUDA out of memory"), picture, picture)
        w._edit_worker(self.job(), self.edit_payload(attempts=2))
        self.assertEqual(w.JOBS["job"]["status"], "done")
        resolutions = [g["6"]["inputs"]["resolution"]
                       for g in self.workflows]
        self.assertEqual(resolutions[1:], [resolutions[1]] * 2)
        self.assertLess(resolutions[1], resolutions[0])
        seeds = [g["7"]["inputs"]["seed"] for g in self.workflows]
        self.assertEqual(seeds[0], seeds[1])
        self.assertEqual([r["mode"] for r in w.JOBS["job"]["results"]],
                         ["safe", "safe"])
        self.fake(RuntimeError("CUDA out of memory"))
        w._edit_worker(self.job("safe"),
                       self.edit_payload(resolution="safe"))
        self.assertEqual(w.JOBS["safe"]["status"], "error")
        self.assertEqual(len(self.workflows), 1)

    def test_cancel_before_save(self):
        self.fake(Image.new("RGB", (320, 192)), cancel=True)
        w._edit_worker(self.job(), self.edit_payload())
        self.assertEqual(w.JOBS["job"]["status"], "cancelled")
        self.assertEqual(list(w.OUTPUT_DIR.glob("*.png")), [])

    def test_qwen_logo_cleanup_intermediate_history(self):
        screen = Image.new("RGB", (400, 240), (10, 220, 30))
        draw = ImageDraw.Draw(screen)
        draw.rectangle((120, 60, 279, 179), fill=(215, 12, 16))
        draw.rectangle((180, 100, 219, 139), fill=(10, 220, 30))
        self.fake(screen, steps=40)
        w._logo_worker(self.job(), {
            "action": "logo", "prompt": "keep the swoosh",
            "image_base64": _b64(self.source()),
            "source_name": "table.png", "seed": 7,
            "logo_model": "qwen_edit", "trim_logo": True,
            "settings": {"action": "logo", "logo_model": "qwen_edit"}})
        job = w.JOBS["job"]
        self.assertEqual(job["status"], "done", job.get("message"))
        info = job["results"][0]
        self.assertEqual(self.workflows[0]["7"]["inputs"]["steps"], 40)
        self.assertIn("same position, same size",
                      self.workflows[0]["6"]["inputs"]["prompt"])
        self.assertEqual(info["intermediate_label"],
                         "Qwen intermediate (opaque)")
        self.assertEqual(info["stage1_native_resolution"], [400, 240])
        self.assertTrue((w.OUTPUT_DIR / info["intermediate_file"]).is_file())
        with Image.open(w.OUTPUT_DIR / info["file"]) as final:
            self.assertEqual(final.mode, "RGBA")
            self.assertLess(final.width, 200)
        history = json.loads((w.APP_DATA_DIR / "history.json").read_text())[0]
        self.assertEqual(history["settings"]["logo_model"], "qwen_edit")
        self.assertEqual(history["stage1_model_key"], "qwen_edit")

    def test_direct_edit_resolver_missing_no_substitution(self):
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp)
            w.install_config = lambda: cfg
            self.fake(Image.new("RGB", (10, 10)))
            w._edit_worker(self.job(), self.edit_payload())
            self.assertEqual(w.JOBS["job"]["status"], "error")
            self.assertIn("will not quietly use Klein",
                          w.JOBS["job"]["message"])
            self.assertEqual(self.workflows, [])


class RemovalTests(unittest.TestCase):
    def _case(self, profile, pack, names):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        cfg = _install(tmp.name, *names)
        comfy = Path(cfg["comfy_dir"])
        result = w.remove_model_pack(pack, confirm=True,
                                     comfy_dir=comfy, profile=profile)
        left = {p.name for p in (comfy / "models").rglob("*") if p.is_file()}
        return result, left

    def test_profile_aware_shared_removal(self):
        loras = ["qwen-image-2.1-outpaint-v2.safetensors",
                 "qwen-image-2.1-outpaint.safetensors"]
        _, left = self._case("16gb", "qwen_outpaint", TRIO + loras)
        self.assertEqual(left, set())
        _, left = self._case("12gb", "qwen_edit", TRIO + loras)
        self.assertEqual(left, set(loras))
        result, left = self._case("12gb", "qwen_outpaint", TRIO + loras)
        self.assertEqual(left, set(TRIO))
        self.assertEqual(len(result["kept"]), 3)
        _, left = self._case("16gb", "qwen_edit", TRIO + loras)
        self.assertEqual(left, set(TRIO + loras))
        _, left = self._case("8gb", "qwen_edit", TRIO + loras)
        self.assertEqual(left, set(loras))

    def test_trio_only_and_partial_trio_protected(self):
        # The review bug: 16GB trio complete, no LoRAs, removing the
        # incompatible 12GB pack deleted a working Qwen Edit.
        result, left = self._case("16gb", "qwen_edit", TRIO)
        self.assertEqual(left, set(TRIO))
        self.assertEqual(len(result["kept"]), 3)
        # Partial/resumable trio belongs to the compatible pack too,
        # on both profiles; removing that compatible pack cleans it.
        for profile, incompatible, compatible in (
                ("16gb", "qwen_edit", "qwen_outpaint"),
                ("12gb", "qwen_outpaint", "qwen_edit")):
            with tempfile.TemporaryDirectory() as tmp:
                cfg = _install(tmp, TRIO[0], TRIO[1], partial=(TRIO[1],))
                comfy = Path(cfg["comfy_dir"])
                w.remove_model_pack(incompatible, confirm=True,
                                    comfy_dir=comfy, profile=profile)
                left = {p.name for p in (comfy / "models").rglob("*")
                        if p.is_file()}
                self.assertEqual(left, {TRIO[0], TRIO[1]}, profile)
                w.remove_model_pack(compatible, confirm=True,
                                    comfy_dir=comfy, profile=profile)
                self.assertEqual([p for p in (comfy / "models").rglob("*")
                                  if p.is_file()], [], profile)

    def test_status_dedupe_and_docs(self):
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _install(tmp, *TRIO)
            status = w.model_packs_status(cfg["comfy_dir"], profile="12gb")
            pack = next(p for p in status["packs"]
                        if p["key"] == "qwen_edit")
            self.assertTrue(pack["installed"] and pack["profile_ok"])
            self.assertEqual(pack["approx_bytes"], 17_290_000_000)
        notes = (ROOT / "CHANGELOG.md").read_text()
        self.assertIn("## 1.6 — Qwen does the editing", notes)
        for words in ("zero new downloads", "optional, unticked",
                      "not been run in PanGen on a real GPU",
                      "no Qwen wallpaper", "8 GB: Klein only",
                      "1.6-beta.1", "1.7-beta", "cannot wipe an AMD"):
            self.assertIn(words, notes)


if __name__ == "__main__":
    unittest.main()
