"""PanGen 2.1.0: the Full-frame (Gemini-style) Wallpaper engine.

Every other engine masks the scene and composites the original
photo back pixel-real.  This one deliberately does not: the photo
is placed on the target canvas per Placement and Qwen-Image-Edit
2.1 regenerates the ENTIRE frame in one pass from the prompt as
scene instruction -- the person is repainted, not preserved.
These tests pin the honesty rails as much as the mechanics: the
info claims no source placement and no seam treatment, the
generation state is left empty (so no recomposite can ever be
claimed later and an upscale is a plain AI upscale of the
generated frame), the prompt is the user's words or the route's
own built-in default, and the engine runs on the existing Qwen
Edit pack with a per-profile missing-pack refusal.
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


class FullFrameCatalogTests(unittest.TestCase):
    def test_model_def_is_its_own_engine(self):
        info = w.WALLPAPER_MODEL_DEFS["qwen_full_frame"]
        self.assertEqual(info["engine"], "full_frame")
        self.assertEqual(info["file"],
                         "qwen_image_2.1_int8_convrot.safetensors")
        self.assertEqual(info["auto_steps"], 25)
        self.assertEqual(info["filename_token"], "full-frame")

    def test_on_16gb_and_12gb_profiles_not_8gb(self):
        # The Edit route has budgets for 16GB and 12GB only.
        self.assertIn("qwen_full_frame",
                      w.WALLPAPER_MODEL_ORDER["16gb"])
        self.assertIn("qwen_full_frame",
                      w.WALLPAPER_MODEL_ORDER["12gb"])
        self.assertNotIn("qwen_full_frame",
                         w.WALLPAPER_MODEL_ORDER["8gb"])

    def test_required_specs_are_the_edit_trio(self):
        specs = w._wallpaper_required_specs("qwen_full_frame")
        self.assertEqual([s["name"] for s in specs], [
            "qwen_image_2.1_int8_convrot.safetensors",
            "qwen3vl_8b_int8_convrot.safetensors",
            "qwen_image_2.1_vae_bf16.safetensors"])

    def test_toggle_names_the_pack_each_profile_downloads(self):
        by16 = {o["key"]: o for o in w.wallpaper_models("16gb", cfg={})}
        by12 = {o["key"]: o for o in w.wallpaper_models("12gb", cfg={})}
        self.assertEqual(by16["qwen_full_frame"]["installer_toggle"],
                         "Qwen 2.1 Outpaint")
        self.assertEqual(by12["qwen_full_frame"]["installer_toggle"],
                         "Qwen 2.1 Edit (12GB)")

    def test_chooser_lists_full_frame_on_both_profiles(self):
        keys16 = [o["key"] for o in w.wallpaper_models("16gb", cfg={})]
        keys12 = [o["key"] for o in w.wallpaper_models("12gb", cfg={})]
        keys8 = [o["key"] for o in w.wallpaper_models("8gb", cfg={})]
        self.assertIn("qwen_full_frame", keys16)
        self.assertIn("qwen_full_frame", keys12)
        self.assertNotIn("qwen_full_frame", keys8)


class FullFrameRoutingTests(unittest.TestCase):
    def test_engine_default_never_crosses_engines(self):
        self.assertEqual(w.default_model_key_for_engine(
            "full_frame", "16gb"), "qwen_full_frame")
        self.assertEqual(w.default_model_key_for_engine(
            "full_frame", "12gb"), "qwen_full_frame")
        self.assertEqual(w.default_model_key_for_engine(
            "krea2", "16gb"), "krea2_turbo")
        self.assertEqual(w.default_model_key_for_engine(
            "qwen", "16gb"), "qwen_v2_training_prompt")

    def test_missing_pack_refuses_with_standard_message(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            cfg = {"comfy_dir": tmp}
            with self.assertRaises(ValueError) as caught:
                w.resolve_wallpaper_model("qwen_full_frame", "12gb",
                                          cfg=cfg)
            self.assertIn("is not installed", str(caught.exception))
            self.assertIn("Qwen 2.1 Edit (12GB)",
                          str(caught.exception))

    def test_auto_steps_are_the_edit_25(self):
        self.assertEqual(w.wallpaper_steps(None, "full_frame"), 25)
        self.assertEqual(w.wallpaper_steps("", "full_frame"), 25)

    def test_blank_prompt_default_is_a_scene_instruction(self):
        # The worker substitutes this for a blank prompt; it must
        # read as an instruction to extend the scene and keep the
        # person/outfit/style, in one plain sentence.
        text = w.FULL_FRAME_DEFAULT_PROMPT
        self.assertIn("fill the whole frame", text)
        self.assertIn("same person", text)
        self.assertIn("same outfit", text)


class FullFrameRouteTests(unittest.TestCase):
    def _run(self, source, preset="iphone", mode="full",
             placement_spec=None, prompt="keep her exact pose, "
             "extend the kitchen behind her", ultrawide_7680=False):
        captured = {}

        def fake_run(workflow, progress, **kwargs):
            captured["workflow"] = workflow
            return Image.new("RGB", (1056, 2240), (150, 140, 130))

        def fake_layer(image, target, model, progress=None,
                       cancel_event=None, label=""):
            captured["layer"] = (image.size, tuple(target), model)
            return image.resize(tuple(target), Image.LANCZOS), {
                "method": "ai"}

        with mock.patch.object(w, "require_qwen_edit_nodes",
                               return_value=True), \
             mock.patch.object(w, "upload_image",
                               side_effect=lambda img, name: name), \
             mock.patch.object(w, "run_comfy", side_effect=fake_run), \
             mock.patch.object(w, "render_upscale_layer",
                               side_effect=fake_layer):
            state = {}
            image, info = w.generate_fullframe_one(
                source, preset, mode, prompt, 42, 25, 30.0,
                ultrawide_7680, lambda *a, **k: None, profile="16gb",
                model=dict(w.WALLPAPER_MODEL_DEFS["qwen_full_frame"],
                           key="qwen_full_frame"),
                state_out=state, placement_spec=placement_spec)
        return image, info, state, captured

    def test_whole_frame_regenerated_and_nothing_composited(self):
        image, info, state, captured = self._run(_photo())
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["engine"], "full_frame")
        self.assertEqual(info["outpaint_passes"], 1)
        # The honesty rails: no composite is claimed anywhere.
        self.assertIsNone(info["source_placement"])
        self.assertIsNone(info["native_source_placement"])
        self.assertIsNone(info["seam_treatment"])
        self.assertIn("no original pixels are composited back",
                      info["outpaint_method"])
        # No generation state: a later upscale can only ever be a
        # plain AI upscale of the finished pixels.
        self.assertEqual(state, {})
        with self.assertRaises(ValueError):
            w._store_wallpaper_state(dict(state), info, b"x", "rid")
        # The prompt went to the Edit node exactly as written.
        self.assertEqual(info["prompt_sent"],
                         "keep her exact pose, extend the kitchen "
                         "behind her")
        graph = captured["workflow"]
        types = [node["class_type"] for node in graph.values()]
        self.assertIn("TextEncodeQwenImage21", types)
        self.assertIn("QwenImage21Cache", types)
        self.assertNotIn("InpaintModelConditioning", types)
        encode = next(node["inputs"] for node in graph.values()
                      if node["class_type"]
                      == "TextEncodeQwenImage21")
        self.assertEqual(encode["prompt"],
                         "keep her exact pose, extend the kitchen "
                         "behind her")
        budget, native = w._qwen_edit_native((1328, 2864), 1536)
        self.assertEqual(encode["resolution"], budget)
        self.assertEqual(info["native_generation_resolution"],
                         list(native))
        # Delivery to the exact target went through the Remacri
        # upscale path (the native frame is smaller than the
        # iPhone final).  2.2.1: the route hands the renderer the
        # resolved model record, not the bare key -- the bare
        # string crashed the real renderer in the upscaling phase
        # ("string indices must be integers, not 'str'").
        self.assertEqual(captured["layer"][1], (1320, 2860))
        self.assertEqual(captured["layer"][2]["file"],
                         "4x_foolhardy_Remacri.pth")
        self.assertEqual(captured["layer"][2]["key"], "remacri")
        self.assertEqual(info["final_file_resolution"], [1320, 2860])
        self.assertFalse(info["native_7680_generation"])

    def test_ultrawide_7680_is_sized_on_from_the_final_frame(self):
        image, info, state, captured = self._run(
            _photo(), preset="ultrawide", ultrawide_7680=True)
        self.assertEqual(image.size, (7680, 2160))
        self.assertEqual(info["final_file_resolution"], [7680, 2160])
        self.assertFalse(info["native_7680_generation"])
        self.assertEqual(state, {})

    def test_large_subject_placement_runs(self):
        image, info, state, _ = self._run(
            _photo((1920, 1080)), preset="iphone",
            placement_spec={"mode": "large", "offset": 0.5})
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["placement"]["mode"], "large")
        self.assertEqual(state, {})


if __name__ == "__main__":
    unittest.main()
