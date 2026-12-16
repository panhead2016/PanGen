"""PanGen 1.7-beta.1 AMD beta: backend profile rules.

No AMD hardware is claimed anywhere here.  These pin the six
profiles, the disabled/experimental model set, reduced AMD 8 GB
sizes, ROCm error classification and Nvidia regression.
"""
import os
import sys
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
IDS = ("8gb", "12gb", "16gb", "amd-8gb", "amd-12gb", "amd-16gb")


class BetaProfileTests(unittest.TestCase):
    def test_six_clean_names_and_legacy_ids(self):
        self.assertEqual([w.profile_display_name(i) for i in IDS],
                         ["Nvidia 8 GB", "Nvidia 12 GB", "Nvidia 16 GB",
                          "AMD 8 GB", "AMD 12 GB", "AMD 16 GB"])
        self.assertEqual(w._profile_id("nope"), "8gb")
        self.assertEqual(w._profile_id(" AMD-16GB "), "amd-16gb")
        for profile in IDS:
            self.assertTrue(w._profile_note(profile).startswith(
                w.profile_display_name(profile)))
        self.assertIn("untested on real AMD hardware",
                      w._profile_note("amd-16gb"))

    def test_env_profile_all_six(self):
        for profile in IDS:
            with mock.patch.dict(os.environ,
                                 {"WALLPAPER_PROFILE": profile}):
                self.assertEqual(w._load_profile(), profile)
        with mock.patch.dict(os.environ, {"WALLPAPER_PROFILE": "amd-99gb"}):
            self.assertIn(w._load_profile(), w.PROFILE_IDS)

    def test_wallpaper_order_defaults_and_disabled(self):
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["amd-16gb"],
                         ("qwen_v2_training_prompt", "qwen_outpaint",
                          "qwen_v1_zoom_out", "q6_k"))
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["amd-12gb"], ("q3_k_s",))
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["amd-8gb"], ())
        self.assertIsNone(w.DEFAULT_WALLPAPER_MODEL["amd-8gb"])
        # Nvidia order is the stable order, Q8 included.
        self.assertIn("q8_0", w.WALLPAPER_MODEL_ORDER["16gb"])
        with self.assertRaises(ValueError) as caught:
            w.resolve_wallpaper_model(None, "amd-8gb", {})
        self.assertIn("AMD 8 GB", str(caught.exception))

    def test_model_pack_gates(self):
        packs = w.MODEL_PACKS
        self.assertEqual(packs["qwen_outpaint"]["profiles"],
                         ["16gb", "amd-16gb"])
        fill = {k: v["profiles"] for k, v in packs.items()
                if "fill" in k.lower()}
        for profiles in fill.values():
            self.assertNotIn("amd-8gb", profiles)
        q8 = [v for k, v in packs.items() if "q8" in k.lower()]
        for pack in q8:
            self.assertFalse(any(p.startswith("amd-")
                                 for p in pack["profiles"]))
        for key in ("flux2_klein_4b",):
            self.assertIn(packs[key]["profiles"], (None, list(IDS)))

    def test_amd8_reduced_klein_and_upscale_cap(self):
        self.assertEqual(w._klein_edit_megapixels("standard", "amd-8gb"), 0.6)
        self.assertEqual(w._klein_edit_megapixels("standard", "8gb"), 1.0)
        amd = w.create_size_plan("square", "amd-8gb")
        safe = w.create_size_plan("square", "8gb", "safe")
        self.assertEqual(amd["native"], safe["native"])
        with self.assertRaises(ValueError):
            w.upscale_plan((3000, 3000), "2", profile="amd-8gb")
        self.assertTrue(w.upscale_plan((3000, 3000), "2", profile="8gb"))
        with self.assertRaises(ValueError) as caught:
            w.resolve_mask_model(None, "amd-8gb", {})
        self.assertIn("AMD 8 GB", str(caught.exception))

    def test_rocm_oom_and_crashes(self):
        for text in ("HIP out of memory", "torch.OutOfMemoryError",
                     "torch.cuda.OutOfMemoryError", "hipErrorOutOfMemory",
                     "CUDA out of memory"):
            self.assertTrue(w.is_oom(RuntimeError(text)), text)
        for text in ("Memory access fault by GPU", "hipErrorIllegalAddress",
                     "HIPBLAS_STATUS_INVALID_VALUE",
                     "invalid value encountered in cast",
                     "a room with zoom and bloom", "Unknown model architecture!"):
            self.assertFalse(w.is_oom(RuntimeError(text)), text)
        self.assertIn("dynamic-vram", w._gpu_error_note("HIP out of memory"))
        self.assertIn("crash", w._gpu_error_note("Memory access fault by GPU"))
        self.assertFalse(w.is_oom(RuntimeError(
            w._gpu_error_note("Memory access fault by GPU"))))

    def test_fingerprint_and_identity_fields(self):
        a = w._config_fingerprint({"comfy_build": "ComfyUI_windows_portable_amd"},
                                  "amd-16gb")
        b = w._config_fingerprint({"comfy_build": "ComfyUI_windows_portable_nvidia"},
                                  "amd-16gb")
        c = w._config_fingerprint({"comfy_build": "ComfyUI_windows_portable_amd"},
                                  "16gb")
        self.assertNotEqual(a, b)
        self.assertNotEqual(a, c)
        src = (ROOT / "app/wallpaper_app.py").read_text()
        for field in ("profile_display", "gpu_vendor", "vram_tier"):
            self.assertIn(field, src)
        self.assertNotIn('"profile": "16gb"', src)

    def test_docs_and_beta_honesty(self):
        readme = (ROOT / "README.md").read_text()
        notes = (ROOT / "CHANGELOG.md").read_text()
        for text in (readme, notes):
            self.assertIn("1.6-beta.1", text)
            self.assertIn("1.7-beta.1", text)
            self.assertIn("untested on real AMD hardware", text)
        self.assertIn("RX 7600", readme)
        self.assertIn("fresh folder", readme)
        build = (ROOT / "windows/build.sh").read_text()
        self.assertIn('VERSION="1.7-beta.1"', build)
        self.assertIn("packages", build)
        self.assertNotIn('your_files/PanGen-Setup.exe"', build)
        self.assertNotIn('your_files/PanGen.zip"', build)

    def test_17_qwen_edit_decision_and_caps(self):
        self.assertEqual(w.VERSION, "1.7-beta.1")
        self.assertEqual([r["key"] for r in w.edit_models("amd-16gb", cfg={})],
                         ["qwen_edit", "klein_edit"])
        self.assertEqual(w.edit_models("amd-16gb", cfg={})[0]["plans"]["edit"]["standard"]["resolution"], 1536)
        self.assertEqual(w.edit_models("amd-16gb", cfg={})[0]["plans"]["edit"]["safe"]["resolution"], 992)
        self.assertIn("untested", w.edit_models("amd-16gb", cfg={})[0]["note"])
        for profile in ("amd-12gb", "amd-8gb"):
            self.assertEqual([r["key"] for r in w.edit_models(profile, cfg={})],
                             ["klein_edit"])
        with self.assertRaisesRegex(ValueError, "ROCm"):
            w.resolve_edit_model("qwen_edit", "edit", "amd-12gb", {})
        self.assertEqual(w.MODEL_PACKS["qwen_edit"]["profiles"], ["12gb"])
        # AMD 8 GB 32 MP cap on state route too
        with self.assertRaises(ValueError):
            w.upscale_plan((3000, 3000), "2", state=True, profile="amd-8gb")
        self.assertTrue(w.upscale_plan((3000, 3000), "2", state=True, profile="amd-16gb"))
        # clean names, internal IDs
        labels = {k: v.get("label") for k, v in w.WALLPAPER_MODELS.items()} if hasattr(w, "WALLPAPER_MODELS") else {}
        src = (ROOT / "app/wallpaper_app.py").read_text()
        for text in ("Qwen v2 · Original", "Qwen v1 · Big zoom-out (test)",
                     "qwen_v2_training_prompt"):
            self.assertIn(text, src)


if __name__ == "__main__":
    unittest.main()
