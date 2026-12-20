import base64
import io
import json
import re
import socket
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image  # noqa: E402
import wallpaper_app as w  # noqa: E402


def _native_backend(test):
    """A real Handler on a loopback port, with its folders in a temp dir.

    This is the contract the native window actually speaks, so the tests
    below go through HTTP (status, content type and JSON shape) instead
    of asserting strings in a page that no longer exists.  The two
    side effect a test must never trigger -- interrupting a real
    ComfyUI -- is stubbed.  (The backend never opens Explorer at
    all; the native window does, so it can come to the front.)
    """
    import urllib.error
    import urllib.request
    from http.server import ThreadingHTTPServer
    tmp = tempfile.TemporaryDirectory(); test.addCleanup(tmp.cleanup)
    root = Path(tmp.name)
    old = {k: getattr(w, k) for k in ("OUTPUT_DIR", "APP_DATA_DIR",
                                      "install_config",
                                      "interrupt_comfy")}
    test.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
    w.OUTPUT_DIR = root / "output"; w.OUTPUT_DIR.mkdir()
    w.APP_DATA_DIR = root / "app-data"
    w.install_config = lambda: {}
    w.interrupt_comfy = lambda: True
    server = ThreadingHTTPServer(("127.0.0.1", 0), w.Handler)
    test.addCleanup(server.server_close); test.addCleanup(server.shutdown)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    base = f"http://127.0.0.1:{server.server_address[1]}"

    def call(path, method="GET", body=None, raw=False):
        request = urllib.request.Request(
            base + path, method=method,
            data=json.dumps(body).encode() if body is not None else None,
            headers={"Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(request, timeout=10) as response:
                status, kind, data = (response.status,
                                      response.headers.get_content_type(),
                                      response.read())
        except urllib.error.HTTPError as exc:
            status, kind, data = (exc.code, exc.headers.get_content_type(),
                                  exc.read())
        if raw or kind != "application/json":
            return status, kind, data
        return status, kind, json.loads(data)

    return call


class GeometryTests(unittest.TestCase):
    SOURCES = [
        (1080, 1440),   # 3:4 portrait
        (1440, 1080),   # landscape
        (1000, 1000),   # square
        (900, 2100),    # taller than iPhone
        (3000, 1000),   # very wide
        (1320, 2860),   # exact iPhone
        (641, 479),     # odd small
    ]

    def test_whole_photo_never_cropped_all_presets(self):
        for presets in (w.PRESETS_16GB, w.PRESETS_8GB):
            for preset in presets.values():
                fw, fh = preset["final"]
                for sw, sh in self.SOURCES:
                    p = w.fit_whole_photo((sw, sh), (fw, fh), preset["anchor"])
                    self.assertGreaterEqual(p.x, 0)
                    self.assertGreaterEqual(p.y, 0)
                    self.assertLessEqual(p.right, fw)
                    self.assertLessEqual(p.bottom, fh)
                    # Aspect preserved within rounding (no crop, no stretch).
                    self.assertAlmostEqual(p.width / p.height, sw / sh, delta=0.01)
                    # As big as possible: touches at least one pair of edges.
                    self.assertTrue(p.width == fw or p.height == fh, (sw, sh, p))
    
    def test_iphone_bottom_anchored_top_clean(self):
        p = w.fit_whole_photo((1080, 1440), (1320, 2860), "bottom")
        self.assertEqual((p.x, p.width, p.height), (0, 1320, 1760))
        self.assertEqual(p.bottom, 2860)
        self.assertEqual(p.y, 1100)  # generated space above, for the clock

    def test_taller_than_screen_fits_by_height(self):
        p = w.fit_whole_photo((900, 2100), (1320, 2860), "bottom")
        self.assertEqual(p.height, 2860)
        self.assertLess(p.width, 1320)
        self.assertEqual(p.bottom, 2860)

    def test_generation_canvases_multiples_of_16(self):
        for preset in list(w.PRESETS_16GB.values()) + list(w.PRESETS_8GB.values()):
            for mode in preset["modes"].values():
                self.assertEqual(mode["generation"][0] % 16, 0)
                self.assertEqual(mode["generation"][1] % 16, 0)

    def test_full_res_numbers_honest(self):
        self.assertEqual(w.PRESETS_16GB["iphone"]["modes"]["full"]["generation"], (1328, 2864))
        self.assertEqual(w.PRESETS_16GB["iphone"]["final"], (1320, 2860))
        self.assertEqual(w.PRESETS_16GB["ipad"]["modes"]["full"]["generation"], (1328, 1760))
        self.assertEqual(w.PRESETS_16GB["ultrawide"]["modes"]["full"]["generation"], (3760, 1056))
        self.assertEqual(w.PRESETS_16GB["ultrawide"]["final"], (3754, 1056))
        for preset in list(w.PRESETS_16GB.values()) + list(w.PRESETS_8GB.values()):
            for mode in preset["modes"].values():
                self.assertNotEqual(mode["generation"], (7680, 2160))

    def test_expansion_plan_small_strips_exact_target(self):
        # The real failed case shape: portrait centred in 3760x1056.
        placement = w.fit_whole_photo((1080, 1440), (3754, 1056), "center")
        passes = w.expansion_plan(placement, (3760, 1056))
        self.assertGreater(len(passes), 10)
        rect = placement
        for step in passes:
            self.assertEqual(step.before, rect)
            # One side only, never more than 192 px of new background.
            moved = [rect.x-step.after.x, step.after.right-rect.right,
                     rect.y-step.after.y, step.after.bottom-rect.bottom]
            self.assertEqual(sum(1 for m in moved if m), 1, moved)
            self.assertLessEqual(max(moved), 192)
            for seg in step.segments:
                pads, union = w.pass_padding(seg)
                canvas = (seg.context.width+pads["left"]+pads["right"],
                          seg.context.height+pads["top"]+pads["bottom"])
                self.assertEqual(canvas[0] % 16, 0); self.assertEqual(canvas[1] % 16, 0)
                # Limited context: no pass sees the whole panorama.
                self.assertLessEqual(canvas[0]*canvas[1], 1600000, canvas)
                # Strip is outside the known rectangle, context inside it.
                self.assertGreaterEqual(seg.context.x, rect.x)
                self.assertLessEqual(seg.context.right, rect.right)
            rect = step.after
        self.assertEqual((rect.x, rect.y, rect.width, rect.height), (0, 0, 3760, 1056))
        # Photo rectangle invariant: it is inside every rectangle, unmoved.
        for step in passes:
            self.assertLessEqual(step.after.x, placement.x)
            self.assertGreaterEqual(step.after.right, placement.right)

    def test_expansion_plan_all_presets_reach_target(self):
        for presets in (w.PRESETS_16GB, w.PRESETS_8GB):
            for preset in presets.values():
                for mode in preset["modes"].values():
                    for sw, sh in self.SOURCES:
                        fp = w.fit_whole_photo((sw, sh), preset["final"], preset["anchor"])
                        gp = w.generation_placement(fp, preset["final"], mode["generation"], mode["kind"])
                        passes = w.expansion_plan(gp, mode["generation"])
                        if passes:
                            last = passes[-1].after
                            self.assertEqual((last.x, last.y, last.width, last.height),
                                             (0, 0) + mode["generation"])
                            for step in passes:
                                for seg in step.segments:
                                    pads, _ = w.pass_padding(seg)
                                    self.assertEqual((seg.context.width+pads["left"]+pads["right"]) % 16, 0)
                                    self.assertEqual((seg.context.height+pads["top"]+pads["bottom"]) % 16, 0)

    def test_background_only_prompt(self):
        p = w.wallpaper_prompt("empty wooden dock, calm lake, green trees, overcast sky")
        self.assertIn("empty wooden dock", p)
        for banned in ("woman", "person", "people", "keep the", "do not"):
            self.assertNotIn(banned, p.lower())
            self.assertNotIn(banned, w.DEFAULT_PROMPT.lower())

    def test_exact_composite_restores_real_pixels(self):
        # Synthetic source with a distinctive pattern; generated frame is
        # solid blue, including where a model might have redrawn the subject.
        source = Image.new("RGB", (660, 880), (10, 200, 60))
        source.putpixel((0, 0), (255, 0, 0))
        generated = Image.new("RGB", (1328, 2864), (0, 0, 255))
        out, info = w.finish_result(generated, source, "iphone", "full", profile="16gb")
        self.assertEqual(out.size, (1320, 2860))
        p = info["source_placement"]
        self.assertEqual((p["x"], p["y"], p["width"], p["height"]), (0, 1100, 1320, 1760))
        self.assertEqual(out.getpixel((660, 2000)), (10, 200, 60))  # real photo
        self.assertEqual(out.getpixel((660, 100)), (0, 0, 255))     # generated top
        self.assertEqual(info["native_generation_resolution"], [1328, 2864])

    def test_safe_and_ultrawide_7680_labelling(self):
        source = Image.new("RGB", (1080, 1440), (20, 20, 200))
        out, info = w.finish_result(
            Image.new("RGB", (960, 2080), (90, 90, 90)), source, "iphone", "safe", profile="16gb")
        self.assertEqual(out.size, (1320, 2860))
        self.assertEqual(info["native_generation_resolution"], [960, 2080])

        out, info = w.finish_result(
            Image.new("RGB", (3760, 1056), (90, 90, 90)), source,
            "ultrawide", "full", ultrawide_7680=True, profile="16gb")
        self.assertEqual(out.size, (7680, 2160))
        self.assertEqual(info["native_generation_resolution"], [3760, 1056])
        self.assertFalse(info["native_7680_generation"])

    def test_scaled_placement_inside_canvas(self):
        for key, preset in w.PRESETS_16GB.items():
            for sw, sh in self.SOURCES:
                final_p = w.fit_whole_photo((sw, sh), preset["final"], preset["anchor"])
                mode = preset["modes"]["safe"]
                gp = w.generation_placement(final_p, preset["final"],
                                            mode["generation"], mode["kind"])
                self.assertGreaterEqual(gp.x, 0, key)
                self.assertLessEqual(gp.right, mode["generation"][0], key)
                self.assertLessEqual(gp.bottom, mode["generation"][1], key)


class WorkflowTests(unittest.TestCase):
    def test_workflow_json_and_nodes(self):
        wf = w.build_workflow("c.png", {"left":192,"top":0,"right":0,"bottom":0}, "empty dock", 42, profile="16gb")
        json.dumps(wf)  # serialisable
        classes = [n["class_type"] for n in wf.values()]
        for expected in ("UnetLoaderGGUF", "DualCLIPLoader", "VAELoader",
                         "LoadImage", "ImagePadForOutpaint", "FluxGuidance",
                         "InpaintModelConditioning", "KSampler", "VAEDecode",
                         "SaveImage"):
            self.assertIn(expected, classes)
        self.assertEqual(wf["10"]["inputs"]["cfg"], 1.0)
        self.assertEqual(wf["7"]["inputs"]["guidance"], 30.0)
        self.assertFalse(wf["9"]["inputs"]["noise_mask"])
        self.assertEqual(wf["13"]["class_type"], "DifferentialDiffusion")
        self.assertEqual(wf["8"]["class_type"], "ConditioningZeroOut")
        self.assertEqual(wf["5"]["inputs"]["feathering"], 24)
        self.assertEqual(wf["5"]["inputs"]["left"], 192)
        self.assertEqual(wf["9"]["inputs"]["pixels"], ["5", 0])
        self.assertEqual(wf["9"]["inputs"]["mask"], ["5", 1])
        self.assertEqual(wf["10"]["inputs"]["steps"], 28)

    def test_8gb_profile_honest_resolutions_and_workflow(self):
        self.assertEqual(w.PRESETS_8GB["iphone"]["modes"]["standard"]["generation"], (768, 1664))
        self.assertEqual(w.PRESETS_8GB["iphone"]["modes"]["safe"]["generation"], (576, 1248))
        self.assertEqual(w.PRESETS_8GB["ipad"]["modes"]["standard"]["generation"], (960, 1280))
        self.assertEqual(w.PRESETS_8GB["ipad"]["modes"]["safe"]["generation"], (768, 1024))
        self.assertEqual(w.PRESETS_8GB["ultrawide"]["modes"]["standard"]["generation"], (2048, 576))
        self.assertEqual(w.PRESETS_8GB["ultrawide"]["modes"]["safe"]["generation"], (1536, 432))
        self.assertNotIn("full", w.PRESETS_8GB["iphone"]["modes"])
        wf = w.build_workflow("c.png", {"left":0,"top":192,"right":0,"bottom":0}, "empty sky", 7, profile="8gb")
        json.dumps(wf)
        self.assertEqual(wf["1"]["inputs"]["unet_name"], "flux1-fill-dev-Q3_K_S.gguf")
        self.assertEqual(wf["2"]["inputs"]["device"], "cpu")
        self.assertEqual(wf["11"]["class_type"], "VAEDecodeTiled")
        self.assertEqual(wf["11"]["inputs"]["tile_size"], 512)
        source = Image.new("RGB", (660, 880), (10, 200, 60))
        out, info = w.finish_result(Image.new("RGB", (768, 1664), (0, 0, 255)),
                                    source, "iphone", "standard", profile="8gb")
        self.assertEqual(out.size, (1320, 2860))
        self.assertEqual(info["native_generation_resolution"], [768, 1664])
        self.assertEqual(info["hardware_profile"], "8gb")
        self.assertEqual(out.getpixel((660, 2000)), (10, 200, 60))

    def test_16gb_profile_default_q6_after_q8_spill(self):
        # Real 16GB test 2026-12-14: Q8_0 still on pass 1 of 16 after 300s.
        wf = w.build_workflow("c.png", {"left":0,"top":192,"right":0,"bottom":0}, "empty sky", 7, profile="16gb")
        self.assertEqual(wf["1"]["inputs"]["unet_name"], "flux1-fill-dev-Q6_K.gguf")
        self.assertEqual(wf["2"]["inputs"]["device"], "cpu")
        self.assertEqual(wf["11"]["class_type"], "VAEDecode")

    def test_oom_detection(self):
        self.assertTrue(w.is_oom(RuntimeError("CUDA out of memory")))
        self.assertFalse(w.is_oom(RuntimeError("model file missing")))


if __name__ == "__main__":
    unittest.main(verbosity=2)

class KleinTests(unittest.TestCase):
    def test_logo_prompt_exact_once_no_mockup(self):
        p=w.logo_prompt("MIDNIGHT MANOR","haunted house","horror","purple and gold","black")
        self.assertEqual(p.count("MIDNIGHT MANOR"),1)
        for x in ("spelled exactly","appearing once","No extra words","gibberish","no mockup","solid pure black"):
            self.assertIn(x,p)
        with self.assertRaises(ValueError): w.logo_prompt("  ")
    def test_general_prompt_unconstrained(self):
        self.assertEqual(w.general_prompt("a red barn at dawn","none"),"a red barn at dawn")
        self.assertNotIn("logo",w.general_prompt("a red barn","photo").lower())
    def test_klein_sizes(self):
        self.assertEqual(w.LOGO_SIZES["8gb"]["wide"],((1344,576),(1008,432)))
        self.assertEqual(w.LOGO_SIZES["16gb"]["square"],((1440,1440),(1024,1024)))
        self.assertEqual(w.GENERAL_SIZES["8gb"]["phone"],((704,1520),(544,1184)))
        self.assertEqual(w.GENERAL_SIZES["16gb"]["ultrawide"],((2560,720),(1536,432)))
        for d in (w.LOGO_SIZES,w.GENERAL_SIZES):
            for prof in d.values():
                for std,safe in prof.values():
                    self.assertTrue(all(v%16==0 for v in std+safe))
                    self.assertLess(safe[0]*safe[1],std[0]*std[1])
    def test_klein_workflow(self):
        for prof,dev,vae in (("8gb","cpu","VAEDecodeTiled"),("16gb","default","VAEDecode")):
            wf=w.build_klein_workflow("x",42,4,(1024,1024),profile=prof); json.dumps(wf)
            classes=[n["class_type"] for n in wf.values()]
            for c in ("UNETLoader","CLIPLoader","Flux2Scheduler","CFGGuider","EmptyFlux2LatentImage",
                      "RandomNoise","KSamplerSelect","SamplerCustomAdvanced","SaveImage"):
                self.assertIn(c,classes)
            self.assertEqual(wf["2"]["inputs"]["type"],"flux2")
            self.assertEqual(wf["2"]["inputs"]["device"],dev)
            self.assertEqual(wf["7"]["inputs"]["cfg"],1.0)
            self.assertEqual(wf["8"]["inputs"]["steps"],4)
            self.assertEqual(wf["13"]["class_type"],vae)
            self.assertNotIn("InpaintModelConditioning",classes)
    def test_transparency_flood_fill(self):
        img=Image.new("RGB",(40,40),(255,255,255))
        for x in range(15,25):
            for y in range(15,25): img.putpixel((x,y),(200,0,0))
        out=w.transparent_from_solid_background(img)
        self.assertEqual(out.getpixel((0,0))[3],0)
        self.assertEqual(out.getpixel((20,20)),(200,0,0,255))

class InstallModeTests(unittest.TestCase):
    def test_logo_only_install(self):
        self.assertEqual(
            w.installed_modes({"wallpaper": False, "logo_general": True, "qwen_edit": False}),
            {"wallpaper": False, "logo_general": True, "qwen_edit": False})

    def test_wallpaper_only_install(self):
        self.assertEqual(
            w.installed_modes({"wallpaper": True, "logo_general": False, "qwen_edit": False}),
            {"wallpaper": True, "logo_general": False, "qwen_edit": False})

    def test_legacy_install_defaults_to_both(self):
        self.assertEqual(w.installed_modes({}),
                         {"wallpaper": True, "logo_general": True, "qwen_edit": False})


class ModelChooserTests(unittest.TestCase):
    def _install(self, *files):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        comfy = Path(tmp.name)
        (comfy / "models" / "unet").mkdir(parents=True)
        (comfy / "models" / "diffusion_models").mkdir(parents=True)
        # Plausible sparse catalog files, including shared FLUX pieces:
        # a one-byte GGUF is a partial model in PanGen 1.0, not a fake.
        wanted = set(files)
        if any(name.endswith(".gguf") for name in wanted):
            wanted.update(spec["name"] for spec in
                          w.MODEL_PACKS["flux_fill_q6_k"]["files"][1:])
        specs = {spec["name"]: spec for pack in w.MODEL_PACKS.values()
                 for spec in pack["files"]}
        for name in wanted:
            spec = specs[name]
            _sparse(comfy / "models" / spec["folder"] / name,
                    spec["minimum_bytes"])
        return {"comfy_dir": str(comfy)}

    def test_detects_installed_and_falls_back_to_q6_without_qwen(self):
        cfg = self._install("flux1-fill-dev-Q6_K.gguf", "flux1-fill-dev-Q8_0.gguf")
        options = {o["key"]: o for o in w.wallpaper_models("16gb", cfg)}
        self.assertTrue(options["q6_k"]["installed"])
        self.assertTrue(options["q8_0"]["installed"])
        self.assertFalse(options["q3_k_s"]["installed"])
        self.assertEqual(w.default_wallpaper_model_key("16gb", cfg), "q6_k")
        self.assertIn("extremely slow", options["q8_0"]["note"])

    def test_qwen_is_16gb_default_when_installed(self):
        cfg = self._install("flux1-fill-dev-Q6_K.gguf")
        comfy = Path(cfg["comfy_dir"])
        _install_pack_files(comfy, "qwen_outpaint")
        self.assertEqual(w.default_wallpaper_model_key("16gb", cfg), "qwen_v2_training_prompt")
        self.assertEqual(w.wallpaper_models("16gb", cfg)[0]["key"], "qwen_v2_training_prompt")

    def test_8gb_defaults_q3_and_fallback_to_installed(self):
        cfg = self._install("flux1-fill-dev-Q3_K_S.gguf")
        self.assertEqual(w.default_wallpaper_model_key("8gb", cfg), "q3_k_s")
        only_q8 = self._install("flux1-fill-dev-Q8_0.gguf")
        self.assertEqual(w.default_wallpaper_model_key("16gb", only_q8), "q8_0")

    def test_uninstalled_model_refused_unknown_dir_not_locked_out(self):
        cfg = self._install("flux1-fill-dev-Q6_K.gguf")
        with self.assertRaises(ValueError):
            w.resolve_wallpaper_model("q8_0", "16gb", cfg)
        self.assertIsNone(w.wallpaper_models("16gb", {})[0]["installed"])
        self.assertEqual(w.resolve_wallpaper_model("q8_0", "16gb", {})["key"], "q8_0")

    def test_chosen_model_in_workflow_and_sidecar_info(self):
        cfg = self._install("flux1-fill-dev-Q6_K.gguf", "flux1-fill-dev-Q8_0.gguf")
        model = w.resolve_wallpaper_model("q8_0", "16gb", cfg)
        wf = w.build_workflow("c.png", {"left":192,"top":0,"right":0,"bottom":0},
                              "empty dock", 1, profile="16gb", model=model)
        self.assertEqual(wf["1"]["inputs"]["unet_name"], "flux1-fill-dev-Q8_0.gguf")
        _, info = w.finish_result(Image.new("RGB", (3760, 1056)),
                                  Image.new("RGB", (1080, 1440)),
                                  "ultrawide", "full", profile="16gb", model=model)
        self.assertEqual(info["model_file"], "flux1-fill-dev-Q8_0.gguf")
        self.assertEqual(info["model_key"], "q8_0")


class ProgressTests(unittest.TestCase):
    def _tracker(self, candidates=1):
        w.JOBS["t"] = {"status": "running", "message": "", "results": []}
        self.addCleanup(lambda: w.JOBS.pop("t", None))
        return w.ProgressTracker("t", candidates)

    def test_percent_from_passes_and_steps_no_invented_eta(self):
        t = self._tracker(candidates=2)
        t.update("plan", {"candidate":1,"passes_total":16,"pass_current":0,"step":0,"steps":28})
        self.assertEqual(w.JOBS["t"]["progress"]["percent"], 0.0)
        self.assertIsNone(w.JOBS["t"]["progress"]["eta_seconds"])
        t.update("p1", {"pass_current":1,"passes_total":16,"step":14,"steps":28,"step_progress":True})
        # Half of pass 1 of 32 overall passes.
        self.assertAlmostEqual(w.JOBS["t"]["progress"]["percent"], 1.6, delta=0.1)
        self.assertIsNone(w.JOBS["t"]["progress"]["eta_seconds"])
        t._pass_started = time.time() - 60  # a finished 60s pass
        t.update("done p1", {"pass_current":1,"pass_completed":1,"step":28,"steps":28,"step_progress":True})
        q = w.JOBS["t"]["progress"]
        self.assertEqual(q["passes_completed"], 1)
        self.assertEqual(q["passes_overall"], 32)
        self.assertAlmostEqual(q["eta_seconds"], 31*60, delta=5)

    def test_pass_level_without_step_feed_and_candidate_rollover(self):
        t = self._tracker(candidates=2)
        t.update("p", {"candidate":1,"passes_total":4,"pass_current":2,"step":0,"steps":28,"step_progress":False})
        self.assertEqual(w.JOBS["t"]["progress"]["percent"], 0.0)  # no fake movement
        self.assertIsNone(w.JOBS["t"]["progress"]["step"])
        t.update("c", {"pass_current":4,"pass_completed":4})
        t.update("next", {"candidate":2,"passes_total":4,"pass_current":0,"step":0})
        q = w.JOBS["t"]["progress"]
        self.assertEqual((q["candidate"], q["passes_completed"], q["percent"]), (2, 4, 50.0))
        t.finish("done")
        self.assertEqual(w.JOBS["t"]["progress"]["percent"], 100.0)

    def test_comfy_progress_messages(self):
        self.assertEqual(w.comfy_progress_from_message(
            {"type":"progress","data":{"value":7,"max":28,"prompt_id":"a"}}, "a"), (7, 28))
        self.assertIsNone(w.comfy_progress_from_message(
            {"type":"progress","data":{"value":7,"max":28,"prompt_id":"b"}}, "a"))
        self.assertEqual(w.comfy_progress_from_message({"type":"progress_state","data":{
            "prompt_id":"a","nodes":{"10":{"value":3,"max":28,"state":"running"},
                                     "3":{"value":1,"max":1,"state":"finished"}}}}, "a"), (3, 28))
        self.assertIsNone(w.comfy_progress_from_message({"type":"status","data":{}}, "a"))

    def test_websocket_frame_parser(self):
        payload = json.dumps({"type":"progress","data":{"value":1,"max":28}}).encode()
        frame = bytes([0x81, len(payload)]) + payload
        fin, opcode, data = w._ws_read_frame(io.BytesIO(frame))
        self.assertTrue(fin); self.assertEqual(opcode, 1); self.assertEqual(data, payload)
        big = b"x" * 300  # 16-bit length, binary preview style
        fin, opcode, data = w._ws_read_frame(io.BytesIO(
            bytes([0x82, 126]) + (300).to_bytes(2, "big") + big))
        self.assertEqual((opcode, data), (2, big))

    def test_cancel_event_stops_before_queueing(self):
        event = threading.Event(); event.set()
        with self.assertRaises(w.GenerationCancelled):
            w.run_comfy({}, lambda m: None, cancel_event=event)

    def test_native_backend_root_ui_info_routes_and_progress(self):
        # Replaces the old one-workspace page assertions: there is no page
        # any more, so the workspace truth is GET /ui-info, POST /route
        # and the job snapshot the native window polls.
        call = _native_backend(self)
        code, kind, raw = call("/", raw=True)
        self.assertEqual((code, kind), (200, "application/json"))
        self.assertFalse(raw.lstrip().lower().startswith((b"<!doctype",
                                                          b"<html")))
        root = json.loads(raw)
        self.assertEqual((root["ok"], root["backend"], root["profile"]),
                         (True, True, w.ACTIVE_PROFILE))
        self.assertIn("PanGen.exe", root["message"])
        self.assertEqual(root["app"], "PanGen")
        self.assertFalse(hasattr(w, "HTML"))
        import ast
        source = Path(w.__file__).read_text(encoding="utf-8")
        imported = set()
        for node in ast.walk(ast.parse(source)):
            if isinstance(node, ast.Import):
                imported.update(a.name.split(".")[0] for a in node.names)
            elif isinstance(node, ast.ImportFrom) and node.module:
                imported.add(node.module.split(".")[0])
        self.assertNotIn("webbrowser", imported)
        for gone in ("indexeddb", "msedge", "--app", "webview2",
                     "edge-profile"):
            self.assertNotIn(gone, source.lower(), gone)

        code, kind, ui = call("/ui-info")
        self.assertEqual((code, kind), (200, "application/json"))
        self.assertEqual(set(ui), {"ok", "app", "version", "app_version",
                                   "profile", "profile_note",
                                   "backend_build", "active_jobs", "pid", "install_root",
                                   "config_fingerprint",
                                   "startup_config_fingerprint",
                                   "current_config_fingerprint",
                                   "config_changed",
                                   "install_warnings", "warnings",
                                   "installed_modes", "wallpaper_models",
                                   "default_wallpaper_model", "edit_models",
                                   "default_edit_model", "default_logo_model",
                                   "default_create_model", "preset_info",
                                   "create_plans"})
        # Identity the launcher checks: an old-name backend still on
        # the port has no "app", so PanGen says so instead of using it.
        # backend_build is this process's own file hash from import, so
        # a backend left over from before an update cannot pass either.
        self.assertEqual(ui["app"], "PanGen")
        self.assertEqual(ui["profile"], w.ACTIVE_PROFILE)
        self.assertEqual(ui["warnings"], ui["install_warnings"])
        self.assertEqual(ui["installed_modes"],
                         {"wallpaper": True, "logo_general": True, "qwen_edit": False})
        finals = {"iphone": [1320, 2860], "ipad": [1320, 1760],
                  "ultrawide": [3754, 1056], "mac": [3024, 1964],
                  "3840": [3840, 2160], "2560": [2560, 1440],
                  "1920": [1920, 1080]}
        self.assertEqual(set(ui["preset_info"]), set(w.FIXED_OUTPUTS))
        for key, info in ui["preset_info"].items():
            preset = w.PRESETS[key]
            self.assertEqual(set(info), {"label", "final", "anchor",
                                         "flux", "qwen", "qwen_v1"}, key)
            self.assertEqual((info["label"], info["final"], info["anchor"]),
                             (preset["label"], finals[key],
                              preset["anchor"]), key)
            for resolution in ("standard", "safe"):
                mode_key = w.resolve_mode_key(key, resolution)
                mode = preset["modes"][mode_key]
                self.assertEqual(info["flux"][resolution],
                                 {"key": mode_key, "label": mode["label"],
                                  "generation": list(mode["generation"])},
                                 (key, resolution))
            self.assertEqual(
                info["qwen"],
                {"standard": list(w.QWEN_SIZES[key]["full"]),
                 "safe": list(w.QWEN_SIZES[key]["safe"])}
                if w.ACTIVE_PROFILE == "16gb" else None, key)
            self.assertEqual(
                info["qwen_v1"],
                {"standard": list(w.QWEN_SIZES[key]["safe"]),
                 "safe": list(w.QWEN_SIZES[key]["safe"])}
                if w.ACTIVE_PROFILE == "16gb" else None, key)
        self.assertEqual(set(ui["create_plans"]),
                         set(w.FIXED_OUTPUTS + w.SHAPE_OUTPUTS))
        for output, plans in ui["create_plans"].items():
            for resolution in ("standard", "safe"):
                plan = w.create_size_plan(output, resolution=resolution)
                self.assertEqual(plans[resolution],
                                 {"kind": plan["kind"],
                                  "native": list(plan["native"]),
                                  "final": list(plan["final"])},
                                 (output, resolution))
                if output in finals:
                    self.assertEqual(plans[resolution]["final"],
                                     finals[output])
                else:  # shapes are native-sized, never stretched
                    self.assertEqual(plans[resolution]["native"],
                                     plans[resolution]["final"])
        models = ui["wallpaper_models"]
        self.assertEqual([m["key"] for m in models],
                         list(w.WALLPAPER_MODEL_ORDER[w.ACTIVE_PROFILE]))
        self.assertIn(ui["default_wallpaper_model"],
                      [m["key"] for m in models])
        for model in models:
            self.assertLessEqual({"key", "label", "note", "file", "engine",
                                  "installer_toggle", "installed",
                                  "default"}, set(model), model["key"])
            # No install.json in this test: unknown, not a guessed no.
            self.assertIsNone(model["installed"])
            self.assertEqual(model["default"],
                             model["key"] ==
                             w.DEFAULT_WALLPAPER_MODEL[w.ACTIVE_PROFILE])
            if model["engine"] == "qwen":
                self.assertEqual(
                    model["files"],
                    list(w.qwen_files_for(model).values()))

        # Both profiles, whichever one this machine is running.
        old = (w.ACTIVE_PROFILE, w.PRESETS)
        try:
            by_profile = {}
            for profile, presets in (("16gb", w.PRESETS_16GB),
                                     ("8gb", w.PRESETS_8GB)):
                w.ACTIVE_PROFILE, w.PRESETS = profile, presets
                by_profile[profile] = w._ui_info()
        finally:
            w.ACTIVE_PROFILE, w.PRESETS = old
        gb16, gb8 = by_profile["16gb"], by_profile["8gb"]
        self.assertEqual(gb16["preset_info"]["iphone"]["qwen"]["standard"],
                         [896, 1952])
        self.assertEqual(gb16["default_wallpaper_model"], "qwen_v2_training_prompt")
        self.assertIn("Direct 7680x2160 generation is never claimed",
                      gb16["profile_note"])
        self.assertTrue(all(p["qwen"] is None
                            for p in gb8["preset_info"].values()))
        self.assertEqual(gb8["preset_info"]["iphone"]["flux"]["standard"]
                         ["generation"], [768, 1664])
        self.assertEqual(gb8["create_plans"]["iphone"]["standard"]["native"],
                         [704, 1520])
        self.assertEqual(gb8["default_wallpaper_model"], "q3_k_s")
        self.assertIn("NOT full-res generation", gb8["profile_note"])

        code, _, health = call("/health")
        self.assertEqual(code, 200)
        self.assertEqual(set(health), {"ok", "app", "version", "app_version",
                                       "comfyui", "profile",
                                       "backend_build", "active_jobs", "pid", "install_root",
                                       "config_fingerprint",
                                       "startup_config_fingerprint",
                                       "current_config_fingerprint",
                                       "config_changed",
                                       "installed_modes", "wallpaper_models",
                                       "default_wallpaper_model",
                                       "logo_general_model", "klein_model",
                                       "edit_models", "default_edit_model",
                                       "default_logo_model",
                                       "default_create_model"})
        self.assertEqual(health["app"], "PanGen")
        self.assertEqual(health["wallpaper_models"], ui["wallpaper_models"])

        # The four chips, in the exact body NativePayload.RouteBody sends.
        tools = {"mask_feather": 4, "upscale_scale": "2",
                 "upscale_width": None, "upscale_model": "realesrgan",
                 "background_method": "ai", "has_mask": False,
                 "batch": False}
        cases = [
            ({"has_image": True, "action": "auto", "output": "iphone",
              "prompt": "quiet lake", "input_size": [1080, 1440]},
             "extend", "iphone", "iphone", False),
            ({"has_image": True, "action": "edit", "output": "auto",
              "prompt": "warmer light", "input_size": [1080, 1440]},
             "edit", "original", None, False),
            ({"has_image": False, "action": "create", "output": "auto",
              "prompt": "a pinball logo", "input_size": None},
             "create", "square", None, False),
            ({"has_image": True, "action": "create", "output": "mac",
              "prompt": "a dock", "input_size": [1080, 1440]},
             "create", "mac", None, True),
            ({"has_image": True, "action": "extend", "output": "3840",
              "prompt": "empty shoreline", "input_size": [1080, 1440]},
             "extend", "3840", "3840", False),
        ]
        for body, route, output, preset, ignored in cases:
            code, _, data = call("/route", "POST", dict(body, **tools))
            self.assertEqual(code, 200, body)
            self.assertEqual(set(data), {"ok", "route", "output", "preset",
                                         "image_ignored", "note",
                                         "edit_models", "default_edit_model",
                                         "default_logo_model",
                                         "default_create_model"} | (
                {"edit_model_key", "edit_model_label", "edit_plan"}
                if route == "edit" else
                {"create_model_key", "create_model_label", "create_plan"}
                if route == "create" else set()))
            self.assertEqual((data["ok"], data["route"], data["output"],
                              data["preset"], data["image_ignored"]),
                             (True, route, output, preset, ignored), body)
            self.assertTrue(data["note"])
        # A refused route is a 200 with the message, which is the shape
        # the native route note renders.
        code, _, data = call("/route", "POST", dict(
            tools, has_image=False, action="extend", output="iphone",
            prompt="", input_size=None))
        self.assertEqual((code, data["ok"]), (200, False))
        self.assertIn("Add an image first", data["error"])
        self.assertTrue(data["edit_models"])  # fresh rows even on refusal

        # Every field NativeText.Progress reads, through GET /job/<id>.
        tracker = self._tracker(candidates=2)
        tracker.update("Sampling", {"candidate": 1, "passes_total": 4,
                                    "pass_current": 1, "step": 7,
                                    "steps": 28, "step_progress": True,
                                    "phase": "generating",
                                    "progress_feed": "live"})
        code, _, job = call("/job/t")
        self.assertEqual(code, 200)
        self.assertEqual((job["status"], job["message"], job["results"]),
                         ("running", "Sampling", []))
        q = job["progress"]
        self.assertEqual(set(q), {"percent", "candidate", "candidates",
                                  "pass_current", "passes_total",
                                  "stage_current", "stage_total", "model_key",
                                  "qwen_variant",
                                  "passes_completed", "passes_overall",
                                  "step", "steps", "step_progress", "phase",
                                  "started_at", "elapsed_seconds",
                                  "eta_seconds", "progress_feed",
                                  "progress_error", "indeterminate"})
        self.assertEqual((q["candidate"], q["candidates"], q["pass_current"],
                          q["passes_total"], q["passes_completed"],
                          q["passes_overall"], q["step"], q["steps"],
                          q["step_progress"], q["phase"],
                          q["progress_feed"], q["progress_error"],
                          q["indeterminate"], q["percent"],
                          q["eta_seconds"]),
                         (1, 2, 1, 4, 0, 8, 7, 28, True, "generating",
                          "live", None, False, 3.1, None))
        self.assertGreaterEqual(q["elapsed_seconds"], 0)
        tracker.update("No feed", {"progress_feed": "unavailable",
                                   "progress_error": "socket closed",
                                   "step_progress": False})
        q = call("/job/t")[2]["progress"]
        # No live feed: the step disappears rather than freezing a fake one.
        self.assertEqual((q["step"], q["steps"], q["progress_feed"],
                          q["progress_error"]),
                         (None, 28, "unavailable", "socket closed"))
        self.assertEqual(call("/job/nope")[2],
                         {"status": "error", "message": "Unknown job"})

    def test_step_eta_during_one_pass(self):
        # One-pass Qwen must get an ETA from real sampler-step intervals,
        # not only after the pass is over.  Model loading before step 1
        # is not in the rate.
        t = self._tracker(candidates=1)
        clock = [1000.0]
        t._now = lambda: clock[0]
        t.update("start", {"passes_total":1,"pass_current":1,"step":1,
                           "steps":25,"step_progress":True})
        self.assertIsNone(w.JOBS["t"]["progress"]["eta_seconds"])
        clock[0] += 4.0  # steps 1 -> 3 in 4s = 2s per step
        t.update("s3", {"passes_total":1,"pass_current":1,"step":3,
                        "steps":25,"step_progress":True})
        q = w.JOBS["t"]["progress"]
        self.assertEqual(q["percent"], 12.0)
        self.assertEqual(q["eta_seconds"], 44)  # 22 steps left x 2s

    def test_progress_parser_ignores_non_sampler_max(self):
        self.assertIsNone(w.comfy_progress_from_message(
            {"type":"progress","data":{"value":1,"max":1}}, None))

    def test_websocket_connect_timeout_does_not_kill_later_steps(self):
        # Regression for 2026-12-14: the 5s connect timeout stayed on the
        # socket, model loading outlasted it, and the buffered reader
        # never delivered a step again (0% then 100%).  Here the step
        # arrives well after a 0.2s connect timeout.
        server = socket.socket()
        server.bind(("127.0.0.1", 0)); server.listen(1)
        self.addCleanup(server.close)
        payload = json.dumps({"type":"progress",
                              "data":{"value":3,"max":25}}).encode()
        def serve():
            conn, _ = server.accept()
            with conn:
                request = b""
                while b"\r\n\r\n" not in request:
                    request += conn.recv(4096)
                conn.sendall(b"HTTP/1.1 101 Switching Protocols\r\n"
                             b"Upgrade: websocket\r\n"
                             b"Connection: Upgrade\r\n\r\n")
                time.sleep(0.6)
                conn.sendall(bytes([0x81, len(payload)]) + payload)
                time.sleep(0.5)
        threading.Thread(target=serve, daemon=True).start()
        old_url = w.COMFY_URL
        w.COMFY_URL = f"http://127.0.0.1:{server.getsockname()[1]}"
        self.addCleanup(lambda: setattr(w, "COMFY_URL", old_url))
        seen, feeds, arrived = [], [], threading.Event()
        listener = w.ComfyProgressListener(
            "test", lambda v, m: (seen.append((v, m)), arrived.set()),
            connect_timeout=0.2,
            on_feed=lambda status, error=None: feeds.append((status, error)))
        self.addCleanup(listener.close)
        self.assertTrue(listener.start())
        self.assertTrue(arrived.wait(3), "step message never arrived")
        self.assertEqual(seen, [(3, 25)])
        self.assertEqual(feeds[0][0], "live")

class QwenTests(unittest.TestCase):
    def test_core_node_workflow_exact_keys(self):
        wf = w.build_qwen_workflow("canvas.png", w.qwen_prompt("empty dock, calm lake"), 42)
        json.dumps(wf)
        classes = [n["class_type"] for n in wf.values()]
        self.assertEqual(classes, ["UNETLoader","LoraLoaderModelOnly","CLIPLoader",
            "VAELoader","LoadImage","TextEncodeQwenImage21","KSampler",
            "VAEDecode","SplitImageWithAlpha","SaveImage"])
        self.assertEqual(wf["6"]["inputs"]["images.image_1"], ["5", 0])
        self.assertEqual(wf["6"]["inputs"]["resolution"], 0)
        self.assertEqual(wf["6"]["inputs"]["vae"], ["4", 0])
        self.assertTrue(wf["6"]["inputs"]["prompt"].startswith(w.QWEN_TRIGGER))
        self.assertIn("Scene: empty dock", wf["6"]["inputs"]["prompt"])
        self.assertEqual(wf["3"]["inputs"]["type"], "qwen_image")
        self.assertEqual(wf["2"]["inputs"]["strength_model"], 1.0)
        k = wf["7"]["inputs"]
        self.assertEqual((k["steps"], k["cfg"], k["sampler_name"], k["scheduler"], k["denoise"]),
                         (25, 1.0, "euler", "simple", 1.0))
        self.assertEqual((k["positive"], k["negative"], k["latent_image"]),
                         (["6",0], ["6",1], ["6",2]))
        self.assertNotIn("SetLatentNoiseMask", classes)

    def test_gray_canvas_whole_photo_32_grid(self):
        source = Image.new("RGB", (1080, 1440), (10, 200, 60))
        for preset in w.QWEN_SIZES:
            for mode, size in w.QWEN_SIZES[preset].items():
                self.assertEqual((size[0] % 32, size[1] % 32), (0, 0))
                self.assertTrue(900000 <= size[0]*size[1] <= 2000000, (preset, size))
                canvas, p = w.qwen_canvas(source, preset, mode)
                self.assertEqual(canvas.size, size)
                self.assertTrue(p.width == size[0] or p.height == size[1])
                self.assertEqual(canvas.getpixel((p.x + p.width//2, p.y + p.height//2)), (10,200,60))
                if (p.width, p.height) != size:  # 3:4 source exactly fills iPad
                    corners = [(0,0),(size[0]-1,0),(0,size[1]-1),(size[0]-1,size[1]-1)]
                    self.assertIn((128,128,128), [canvas.getpixel(c) for c in corners])

    def test_qwen_detection_needs_all_files_16gb_only(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        comfy = Path(tmp.name)
        _install_pack_files(
            comfy, "qwen_outpaint",
            only={name for key, name in w.QWEN_FILES.items()
                  if key != "lora"})
        cfg = {"comfy_dir": str(comfy)}
        qwen = [o for o in w.wallpaper_models("16gb", cfg) if o["key"]=="qwen_outpaint"][0]
        self.assertFalse(qwen["installed"])  # LoRA missing = not installed
        _install_pack_files(comfy, "qwen_outpaint", only={w.QWEN_FILES["lora"]})
        qwen = [o for o in w.wallpaper_models("16gb", cfg) if o["key"]=="qwen_outpaint"][0]
        self.assertTrue(qwen["installed"])
        self.assertNotIn("qwen_outpaint", [o["key"] for o in w.wallpaper_models("8gb", cfg)])


class UnifiedRoutingTests(unittest.TestCase):
    def test_routing_table(self):
        cases = [
            # has, action, output, prompt, route, resolved
            (False, "auto", "auto", "a red barn", "create", "square"),
            (False, "auto", "iphone", "a red barn", "create", "iphone"),
            (False, "create", "landscape", "a barn", "create", "landscape"),
            (True, "auto", "auto", "remove the logo", "edit", "original"),
            (True, "auto", "original", "make it a wallpaper", "edit", "original"),
            (True, "auto", "auto", "extend her hair", "edit", "original"),
            (True, "auto", "auto", "change the background to a beach", "edit", "original"),
            (True, "auto", "mac", "remove the logo", "extend", "mac"),
            (True, "auto", "auto", "make this an ultrawide wallpaper", "extend", "ultrawide"),
            (True, "auto", "auto", "extend the background", "extend", "iphone"),
            (True, "auto", "auto", "outpaint to 3840x2160", "extend", "3840"),
            (True, "auto", "auto", "fit my iPad lock screen", "extend", "ipad"),
            (True, "edit", "3840", "remove the logo", "edit", "original"),
            (True, "extend", "auto", "empty dock, calm lake", "extend", "iphone"),
            (True, "extend", "1920", "", "extend", "1920"),
            (True, "create", "square", "a barn", "create", "square"),
        ]
        for has, action, output, prompt, route, resolved in cases:
            got = w.decide_route(has, action, output, prompt, (800, 600))
            self.assertEqual((got["route"], got["output"]), (route, resolved),
                             (has, action, output, prompt))
        self.assertTrue(w.decide_route(True, "create", "square", "x")["image_ignored"])
        self.assertIn("ignored", w.decide_route(True, "edit", "3840", "x")["note"])

    def test_general_background_prompt_routes_extend_not_ordinary_edits(self):
        general = ("the same empty background continuing naturally in every "
                   "direction, matching the exact location, architecture, "
                   "landscape, furniture, surfaces, colors, lighting, "
                   "shadows, perspective, focus, depth of field, and "
                   "photographic grain, realistic geometry and scale, plain "
                   "uncluttered continuation, no unrelated objects, text, "
                   "logos, or repeated elements")
        got = w.decide_route(True, "auto", "auto", general, (800, 1200))
        self.assertEqual((got["route"], got["output"]), ("extend", "iphone"))
        self.assertIn("iPhone 1320x2860", got["note"])
        self.assertEqual(w.decide_route(True, "auto", "auto",
                                        w.BACKGROUND_PROMPT,
                                        (800, 1200))["route"], "extend")
        for prompt in ("empty wooden dock, the background continues to the sides",
                       "a plain background continuation",
                       "continuation of the scene, calm lake and trees",
                       "extending the background above her"):
            self.assertEqual(w.decide_route(True, "auto", "auto", prompt,
                                            (800, 1200))["route"],
                             "extend", prompt)
        for prompt in ("change the background to a beach",
                       "remove the background",
                       "blur the background",
                       "make the background darker",
                       "continue the pattern on her shirt",
                       "extend her hair"):
            self.assertEqual(w.decide_route(True, "auto", "auto", prompt,
                                            (800, 1200))["route"],
                             "edit", prompt)

    def test_routing_errors_are_clear(self):
        for args in [(False, "edit", "auto", "x"), (False, "extend", "iphone", ""),
                     (False, "auto", "original", "x"), (True, "auto", "square", "x"),
                     (True, "extend", "original", ""), (True, "create", "original", "x"),
                     (True, "bogus", "auto", "x"), (True, "auto", "3860", "x")]:
            with self.assertRaises(ValueError, msg=str(args)):
                w.decide_route(*args)

    def test_steps_auto(self):
        self.assertEqual(w.wallpaper_steps(None, "qwen"), 25)
        self.assertEqual(w.wallpaper_steps("", "flux"), 28)
        self.assertEqual(w.wallpaper_steps(40, "qwen"), 40)
        self.assertEqual(w.wallpaper_steps(999, "flux"), 60)

    def test_resolution_mode_mapping(self):
        self.assertEqual(w.resolve_mode_key("mac", "standard", "flux", "16gb"), "full")
        self.assertEqual(w.resolve_mode_key("mac", "standard", "flux", "8gb"), "standard")
        self.assertEqual(w.resolve_mode_key("mac", "standard", "qwen", "16gb"), "full")
        self.assertEqual(w.resolve_mode_key("mac", "safe", "qwen", "16gb"), "safe")
        self.assertEqual(w.resolve_mode_key("iphone", "full", "flux", "8gb"), "standard")


class NewPresetTests(unittest.TestCase):
    def test_desktop_presets_exact_and_centred(self):
        expected16 = {"mac": ((3024, 1964), (3024, 1968), (1760, 1152)),
                      "3840": ((3840, 2160), (3840, 2160), (1920, 1088)),
                      "2560": ((2560, 1440), (2560, 1440), (1792, 1008)),
                      "1920": ((1920, 1080), (1920, 1088), (1280, 720))}
        for key, (final, full, safe) in expected16.items():
            preset = w.PRESETS_16GB[key]
            self.assertEqual((preset["final"], preset["anchor"]), (final, "center"))
            self.assertEqual(preset["modes"]["full"]["generation"], full)
            self.assertEqual(preset["modes"]["safe"]["generation"], safe)
            self.assertEqual(w.PRESETS_8GB[key]["final"], final)
            self.assertEqual(w.PRESETS_8GB[key]["anchor"], "center")
        self.assertEqual(w.PRESETS_8GB["mac"]["modes"]["standard"]["generation"], (1360, 880))
        self.assertEqual(w.PRESETS_8GB["3840"]["modes"]["standard"]["generation"], (1456, 816))
        self.assertNotIn("3860", w.PRESETS_16GB)

    def test_qwen_desktop_grid_and_megapixels(self):
        self.assertEqual(w.QWEN_SIZES["mac"], {"full": (1632, 1056), "safe": (1248, 800)})
        for key in ("3840", "2560", "1920"):
            self.assertEqual(w.QWEN_SIZES[key], {"full": (1760, 992), "safe": (1312, 736)})
        for sizes in w.QWEN_SIZES.values():
            for mode, size in sizes.items():
                self.assertEqual((size[0] % 32, size[1] % 32), (0, 0))
                megapixels = size[0] * size[1] / 1e6
                self.assertTrue(1.6 <= megapixels <= 1.85 if mode == "full"
                                else 0.9 <= megapixels <= 1.1, (size, megapixels))

    def test_create_final_size_mapping(self):
        for profile in ("16gb", "8gb"):
            for output in w.FIXED_OUTPUTS:
                for resolution in ("standard", "safe"):
                    plan = w.create_size_plan(output, profile, resolution)
                    self.assertEqual(plan["final"], w.PRESETS_16GB[output]["final"])
                    self.assertTrue(all(v % 16 == 0 for v in plan["native"]))
            for output in w.SHAPE_OUTPUTS:
                plan = w.create_size_plan(output, profile)
                self.assertEqual(plan["final"], plan["native"])
        self.assertEqual(w.create_size_plan("3840", "16gb")["native"], (1920, 1088))
        self.assertEqual(w.create_size_plan("auto", "16gb")["output"], "square")


class KleinEditTests(unittest.TestCase):
    def test_official_edit_graph_exact(self):
        wf = w.build_klein_edit_workflow("in.png", "remove the logo", 42, profile="16gb")
        json.dumps(wf)
        self.assertEqual([wf[str(i)]["class_type"] for i in range(1, 20)], [
            "UNETLoader", "CLIPLoader", "VAELoader", "LoadImage",
            "ImageScaleToTotalPixels", "GetImageSize", "CLIPTextEncode",
            "ConditioningZeroOut", "VAEEncode", "ReferenceLatent",
            "ReferenceLatent", "CFGGuider", "KSamplerSelect",
            "Flux2Scheduler", "EmptyFlux2LatentImage", "RandomNoise",
            "SamplerCustomAdvanced", "VAEDecode", "SaveImage"])
        self.assertEqual(wf["5"]["inputs"], {"image": ["4", 0],
            "upscale_method": "lanczos", "megapixels": 1.0, "resolution_steps": 16})
        self.assertEqual(wf["8"]["inputs"]["conditioning"], ["7", 0])
        self.assertEqual(wf["10"]["inputs"], {"conditioning": ["7", 0], "latent": ["9", 0]})
        self.assertEqual(wf["11"]["inputs"], {"conditioning": ["8", 0], "latent": ["9", 0]})
        self.assertEqual(wf["12"]["inputs"]["cfg"], 1.0)
        self.assertEqual(wf["14"]["inputs"], {"steps": 4, "width": ["6", 0], "height": ["6", 1]})
        self.assertEqual(wf["15"]["inputs"]["batch_size"], 1)
        self.assertEqual(wf["17"]["inputs"]["latent_image"], ["15", 0])
        self.assertEqual(wf["2"]["inputs"]["device"], "default")
        low = w.build_klein_edit_workflow("in.png", "x", 1, profile="8gb", megapixels=0.6)
        self.assertEqual(low["2"]["inputs"]["device"], "cpu")
        self.assertEqual(low["18"]["class_type"], "VAEDecode")  # normal; OOM drops MP
        self.assertEqual(low["5"]["inputs"]["megapixels"], 0.6)

    def test_edit_guard_and_white_flatten(self):
        self.assertEqual(w.validate_edit_size((800, 600)), (1152, 864))
        with self.assertRaises(ValueError):
            w.validate_edit_size((8000, 100))
        img = Image.new("RGBA", (4, 4), (255, 0, 0, 0))
        flat, had = w.flatten_on_white(img)
        self.assertTrue(had); self.assertEqual(flat.getpixel((0, 0)), (255, 255, 255))
        _, had = w.flatten_on_white(Image.new("RGB", (4, 4)))
        self.assertFalse(had)

    def test_missing_models_name_installer_toggles(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        cfg = {"comfy_dir": tmp.name, "logo_general": False, "wallpaper": False}
        with self.assertRaises(ValueError) as caught:
            w.require_klein(cfg)
        self.assertIn('"FLUX.2 Klein 4B Edit + Create"', str(caught.exception))
        for key, toggle in (("qwen_outpaint", "Qwen 2.1 Outpaint"),
                            ("q6_k", "FLUX.1 Fill Q6_K"),
                            ("q8_0", "FLUX.1 Fill Q8_0"),
                            ("q3_k_s", "FLUX.1 Fill Q3_K_S")):
            with self.assertRaises(ValueError) as caught:
                w.resolve_wallpaper_model(key, "16gb", cfg)
            self.assertIn(f'"{toggle}"', str(caught.exception))


class FakeWorkerTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.old = {k: getattr(w, k) for k in
                    ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE", "PRESETS",
                     "require_klein", "upload_image", "run_comfy")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in self.old.items()])
        w.OUTPUT_DIR = Path(self.tmp.name)
        w.APP_DATA_DIR = Path(self.tmp.name) / "app-data"
        w.ACTIVE_PROFILE = "16gb"
        w.PRESETS = w.PRESETS_16GB; w.require_klein = lambda cfg=None: True
        w.upload_image = lambda image, name: name
        w.JOBS["job"] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS["job"] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop("job", None), w.CANCEL_EVENTS.pop("job", None)))

    def test_edit_worker_exact_final_actual_native_oom_and_source_name(self):
        calls = []
        def fake(workflow, progress, on_step=None, cancel_event=None, on_feed=None):
            calls.append(workflow["5"]["inputs"]["megapixels"])
            if len(calls) == 1:
                raise RuntimeError("CUDA out of memory")
            on_feed("live", None); on_step(2, 4)
            return Image.new("RGB", (896, 672), (10, 20, 30))
        w.run_comfy = fake
        buffer = io.BytesIO()
        Image.new("RGBA", (800, 600), (255, 0, 0, 0)).save(buffer, "PNG")
        w._edit_worker("job", {"prompt": "remove the logo", "seed": 7,
            "source_name": "My Photo (1).png",
            "image_base64": base64.b64encode(buffer.getvalue()).decode()})
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        self.assertEqual(calls, [1.0, 0.6])
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["native_generation_resolution"], [896, 672])
        self.assertEqual(info["final_file_resolution"], [800, 600])
        self.assertTrue(info["input_transparency_flattened_on_white"])
        self.assertIn("My-Photo-1", info["file"])
        self.assertEqual(Image.open(w.OUTPUT_DIR / info["file"]).size, (800, 600))
        sidecar = json.loads(w._sidecar_file(info["result_id"]).read_text())
        self.assertEqual(sidecar["oom_fallback_from"], "1.0 MP")

    def test_create_worker_fixed_final_from_disclosed_native(self):
        w.run_comfy = lambda workflow, progress, **kw: Image.new("RGB", (1920, 1088))
        w._klein_worker("job", {"prompt": "a barn", "output": "3840", "seed": 3}, "create")
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["native_generation_resolution"], [1920, 1088])
        self.assertEqual(info["final_file_resolution"], [3840, 2160])
        self.assertIn("Lanczos", info["final_sizing"])
        self.assertEqual(Image.open(w.OUTPUT_DIR / info["file"]).size, (3840, 2160))


    def test_worker_records_history_server_side(self):
        w.run_comfy = lambda workflow, progress, **kw: Image.new("RGB", (1024, 1024))
        w._klein_worker("job", {"prompt": "a barn", "output": "square",
                                "seed": 9, "settings": {"action": "create",
                                                        "output": "square"}},
                        "create")
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        entries = w.load_history(w.APP_DATA_DIR, w.OUTPUT_DIR)
        self.assertEqual(len(entries), 1)
        self.assertEqual((entries[0]["route"], entries[0]["prompt"],
                          entries[0]["seed"], entries[0]["exists"]),
                         ("create", "a barn", 9, True))
        self.assertTrue((w.APP_DATA_DIR / "history.json").is_file())

class BatchTests(unittest.TestCase):
    def test_source_stem_and_uniqueness(self):
        self.assertEqual(w.sanitize_source_stem(r"C:\photos\My Photo (1).JPG"), "My-Photo-1")
        self.assertEqual(w.sanitize_source_stem("../../secret.png"), "secret")
        self.assertEqual(w.sanitize_source_stem(""), "")
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        folder = Path(tmp.name)
        first = w.make_output_name(["iphone", "full"], 7, "dock.jpg",
                                   stamp="20261214-120000", output_dir=folder)
        (folder / first).write_bytes(b"x")
        second = w.make_output_name(["iphone", "full"], 7, "dock.jpg",
                                    stamp="20261214-120000", output_dir=folder)
        self.assertNotEqual(first, second); self.assertTrue(second.endswith("-2.png"))
        (folder / (second + ".json")).write_text("{}")
        self.assertTrue(w.make_output_name(
            ["iphone", "full"], 7, "dock.jpg", stamp="20261214-120000",
            output_dir=folder).endswith("-3.png"))

    def test_zip_only_listed_safe_outputs_plus_sidecars(self):
        import zipfile
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        folder = Path(tmp.name) / "output"; folder.mkdir()
        Image.new("RGB", (4, 4)).save(folder / "a.png")
        w._write_sidecar(folder / "a.png.json",
                         {"file": "a.png", "kind": "edit",
                          "final_file_resolution": [4, 4]},
                         data_dir=Path(tmp.name) / "data")
        (folder / "unlisted.png").write_bytes(b"u")
        (Path(tmp.name) / "secret.png").write_bytes(b"s")
        destination = Path(tmp.name) / "batch.zip"
        included = w.write_batch_zip(
            ["a.png", "a.png", "../secret.png", "/etc/passwd", ".hidden.png",
             "missing.png", "a.png.json"], destination, folder,
            data_dir=Path(tmp.name) / "data")
        self.assertEqual(included, ["a.png", "a.png.json"])
        with zipfile.ZipFile(destination) as archive:
            self.assertEqual(archive.namelist(), ["a.png", "a.png.json"])

    def test_batch_backend_contract_one_photo_at_a_time(self):
        # Replaces the old queue-page assertions.  The queue itself (folder
        # picking, thumbnails, cancel-all, the saved state) is native now
        # and its logic is tested in windows/tests; what the backend still
        # owes it is batch routing, one job per photo, cancel, the ZIP and
        # the output folder.
        import zipfile
        call = _native_backend(self)
        source = Path(w.__file__).read_text(encoding="utf-8")
        # Client-driven queue: no endpoint takes the whole batch of images.
        self.assertNotIn("images_base64", source)
        self.assertIn("image_base64", source)

        tools = {"mask_feather": 4, "upscale_scale": "2",
                 "upscale_width": None, "upscale_model": "realesrgan",
                 "background_method": "ai", "has_mask": False,
                 "batch": True, "has_image": True, "input_size": None}
        # A batch has no one input size; Extend still names its preset (the
        # also-make frames hang off it) and Edit stays original-size.
        for body, route, output, preset in (
                ({"action": "auto", "output": "iphone",
                  "prompt": "quiet lake"}, "extend", "iphone", "iphone"),
                ({"action": "extend", "output": "ultrawide",
                  "prompt": "empty shoreline"},
                 "extend", "ultrawide", "ultrawide"),
                ({"action": "edit", "output": "auto",
                  "prompt": "warmer light"}, "edit", "original", None),
                ({"action": "upscale", "output": "auto", "prompt": ""},
                 "upscale", "upscale", None),
                ({"action": "background", "output": "auto", "prompt": ""},
                 "background", "background", None)):
            code, _, data = call("/route", "POST", dict(tools, **body))
            self.assertEqual((code, data["ok"], data["route"],
                              data["output"], data["preset"]),
                             (200, True, route, output, preset), body)
        # Each photo is validated on its own turn, so an oversized batch
        # upscale is not refused up front the way a single image is.
        self.assertTrue(call("/route", "POST", dict(
            tools, action="upscale", output="auto", prompt="",
            upscale_scale="custom", upscale_width=99999))[2]["ok"])

        # Cancel current: a running job's event is set; the worker stops
        # only its own prompt with fresh queue state (no blind interrupt).
        # Anything else is a plain no, not an error.
        event = threading.Event()
        w.JOBS["batchjob"] = {"status": "running", "message": "",
                              "results": []}
        w.CANCEL_EVENTS["batchjob"] = event
        self.addCleanup(lambda: (w.JOBS.pop("batchjob", None),
                                 w.CANCEL_EVENTS.pop("batchjob", None)))
        code, _, data = call("/job/batchjob/cancel", "POST", {})
        self.assertEqual((code, data), (200, {"ok": True,
                                              "interrupted": False}))
        self.assertTrue(event.is_set())
        w.JOBS["batchjob"]["status"] = "done"
        self.assertFalse(call("/job/batchjob/cancel", "POST", {})[2]["ok"])
        self.assertFalse(call("/job/unknown/cancel", "POST", {})[2]["ok"])

        # Download all ZIP over HTTP: only the listed safe outputs plus
        # their sidecars, streamed as a real zip.
        Image.new("RGB", (4, 4)).save(w.OUTPUT_DIR / "a.png")
        w._write_sidecar(w.OUTPUT_DIR / "a.png.json",
                         {"file": "a.png", "kind": "edit",
                          "final_file_resolution": [4, 4]})
        (w.OUTPUT_DIR / "b.png").write_bytes(b"b")
        (w.OUTPUT_DIR / "unlisted.png").write_bytes(b"u")
        code, kind, data = call("/batch-zip", "POST", {"files": [
            "a.png", "b.png", "a.png", "../secret.png", "missing.png"]})
        self.assertEqual((code, kind), (200, "application/zip"))
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            self.assertEqual(archive.namelist(),
                             ["a.png", "a.png.json", "b.png"])
        self.assertEqual(call("/batch-zip", "POST",
                              {"files": ["missing.png"]})[0], 404)
        self.assertEqual(call("/batch-zip", "POST", {"files": []})[0], 404)

        # The backend only names the output folder; opening Explorer
        # from this invisible background process put it behind
        # everything, so the native window does the opening.
        self.assertFalse(hasattr(w, "open_output_folder"))
        code, _, data = call("/open-output", "POST", {})
        self.assertEqual(code, 200)
        self.assertEqual(data["path"], str(w.OUTPUT_DIR))
        self.assertIn(str(w.OUTPUT_DIR), data["message"])

        # One bad photo is one failed job record: a refused unified job
        # lands as an error the queue can report and skip, and the next
        # photo's job is untouched by it.
        for job_id in ("badphoto", "nextphoto"):
            w.JOBS[job_id] = {"status": "running", "message": "Starting...",
                              "results": []}
            self.addCleanup(w.JOBS.pop, job_id, None)
        w._unified_worker("badphoto", {"action": "extend",
                                       "output": "iphone", "batch": True,
                                       "source_name": "My Photo (1).JPG"})
        job = call("/job/badphoto")[2]
        self.assertEqual(job["status"], "error")
        self.assertIn("Add an image first", job["message"])
        self.assertEqual(call("/job/nextphoto")[2]["status"], "running")

class HistoryPresetTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.data = self.root / "app-data"; self.output = self.root / "output"
        self.output.mkdir()

    def _info(self, name="a.png", **extra):
        info = {"file": name, "kind": "extend", "output": "ultrawide",
                "model": "Qwen 2.1 Outpaint LoRA v2", "model_key": "qwen_outpaint",
                "seed": 42, "mode": "full", "prompt": "trigger. Scene: dock",
                "source_name": "dock.jpg",
                "native_generation_resolution": [2496, 704],
                "final_file_resolution": [3754, 1056]}
        info.update(extra); return info

    def test_missing_and_corrupt_files_read_as_empty(self):
        self.assertEqual(w.load_history(self.data, self.output), [])
        self.assertEqual(w.load_presets(self.data), [])
        self.data.mkdir()
        (self.data / "history.json").write_text("{not json")
        (self.data / "presets.json").write_text('{"not": "a list"}')
        self.assertEqual(w.load_history(self.data, self.output), [])
        self.assertEqual(w.load_presets(self.data), [])
        # And a corrupt file does not lock recording out.
        w.record_history(self._info(), {"prompt": "dock"}, self.data)
        self.assertEqual(len(w.load_history(self.data, self.output)), 1)

    def test_record_fields_whitelist_dedupe_cap_and_exists(self):
        (self.output / "a.png").write_bytes(b"png")
        entry = w.record_history(self._info(), {
            "prompt": "empty dock, calm lake", "image_base64": "SECRETBYTES",
            "settings": {"action": "auto", "output": "iphone",
                         "model": "q6_k", "seed": None, "attempts": 4,
                         "alsomake": ["mac", "../evil"],
                         "image_base64": "SECRETBYTES", "path": "C:/x"}},
            self.data)
        self.assertEqual(entry["prompt"], "empty dock, calm lake")
        self.assertEqual(entry["prompt_sent"], "trigger. Scene: dock")
        self.assertEqual((entry["route"], entry["output"], entry["seed"],
                          entry["source_name"]),
                         ("extend", "ultrawide", 42, "dock.jpg"))
        self.assertTrue(entry["timestamp"])
        # Settings describe what actually ran, and nothing else leaks in.
        self.assertEqual(entry["settings"]["output"], "ultrawide")
        self.assertEqual(entry["settings"]["model"], "qwen_outpaint")
        self.assertEqual(entry["settings"]["seed"], 42)
        self.assertEqual(entry["settings"]["alsomake"], ["mac"])
        self.assertNotIn("SECRETBYTES", (self.data / "history.json").read_text())
        w.record_history(self._info(), {"prompt": "again"}, self.data)
        self.assertEqual(len(w.load_history(self.data, self.output)), 1)
        old = w.HISTORY_LIMIT; w.HISTORY_LIMIT = 3
        self.addCleanup(setattr, w, "HISTORY_LIMIT", old)
        for name in ("b.png", "c.png", "d.png"):
            w.record_history(self._info(name), {"prompt": name}, self.data)
        entries = w.load_history(self.data, self.output)
        self.assertEqual([e["file"] for e in entries], ["d.png", "c.png", "b.png"])
        self.assertFalse(entries[0]["exists"])  # b/c/d were never written

    def test_delete_history_never_deletes_output(self):
        (self.output / "a.png").write_bytes(b"png")
        entry = w.record_history(self._info(), {"prompt": "dock"}, self.data)
        self.assertTrue(w.load_history(self.data, self.output)[0]["exists"])
        self.assertEqual(w.delete_history(entry["id"], self.data), 1)
        self.assertTrue((self.output / "a.png").is_file())
        w.record_history(self._info(), {"prompt": "dock"}, self.data)
        self.assertEqual(w.delete_history(None, self.data), 1)
        self.assertTrue((self.output / "a.png").is_file())

    def test_presets_save_replace_delete(self):
        with self.assertRaises(ValueError):
            w.save_preset("  ", "x", {}, self.data)
        first = w.save_preset("Dock", "empty dock",
                              {"action": "extend", "output": "ultrawide",
                               "image_base64": "no"}, self.data)
        again = w.save_preset("dock", "empty dock, trees",
                              {"action": "extend"}, self.data)
        presets = w.load_presets(self.data)
        self.assertEqual(len(presets), 1)  # same name replaces, any case
        self.assertEqual(presets[0]["id"], first["id"])
        self.assertEqual(presets[0]["prompt"], "empty dock, trees")
        self.assertNotIn("image_base64", presets[0]["settings"])
        self.assertEqual(w.delete_preset(again["id"], self.data), 1)
        self.assertEqual(w.load_presets(self.data), [])

    def test_thumbnail_cached_and_traversal_refused(self):
        Image.new("RGB", (1200, 600), (10, 20, 30)).save(self.output / "big.png")
        thumb = w.output_thumbnail("big.png", self.output, self.data)
        self.assertTrue(thumb.is_file())
        self.assertEqual(Image.open(thumb).size, (900, 450))  # card-sized, was 360
        stamp = thumb.stat().st_mtime_ns
        self.assertEqual(w.output_thumbnail("big.png", self.output,
                                            self.data).stat().st_mtime_ns, stamp)
        (self.root / "secret.png").write_bytes(b"s")
        self.assertIsNone(w.output_thumbnail("../secret.png", self.output, self.data))
        self.assertIsNone(w.output_thumbnail("missing.png", self.output, self.data))

    def test_wallpaper_guarded_off_windows(self):
        Image.new("RGB", (64, 64)).save(self.output / "a.png")
        ok, message = w.set_windows_wallpaper(self.output / "a.png",
                                              platform="posix",
                                              data_dir=self.data)
        self.assertFalse(ok); self.assertIn("Windows-only", message)
        self.assertFalse((self.data / "current-wallpaper.jpg").exists())


class _RangeServer:
    """Tiny HTTP server with HEAD and Range, like Hugging Face."""

    def __init__(self, files):
        from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
        self.files = files; self.gets = []
        outer = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_HEAD(self):
                data = outer.files.get(self.path)
                if data is None:
                    self.send_response(404); self.end_headers(); return
                self.send_response(200)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()

            def do_GET(self):
                data = outer.files.get(self.path)
                if data is None:
                    self.send_response(404); self.end_headers(); return
                outer.gets.append((self.path, self.headers.get("Range")))
                start = 0
                match = re.fullmatch(r"bytes=(\d+)-", self.headers.get("Range") or "")
                if match:
                    start = int(match.group(1))
                    if start >= len(data):
                        self.send_response(416); self.end_headers(); return
                    self.send_response(206)
                    self.send_header("Content-Range",
                                     f"bytes {start}-{len(data)-1}/{len(data)}")
                else:
                    self.send_response(200)
                body = data[start:]
                self.send_header("Content-Length", str(len(body)))
                self.end_headers(); self.wfile.write(body)

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.base = f"http://127.0.0.1:{self.server.server_address[1]}"

    def stop(self):
        self.server.shutdown(); self.server.server_close()


def _fake_packs(base="http://127.0.0.1:1"):
    shared = [{"name": "shared.safetensors", "folder": "text_encoders",
               "alt_folders": [], "shared": True, "url": base + "/shared",
               "approx_bytes": 1000, "minimum_bytes": 100}]
    def pack(label, name, licence=None, node=None, profiles=None):
        return {"label": label, "description": label,
                "licence": licence or {"name": "Apache 2.0",
                                       "requires_acceptance": False},
                "requires_node": node, "profiles": profiles,
                "files": [{"name": name, "folder": "unet",
                           "alt_folders": ["diffusion_models"],
                           "hardlink_folders": ["diffusion_models"],
                           "shared": False, "url": base + "/" + name,
                           "approx_bytes": 2000, "minimum_bytes": 100}]
                + [dict(f) for f in shared]}
    return {"one": pack("One", "one.gguf", node="comfyui-gguf"),
            "two": pack("Two", "two.gguf")}


class ModelManagerTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.comfy = Path(self.tmp.name) / "ComfyUI"
        (self.comfy / "models").mkdir(parents=True)

    def _write(self, folder, name, size):
        path = self.comfy / "models" / folder / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b"x" * size); return path

    def test_real_catalog_matches_installer_and_is_extensible(self):
        self.assertEqual(set(w.MODEL_PACKS),
                         {"qwen_outpaint", "qwen_edit", "flux_fill_q6_k", "flux_fill_q8_0",
                          "flux_fill_q3_k_s", "flux2_klein_4b", "flux2_klein_9b", "krea2", "ideogram_46", "ideogram_46_gguf_q6_k", "ideogram_46_gguf_q4_k_m", "moss_anypaint", "ai_upscale",
                          "ai_background_removal"})
        for pack in w.MODEL_PACKS.values():
            for field in ("label", "description", "licence", "requires_node",
                          "profiles", "files"):
                self.assertIn(field, pack)
            for spec in pack["files"]:
                for field in ("name", "folder", "alt_folders", "url",
                              "approx_bytes", "minimum_bytes", "shared"):
                    self.assertIn(field, spec)
                self.assertTrue(spec["url"].startswith("https://"))
                self.assertIn(spec["name"], spec["url"])
        qwen = w.MODEL_PACKS["qwen_outpaint"]
        self.assertAlmostEqual(sum(f["approx_bytes"] for f in qwen["files"]) / 1e9,
                               17.6, delta=0.05)
        self.assertEqual(qwen["profiles"], ["16gb"])
        self.assertTrue(qwen["licence"]["requires_acceptance"])
        self.assertIn("Non-commercial", qwen["licence"]["text"])
        klein = w.MODEL_PACKS["flux2_klein_4b"]
        self.assertAlmostEqual(sum(f["approx_bytes"] for f in klein["files"]) / 1e9,
                               12.5, delta=0.2)
        self.assertFalse(klein["licence"]["requires_acceptance"])
        fills = [w.MODEL_PACKS[k] for k in
                 ("flux_fill_q6_k", "flux_fill_q8_0", "flux_fill_q3_k_s")]
        for pack in fills:
            self.assertEqual(pack["requires_node"], "comfyui-gguf")
            self.assertTrue(pack["licence"]["requires_acceptance"])
            self.assertEqual({f["name"] for f in pack["files"] if f["shared"]},
                             {"t5xxl_fp8_e4m3fn_scaled.safetensors",
                              "clip_l.safetensors", "ae.safetensors"})
        urls = {f["name"]: f["url"] for p in w.MODEL_PACKS.values() for f in p["files"]}
        self.assertEqual(urls["flux1-fill-dev-Q8_0.gguf"],
                         "https://huggingface.co/YarvixPA/FLUX.1-Fill-dev-GGUF/resolve/main/flux1-fill-dev-Q8_0.gguf")
        self.assertEqual(urls["qwen-image-2.1-outpaint-v2.safetensors"],
                         "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint-v2.safetensors")
        self.assertEqual(urls["ae.safetensors"],
                         "https://huggingface.co/Comfy-Org/Lumina_Image_2.0_Repackaged/resolve/main/split_files/vae/ae.safetensors")

    def test_status_installed_partial_missing_and_node(self):
        packs = _fake_packs()
        self._write("unet", "one.gguf", 2000)
        self._write("text_encoders", "shared.safetensors", 50)  # partial
        status = w.model_packs_status(self.comfy, packs, profile="16gb")
        one, two = status["packs"]
        self.assertTrue(status["available"])
        self.assertFalse(one["installed"]); self.assertTrue(one["any_present"])
        self.assertEqual([f["state"] for f in one["files"]],
                         ["installed", "partial"])
        self.assertFalse(one["node_installed"])
        self.assertEqual(two["files"][0]["state"], "missing")
        unknown = w.model_packs_status(Path(self.tmp.name) / "nope", packs)
        self.assertFalse(unknown["available"])
        self.assertIn("Setup", unknown["message"])

    def test_removal_needs_confirm_and_keeps_shared_and_output(self):
        packs = _fake_packs()
        self._write("unet", "one.gguf", 2000)
        link = self._write("diffusion_models", "one.gguf", 2000)
        self._write("unet", "two.gguf", 2000)
        shared = self._write("text_encoders", "shared.safetensors", 1000)
        output = Path(self.tmp.name) / "output" / "keep.png"
        output.parent.mkdir(); output.write_bytes(b"png")
        for bad in (False, None, "true", 1):
            with self.assertRaises(ValueError):
                w.remove_model_pack("one", confirm=bad, comfy_dir=self.comfy,
                                    packs=packs)
        self.assertTrue((self.comfy / "models/unet/one.gguf").is_file())
        result = w.remove_model_pack("one", confirm=True, comfy_dir=self.comfy,
                                     packs=packs)
        self.assertFalse((self.comfy / "models/unet/one.gguf").exists())
        self.assertFalse(link.exists())       # hardlink name goes too
        self.assertTrue(shared.is_file())     # Two still needs it
        self.assertEqual(result["kept"][0]["name"], "shared.safetensors")
        self.assertIn("Two", result["kept"][0]["reason"])
        self.assertTrue(output.is_file())
        # Last owner gone: the shared file can go with it.
        w.remove_model_pack("two", confirm=True, comfy_dir=self.comfy, packs=packs)
        self.assertFalse(shared.exists())
        self.assertTrue(output.is_file())

    def test_licence_and_profile_gates_download_nothing(self):
        with self.assertRaisesRegex(ValueError, "licence"):
            w.start_model_download("qwen_outpaint", comfy_dir=self.comfy,
                                   profile="16gb")
        with self.assertRaisesRegex(ValueError, "16gb"):
            w.start_model_download("qwen_outpaint", licence_accepted=True,
                                   comfy_dir=self.comfy, profile="8gb")
        with self.assertRaises(ValueError):
            w.start_model_download("nope", comfy_dir=self.comfy)

    def test_download_resumes_exact_skip_and_too_big(self):
        data = bytes(range(256)) * 100
        server = _RangeServer({"/model": data}); self.addCleanup(server.stop)
        spec = {"url": server.base + "/model", "minimum_bytes": 100}
        destination = Path(self.tmp.name) / "model.gguf"
        destination.write_bytes(data[:1000])  # an installer partial
        seen = []
        done = w.download_model_file(spec, destination,
                                     on_progress=lambda n, t: seen.append((n, t)))
        self.assertEqual(destination.read_bytes(), data)
        self.assertEqual(server.gets[-1][1], "bytes=1000-")  # resumed
        self.assertEqual(seen[-1], (len(data), len(data)))   # real bytes
        self.assertFalse(done["skipped"])
        gets = len(server.gets)
        again = w.download_model_file(spec, destination)
        self.assertTrue(again["skipped"])          # exact size: no GET
        self.assertEqual(len(server.gets), gets)
        destination.write_bytes(data + b"extra")
        with self.assertRaisesRegex(ValueError, "larger"):
            w.download_model_file(spec, destination)
        self.assertTrue(destination.is_file())     # never deleted on a guess

    def test_pack_download_parallel_progress_and_hardlink(self):
        server = _RangeServer({"/two.gguf": b"m" * 5000,
                               "/shared": b"s" * 3000})
        self.addCleanup(server.stop)
        packs = _fake_packs(server.base)
        job_id = w.start_model_download("two", comfy_dir=self.comfy, packs=packs)
        deadline = time.time() + 15
        job = w._model_job_snapshot(job_id)
        while job["status"] == "running" and time.time() < deadline:
            time.sleep(0.05); job = w._model_job_snapshot(job_id)
        self.assertEqual(job["status"], "done", job)
        self.assertEqual((job["bytes_done"], job["bytes_total"], job["percent"]),
                         (8000, 8000, 100.0))
        self.assertTrue((self.comfy / "models/unet/two.gguf").is_file())
        self.assertTrue((self.comfy / "models/diffusion_models/two.gguf").is_file())
        self.assertTrue(w.model_packs_status(self.comfy, packs)["packs"][1]["installed"])

    def test_gguf_node_present_half_installed_and_zip_install(self):
        import zipfile as zip_module
        node = self.comfy / "custom_nodes" / "ComfyUI-GGUF"
        node.mkdir(parents=True)
        with self.assertRaisesRegex(RuntimeError, "half-installed"):
            w._ensure_gguf_node(self.comfy)
        node.rmdir()
        buffer = io.BytesIO()
        with zip_module.ZipFile(buffer, "w", zip_module.ZIP_STORED) as bundle:
            bundle.writestr("ComfyUI-GGUF-main/nodes.py", "# node\n")
            bundle.writestr("ComfyUI-GGUF-main/pad.bin", b"x" * 12000)
        server = _RangeServer({"/gguf.zip": buffer.getvalue()})
        self.addCleanup(server.stop)
        old = w.GGUF_NODE_URL; w.GGUF_NODE_URL = server.base + "/gguf.zip"
        self.addCleanup(setattr, w, "GGUF_NODE_URL", old)
        self.assertTrue(w._ensure_gguf_node(
            self.comfy, download_dir=Path(self.tmp.name) / "downloads"))
        self.assertTrue((node / "nodes.py").is_file())
        self.assertFalse(w._ensure_gguf_node(self.comfy))  # already there


