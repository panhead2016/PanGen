"""PanGen 2.1.0: FLUX.1 Fill as a Wallpaper engine.

The Fill route is ONE inpaint pass over the whole canvas (the
Paint an area graph) with the mask drawn from the placement --
everything outside the photo plus the seam-margin strip inside
its edges -- then the same finish_result composite as every other
route, with interior_redrawn=True because the pass did redraw the
interior.  These tests pin the routing, the mask geometry, the
prompt handling (user text as-is; no Qwen prompt route), and the
state round-trip that makes Fill results upscale/recomposite
exactly like Qwen results.
"""
import sys
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w
from PIL import Image


def _photo(size=(800, 450)):
    image = Image.new("RGB", size, (120, 90, 60))
    return image


class FillMaskGeometryTests(unittest.TestCase):
    def test_mask_regenerates_outside_and_margin_only(self):
        size = (400, 300)
        rect = w.Placement(100, 75, 200, 150)   # centred, all edges gen
        mask = w._fill_mask(size, rect, {"left", "top", "right",
                                         "bottom"}, 20)
        px = mask.load()
        self.assertEqual(px[10, 10], 255)       # outside: regenerate
        self.assertEqual(px[105, 150], 255)     # margin strip inside left
        self.assertEqual(px[200, 80], 255)      # margin strip inside top
        self.assertEqual(px[200, 150], 0)       # interior: keep
        self.assertEqual(px[390, 290], 255)

    def test_mask_without_generated_edges_keeps_that_side(self):
        # A Large-subject visible rect spans the full width: no
        # left/right generated edges, so no margin is cut there.
        size = (400, 300)
        rect = w.Placement(0, 100, 400, 200)
        mask = w._fill_mask(size, rect, {"top"}, 24)
        px = mask.load()
        self.assertEqual(px[5, 200], 0)         # left edge untouched
        self.assertEqual(px[200, 110], 255)     # top margin strip
        self.assertEqual(px[200, 200], 0)       # interior

    def test_canvas_pastes_the_exact_photo(self):
        photo = _photo((200, 150))
        rect = w.Placement(100, 75, 200, 150)
        canvas = w._fill_canvas(photo, rect, (400, 300))
        self.assertEqual(canvas.size, (400, 300))
        self.assertEqual(canvas.crop((100, 75, 300, 225)).tobytes(),
                         photo.tobytes())


class FillRouteTests(unittest.TestCase):
    def _run(self, source, preset="iphone", mode="standard",
             placement_spec=None, prompt="a calm studio wall"):
        captured = {}

        def fake_run(workflow, progress, **kwargs):
            captured["workflow"] = workflow
            captured["progress"] = progress
            size = (1328, 2864) if preset == "iphone" else (3760, 1056)
            return Image.new("RGB", size, (150, 140, 130))

        with mock.patch.object(w, "upload_image",
                               side_effect=lambda img, name: name), \
             mock.patch.object(w, "run_comfy", side_effect=fake_run):
            state = {}
            image, info = w.generate_fill_one(
                source, preset, mode, prompt, 42, 28, 30.0, False,
                lambda *a, **k: None,
                model=w.WALLPAPER_MODEL_DEFS["q6_k"],
                state_out=state, placement_spec=placement_spec)
        return image, info, state, captured

    def test_single_pass_mask_workflow_with_user_prompt(self):
        image, info, state, captured = self._run(_photo())
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["outpaint_passes"], 1)
        self.assertEqual(info["engine"], "flux_fill")
        self.assertEqual(info["prompt_sent"], "a calm studio wall")
        graph = captured["workflow"]
        types = {node["class_type"] for node in graph.values()}
        # The Paint an area Fill graph, not the strip pad graph.
        self.assertIn("InpaintModelConditioning", types)
        self.assertIn("LoadImageMask", types)
        self.assertNotIn("ImagePadForOutpaint", types)
        texts = [node["inputs"].get("text") for node in graph.values()
                 if node["class_type"] == "CLIPTextEncode"]
        self.assertIn("a calm studio wall", texts)
        # State has the same shape the strip route stores, so the
        # upscale/recomposite machinery treats it identically.
        self.assertEqual(state["engine"], "flux")
        self.assertEqual(state["flux"]["passes"], 1)
        self.assertTrue(state["flux"]["single_pass"])
        self.assertIsNotNone(state["seam_original"])
        self.assertGreater(info["fill_margin_px"], 0)

    def test_fill_state_round_trips_through_storage(self):
        import tempfile
        image, info, state, _ = self._run(_photo())
        with tempfile.TemporaryDirectory() as tmp:
            data = Path(tmp) / "app-data"
            rid = "cd" * 16    # result ids are uuid hex
            full_info = dict(info, file="x.png", kind="extend",
                             output="iphone", seed=42, steps=28,
                             guidance=30.0, prompt="a calm studio wall",
                             result_id=rid)
            manifest = w._store_wallpaper_state(
                dict(state), full_info, _png_bytes(_photo()), rid,
                data_dir=data)
            self.assertEqual(manifest["engine"], "flux")
            self.assertEqual(manifest["flux"]["passes"], 1)
            loaded, problem = w._load_generation(rid, data_dir=data)
            self.assertIsNotNone(loaded, problem)
            # Upscale eligibility: a recomposite upscale runs off
            # the loaded Fill state exactly like a Qwen one.
            def fake_layer(image, size, model, progress, cancel, label):
                return image.resize(size, Image.LANCZOS), ("lanczos", 0)
            with mock.patch.object(w, "render_upscale_layer",
                                   fake_layer):
                out, up = w.state_upscale(loaded, (2640, 5720), None,
                                          data_dir=data)
            self.assertEqual(out.size, (2640, 5720))

    def test_large_subject_fill_uses_the_visible_window(self):
        source = _photo((1600, 900))
        spec = {"mode": "large", "offset": 0.25}
        image, info, state, _ = self._run(
            source, placement_spec=spec)
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["placement"]["mode"], "large")
        self.assertEqual(info["placement"]["offset"], 0.25)
        self.assertEqual(state["placement"]["visible"]["height"],
                         state["native_original"].height)


