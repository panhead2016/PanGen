"""PanGen 2.2.0: FLUX.2 Klein 9B as a Wallpaper engine.

The Klein 9B route is ONE distilled pass over the whole canvas on
ComfyUI's official outpainting template: the placed canvas is
VAE-encoded and attached to both conditionings with
ReferenceLatent, the model regenerates the entire frame, and the
same finish_result composite as every other route puts the
original back (interior_redrawn=True, because the pass redrew the
interior).  These tests pin the catalog (pack, licence, 16GB-only
profile), the routing (engine default never crosses engines, the
picker only ever shows the engine's own models), the graph shape,
the prompt handling (user text as-is), and the state round-trip
that makes Klein 9B results upscale/recomposite exactly like Fill
results.
"""
import sys
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w
from PIL import Image


def _photo(size=(800, 450)):
    return Image.new("RGB", size, (120, 90, 60))


def _png_bytes(image):
    import io
    buffer = io.BytesIO()
    image.save(buffer, format="PNG")
    return buffer.getvalue()


class Klein9BCatalogTests(unittest.TestCase):
    def test_model_def_is_its_own_engine(self):
        info = w.WALLPAPER_MODEL_DEFS["klein_9b"]
        self.assertEqual(info["engine"], "klein9b")
        self.assertEqual(info["file"], "flux-2-klein-9b-fp8.safetensors")
        self.assertEqual(info["auto_steps"], 4)
        self.assertEqual(info["installer_toggle"],
                         "FLUX.2 Klein 9B Wallpaper")

    def test_only_on_the_16gb_profile(self):
        self.assertIn("klein_9b", w.WALLPAPER_MODEL_ORDER["16gb"])
        self.assertNotIn("klein_9b", w.WALLPAPER_MODEL_ORDER["12gb"])
        self.assertNotIn("klein_9b", w.WALLPAPER_MODEL_ORDER["8gb"])
        pack = w.MODEL_PACKS["flux2_klein_9b"]
        self.assertEqual(pack["profiles"], ["16gb"])

    def test_pack_files_and_sizes(self):
        pack = w.MODEL_PACKS["flux2_klein_9b"]
        by_name = {f["name"]: f for f in pack["files"]}
        self.assertEqual(set(by_name), {
            "flux-2-klein-9b-fp8.safetensors",
            "qwen_3_8b_fp8mixed.safetensors",
            "flux2-vae.safetensors"})
        # Exact server sizes for the two big files (HF, 2026-12-19).
        self.assertEqual(by_name["flux-2-klein-9b-fp8.safetensors"]
                         ["approx_bytes"], 9_433_061_528)
        self.assertEqual(by_name["qwen_3_8b_fp8mixed.safetensors"]
                         ["approx_bytes"], 8_664_848_742)
        self.assertEqual(by_name["flux-2-klein-9b-fp8.safetensors"]
                         ["folder"], "diffusion_models")
        self.assertEqual(by_name["qwen_3_8b_fp8mixed.safetensors"]
                         ["folder"], "text_encoders")
        self.assertEqual(by_name["flux2-vae.safetensors"]["folder"], "vae")
        # The VAE is the file the Klein 4B pack already installs.
        self.assertTrue(by_name["flux2-vae.safetensors"]["shared"])

    def test_pack_licence_is_the_flux_noncommercial_tick(self):
        pack = w.MODEL_PACKS["flux2_klein_9b"]
        self.assertEqual(pack["licence"]["name"],
                         "FLUX Non-Commercial License")
        self.assertTrue(pack["licence"]["requires_acceptance"])
        self.assertEqual(pack["label"], w.KLEIN9B_INSTALLER_TOGGLE)

    def test_required_specs_come_from_the_klein_pack(self):
        specs = w._wallpaper_required_specs("klein_9b")
        self.assertEqual([s["name"] for s in specs],
                         [f["name"] for f in
                          w.MODEL_PACKS["flux2_klein_9b"]["files"]])

    def test_chooser_lists_klein_only_on_16gb(self):
        keys16 = [o["key"] for o in w.wallpaper_models("16gb", cfg={})]
        keys12 = [o["key"] for o in w.wallpaper_models("12gb", cfg={})]
        self.assertIn("klein_9b", keys16)
        self.assertNotIn("klein_9b", keys12)