class EndpointTests(unittest.TestCase):
    def test_history_presets_models_wallpaper_endpoints(self):
        import urllib.error
        import urllib.request
        from http.server import ThreadingHTTPServer
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        old = {k: getattr(w, k) for k in ("OUTPUT_DIR", "APP_DATA_DIR",
                                          "install_config")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.OUTPUT_DIR = root / "output"; w.OUTPUT_DIR.mkdir()
        w.APP_DATA_DIR = root / "app-data"; w.install_config = lambda: {}
        Image.new("RGB", (80, 40)).save(w.OUTPUT_DIR / "a.png")
        server = ThreadingHTTPServer(("127.0.0.1", 0), w.Handler)
        self.addCleanup(server.server_close); self.addCleanup(server.shutdown)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        base = f"http://127.0.0.1:{server.server_address[1]}"

        def call(path, method="GET", body=None):
            request = urllib.request.Request(
                base + path, method=method,
                data=json.dumps(body).encode() if body is not None else None,
                headers={"Content-Type": "application/json"})
            try:
                with urllib.request.urlopen(request, timeout=10) as response:
                    return response.status, json.loads(response.read())
            except urllib.error.HTTPError as exc:
                return exc.code, json.loads(exc.read())

        self.assertEqual(call("/history")[1]["history"], [])
        code, data = call("/history", "POST",
                          {"file": "a.png", "kind": "edit", "prompt": "x"})
        self.assertEqual(code, 200)
        entry_id = data["entry"]["id"]
        self.assertEqual(call("/history", "POST", {"file": "../a.png"})[0], 400)
        self.assertEqual(len(call("/history")[1]["history"]), 1)
        code, data = call("/presets", "POST",
                          {"name": "Dock", "prompt": "dock", "settings": {}})
        self.assertEqual(code, 200)
        self.assertEqual(len(call("/presets")[1]["presets"]), 1)
        call("/presets/" + data["preset"]["id"], "DELETE")
        self.assertEqual(call("/presets")[1]["presets"], [])
        models = call("/models")[1]
        self.assertFalse(models["available"])  # no install.json here
        self.assertEqual(len(models["packs"]), 14)
        self.assertEqual(call("/models/remove", "POST",
                              {"pack": "qwen_outpaint"})[0], 400)
        self.assertEqual(call("/set-wallpaper", "POST",
                              {"file": "../../etc/passwd"})[0], 400)
        code, data = call("/set-wallpaper", "POST", {"file": "a.png"})
        self.assertEqual(code, 200)  # Linux: a clear no, not a crash
        self.assertIn("message", data)
        call("/history/" + entry_id, "DELETE")
        self.assertEqual(call("/history")[1]["history"], [])
        self.assertTrue((w.OUTPUT_DIR / "a.png").is_file())


class NewFeatureUiTests(unittest.TestCase):
    def test_compare_history_and_models_backend_contract(self):
        # Replaces the old compare/history/queue/models/notification page
        # assertions.  The slider, the saved queue and the done
        # notification are native (queue logic in windows/tests; the
        # WinForms parts cannot run here), so this pins the data they are
        # fed: the exact Extend rectangle, history/preset rows, thumbnails
        # and the model panel plus its download snapshot.
        call = _native_backend(self)

        # Before/after: the native compare dialog places the real photo at
        # source_placement, so it must be the exact final-frame rectangle.
        _, info = w.finish_result(Image.new("RGB", (960, 2080)),
                                  Image.new("RGB", (132, 132)),
                                  "iphone", "safe", profile="16gb")
        self.assertEqual(info["source_placement"],
                         {"x": 0, "y": 1540, "width": 1320, "height": 1320})
        self.assertEqual((info["native_generation_resolution"],
                          info["final_file_resolution"],
                          info["native_7680_generation"]),
                         ([960, 2080], [1320, 2860], False))
        self.assertLessEqual({"preset", "mode", "model", "model_key",
                              "model_file", "hardware_profile"}, set(info))

        Image.new("RGB", (80, 40), (10, 20, 30)).save(w.OUTPUT_DIR / "a.png")
        code, _, data = call("/history", "POST", {
            "file": "a.png", "kind": "extend", "output": "iphone",
            "model": "Qwen 2.1", "model_key": "qwen_outpaint", "seed": 7,
            "mode": "full", "source_name": "dock.jpg", "prompt": "quiet lake",
            "native_generation_resolution": [896, 1952],
            "final_file_resolution": [1320, 2860],
            "settings": {"action": "extend", "output": "iphone",
                         "resolution": "standard", "attempts": 2,
                         "image_base64": "SECRET"}})
        self.assertEqual(code, 200)
        code, _, data = call("/history")
        self.assertEqual((code, data["ok"], data["limit"]),
                         (200, True, w.HISTORY_LIMIT))
        entry, = data["history"]
        self.assertEqual(set(entry), {"id", "file", "prompt", "prompt_sent",
                                      "prompt_auto_described", "auto_describe_note",
                                      "prompt_route", "route", "output",
                                      "model", "model_label", "model_files",
                                      "model_key", "edit_model_key", "edit_model_label",
                                      "logo_model_key", "create_model_key",
                                      "create_model_label", "create_plan", "edit_plan",
                                      "intermediate_label", "qwen_variant", "passes",
                                      "outpaint_passes", "app_version",
                                      "version", "seed", "mode",
                                      "timestamp", "source_name", "settings",
                                      "native_generation_resolution",
                                      "final_file_resolution",
                                      "transparent_file", "intermediate_file",
                                      "output_dir", "exists", "result_id",
                                      "generation_id", "parent_result_id",
                                      "upscale_method", "wallpaper_state", "wallpaper_state_available"})
        self.assertEqual((entry["file"], entry["route"], entry["output"],
                          entry["seed"], entry["source_name"],
                          entry["exists"], entry["prompt"]),
                         ("a.png", "extend", "iphone", 7, "dock.jpg", True,
                          "quiet lake"))
        # Rerun / tweak gets the settings back, never image data.
        self.assertEqual(entry["settings"]["attempts"], 2)
        self.assertEqual(entry["settings"]["model"], "qwen_outpaint")
        self.assertNotIn("image_base64", entry["settings"])
        # Removing the record never deletes the output PNG.
        self.assertEqual(call("/history/" + entry["id"], "DELETE")[2],
                         {"ok": True, "removed": 1})
        self.assertTrue((w.OUTPUT_DIR / "a.png").is_file())

        code, kind, thumb = call("/thumb/a.png")
        self.assertEqual((code, kind), (200, "image/jpeg"))
        self.assertTrue(thumb.startswith(b"\xff\xd8"))
        code, kind, full = call("/output/a.png")
        self.assertEqual((code, kind), (200, "image/png"))
        self.assertTrue(full.startswith(b"\x89PNG"))
        self.assertEqual(call("/output/missing.png")[0], 404)
        self.assertEqual(call("/thumb/missing.png")[0], 404)

        code, _, data = call("/presets", "POST",
                             {"name": "Dock", "prompt": "quiet lake",
                              "settings": {"action": "extend",
                                           "output": "iphone",
                                           "mask_base64": "SECRET"}})
        self.assertEqual(code, 200)
        preset, = call("/presets")[2]["presets"]
        self.assertEqual(set(preset), {"id", "name", "prompt", "settings",
                                       "timestamp"})
        self.assertNotIn("mask_base64", preset["settings"])

        code, _, models = call("/models")
        self.assertEqual((code, models["ok"], models["available"],
                          models["profile"]),
                         (200, True, False, w.ACTIVE_PROFILE))
        self.assertEqual([p["key"] for p in models["packs"]],
                         list(w.MODEL_PACKS))
        for pack in models["packs"]:
            self.assertEqual(set(pack),
                             {"key", "label", "description", "licence",
                              "profiles", "profile_ok", "requires_node",
                              "pip_packages", "node_installed", "files",
                              "installed", "any_present", "approx_bytes",
                              "present_bytes", "download_bytes"}, pack["key"])
            self.assertEqual(set(pack["licence"]),
                             {"name", "text", "url", "requires_acceptance"},
                             pack["key"])
            # No ComfyUI folder to inspect: unknown files, and a required
            # node is unknown too rather than claimed missing.
            self.assertTrue(all(f["state"] == "unknown"
                                for f in pack["files"]))
            self.assertEqual(pack["node_installed"],
                             None if pack["requires_node"] else True)
            for spec in pack["files"]:
                self.assertLessEqual({"name", "folder", "url", "approx_bytes",
                                      "minimum_bytes", "shared", "state",
                                      "installed", "size_bytes"}, set(spec))
        packs = {p["key"]: p for p in models["packs"]}
        self.assertEqual(packs["ai_background_removal"]["pip_packages"],
                         ["onnxruntime"])
        self.assertTrue(packs["qwen_outpaint"]["licence"]
                        ["requires_acceptance"])
        # Removal without the typed confirmation changes nothing.
        self.assertEqual(call("/models/remove", "POST",
                              {"pack": "qwen_outpaint"})[0], 400)
        self.assertEqual(call("/set-wallpaper", "POST",
                              {"file": "../../etc/passwd"})[0], 400)

        # The download snapshot the model panel polls: a percent only once
        # every exact server size is known.
        event = threading.Event()
        w.MODEL_DOWNLOADS["dl1"] = {
            "id": "dl1", "pack": "ai_upscale", "label": "AI Upscale",
            "status": "running", "message": "Downloading...",
            "started_at": time.time(),
            "files": [{"name": "one.pth", "shared": False,
                       "state": "downloading", "bytes_done": 300,
                       "bytes_total": 600, "error": None},
                      {"name": "two.pth", "shared": False, "state": "queued",
                       "bytes_done": 0, "bytes_total": None, "error": None}]}
        w.MODEL_CANCEL_EVENTS["dl1"] = event
        self.addCleanup(lambda: (w.MODEL_DOWNLOADS.pop("dl1", None),
                                 w.MODEL_CANCEL_EVENTS.pop("dl1", None)))
        job = call("/models/download/dl1")[2]["job"]
        self.assertEqual((job["bytes_done"], job["bytes_total"],
                          job["percent"]), (300, None, None))
        w.MODEL_DOWNLOADS["dl1"]["files"][1]["bytes_total"] = 400
        job = call("/models/download/dl1")[2]["job"]
        self.assertEqual((job["id"], job["pack"], job["status"],
                          job["bytes_done"], job["bytes_total"],
                          job["percent"]),
                         ("dl1", "ai_upscale", "running", 300, 1000, 30.0))
        self.assertGreaterEqual(job["elapsed_seconds"], 0)
        self.assertEqual(call("/models/download/unknown")[0], 404)
        code, _, data = call("/models/download/dl1/cancel", "POST", {})
        self.assertEqual(code, 200)
        self.assertIn("partial files are kept", data["message"])
        self.assertTrue(event.is_set())

def _sparse(path, size):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "wb") as stream:
        stream.truncate(size)
    return path


