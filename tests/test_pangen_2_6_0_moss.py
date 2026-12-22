"""PanGen 2.1.0: MOSS AnyPaint engine."""
import unittest

from app import wallpaper_app as w


class MossEngine(unittest.TestCase):
    def test_catalog_and_pack(self):
        model = w.WALLPAPER_MODEL_DEFS["moss_anypaint"]
        self.assertEqual(model["engine"], "moss")
        self.assertEqual(model["auto_steps"], 8)
        self.assertIn("moss_anypaint", w.WALLPAPER_MODEL_ORDER["16gb"])
        self.assertNotIn("moss_anypaint", w.WALLPAPER_MODEL_ORDER["12gb"])
        self.assertNotIn("moss_anypaint", w.WALLPAPER_MODEL_ORDER["8gb"])
        pack = w.MODEL_PACKS["moss_anypaint"]
        self.assertEqual(pack["profiles"], ["16gb"])
        self.assertEqual(pack["requires_node"], "moss-anypaint")
        self.assertFalse(pack["licence"]["requires_acceptance"])
        sizes = {f["name"]: f["approx_bytes"] for f in pack["files"]}
        self.assertEqual(sizes, {
            "moss_image_base_int8_convrot.safetensors": 5_413_698_958,
            "qwen3.5_9b_int8_convrot.safetensors": 9_748_121_532,
            "flux2-vae_small.safetensors": 249_521_340,
            "moss_anypaint_rank32.safetensors": 148_693_368,
            "lora_dmd2.safetensors": 1_189_176_800})
        self.assertTrue(all(not f["shared"] for f in pack["files"]))

    def test_engine_default_never_crosses(self):
        self.assertEqual(w.default_model_key_for_engine("moss", "16gb"),
                         "moss_anypaint")
        self.assertEqual(w.wallpaper_steps(None, "moss"), 8)

    def test_workflow_matches_official_graph(self):
        graph = w.build_moss_workflow("placed.png", "whole scene", 7, 8,
                                      (100, 50, 300, 200))
        types = [n["class_type"] for n in graph.values()]
        self.assertEqual(types, [
            "UNETLoader", "LoraLoaderModelOnly", "LoraLoaderModelOnly",
            "MOSSAnyPaintModelPatch", "CLIPLoader", "VAELoader",
            "LoadImage", "MOSSAnyPaintPrepare", "MOSSAnyPaintEncode",
            "CLIPTextEncode", "KSampler", "VAEDecode", "SaveImage"])
        prep = graph["8"]["inputs"]
        self.assertEqual((prep["left"], prep["top"], prep["right"],
                          prep["bottom"]), (100, 50, 300, 200))
        self.assertEqual(prep["reference_max_edge"], 384)
        self.assertEqual(prep["boundary_redraw_px"], 32)
        enc = graph["9"]["inputs"]
        self.assertEqual(enc["semantic_reference"], ["8", 0])
        self.assertEqual(enc["known_image"], ["8", 1])
        self.assertEqual(enc["keep_mask"], ["8", 3])
        ks = graph["11"]["inputs"]
        self.assertEqual((ks["steps"], ks["cfg"], ks["sampler_name"],
                          ks["scheduler"], ks["denoise"]),
                         (8, 1.0, "euler", "simple", 1.0))
        self.assertEqual(graph["2"]["inputs"]["lora_name"],
                         "moss_anypaint_rank32.safetensors")
        self.assertEqual(graph["3"]["inputs"]["lora_name"],
                         "lora_dmd2.safetensors")
        self.assertTrue(graph["4"]["inputs"]["kv_cache"])

    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.15")


if __name__ == "__main__":
    unittest.main()