class Klein9BRoutingTests(unittest.TestCase):
    def test_engine_default_never_crosses_engines(self):
        self.assertEqual(w.default_model_key_for_engine(
            "klein9b", "16gb"), "klein_9b")
        self.assertEqual(w.default_model_key_for_engine(
            "qwen", "16gb"), "qwen_v2_training_prompt")
        self.assertEqual(w.default_model_key_for_engine(
            "flux_fill", "16gb"), "q6_k")

    def test_missing_pack_refuses_with_standard_message(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            cfg = {"comfy_dir": tmp}
            with self.assertRaises(ValueError) as caught:
                w.resolve_wallpaper_model("klein_9b", "16gb", cfg=cfg)
            self.assertIn("is not installed", str(caught.exception))
            self.assertIn("FLUX.2 Klein 9B Wallpaper",
                          str(caught.exception))

    def test_auto_steps_are_the_distilled_four(self):
        self.assertEqual(w.wallpaper_steps(None, "klein9b"), 4)
        self.assertEqual(w.wallpaper_steps("", "klein9b"), 4)
        self.assertEqual(w.wallpaper_steps(None, "qwen"), 25)
        self.assertEqual(w.wallpaper_steps(None, "flux"), 28)


class Klein9BRouteTests(unittest.TestCase):
    def _run(self, source, preset="iphone", mode="full",
             placement_spec=None, prompt="a calm studio wall"):
        captured = {}

        def fake_run(workflow, progress, **kwargs):
            captured["workflow"] = workflow
            size = (1328, 2864) if preset == "iphone" else (3760, 1056)
            return Image.new("RGB", size, (150, 140, 130))

        with mock.patch.object(w, "upload_image",
                               side_effect=lambda img, name: name), \
             mock.patch.object(w, "run_comfy", side_effect=fake_run):
            state = {}
            image, info = w.generate_klein9b_one(
                source, preset, mode, prompt, 42, 4, 30.0, False,
                lambda *a, **k: None, profile="16gb",
                model=dict(w.WALLPAPER_MODEL_DEFS["klein_9b"],
                           key="klein_9b"),
                state_out=state, placement_spec=placement_spec)
        return image, info, state, captured

    def test_single_pass_template_graph_with_user_prompt(self):
        image, info, state, captured = self._run(_photo())
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["outpaint_passes"], 1)
        self.assertEqual(info["engine"], "klein9b")
        self.assertEqual(info["prompt_sent"], "a calm studio wall")
        graph = captured["workflow"]
        types = [node["class_type"] for node in graph.values()]
        # The official template's shape: reference conditioning,
        # custom sampling, no mask, no pad node, no GGUF loader.
        self.assertEqual(types.count("ReferenceLatent"), 2)
        self.assertIn("SamplerCustomAdvanced", types)
        self.assertIn("Flux2Scheduler", types)
        self.assertNotIn("InpaintModelConditioning", types)
        self.assertNotIn("LoadImageMask", types)
        self.assertNotIn("ImagePadForOutpaint", types)
        self.assertNotIn("UnetLoaderGGUF", types)
        loaders = {node["class_type"]: node["inputs"]
                   for node in graph.values()
                   if node["class_type"] in ("UNETLoader", "CLIPLoader",
                                             "VAELoader")}
        self.assertEqual(loaders["UNETLoader"]["unet_name"],
                         "flux-2-klein-9b-fp8.safetensors")
        self.assertEqual(loaders["CLIPLoader"]["clip_name"],
                         "qwen_3_8b_fp8mixed.safetensors")
        self.assertEqual(loaders["CLIPLoader"]["type"], "flux2")
        self.assertEqual(loaders["VAELoader"]["vae_name"],
                         "flux2-vae.safetensors")
        scheduler = next(node["inputs"] for node in graph.values()
                         if node["class_type"] == "Flux2Scheduler")
        self.assertEqual(scheduler["steps"], 4)
        self.assertEqual((scheduler["width"], scheduler["height"]),
                         (1328, 2864))
        texts = [node["inputs"].get("text") for node in graph.values()
                 if node["class_type"] == "CLIPTextEncode"]
        self.assertIn("a calm studio wall", texts)
        # State has the Fill shape, so the upscale/recomposite
        # machinery treats it identically.
        self.assertEqual(state["engine"], "flux")
        self.assertEqual(state["flux"]["passes"], 1)
        self.assertTrue(state["flux"]["single_pass"])
        self.assertEqual(state["flux"]["route"], "klein9b")
        self.assertIsNotNone(state["seam_original"])

    def test_klein_state_round_trips_through_storage(self):
        import tempfile
        image, info, state, _ = self._run(_photo())
        with tempfile.TemporaryDirectory() as tmp:
            data = Path(tmp) / "app-data"
            rid = "ab" * 16
            full_info = dict(info, file="x.png", kind="extend",
                             output="iphone", seed=42, steps=4,
                             guidance=30.0, prompt="a calm studio wall",
                             result_id=rid)
            manifest = w._store_wallpaper_state(
                dict(state), full_info, _png_bytes(_photo()), rid,
                data_dir=data)
            self.assertEqual(manifest["engine"], "flux")
            self.assertEqual(manifest["route"]["model_key"], "klein_9b")
            loaded, reason = w._load_generation(rid, data_dir=data)
            self.assertIsNotNone(loaded, reason)

    def test_large_subject_placement_runs(self):
        image, info, state, _ = self._run(
            _photo((1920, 1080)), preset="iphone",
            placement_spec={"mode": "large", "offset": 0.5})
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["placement"]["mode"], "large")
        self.assertEqual(state["placement"]["mode"], "large")


if __name__ == "__main__":
    unittest.main()
