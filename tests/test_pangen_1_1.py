"""PanGen 1.1 default-route and compatibility tests.

Fakes prove wiring only. Training prompt's quality evidence is the
real-GPU 1.0 hard tests; nothing here claims a 1.1 GPU run.
"""
import base64
import io
import json
import sys
import tempfile
import threading
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image  # noqa: E402
import wallpaper_app as w  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]


def sparse(path, size):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "wb") as stream:
        stream.truncate(size)


def install_pack(comfy, key, omit=()):
    for spec in w.MODEL_PACKS[key]["files"]:
        if spec["name"] not in omit:
            sparse(comfy / "models" / spec["folder"] / spec["name"],
                   spec["minimum_bytes"])


class PanGen11Tests(unittest.TestCase):
    def temp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        return Path(tmp.name)

    def patch(self, name, value):
        old = getattr(w, name)
        setattr(w, name, value)
        self.addCleanup(setattr, w, name, old)

    def cfg(self):
        root = self.temp()
        (root / "models").mkdir()
        return root, {"comfy_dir": str(root)}

    def test_default_labels_stable_ids_and_fallbacks(self):
        self.assertEqual(w.VERSION, "2.2.15")
        self.assertEqual(w.DEFAULT_WALLPAPER_MODEL["16gb"],
                         "qwen_v2_training_prompt")
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["16gb"][:4],
                         ("qwen_v2_training_prompt", "qwen_v2_single_pass",
                          "qwen_outpaint", "qwen_v1_zoom_out"))
        self.assertEqual(w.QWEN_VARIANT_KEYS,
                         {"current": "qwen_outpaint",
                          "training": "qwen_v2_training_prompt",
                          "v1": "qwen_v1_zoom_out"})
        self.assertTrue(w.WALLPAPER_MODEL_DEFS[
            "qwen_v2_training_prompt"]["label"].startswith(
                "Qwen v2 · Recommended —"))
        self.assertTrue(w.WALLPAPER_MODEL_DEFS[
            "qwen_outpaint"]["label"].startswith(
                "Qwen v2 · Original —"))

        comfy, cfg = self.cfg()
        install_pack(comfy, "qwen_outpaint")
        install_pack(comfy, "flux_fill_q6_k")
        self.assertEqual(w.default_wallpaper_model_key("16gb", cfg),
                         "qwen_v2_training_prompt")
        self.assertEqual(w.resolve_wallpaper_model(None, "16gb", cfg)["key"],
                         "qwen_v2_training_prompt")
        self.assertEqual(w.resolve_wallpaper_model(
            "qwen_outpaint", "16gb", cfg)["qwen_variant"], "current")

        # A partial v2 LoRA makes both v2 wordings unavailable; FLUX is
        # the truthful default even though v1 is complete.
        lora = comfy / "models/loras" / w.QWEN_FILES["lora"]
        sparse(lora, 100)
        options = {m["key"]: m for m in w.wallpaper_models("16gb", cfg)}
        self.assertFalse(options["qwen_v2_training_prompt"]["installed"])
        self.assertFalse(options["qwen_outpaint"]["installed"])
        self.assertEqual(w.default_wallpaper_model_key("16gb", cfg), "q6_k")

        for profile in ("12gb", "8gb"):
            self.assertEqual(w.DEFAULT_WALLPAPER_MODEL[profile], "q3_k_s")
            # FLUX everywhere except the Full-frame engine's own
            # row, which 2.1.0 adds to 12GB only.
            self.assertTrue(all(m["engine"] == "flux"
                                for m in w.wallpaper_models(profile, cfg)
                                if m["key"] != "qwen_full_frame"))

    def test_auto_omitted_model_executes_training_and_records_it(self):
        comfy, cfg = self.cfg()
        install_pack(comfy, "qwen_outpaint")
        root = self.temp()
        self.patch("ACTIVE_PROFILE", "16gb")
        self.patch("PRESETS", w.PROFILES["16gb"]["presets"])
        self.patch("OUTPUT_DIR", root / "output")
        self.patch("APP_DATA_DIR", root / "data")
        self.patch("install_config", lambda: cfg)
        self.patch("installed_modes",
                   lambda cfg=None: {"wallpaper": True, "logo_general": True})
        calls = []

        def generate(source, preset, mode, prompt, seed, steps, ultra,
                     progress, model=None, cancel_event=None, state_out=None, placement_spec=None):
            calls.append((preset, mode, prompt, seed, steps, model["key"]))
            progress(f"{model['label']}: fake stage",
                     {"model_key": model["key"], "stage_current": 1,
                      "stage_total": 1})
            return Image.new("RGB", (40, 30)), {
                "preset": preset, "mode": mode, "model": model["label"],
                "model_label": model["label"], "model_key": model["key"],
                "model_files": w.qwen_files_for(model=model),
                "qwen_variant": model["qwen_variant"],
                "prompt_route": "training", "prompt_sent": prompt,
                "passes": 1, "outpaint_passes": 1,
                "native_generation_resolution": [2496, 704],
                "final_file_resolution": [40, 30]}

        self.patch("generate_qwen_one", generate)
        job = "pangen11-auto"
        w.JOBS[job] = {"status": "running", "results": []}
        w.CANCEL_EVENTS[job] = threading.Event()
        self.addCleanup(w.JOBS.pop, job, None)
        self.addCleanup(w.CANCEL_EVENTS.pop, job, None)
        buf = io.BytesIO()
        Image.new("RGB", (20, 30)).save(buf, "PNG")
        w._unified_worker(job, {
            "image_base64": base64.b64encode(buf.getvalue()).decode(),
            "action": "auto", "output": "auto", "batch": True,
            "prompt": "extend this photo to ultrawide",
            "seed": 7, "attempts": 1, "source_name": "Photo.jpg",
            "settings": {"action": "auto", "output": "ultrawide"}})
        self.assertEqual(w.JOBS[job]["status"], "done", w.JOBS[job])
        self.assertEqual(calls[0][0], "ultrawide")
        self.assertEqual(calls[0][-1], "qwen_v2_training_prompt")
        self.assertEqual(calls[0][2],
                         w.QWEN_TRIGGER + " Scene: extend this photo to ultrawide")
        result = w.JOBS[job]["results"][0]
        self.assertIn("qwen-training-prompt", result["file"])
        sidecar = json.loads(
            w._sidecar_file(result["result_id"]).read_text())
        self.assertEqual((sidecar["version"], sidecar["model_key"]),
                         ("2.2.15", "qwen_v2_training_prompt"))
        entry = w.load_history()[0]
        self.assertEqual((entry["version"], entry["model_key"],
                          entry["settings"]["model"]),
                         ("2.2.15", "qwen_v2_training_prompt",
                          "qwen_v2_training_prompt"))

    def test_old_history_version_and_route_are_not_rewritten(self):
        data = self.temp()
        data.mkdir(exist_ok=True)
        old = {"id": "old", "file": "old.png", "version": "1.0",
               "app_version": "1.0", "model_key": "qwen_outpaint",
               "model": "Qwen v2 · Current — staged whole-scene (v7)",
               "settings": {"model": "qwen_outpaint"}}
        (data / "history.json").write_text(json.dumps([old]))
        w.record_history({"file": "new.png", "kind": "extend",
                          "model_key": "qwen_v2_training_prompt"},
                         {}, data_dir=data)
        entries = json.loads((data / "history.json").read_text())
        self.assertEqual(entries[0]["version"], "2.2.15")
        self.assertEqual(entries[1], old)

    def test_about_copy_has_no_actual_name(self):
        src = (ROOT / "windows/NativeDialogs.cs").read_text()
        about = src.split("string about =", 1)[1].split(
            "var text = NativeUi.Box", 1)[0]
        self.assertIn("panhead2016", about)
        self.assertIn("Panhead Industries", about)
        self.assertIn("several lefts too", about)
        self.assertIn("No pans were harmed", about)
        for name in ("Dal"+"ton", "Gro"+"ves"):
            self.assertNotIn(name, about)


if __name__ == "__main__":
    unittest.main()
