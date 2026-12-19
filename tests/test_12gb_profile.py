import sys, unittest
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w

class TwelveGb(unittest.TestCase):
    def test_profile_exists_q3_no_qwen(self):
        self.assertEqual(w.PROFILES["12gb"]["unet"], "flux1-fill-dev-Q3_K_S.gguf")
        # 2.4.0 adds the Full-frame engine's row (Qwen Edit trio) --
        # still no staged-Qwen wallpaper model on 12GB.
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["12gb"], ("q3_k_s", "q6_k", "qwen_full_frame"))
        self.assertEqual(w.DEFAULT_WALLPAPER_MODEL["12gb"], "q3_k_s")
        self.assertEqual(w.MODEL_PACKS["qwen_outpaint"]["profiles"], ["16gb"])
        keys=[m["key"] for m in w.wallpaper_models("12gb", cfg={})]
        self.assertNotIn("qwen_outpaint", keys); self.assertNotIn("q8_0", keys)
        self.assertTrue(all(m["engine"] != "qwen"
                            for m in w.wallpaper_models("12gb", cfg={})))
    def test_sizes_between_8_and_16(self):
        for k,p in w.PRESETS_12GB.items():
            std=p["modes"]["standard"]["generation"]; safe=p["modes"]["safe"]["generation"]
            self.assertTrue(all(v%16==0 for v in std+safe))
            self.assertGreater(std[0]*std[1], w.PRESETS_8GB[k]["modes"]["standard"]["generation"][0]*w.PRESETS_8GB[k]["modes"]["standard"]["generation"][1])
            self.assertEqual(p["final"], w.PRESETS_16GB[k]["final"])
            self.assertNotIn("full", p["modes"])
        self.assertEqual(w.PRESETS_12GB["iphone"]["modes"]["standard"]["generation"],(896,1952))
        self.assertEqual(w.create_size_plan("3840","12gb")["native"],(1632,912))
        self.assertEqual(w.create_size_plan("square","12gb")["native"],(1248,1248))
        self.assertEqual(w.LOGO_SIZES["12gb"]["wide"][0],(1568,672))
    def test_workflows_cpu_encoder_tiled(self):
        k=w.build_klein_workflow("x",1,4,(1248,1248),profile="12gb")
        self.assertEqual(k["2"]["inputs"]["device"],"cpu")
        self.assertEqual(k["13"]["class_type"],"VAEDecodeTiled")
        e=w.build_klein_edit_workflow("a.png","x",1,profile="12gb")
        self.assertEqual(e["2"]["inputs"]["device"],"cpu")
        self.assertEqual(w.MASK_MAX_PIXELS["12gb"],1_250_000)
        self.assertEqual(w.MASK_SAFE_PIXELS["12gb"],750_000)
        size=w.mask_generation_size((4000,3000),profile="12gb")
        self.assertLessEqual(size[0]*size[1],1_250_000)
    def test_unknown_never_16(self):
        import os
        old=os.environ.get("WALLPAPER_PROFILE"); cfg=w.install_config
        try:
            os.environ["WALLPAPER_PROFILE"]="nonsense"; w.install_config=lambda:{"profile":" 12GB "}
            self.assertEqual(w._load_profile(),"12gb")
            w.install_config=lambda:{"profile":"huge"}
            self.assertEqual(w._load_profile(),"8gb")
        finally:
            w.install_config=cfg
            if old is None: os.environ.pop("WALLPAPER_PROFILE",None)
            else: os.environ["WALLPAPER_PROFILE"]=old
if __name__=="__main__": unittest.main()
