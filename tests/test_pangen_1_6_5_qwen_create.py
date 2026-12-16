"""PanGen 1.6.5: Qwen Create beside Klein (fast).

Create gets the same visible picker as Edit, remembered separately:
Qwen default on 16GB when installed, Klein fallback/fast, 12GB
explicit Qwen at the reduced budget, 8GB Klein only, no silent
substitution, prompt verbatim, official base template recipe
(25 steps, CFG 1, euler/simple, no LoRA/reference/enhancer),
exact final PNG sizes, History/Rerun exact model.
"""

import json
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w  # noqa: E402


def _cfg(tmp, present=()):
    comfy = Path(tmp) / "comfy"
    for pack in w.MODEL_PACKS.values():
        for spec in pack["files"]:
            if spec["name"] in present:
                path = comfy / "models" / spec["folder"] / spec["name"]
                path.parent.mkdir(parents=True, exist_ok=True)
                with open(path, "wb") as fh:
                    fh.truncate(spec["minimum_bytes"])
    return {"comfy_dir": str(comfy)}


QWEN_TRIO = [w.QWEN_FILES[r] for r in ("unet", "clip", "vae")]
KLEIN_TRIO = list(w.KLEIN_FILES.values())


class PlanTests(unittest.TestCase):
    def test_qwen_sizes_steps(self):
        plan = w.create_model_plan("square", "qwen_edit", "16gb")
        self.assertEqual((plan["native"], plan["final"], plan["steps"]),
                         ([1536, 1536], [1536, 1536], 25))
        plan = w.create_model_plan("iphone", "qwen_edit", "16gb")
        self.assertEqual(plan["final"], [1320, 2860])
        self.assertEqual(plan["native"], [1056, 2272])
        self.assertTrue(all(v % 32 == 0 for v in plan["native"]))
        plan = w.create_model_plan("square", "qwen_edit", "12gb")
        self.assertEqual(plan["native"], [992, 992])
        plan = w.create_model_plan("square", "qwen_edit", "12gb", "safe")
        self.assertEqual(plan["native"], [768, 768])
        with self.assertRaises(ValueError):
            w.create_model_plan("square", "qwen_edit", "8gb")

    def test_klein_plan_unchanged(self):
        plan = w.create_model_plan("iphone", "klein_edit", "16gb")
        self.assertEqual((plan["native"], plan["steps"]), ([960, 2080], 4))


class ResolverTests(unittest.TestCase):
    def test_defaults(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _cfg(tmp, QWEN_TRIO + KLEIN_TRIO)
            self.assertEqual(w.default_create_model_key("16gb", cfg),
                             "qwen_edit")
            self.assertEqual(w.default_create_model_key("12gb", cfg),
                             "klein_edit")
            self.assertEqual(w.default_create_model_key("8gb", cfg),
                             "klein_edit")
            rows = w.edit_models("16gb", cfg)
            self.assertTrue(next(r for r in rows
                                 if r["key"] == "qwen_edit")["default_create"])
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _cfg(tmp, KLEIN_TRIO)
            self.assertEqual(w.default_create_model_key("16gb", cfg),
                             "klein_edit")

    def test_explicit_missing_qwen_refuses_no_swap(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _cfg(tmp, KLEIN_TRIO)
            with self.assertRaises(ValueError) as ctx:
                w.resolve_create_model("qwen_edit", "16gb", cfg)
            self.assertIn("will not quietly use Klein", str(ctx.exception))
            with self.assertRaises(ValueError):
                w.resolve_create_model("qwen_edit", "8gb", cfg)
            with self.assertRaises(ValueError):
                w.resolve_create_model("nope", "16gb", cfg)


class WorkflowTests(unittest.TestCase):
    def test_golden_graph(self):
        wf = w.build_qwen_create_workflow("a cat, exactly", 42, (1056, 2272))
        text = json.dumps(wf)
        self.assertNotIn("Lora", text)
        self.assertNotIn("LoadImage", text)
        self.assertNotIn("images.image_1", text)
        self.assertEqual(wf["5"]["inputs"]["prompt"], "a cat, exactly")
        self.assertEqual(wf["5"]["inputs"]["negative_prompt"], "")
        self.assertEqual(wf["6"]["inputs"]["width"], 1056)
        sampler = wf["7"]["inputs"]
        self.assertEqual((sampler["steps"], sampler["cfg"],
                          sampler["sampler_name"], sampler["scheduler"],
                          sampler["denoise"], sampler["seed"]),
                         (25, 1.0, "euler", "simple", 1.0, 42))


class RouteAndHistoryTests(unittest.TestCase):
    def test_route_names_model_and_plan(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            cfg = _cfg(tmp, QWEN_TRIO + KLEIN_TRIO)
            route = w.decide_route(False, "create", "iphone", "a cat",
                                   options={}, profile="16gb", cfg=cfg)
            self.assertEqual(route["create_model_key"], "qwen_edit")
            self.assertIn("Create with Qwen", route["note"])
            route = w.decide_route(
                False, "create", "square", "a cat",
                options={"create_model": "klein_edit"},
                profile="16gb", cfg=cfg)
            self.assertEqual(route["create_model_key"], "klein_edit")
            self.assertIn("FLUX.2 Klein", route["note"])

    def test_history_settings_exact_model(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            info = {"file": "create-square-standard-qwen-seed1.png",
                    "kind": "create", "output": "square", "seed": 1,
                    "create_model_key": "qwen_edit",
                    "create_model_label": "Qwen",
                    "prompt": "a cat"}
            entry = w.record_history(info, {"prompt": "a cat",
                                            "settings": {"action": "create"}},
                                     data_dir=tmp)
            self.assertEqual(entry["settings"]["create_model"], "qwen_edit")
            self.assertEqual(entry["create_model_key"], "qwen_edit")
            clean = w._clean_settings({"create_model": "klein_edit"})
            self.assertEqual(clean["create_model"], "klein_edit")
            self.assertNotIn("create_model",
                             w._clean_settings({"create_model": "bogus"}))


if __name__ == "__main__":
    unittest.main()