def _install_pack_files(comfy, pack_key, only=None):
    for spec in w.MODEL_PACKS[pack_key]["files"]:
        if only and spec["name"] not in only:
            continue
        _sparse(Path(comfy) / "models" / spec["folder"] / spec["name"],
                spec["minimum_bytes"])


class MaskEditTests(unittest.TestCase):
    def test_graph_exact_both_profiles(self):
        model = {"file": "flux1-fill-dev-Q6_K.gguf", "key": "q6_k"}
        wf = w.build_mask_workflow("in.png", "mask.png", "empty dock boards",
                                   7, profile="16gb", model=model)
        self.assertEqual(wf["1"], {"class_type": "UnetLoaderGGUF", "inputs": {
            "unet_name": "flux1-fill-dev-Q6_K.gguf"}})
        # The app's established clip order: clip-l, then t5.
        self.assertEqual(wf["2"]["inputs"]["clip_name1"], "clip_l.safetensors")
        self.assertEqual(wf["2"]["inputs"]["clip_name2"],
                         "t5xxl_fp8_e4m3fn_scaled.safetensors")
        self.assertEqual(wf["2"]["inputs"]["type"], "flux")
        self.assertEqual(wf["4"]["class_type"], "LoadImage")
        self.assertEqual(wf["5"], {"class_type": "LoadImageMask", "inputs": {
            "image": "mask.png", "channel": "red"}})
        self.assertEqual(wf["6"]["inputs"]["text"], "empty dock boards")
        self.assertEqual(wf["7"]["inputs"]["guidance"], 30.0)
        self.assertEqual(wf["8"]["class_type"], "ConditioningZeroOut")
        self.assertEqual(wf["9"], {"class_type": "DifferentialDiffusion",
                                   "inputs": {"model": ["1", 0],
                                              "strength": 1.0}})
        self.assertEqual(wf["10"]["class_type"], "InpaintModelConditioning")
        self.assertEqual(wf["10"]["inputs"],
                         {"positive": ["7", 0], "negative": ["8", 0],
                          "vae": ["3", 0], "pixels": ["4", 0],
                          "mask": ["5", 0], "noise_mask": True})
        sampler = wf["11"]["inputs"]
        self.assertEqual((sampler["steps"], sampler["cfg"],
                          sampler["sampler_name"], sampler["scheduler"],
                          sampler["denoise"], sampler["model"],
                          sampler["latent_image"]),
                         (28, 1.0, "euler", "normal", 1.0, ["9", 0],
                          ["10", 2]))
        self.assertEqual(wf["12"]["class_type"], "VAEDecode")
        self.assertEqual(wf["13"]["class_type"], "SaveImage")
        json.dumps(wf)
        small = w.build_mask_workflow("in.png", "m.png", "x", 1,
                                      profile="8gb")
        self.assertEqual(small["12"]["class_type"], "VAEDecodeTiled")
        self.assertEqual(small["1"]["inputs"]["unet_name"],
                         "flux1-fill-dev-Q3_K_S.gguf")

    def test_generation_size_caps_grid_and_no_blowup(self):
        for profile, cap in (("16gb", 1_500_000), ("8gb", 1_000_000)):
            for size in ((4000, 3000), (1320, 2860), (7680, 2160),
                         (10000, 500), (641, 479)):
                gen = w.mask_generation_size(size, profile)
                self.assertEqual((gen[0] % 16, gen[1] % 16), (0, 0), gen)
                self.assertLessEqual(gen[0] * gen[1], cap, (size, gen))
        self.assertEqual(w.mask_generation_size((800, 608), "16gb"),
                         (800, 608))  # small images are not blown up
        self.assertLess(
            w.mask_generation_size((4000, 3000), "16gb", "safe")[0],
            w.mask_generation_size((4000, 3000), "16gb")[0])

    def test_mask_grow_feather_and_exact_composite(self):
        from PIL import ImageDraw
        mask = Image.new("L", (400, 300), 0)
        ImageDraw.Draw(mask).rectangle((150, 100, 249, 199), fill=255)
        grown = w.prepare_mask(mask, (400, 300), (400, 300), feather=0)
        self.assertEqual(grown.getbbox(), (142, 92, 258, 208))  # 8px a side
        feathered = w.prepare_mask(mask, (400, 300), (208, 160), feather=4)
        self.assertEqual(feathered.size, (208, 160))
        self.assertEqual(feathered.getpixel((0, 0)), 0)
        self.assertTrue(any(0 < v < 255 for v in w._pixels(feathered)))
        original = Image.new("RGB", (400, 300))
        original.putdata([(x % 256, y % 256, (x + y) % 256)
                          for y in range(300) for x in range(400)])
        result = w.composite_masked_edit(
            original, Image.new("RGB", (208, 160), (255, 0, 0)), feathered)
        self.assertEqual(result.size, (400, 300))
        for point in ((0, 0), (399, 0), (0, 299), (399, 299), (20, 150)):
            self.assertEqual(result.getpixel(point),
                             original.getpixel(point), point)
        self.assertEqual(result.getpixel((200, 150)), (255, 0, 0))
        with self.assertRaisesRegex(ValueError, "empty"):
            w.prepare_mask(Image.new("L", (40, 40), 0), (40, 40), (32, 32))

    def test_missing_fill_names_toggle_qwen_choice_finds_flux(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        comfy = Path(tmp.name); (comfy / "models").mkdir()
        cfg = {"comfy_dir": str(comfy), "logo_general": True,
               "wallpaper": False}
        with self.assertRaises(ValueError) as caught:  # Klein-only install
            w.resolve_mask_model("qwen_outpaint", "16gb", cfg)
        self.assertIn('"FLUX.1 Fill Q6_K"', str(caught.exception))
        self.assertIn("Klein", str(caught.exception))
        with self.assertRaisesRegex(ValueError, "Q3_K_S"):
            w.resolve_mask_model(None, "8gb", cfg)
        _install_pack_files(comfy, "flux_fill_q6_k",
                            only={"flux1-fill-dev-Q6_K.gguf"})
        with self.assertRaisesRegex(ValueError, "incomplete"):
            w.resolve_mask_model(None, "16gb", cfg)
        _install_pack_files(comfy, "flux_fill_q6_k")
        # The Extend chooser sitting on Qwen is not an error here.
        self.assertEqual(w.resolve_mask_model("qwen_outpaint", "16gb",
                                              cfg)["key"], "q6_k")

    def test_mask_routing(self):
        route = w.decide_route(True, "mask_edit", "3840", "dock",
                               (800, 600), has_mask=True)
        self.assertEqual(route["route"], "mask_edit")
        self.assertIn("IN the painted area", route["note"])
        self.assertIn("ignored", route["note"])
        with self.assertRaisesRegex(ValueError, "Paint the area"):
            w.decide_route(True, "mask_edit", "auto", "x", (800, 600))
        with self.assertRaisesRegex(ValueError, "one image"):
            w.decide_route(True, "mask_edit", "auto", "x", None,
                           has_mask=True, is_batch=True)
        with self.assertRaisesRegex(ValueError, "Add an image"):
            w.decide_route(False, "mask_edit")


class UpscaleTests(unittest.TestCase):
    def test_graph_core_nodes_and_area_scale(self):
        wf = w.build_upscale_workflow("in.png", "RealESRGAN_x4plus.pth",
                                      (1600, 1200), (3200, 2400))
        self.assertEqual(wf["2"], {"class_type": "UpscaleModelLoader",
                                   "inputs": {"model_name":
                                              "RealESRGAN_x4plus.pth"}})
        self.assertEqual(wf["3"]["class_type"], "ImageUpscaleWithModel")
        self.assertEqual(wf["3"]["inputs"],
                         {"upscale_model": ["2", 0], "image": ["1", 0]})
        self.assertEqual(wf["4"]["class_type"], "ImageScale")
        self.assertEqual(wf["4"]["inputs"]["upscale_method"], "area")
        self.assertEqual((wf["4"]["inputs"]["width"],
                          wf["4"]["inputs"]["height"],
                          wf["4"]["inputs"]["crop"]),
                         (1600, 1200, "disabled"))
        self.assertEqual(wf["5"]["inputs"]["images"], ["4", 0])
        full = w.build_upscale_workflow("in.png", "m.pth", (3200, 2400),
                                        (3200, 2400))
        self.assertNotIn("ImageScale",
                         [n["class_type"] for n in full.values()])
        json.dumps(wf); json.dumps(full)

    def test_plan_math_and_refusals(self):
        self.assertEqual(w.upscale_plan((800, 600), "2")["final"],
                         (1600, 1200))
        self.assertEqual(w.upscale_plan((800, 600), "4x")["native"],
                         (3200, 2400))
        plan = w.upscale_plan((3754, 1056), "custom", 7680)
        self.assertEqual(plan["final"], (7680, 2160))
        self.assertEqual(plan["native"], (15016, 4224))
        with self.assertRaisesRegex(ValueError, "more than 4x"):
            w.upscale_plan((800, 600), "custom", 3201)
        with self.assertRaisesRegex(ValueError, "not an upscale"):
            w.upscale_plan((800, 600), "custom", 800)
        with self.assertRaisesRegex(ValueError, "custom target width"):
            w.upscale_plan((800, 600), "custom", None)
        with self.assertRaisesRegex(ValueError, "64 MP"):
            w.upscale_plan((5000, 4000), "2")
        with self.assertRaisesRegex(ValueError, "160 MP"):
            w.upscale_plan((4500, 3000), "2")
        with self.assertRaisesRegex(ValueError, "more than 4x"):
            w.decide_route(True, "upscale", "auto", "", (800, 600),
                           options={"upscale_scale": "custom",
                                    "upscale_width": 9999})

    def test_ultrawide_defaults_to_exact_7680_not_custom(self):
        # panhead2016, 2026-12-14: "Why do I have to do a custom? The whole
        # plan was 7680x2160."  PanGen's own Extend frame and the nearby
        # 32:9 grids default to the exact monitor file.
        for size in ((3754, 1056), (3760, 1056), (2496, 704),
                     (3840, 1080), (5120, 1440)):
            self.assertEqual(w.default_upscale_scale(size),
                             "ultrawide7680", size)
        # iPhone / iPad / portrait / 21:9 / too small for 4x / already
        # there all stay 2x, and no batch is ever forced to 7680.
        for size in ((1320, 2860), (1320, 1760), (800, 1200),
                     (3440, 1440), (3840, 2160), (1280, 360),
                     (7680, 2160), None):
            self.assertEqual(w.default_upscale_scale(size), "2", size)
        self.assertEqual(w.default_upscale_scale((3754, 1056),
                                                 is_batch=True), "2")
        plan = w.upscale_plan((3754, 1056),
                              w.default_upscale_scale((3754, 1056)))
        self.assertEqual(plan["native"], (15016, 4224))  # the full 4x pass
        self.assertEqual(plan["final"], (7680, 2160))    # exact, not rounded
        self.assertNotIn(plan["final"], ((7508, 2112), (7680, 2161)))
        wf = w.build_upscale_workflow("in.png", "4x_foolhardy_Remacri.pth",
                                      plan["final"], plan["native"])
        self.assertEqual((wf["4"]["inputs"]["width"],
                          wf["4"]["inputs"]["height"]), (7680, 2160))
        # Explicit picks still mean what they say, full 4x included.
        self.assertEqual(w.upscale_plan((3754, 1056), "2")["final"],
                         (7508, 2112))
        full = w.upscale_plan((3754, 1056), "4")
        self.assertEqual((full["native"], full["final"]),
                         ((15016, 4224), (15016, 4224)))
        self.assertEqual(w.upscale_plan((3754, 1056), "custom", 6000)["final"][0],
                         6000)
        with self.assertRaisesRegex(ValueError, "smaller 32:9"):
            w.upscale_plan((1320, 2860), "ultrawide7680")
        note = w.decide_route(
            True, "upscale", "auto", "", (3754, 1056),
            options={"upscale_scale": "ultrawide7680",
                     "upscale_model": "remacri"})["note"]
        self.assertIn("Target 7680x2160 ultrawide (exact)", note)
        self.assertIn("Native 15016x4224 (4x model), final file 7680x2160",
                      note)
        batch = w.decide_route(
            True, "upscale", "auto", "", None, is_batch=True,
            options={"upscale_scale": "ultrawide7680"})["note"]
        self.assertIn("fails alone", batch)

    def test_catalog_licences_and_missing_pack(self):
        pack = w.MODEL_PACKS["ai_upscale"]
        self.assertEqual(pack["label"], "AI Upscale")
        self.assertTrue(pack["licence"]["requires_acceptance"])
        self.assertIn("non-commercial", pack["licence"]["text"])
        self.assertEqual([f["folder"] for f in pack["files"]],
                         ["upscale_models"] * 2)
        urls = {f["name"]: f for f in pack["files"]}
        self.assertEqual(
            urls["RealESRGAN_x4plus.pth"]["url"],
            "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.1.0/RealESRGAN_x4plus.pth")
        self.assertEqual(urls["RealESRGAN_x4plus.pth"]["approx_bytes"],
                         67_040_989)
        self.assertEqual(
            urls["4x_foolhardy_Remacri.pth"]["url"],
            "https://huggingface.co/FacehugmanIII/4x_foolhardy_Remacri/resolve/main/4x_foolhardy_Remacri.pth?download=true")
        self.assertEqual(urls["4x_foolhardy_Remacri.pth"]["approx_bytes"],
                         67_025_055)
        self.assertEqual(w.upscale_model_def(None)["key"], "realesrgan")
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        with self.assertRaisesRegex(ValueError, '"AI Upscale"'):
            w.require_upscale_model("remacri", {"comfy_dir": tmp.name})


class _FakeOnnxSession:
    def __init__(self, output):
        self.output = output; self.seen = None

    def get_inputs(self):
        return [type("I", (), {"name": "input"})()]

    def run(self, _outputs, feeds):
        self.seen = feeds
        return [self.output]


class BackgroundTests(unittest.TestCase):
    def setUp(self):
        try:
            import numpy
        except ImportError:
            self.skipTest("numpy not in this Python")
        self.np = numpy

    def test_preprocess_author_recipe(self):
        array = w.birefnet_preprocess(
            Image.new("RGB", (200, 100), (255, 0, 128)))
        self.assertEqual(array.shape, (1, 3, 1024, 1024))  # squished
        self.assertEqual(array.dtype, self.np.float32)
        self.assertAlmostEqual(float(array[0, 0, 0, 0]),
                               (1.0 - 0.485) / 0.229, places=4)
        self.assertAlmostEqual(float(array[0, 1, 0, 0]),
                               (0.0 - 0.456) / 0.224, places=4)
        self.assertAlmostEqual(float(array[0, 2, 0, 0]),
                               (128 / 255 - 0.406) / 0.225, places=4)

    def test_matte_logits_or_matte_and_fake_session(self):
        np = self.np
        logits = np.array([[[[10.0, -10.0], [0.0, 10.0]]]], dtype=np.float32)
        matte = w.birefnet_matte(logits, (2, 2))
        self.assertEqual((matte.getpixel((0, 0)), matte.getpixel((1, 0)),
                          matte.getpixel((0, 1))), (255, 0, 128))
        already = w.birefnet_matte(
            np.full((1, 1, 4, 4), 0.5, dtype=np.float32), (4, 4))
        self.assertEqual(already.getpixel((0, 0)), 128)  # no second sigmoid
        output = np.zeros((1, 1, 8, 8), dtype=np.float32)
        output[:, :, :, :4] = 1.0
        session = _FakeOnnxSession(output)
        image = Image.new("RGBA", (80, 40), (10, 20, 30, 128))
        result = w.remove_background_ai(image, session=session)
        self.assertEqual(session.seen["input"].shape, (1, 3, 1024, 1024))
        self.assertEqual(result.size, (80, 40))
        self.assertEqual(result.getpixel((5, 20)), (10, 20, 30, 128))
        self.assertEqual(result.getpixel((75, 20)), (10, 20, 30, 0))

    def test_catalog_pip_and_missing_model(self):
        pack = w.MODEL_PACKS["ai_background_removal"]
        self.assertEqual(pack["label"], "AI Background Removal")
        self.assertEqual(pack["pip_packages"], ["onnxruntime"])
        self.assertFalse(pack["licence"]["requires_acceptance"])
        spec = pack["files"][0]
        self.assertEqual(spec["folder"], "background_removal")
        self.assertEqual(
            spec["url"],
            "https://github.com/danielgatis/rembg/releases/download/v0.0.0/BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx")
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        with self.assertRaisesRegex(ValueError, '"AI Background Removal"'):
            w.require_background_model({"comfy_dir": tmp.name})
        with self.assertRaisesRegex(ValueError, "install.json"):
            w.require_background_model({})

    def test_pip_packages_guarded(self):
        from types import SimpleNamespace
        calls = []
        def missing_then_ok(cmd, **kw):
            calls.append(cmd)
            return SimpleNamespace(returncode=1 if "-c" in cmd else 0,
                                   stdout="", stderr="")
        self.assertEqual(
            w._ensure_pip_packages(["onnxruntime"], python="/py/python",
                                   runner=missing_then_ok),
            ["onnxruntime"])
        self.assertEqual(calls[1], ["/py/python", "-s", "-m", "pip",
                                    "install", "onnxruntime"])
        calls.clear()
        present = lambda cmd, **kw: (calls.append(cmd),
                                     SimpleNamespace(returncode=0, stdout="",
                                                     stderr=""))[1]
        self.assertEqual(w._ensure_pip_packages(
            ["onnxruntime"], python="/py/python", runner=present), [])
        self.assertEqual(len(calls), 1)  # probe only, no pip
        def broken(cmd, **kw):
            return SimpleNamespace(returncode=1, stdout="", stderr="no index")
        with self.assertRaisesRegex(RuntimeError, "no index"):
            w._ensure_pip_packages(["onnxruntime"], python="/py/python",
                                   runner=broken)
        with self.assertRaisesRegex(RuntimeError, "suspicious"):
            w._ensure_pip_packages(["--index-url=http://x"],
                                   python="/py/python", runner=present)


class ToolWorkerTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE", "PRESETS",
                "upload_image", "run_comfy", "resolve_mask_model",
                "require_upscale_model", "require_background_model",
                "_birefnet_session")
        self.old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in self.old.items()])
        w.OUTPUT_DIR = Path(self.tmp.name)
        w.APP_DATA_DIR = Path(self.tmp.name) / "app-data"
        w.ACTIVE_PROFILE = "16gb"; w.PRESETS = w.PRESETS_16GB
        self.uploads = []
        w.upload_image = lambda image, name: (
            self.uploads.append((name, image.size, image.mode)), name)[1]
        w.JOBS["job"] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS["job"] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop("job", None),
                                 w.CANCEL_EVENTS.pop("job", None)))

    @staticmethod
    def _b64(image):
        buffer = io.BytesIO(); image.save(buffer, "PNG")
        return base64.b64encode(buffer.getvalue()).decode()

    def test_mask_worker_exact_outside_history_and_steps(self):
        from PIL import ImageDraw
        w.resolve_mask_model = lambda requested=None, profile=None, cfg=None: {
            "key": "q6_k", "file": "flux1-fill-dev-Q6_K.gguf",
            "label": "FLUX.1 Fill Q6_K", "engine": "flux"}
        def fake(workflow, progress, on_step=None, cancel_event=None,
                 on_feed=None):
            self.assertTrue(workflow["10"]["inputs"]["noise_mask"])
            on_feed("live", None); on_step(14, 28)
            self.assertEqual(w.JOBS["job"]["progress"]["percent"], 50.0)
            return Image.new("RGB", (800, 608), (255, 0, 0))
        w.run_comfy = fake
        mask = Image.new("L", (800, 600), 0)
        ImageDraw.Draw(mask).ellipse((300, 200, 500, 400), fill=255)
        w._mask_worker("job", {
            "prompt": "empty dock boards", "seed": 5, "mask_feather": 4,
            "source_name": "dock.jpg",
            "image_base64": self._b64(Image.new("RGB", (800, 600),
                                                (0, 0, 255))),
            "mask_base64": self._b64(mask.convert("RGB"))})
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        self.assertEqual([u[1] for u in self.uploads],
                         [(800, 608), (800, 608)])  # identical, 16px grid
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["final_file_resolution"], [800, 600])
        self.assertEqual(info["native_generation_resolution"], [800, 608])
        result = Image.open(w.OUTPUT_DIR / info["file"])
        self.assertEqual(result.getpixel((0, 0)), (0, 0, 255))
        self.assertEqual(result.getpixel((400, 300)), (255, 0, 0))
        self.assertTrue(w._sidecar_file(info["result_id"]).is_file())
        entries = w.load_history(w.APP_DATA_DIR, w.OUTPUT_DIR)
        self.assertEqual((entries[0]["route"], entries[0]["seed"]),
                         ("mask_edit", 5))

    def test_upscale_worker_alpha_indeterminate_and_no_seed(self):
        w.require_upscale_model = lambda key=None, cfg=None: \
            w.upscale_model_def(key)
        def fake(workflow, progress, cancel_event=None, **kw):
            q = w.JOBS["job"]["progress"]
            self.assertTrue(q["indeterminate"])
            self.assertIsNone(q["percent"])  # never an invented percent
            self.assertIsNone(q["eta_seconds"])
            self.assertEqual(workflow["4"]["inputs"]["upscale_method"],
                             "area")
            return Image.new("RGB", (400, 300), (9, 9, 9))
        w.run_comfy = fake
        image = Image.new("RGBA", (200, 150), (10, 20, 30, 255))
        image.putpixel((0, 0), (10, 20, 30, 0))
        for x in range(50):
            for y in range(150):
                image.putpixel((x, y), (10, 20, 30, 0))
        w._upscale_worker("job", {"upscale_scale": "2", "prompt": "ignored",
                                  "source_name": "logo.png",
                                  "image_base64": self._b64(image)})
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["native_generation_resolution"], [800, 600])
        self.assertEqual(info["final_file_resolution"], [400, 300])
        self.assertIsNone(info["seed"]); self.assertNotIn("seed", info["file"])
        self.assertTrue(info["alpha_preserved"])
        result = Image.open(w.OUTPUT_DIR / info["file"])
        self.assertEqual(result.mode, "RGBA")
        self.assertEqual(result.getpixel((10, 150))[3], 0)
        self.assertEqual(result.getpixel((300, 150))[3], 255)
        entries = w.load_history(w.APP_DATA_DIR, w.OUTPUT_DIR)
        self.assertEqual((entries[0]["route"], entries[0]["prompt"]),
                         ("upscale", ""))

    def test_background_workers_solid_and_fake_onnx(self):
        image = Image.new("RGB", (80, 40), (255, 255, 255))
        for x in range(30, 50):
            for y in range(10, 30):
                image.putpixel((x, y), (255, 0, 0))
        w._background_worker("job", {"background_method": "solid",
                                     "image_base64": self._b64(image)})
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        info = w.JOBS["job"]["results"][0]
        result = Image.open(w.OUTPUT_DIR / info["file"])
        self.assertEqual(result.getpixel((0, 0))[3], 0)
        self.assertEqual(result.getpixel((40, 20)), (255, 0, 0, 255))
        try:
            import numpy as np
        except ImportError:
            self.skipTest("numpy not in this Python")
        w.require_background_model = lambda cfg=None: Path("model.onnx")
        output = np.zeros((1, 1, 8, 8), dtype=np.float32)
        output[:, :, 2:6, 2:6] = 1.0
        w._birefnet_session = lambda path: _FakeOnnxSession(output)
        w.JOBS["job"] = {"status": "running", "message": "", "results": []}
        w._background_worker("job", {"background_method": "ai",
                                     "image_base64": self._b64(image)})
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        info = w.JOBS["job"]["results"][0]
        self.assertEqual(info["native_generation_resolution"], [1024, 1024])
        self.assertEqual(info["final_file_resolution"], [80, 40])
        result = Image.open(w.OUTPUT_DIR / info["file"])
        self.assertEqual(result.getpixel((40, 20))[3], 255)
        self.assertEqual(result.getpixel((0, 0))[3], 0)
        self.assertEqual(len(w.load_history(w.APP_DATA_DIR, w.OUTPUT_DIR)), 2)


