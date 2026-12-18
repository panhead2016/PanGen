"""PanGen 1.5.1: Setup finds the install, cleaner model names.

Detection itself is native (windows/InstallDetection.cs, tested for
real in windows/tests).  Here: the rename is display only -- route
IDs, filename tokens and prompt bytes pinned literally -- the honest
notes, and no actual names anywhere in the shipped source.
"""
import re
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
TRIGGER = ("Outpaint the image: replace the solid gray areas with a "
           "seamless continuation of the scene, keeping the existing "
           "picture unchanged.")


class CleanModelNameTests(unittest.TestCase):
    def test_labels_clean_ids_and_tokens_unchanged(self):
        defs = w.WALLPAPER_MODEL_DEFS
        self.assertEqual(defs["qwen_v2_training_prompt"]["label"],
                         "Qwen v2 \u00b7 Recommended — staged whole-scene")
        self.assertEqual(defs["qwen_outpaint"]["label"],
                         "Qwen v2 · Original — staged whole-scene (v7)")
        self.assertEqual(
            defs["qwen_v1_zoom_out"]["label"],
            "Qwen v1 · Big zoom-out (test) — older LoRA for very large extensions")
        # The window shows the prefix before the dash.
        self.assertEqual(
            [defs[k]["label"].split(" — ")[0] for k in
             ("qwen_v2_training_prompt", "qwen_outpaint", "qwen_v1_zoom_out")],
            ["Qwen v2 · Recommended", "Qwen v2 · Original", "Qwen v1 · Big zoom-out (test)"])
        self.assertIn("ausboss's training format",
                      defs["qwen_v2_training_prompt"]["note"])
        self.assertEqual(w.QWEN_VARIANT_KEYS,
                         {"current": "qwen_outpaint",
                          "training": "qwen_v2_training_prompt",
                          "v1": "qwen_v1_zoom_out"})
        self.assertEqual(
            {k: (defs[k]["qwen_variant"], defs[k]["prompt_route"],
                 defs[k]["filename_token"], defs[k]["size_table"])
             for k in w.QWEN_VARIANT_KEYS.values()},
            {"qwen_outpaint": ("current", "current", "qwen-current", "qwen"),
             "qwen_v2_training_prompt": ("training", "training",
                                         "qwen-training-prompt", "qwen"),
             "qwen_v1_zoom_out": ("v1", "training", "qwen-v1-zoom-out",
                                  "qwen_v1")})
        self.assertEqual(w.DEFAULT_WALLPAPER_MODEL["16gb"],
                         "qwen_v2_training_prompt")
        # Klein / Fill / upscalers keep their recognizable names.
        self.assertTrue(defs["q6_k"]["label"].startswith("FLUX.1 Fill Q6_K"))
        self.assertEqual(w.MODEL_PACKS["qwen_outpaint"]["label"],
                         "Qwen 2.1 Outpaint")
        self.assertIn("Qwen v2 · Original fallback",
                      w.MODEL_PACKS["qwen_outpaint"]["description"])

    def test_prompt_bytes_unchanged(self):
        self.assertEqual(w.QWEN_TRIGGER, TRIGGER)
        # Default route: trigger alone, then Scene: verbatim.
        self.assertEqual(w.qwen_training_prompt(""), TRIGGER)
        self.assertEqual(w.qwen_training_prompt(w.BACKGROUND_PROMPT), TRIGGER)
        self.assertEqual(w.qwen_training_prompt("  quiet dock, lake\n"),
                         TRIGGER + " Scene: quiet dock, lake")
        self.assertEqual(w.qwen_prompt_for_variant("x", "training"),
                         TRIGGER + " Scene: x")
        self.assertEqual(w.qwen_prompt_for_variant("x", "v1"),
                         TRIGGER + " Scene: x")
        # Original: the long PanGen prompt, edge completion included.
        original = w.qwen_prompt_for_variant("quiet dock", "current")
        self.assertTrue(original.startswith(TRIGGER + " Scene: quiet dock. "))
        self.assertIn("Continue anything cut off by an edge", original)
        self.assertTrue(original.endswith(
            "no new or duplicated people, faces, hands, objects or buildings."))
        self.assertEqual(original,
                         TRIGGER + " Scene: quiet dock. " + w.EDGE_COMPLETION)

    def test_remembered_and_rerun_resolve_by_id_not_label(self):
        native = (ROOT / "windows/NativeLogic.cs").read_text()
        # Remembered model: the saved settings carry the key, and the
        # picker judges keys, never label text.
        self.assertIn('NativeJson.Str(m, "key") == key', native)
        self.assertIn('"qwen_v2_training_prompt"', native)
        app = (ROOT / "windows/NativeApp.cs").read_text()
        # E1 prompt card says Default / Training prompt (the picked
        # mockup); the model name stays clean Qwen v2.
        self.assertNotIn("Qwen v2 · Training prompt", app)
        self.assertIn(': isDefault ? "Training prompt"', app)  # F1b: open says Editing below
        self.assertNotIn("Training prompt",
                         (ROOT / "windows/NativeDialogs.cs").read_text())

    def test_notes_and_setup_detection_contract(self):
        notes = (ROOT / "CHANGELOG.md").read_text()
        self.assertIn("## 1.5.1 — Setup remembers where it lives", notes)
        self.assertIn("Qwen v2 · Training prompt is now just Qwen v2 — "
                      "same route, cleaner name", notes)
        self.assertIn("first true updater jump test", notes)
        self.assertIn("custom folder on C: is remembered", notes)
        self.assertIn("AMD beta", notes)
        detection = (ROOT / "windows/InstallDetection.cs").read_text()
        installer = (ROOT / "windows/Installer.cs").read_text()
        common = (ROOT / "windows/Common.cs").read_text()
        self.assertIn("InstallLocation", detection)
        self.assertIn("Install.Registered()", installer)
        self.assertIn("OpenSubKey", common)  # read-only detection
        self.assertIn("_folderRefused", installer)

    def test_no_actual_names_in_shipped_source(self):
        names = re.compile(r"\b(" + "Dal" + "ton|" + "Ti" + "m|"
                           + "Gro" + r"ves)\b", re.IGNORECASE)
        shipped = [ROOT / "app/wallpaper_app.py", ROOT / "README.md",
                   ROOT / "CHANGELOG.md"]
        shipped += sorted(ROOT.glob("*.bat")) + sorted(ROOT.glob("*.ps1"))
        shipped += sorted((ROOT / "tests").glob("*.py"))
        shipped += sorted((ROOT / "windows").glob("*.cs"))
        shipped += sorted((ROOT / "windows/tests").glob("*.cs"))
        shipped += [ROOT / "windows/build.sh",
                    ROOT / "windows/LocalGenerator.csproj"]
        for path in shipped:
            self.assertIsNone(names.search(path.read_text()), str(path))


if __name__ == "__main__":
    unittest.main()