def _png_bytes(image):
    import io
    buf = io.BytesIO()
    image.save(buf, "PNG")
    return buf.getvalue()


class EngineSettingTests(unittest.TestCase):
    def test_engine_is_a_whitelisted_setting(self):
        self.assertIn("engine", w.SETTINGS_KEYS)
        clean = w._clean_settings({"engine": "flux_fill",
                                   "bogus": "x"})
        self.assertEqual(clean.get("engine"), "flux_fill")
        self.assertNotIn("bogus", clean)

    def test_fill_models_are_the_paint_pack_no_duplicate(self):
        # The Fill engine's files are exactly the Paint an area
        # pack's GGUF + shared FLUX support files: one download.
        for key in ("q6_k", "q8_0", "q3_k_s"):
            specs = w._wallpaper_required_specs(key)
            names = [s["name"] for s in specs]
            self.assertIn(w.WALLPAPER_MODEL_DEFS[key]["file"], names)

    def test_engine_default_model_never_crosses_engines(self):
        # A job that names the Fill engine but no model must mean
        # the Fill default, so a missing Fill pack refuses cleanly
        # instead of silently running Qwen (and vice versa).
        self.assertEqual(w.default_model_key_for_engine(
            "flux_fill", "16gb"), "q6_k")
        self.assertEqual(w.default_model_key_for_engine(
            "flux_fill", "12gb"), "q3_k_s")
        self.assertEqual(w.default_model_key_for_engine(
            "flux_fill", "8gb"), "q3_k_s")
        self.assertEqual(w.default_model_key_for_engine(
            "qwen", "16gb"), "qwen_v2_training_prompt")
        for profile in ("16gb", "12gb", "8gb"):
            key = w.default_model_key_for_engine("flux_fill", profile)
            self.assertEqual(
                w.WALLPAPER_MODEL_DEFS[key].get("engine", "flux"),
                "flux")

    def test_missing_fill_pack_refuses_with_standard_message(self):
        # With no ComfyUI folder to inspect, installed is None and
        # resolution succeeds; with a real folder missing the
        # files, resolve raises the standard missing-model error.
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            cfg = {"comfy_dir": tmp}
            with self.assertRaises(ValueError) as caught:
                w.resolve_wallpaper_model(
                    w.default_model_key_for_engine("flux_fill", "16gb"),
                    cfg=cfg)
            self.assertIn("is not installed", str(caught.exception))
            self.assertIn("in Models", str(caught.exception))


if __name__ == "__main__":
    unittest.main()
