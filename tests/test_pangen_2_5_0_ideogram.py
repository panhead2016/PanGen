"""PanGen 2.1.0: the Ideogram 4.6 dev Wallpaper engine."""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402


class IdeogramTests(unittest.TestCase):
    def test_catalog_row_and_pack(self):
        self.assertEqual(w.VERSION, "2.2.13")
        row = w.WALLPAPER_MODEL_DEFS["ideogram_46"]
        self.assertEqual(row["engine"], "ideogram")
        self.assertEqual(row["auto_steps"], 12)
        self.assertIn("ideogram_46", w.WALLPAPER_MODEL_ORDER["16gb"])
        self.assertNotIn("ideogram_46", w.WALLPAPER_MODEL_ORDER["12gb"])
        pack = w.MODEL_PACKS["ideogram_46"]
        self.assertEqual(pack["profiles"], ["16gb"])
        self.assertTrue(pack["licence"]["requires_acceptance"])
        names = [f["name"] for f in pack["files"]]
        self.assertEqual(names, [
            "ideogram_4.6_int8_convrot.safetensors",
            "qwen3vl_8b_int8_convrot.safetensors",
            "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
            "flux2-vae.safetensors"])
        # encoder + VAE are the shared files other packs install
        shared = {f["name"]: f["shared"] for f in pack["files"]}
        self.assertTrue(shared["qwen3vl_8b_int8_convrot.safetensors"])
        self.assertTrue(shared["flux2-vae.safetensors"])

    def test_engine_default_never_crosses(self):
        # 2.2.2: the 16GB default is the GGUF Q6_K route; the INT8
        # def stays selectable and is never substituted for it.
        self.assertEqual(w.default_model_key_for_engine("ideogram", "16gb"),
                         "ideogram_46_gguf_q6_k")
        self.assertEqual(w.wallpaper_steps(None, "ideogram"), 12)

    def test_workflow_matches_official_template(self):
        g = w.build_ideogram_workflow("canvas.png", "extend it", 7, 12,
                                      (3754, 1056))
        self.assertEqual(g["1"]["inputs"]["unet_name"],
                         "ideogram_4.6_int8_convrot.safetensors")
        self.assertEqual(g["2"]["inputs"]["type"], "ideogram4")
        self.assertEqual(g["2"]["inputs"]["device"], "cpu")
        self.assertEqual(g["4"]["inputs"]["strength_model"], 0.0)
        self.assertEqual(g["4"]["inputs"]["strength_clip"], 1.0)
        self.assertEqual(g["6"]["class_type"], "Ideogram46MagicPrompt")
        self.assertEqual(g["8"]["class_type"], "ReferenceMultiLatent")
        self.assertEqual(g["8"]["inputs"]["vae"], ["3", 0])
        sched = g["10"]["inputs"]
        self.assertEqual((sched["steps"], sched["mu"], sched["std"],
                          sched["alpha"]), (12, 1.25, 2.25, 0.25))
        # No Snapback: its reference would be the padded canvas.
        self.assertNotIn("Ideogram46Snapback",
                         [n["class_type"] for n in g.values()])


if __name__ == "__main__":
    unittest.main()