class ToolUiTests(unittest.TestCase):
    def test_tool_routes_indeterminate_progress_and_settings_whitelist(self):
        # Replaces the old tools-page assertions.  Brush, ellipse, eraser,
        # undo and the checkerboard are native painting; the backend owes
        # them the three tool routes, their refusals, honest indeterminate
        # progress and a settings whitelist with no image data in it.
        call = _native_backend(self)
        self.assertEqual(w.TOOL_ACTIONS,
                         ("mask_edit", "upscale", "background", "logo"))
        base = {"has_image": True, "output": "auto", "prompt": "",
                "input_size": [800, 600], "has_mask": False, "batch": False,
                "mask_feather": 4, "upscale_scale": "2",
                "upscale_width": None, "upscale_model": "realesrgan",
                "background_method": "ai"}

        def route(**extra):
            code, _, data = call("/route", "POST", dict(base, **extra))
            self.assertEqual(code, 200, extra)
            return data

        data = route(action="mask_edit", has_mask=True,
                     prompt="empty dock boards")
        self.assertEqual((data["ok"], data["route"], data["output"],
                          data["preset"], data["image_ignored"]),
                         (True, "mask_edit", "original", None, False))
        self.assertIn("painted area", data["note"])
        self.assertIn("original size exact 800x600", data["note"])
        self.assertIn("what should be IN the painted area", data["note"])
        data = route(action="mask_edit")
        self.assertFalse(data["ok"])
        self.assertIn("Paint the area to change first", data["error"])
        data = route(action="mask_edit", has_mask=True, batch=True,
                     input_size=None)
        self.assertFalse(data["ok"])
        self.assertIn("one image at a time", data["error"])

        data = route(action="upscale")
        self.assertEqual((data["route"], data["output"]),
                         ("upscale", "upscale"))
        self.assertIn("RealESRGAN x4plus", data["note"])
        self.assertIn("finished pixels only", data["note"])
        self.assertEqual(data["upscale_plan"]["final_size"], [1600, 1200])
        self.assertIn("Native 3200x2400 (4x model), final file 1600x1200",
                      data["note"])
        data = route(action="upscale", input_size=[3754, 1056],
                     upscale_scale="custom", upscale_width=7680,
                     upscale_model="remacri")
        self.assertIn("Remacri (non-commercial)", data["note"])
        self.assertIn("final file 7680x2160", data["note"])
        data = route(action="upscale", upscale_scale="custom",
                     upscale_width=3201)
        self.assertFalse(data["ok"])
        self.assertIn("more than 4x", data["error"])
        self.assertIn("not stretch past it", data["error"])

        data = route(action="background")
        self.assertEqual((data["route"], data["output"]),
                         ("background", "background"))
        self.assertIn("BiRefNet", data["note"])
        self.assertIn("original size 800x600", data["note"])
        # A fixed frame is named as ignored, never silently applied.
        self.assertIn("is ignored", route(action="background",
                                          output="iphone")["note"])

        # No sampler steps to count: phase and elapsed are real, and the
        # snapshot the native bar polls carries no invented percent.
        w.JOBS["tooljob"] = {"status": "running", "message": "",
                             "results": []}
        self.addCleanup(w.JOBS.pop, "tooljob", None)
        tracker, _ = w._tool_tracker("tooljob", "upscaling", "Upscaling...")
        q = call("/job/tooljob")[2]["progress"]
        self.assertEqual((q["indeterminate"], q["percent"], q["eta_seconds"],
                          q["step"], q["steps"], q["step_progress"],
                          q["phase"], q["pass_current"], q["passes_total"]),
                         (True, None, None, None, None, False, "upscaling",
                          1, 1))
        self.assertGreaterEqual(q["elapsed_seconds"], 0)
        tracker.finish("Done")
        q = call("/job/tooljob")[2]["progress"]
        self.assertEqual((q["indeterminate"], q["percent"], q["phase"]),
                         (False, 100.0, "done"))

        clean = w._clean_settings({
            "action": "upscale", "upscale_scale": "custom",
            "upscale_width": 7680, "upscale_model": "remacri",
            "background_method": "solid", "mask_feather": 6,
            "alsomake": ["iphone", "square", "../secret"],
            "path": "SECRET",
            "mask_base64": "SECRET", "image_base64": "SECRET"})
        self.assertEqual(clean["upscale_width"], 7680)
        self.assertEqual(clean["mask_feather"], 6)
        self.assertNotIn("mask_base64", clean)
        self.assertNotIn("image_base64", clean)
        self.assertNotIn("path", clean)
        self.assertEqual(clean["alsomake"], ["iphone"])
        self.assertLessEqual(set(clean), set(w.SETTINGS_KEYS))
        route = w.decide_route(True, "background", "auto", "", (80, 40),
                               options={"background_method": "solid"})
        self.assertIn("first choice for logos", route["note"])
        with self.assertRaisesRegex(ValueError, "Add an image"):
            w.decide_route(False, "upscale")


