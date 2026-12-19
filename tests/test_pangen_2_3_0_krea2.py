"""PanGen 2.3.0: Krea 2 as a Wallpaper engine.

Krea 2 is natively text-to-image only; the engine extends photos
through the community yijunwang2/krea2-outpaint rank-32 LoRA on
Krea 2 Turbo, via RealRebelAI's registered-outpaint ComfyUI nodes:
the placed photo is registered into the target canvas at the
placement box, one 8-step pass (CFG 1, euler) generates the rest,
and the same finish_result composite as every other route puts
the original back (interior_redrawn=True).  These tests pin the
catalog (pack, Krea Community License tick, 16GB-only profile,
the Rebels node requirement), the routing (engine default never
crosses engines), the direction derivation that maps PanGen's
placements onto the node's build_bbox anchors, the graph shape,
the prompt handling (user text as-is -- this route reads it as a
description of the whole finished picture), and the state
round-trip that makes Krea 2 results upscale/recomposite exactly
like Fill results.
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


class Krea2CatalogTests(unittest.TestCase):
    def test_model_def_is_its_own_engine(self):
        info = w.WALLPAPER_MODEL_DEFS["krea2_turbo"]
        self.assertEqual(info["engine"], "krea2")
        self.assertEqual(info["file"],
                         "krea2_turbo_int8_convrot.safetensors")
        self.assertEqual(info["auto_steps"], 8)
        self.assertEqual(info["installer_toggle"],
                         "Krea 2 Wallpaper (community outpaint LoRA)")

    def test_only_on_the_16gb_profile(self):
        # The int8 Turbo file alone is 13.49 GB -- more than a
        # whole 12GB card -- so there is no 12GB question to decide.
        self.assertIn("krea2_turbo", w.WALLPAPER_MODEL_ORDER["16gb"])
        self.assertNotIn("krea2_turbo", w.WALLPAPER_MODEL_ORDER["12gb"])
        self.assertNotIn("krea2_turbo", w.WALLPAPER_MODEL_ORDER["8gb"])
        self.assertEqual(w.MODEL_PACKS["krea2"]["profiles"], ["16gb"])

    def test_pack_files_and_sizes(self):
        pack = w.MODEL_PACKS["krea2"]
        by_name = {f["name"]: f for f in pack["files"]}
        self.assertEqual(set(by_name), {
            "krea2_turbo_int8_convrot.safetensors",
            "qwen3vl_4b_fp8_scaled.safetensors",
            "qwen_image_vae.safetensors",
            "krea2_outpaint_rank32.safetensors"})
        # Exact server sizes (HF, 2026-12-19).
        self.assertEqual(by_name["krea2_turbo_int8_convrot.safetensors"]
                         ["approx_bytes"], 13_492_686_496)
        self.assertEqual(by_name["qwen3vl_4b_fp8_scaled.safetensors"]
                         ["approx_bytes"], 5_242_467_968)
        self.assertEqual(by_name["qwen_image_vae.safetensors"]
                         ["approx_bytes"], 253_806_246)
        self.assertEqual(by_name["krea2_outpaint_rank32.safetensors"]
                         ["approx_bytes"], 228_587_736)
        self.assertEqual(by_name["krea2_turbo_int8_convrot.safetensors"]
                         ["folder"], "diffusion_models")
        self.assertEqual(by_name["qwen3vl_4b_fp8_scaled.safetensors"]
                         ["folder"], "text_encoders")
        self.assertEqual(by_name["qwen_image_vae.safetensors"]
                         ["folder"], "vae")
        self.assertEqual(by_name["krea2_outpaint_rank32.safetensors"]
                         ["folder"], "loras")
        # The pack's VAE is its own file: it is NOT byte-identical
        # to the Qwen pack's VAE, so it is not marked shared and
        # does not reuse that download.
        self.assertFalse(by_name["qwen_image_vae.safetensors"]["shared"])
        qwen_vae = {f["name"] for f in
                    w.MODEL_PACKS["qwen_outpaint"]["files"]}
        self.assertNotIn("qwen_image_vae.safetensors", qwen_vae)

    def test_pack_licence_and_node_requirement(self):
        pack = w.MODEL_PACKS["krea2"]
        self.assertEqual(pack["licence"]["name"],
                         "Krea Community License")
        self.assertTrue(pack["licence"]["requires_acceptance"])
        self.assertEqual(pack["label"], w.KREA2_INSTALLER_TOGGLE)
        self.assertEqual(pack["requires_node"],
                         "rebels-krea2-outpaint")

    def test_required_specs_come_from_the_krea_pack(self):
        specs = w._wallpaper_required_specs("krea2_turbo")
        self.assertEqual([s["name"] for s in specs],
                         [f["name"] for f in
                          w.MODEL_PACKS["krea2"]["files"]])

    def test_chooser_lists_krea_only_on_16gb(self):
        keys16 = [o["key"] for o in w.wallpaper_models("16gb", cfg={})]
        keys12 = [o["key"] for o in w.wallpaper_models("12gb", cfg={})]
        self.assertIn("krea2_turbo", keys16)
        self.assertNotIn("krea2_turbo", keys12)

    def test_node_install_check_and_pack_status(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            (comfy / "models").mkdir(parents=True)
            self.assertFalse(w.rebels_krea_node_installed(comfy))
            node = (comfy / "custom_nodes"
                    / "ComfyUI-Rebels-Krea2-Outpaint")
            node.mkdir(parents=True)
            (node / "nodes.py").write_text("# nodes")
            self.assertTrue(w.rebels_krea_node_installed(comfy))
            status = {p["key"]: p for p in
                      w.model_packs_status(comfy_dir=comfy)["packs"]}
            self.assertEqual(status["krea2"]["requires_node"],
                             "rebels-krea2-outpaint")
            self.assertTrue(status["krea2"]["node_installed"])
            self.assertFalse(status["krea2"]["installed"])


class Krea2RoutingTests(unittest.TestCase):
    def test_engine_default_never_crosses_engines(self):
        self.assertEqual(w.default_model_key_for_engine(
            "krea2", "16gb"), "krea2_turbo")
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
                w.resolve_wallpaper_model("krea2_turbo", "16gb",
                                          cfg=cfg)
            self.assertIn("is not installed", str(caught.exception))
            self.assertIn("Krea 2 Wallpaper (community outpaint LoRA)",
                          str(caught.exception))

    def test_auto_steps_are_eight(self):
        self.assertEqual(w.wallpaper_steps(None, "krea2"), 8)
        self.assertEqual(w.wallpaper_steps("", "krea2"), 8)
        self.assertEqual(w.wallpaper_steps(None, "klein9b"), 4)


class Krea2DirectionTests(unittest.TestCase):
    def _dir(self, rect, size):
        return w._krea2_direction(w.Placement(*rect), size)

    def test_bottom_anchored_full_width_extends_up(self):
        # The iPhone whole-photo placement: 16:9 photo spanning the
        # width, sitting on the bottom edge.
        self.assertEqual(
            self._dir((0, 2084, 1328, 780), (1328, 2864)),
            ("extend_up", False))

    def test_final_frame_placement_on_generation_canvas(self):
        # The real iPhone geometry: the placement is computed on
        # the 1320x2860 final frame and mapped onto the 1328x2864
        # generation canvas -- a few px short on both axes, still
        # spanning the width and sitting on the bottom.
        self.assertEqual(
            self._dir((0, 2118, 1320, 742), (1328, 2864)),
            ("extend_up", False))

    def test_top_anchored_full_width_extends_down(self):
        self.assertEqual(
            self._dir((0, 0, 1328, 780), (1328, 2864)),
            ("extend_down", False))

    def test_centred_full_width_extends_height_both(self):
        self.assertEqual(
            self._dir((0, 1042, 1328, 780), (1328, 2864)),
            ("extend_height_both", False))

    def test_full_height_sides(self):
        # The ultrawide placement family: photo spanning the
        # height, gaps left/right.
        self.assertEqual(
            self._dir((0, 0, 1877, 1056), (3760, 1056)),
            ("extend_right", False))
        self.assertEqual(
            self._dir((1883, 0, 1877, 1056), (3760, 1056)),
            ("extend_left", False))
        self.assertEqual(
            self._dir((941, 0, 1877, 1056), (3760, 1056)),
            ("extend_width_both", False))

    def test_exact_fit_shaves_and_extends_up(self):
        # Nothing to extend: build_bbox would refuse, so the route
        # shaves the reference and extends up a sliver; the
        # composite restores the true original regardless.
        self.assertEqual(
            self._dir((0, 0, 1328, 2864), (1328, 2864)),
            ("extend_up", True))


class Krea2RouteTests(unittest.TestCase):
    def _run(self, source, preset="iphone", mode="full",
             placement_spec=None,
             prompt="a woman in a yellow dress in a bright kitchen, "
                    "photorealistic, full scene"):
        captured = {}

        def fake_run(workflow, progress, **kwargs):
            captured["workflow"] = workflow
            size = (1328, 2864) if preset == "iphone" else (3760, 1056)
            return Image.new("RGB", size, (150, 140, 130))

        with mock.patch.object(w, "require_rebels_krea_nodes",
                               return_value=True), \
             mock.patch.object(w, "upload_image",
                               side_effect=lambda img, name: name), \
             mock.patch.object(w, "run_comfy", side_effect=fake_run):
            state = {}
            image, info = w.generate_krea2_one(
                source, preset, mode, prompt, 42, 8, 30.0, False,
                lambda *a, **k: None, profile="16gb",
                model=dict(w.WALLPAPER_MODEL_DEFS["krea2_turbo"],
                           key="krea2_turbo"),
                state_out=state, placement_spec=placement_spec)
        return image, info, state, captured

    def test_single_pass_registered_graph_with_user_prompt(self):
        image, info, state, captured = self._run(_photo())
        self.assertEqual(image.size, (1320, 2860))
        self.assertEqual(info["outpaint_passes"], 1)
        self.assertEqual(info["engine"], "krea2")
        # The prompt goes as written: a whole-picture description,
        # no other engine's formatting.
        self.assertEqual(
            info["prompt_sent"],
            "a woman in a yellow dress in a bright kitchen, "
            "photorealistic, full scene")
        graph = captured["workflow"]
        types = [node["class_type"] for node in graph.values()]
        self.assertIn("RebelsKrea2OutpaintCanvas", types)
        self.assertIn("RebelsKrea2OutpaintEncode", types)
        self.assertIn("RebelsKrea2OutpaintModelPatch", types)
        # PanGen composites the original itself; the node's own
        # composite would double-restore with its own feather.
        self.assertNotIn("RebelsKrea2OutpaintComposite", types)
        self.assertNotIn("InpaintModelConditioning", types)
        loaders = {node["class_type"]: node["inputs"]
                   for node in graph.values()
                   if node["class_type"] in ("UNETLoader", "CLIPLoader",
                                             "VAELoader",
                                             "LoraLoaderModelOnly")}
        self.assertEqual(loaders["UNETLoader"]["unet_name"],
                         "krea2_turbo_int8_convrot.safetensors")
        self.assertEqual(loaders["CLIPLoader"]["clip_name"],
                         "qwen3vl_4b_fp8_scaled.safetensors")
        self.assertEqual(loaders["CLIPLoader"]["type"], "krea2")
        self.assertEqual(loaders["VAELoader"]["vae_name"],
                         "qwen_image_vae.safetensors")
        self.assertEqual(loaders["LoraLoaderModelOnly"]["lora_name"],
                         "krea2_outpaint_rank32.safetensors")
        canvas = next(node["inputs"] for node in graph.values()
                      if node["class_type"]
                      == "RebelsKrea2OutpaintCanvas")
        # A 16:9 photo on the tall iPhone canvas sits on the
        # bottom edge: extend_up, at the canvas's own size.
        self.assertEqual(canvas["direction"], "extend_up")
        self.assertEqual((canvas["target_width"],
                          canvas["target_height"]), (1328, 2864))
        self.assertEqual(canvas["source_max_edge"], 384)
        patch = next(node["inputs"] for node in graph.values()
                     if node["class_type"]
                     == "RebelsKrea2OutpaintModelPatch")
        self.assertEqual(patch["placement"], ["6", 2])
        self.assertTrue(patch["kv_cache"])
        encode = next(node["inputs"] for node in graph.values()
                      if node["class_type"]
                      == "RebelsKrea2OutpaintEncode")
        self.assertEqual(
            encode["prompt"],
            "a woman in a yellow dress in a bright kitchen, "
            "photorealistic, full scene")
        self.assertFalse(encode["vlm_reference"])
        latent = next(node["inputs"] for node in graph.values()
                      if node["class_type"] == "EmptyLatentImage")
        # The latent size is wired from the Canvas node's snapped
        # canvas outputs, so the two can never disagree.
        self.assertEqual(latent["width"], ["6", 3])
        self.assertEqual(latent["height"], ["6", 4])
        sampler = next(node["inputs"] for node in graph.values()
                       if node["class_type"] == "KSampler")
        self.assertEqual((sampler["steps"], sampler["cfg"],
                          sampler["sampler_name"],
                          sampler["denoise"]),
                         (8, 1.0, "euler", 1.0))
        # State has the Fill shape, so the upscale/recomposite
        # machinery treats it identically.
        self.assertEqual(state["engine"], "flux")
        self.assertEqual(state["flux"]["passes"], 1)
        self.assertTrue(state["flux"]["single_pass"])
        self.assertEqual(state["flux"]["route"], "krea2")
        self.assertIsNotNone(state["seam_original"])

    def test_krea_state_round_trips_through_storage(self):
        import tempfile
        image, info, state, _ = self._run(_photo())
        with tempfile.TemporaryDirectory() as tmp:
            data = Path(tmp) / "app-data"
            rid = "cd" * 16
            full_info = dict(info, file="x.png", kind="extend",
                             output="iphone", seed=42, steps=8,
                             guidance=30.0, prompt="a bright kitchen",
                             result_id=rid)
            manifest = w._store_wallpaper_state(
                dict(state), full_info, _png_bytes(_photo()), rid,
                data_dir=data)
            self.assertEqual(manifest["engine"], "flux")
            self.assertEqual(manifest["route"]["model_key"],
                             "krea2_turbo")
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