class WebPDisplayTests(unittest.TestCase):
    """The native window has no WebP codec; Pillow here shows the picture.

    Display only: these tests pin exact oriented dimensions and alpha
    (mask / before-after alignment), first-frame animation, thumbnail
    bounds that still report the original size, and plain refusals.
    """

    @staticmethod
    def _webp(image, **kwargs):
        buffer = io.BytesIO()
        image.save(buffer, "WEBP", lossless=True, **kwargs)
        return buffer.getvalue()

    @staticmethod
    def _body(raw, **kwargs):
        return dict(image_base64=base64.b64encode(raw).decode(), **kwargs)

    @staticmethod
    def _png(reply):
        return Image.open(io.BytesIO(base64.b64decode(reply["png_base64"])))

    def test_exact_size_alpha_and_pixels(self):
        image = Image.new("RGBA", (37, 21), (10, 200, 90, 128))
        image.putpixel((0, 0), (255, 0, 0, 0))
        image.putpixel((36, 20), (1, 2, 3, 255))
        reply = w.decode_webp_for_display(self._body(self._webp(image)))
        self.assertEqual((reply["width"], reply["height"],
                          reply["display_width"], reply["display_height"],
                          reply["frames"], reply["animated"]),
                         (37, 21, 37, 21, 1, False))
        shown = self._png(reply)
        self.assertEqual((shown.format, shown.mode, shown.size),
                         ("PNG", "RGBA", (37, 21)))
        self.assertEqual(shown.getpixel((5, 5)), (10, 200, 90, 128))
        self.assertEqual(shown.getpixel((0, 0))[3], 0)
        self.assertEqual(shown.getpixel((36, 20)), (1, 2, 3, 255))

    def test_orientation_matches_the_generation_path(self):
        image = Image.new("RGB", (4, 2), (255, 0, 0))
        image.putpixel((0, 0), (0, 255, 0))
        exif = Image.Exif(); exif[274] = 6  # rotate 90 CW to display
        raw = self._webp(image, exif=exif)
        reply = w.decode_webp_for_display(self._body(raw))
        job_image = w._payload_image(self._body(raw), "test")
        self.assertEqual((reply["width"], reply["height"]), (2, 4))
        self.assertEqual((reply["width"], reply["height"]), job_image.size)
        self.assertEqual(self._png(reply).getpixel((1, 0)), (0, 255, 0))

    def test_animated_shows_first_frame_and_thumbnail_reports_original(self):
        first = Image.new("RGBA", (200, 100), (255, 0, 0, 128))
        second = Image.new("RGBA", (200, 100), (0, 0, 255, 255))
        raw = self._webp(first, save_all=True, append_images=[second],
                         duration=100)
        reply = w.decode_webp_for_display(self._body(raw))
        self.assertEqual((reply["frames"], reply["animated"]), (2, True))
        self.assertEqual(self._png(reply).getpixel((0, 0)), (255, 0, 0, 128))
        thumb = w.decode_webp_for_display(
            self._body(raw, max_width=128, max_height=96))
        self.assertEqual((thumb["width"], thumb["height"]), (200, 100))
        self.assertLessEqual(thumb["display_width"], 128)
        self.assertLessEqual(thumb["display_height"], 96)
        self.assertEqual(self._png(thumb).size,
                         (thumb["display_width"], thumb["display_height"]))

    def test_corrupt_wrong_format_and_oversized_are_plain_refusals(self):
        good = self._webp(Image.new("RGB", (20, 20), (1, 2, 3)))
        with self.assertRaisesRegex(ValueError, "corrupt or incomplete"):
            w.decode_webp_for_display(self._body(good[:30]))
        png = io.BytesIO(); Image.new("RGB", (4, 4)).save(png, "PNG")
        with self.assertRaisesRegex(ValueError, "not a WebP"):
            w.decode_webp_for_display(self._body(png.getvalue()))
        with self.assertRaisesRegex(ValueError, "invalid data"):
            w.decode_webp_for_display({"image_base64": "!!!"})
        with self.assertRaisesRegex(ValueError, "go together"):
            w.decode_webp_for_display(self._body(good, max_width=10))
        old = w.WEBP_DISPLAY_MAX_PIXELS
        self.addCleanup(setattr, w, "WEBP_DISPLAY_MAX_PIXELS", old)
        w.WEBP_DISPLAY_MAX_PIXELS = 100
        with self.assertRaisesRegex(ValueError, "too large to preview"):
            w.decode_webp_for_display(self._body(good))

    def test_http_contract(self):
        call = _native_backend(self)
        raw = self._webp(Image.new("RGBA", (12, 9), (9, 8, 7, 64)))
        status, kind, reply = call("/decode-webp", "POST", self._body(raw))
        self.assertEqual((status, kind), (200, "application/json"))
        self.assertEqual((reply["ok"], reply["width"], reply["height"]),
                         (True, 12, 9))
        self.assertEqual(self._png(reply).getpixel((0, 0)), (9, 8, 7, 64))
        status, _, reply = call("/decode-webp", "POST",
                                self._body(b"RIFF\x00\x00\x00\x00WEBPjunk"))
        self.assertEqual(status, 400)
        self.assertFalse(reply["ok"])
        self.assertIn("could not be decoded", reply["error"])
