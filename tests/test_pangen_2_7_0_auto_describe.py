"""PanGen 2.2.0: Auto-describe.

The acceptance bar, in the user's words: "I just want it to be
able to extend correctly."  Out of the box that means: default engine
(Qwen staged outpaint), blank prompt box, drop a photo -> a
correct extension, no prompt craft.  These tests pin the contract
that makes that work:

* a blank Wallpaper prompt is captioned locally (the Qwen3-VL
  already on disk, through ComfyUI's core Generate Text + Save
  Text nodes) and the caption becomes the job's prompt BEFORE each
  engine's own prompt handling, so every engine -- the default
  Qwen route included -- consumes it exactly like typed text;
* a typed prompt is never captioned over;
* a caption that cannot be produced never fails the job: the old
  blank behaviour runs and a plain note lands on the result;
* the Settings toggle (app-data file) turns it off, default on;
* the caption graph follows the same V3 autogrow contract the
  2.1.2 Ideogram fix established (flat dotted key on V2, plain
  link on the older node), greedy decoding, Save Text tail.

No GPU is involved: the caption runner and the generators are
faked, and the real-hardware proof is the user dropping a photo
with an empty prompt box on the default engine.
"""
import base64
import io
import json
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402

CAPTION = ("A woman with long blonde hair wearing a yellow sundress "
           "sits at a diner counter holding a lemon pie, a vintage "
           "1950s diner kitchen behind her, cream beadboard "
           "wainscoting at the left edge and a checkered floor at "
           "the right, warm soft light, photorealistic")


def _photo(size=(640, 360)):
    return Image.new("RGB", size, (120, 110, 100))


class CaptionWorkflowTests(unittest.TestCase):
    def test_v2_graph_uses_the_autogrow_dotted_key(self):
        graph = w.build_caption_workflow("cap.png", "TextGenerateV2")
        self.assertEqual(graph["1"]["class_type"], "CLIPLoader")
        self.assertEqual(graph["1"]["inputs"]["clip_name"],
                         w.CAPTION_MODEL_FILE)
        self.assertEqual(graph["1"]["inputs"]["type"], "ideogram4")
        # No LoRA anywhere: the base instruct model answers.
        self.assertNotIn("LoraLoader",
                         [n["class_type"] for n in graph.values()])
        gen = graph["3"]
        self.assertEqual(gen["class_type"], "TextGenerateV2")
        # The 2.1.2 crash shape must never come back: no plain
        # "images" link, the photo rides the dotted slot key.
        self.assertNotIn("images", gen["inputs"])
        self.assertNotIn("image", gen["inputs"])
        self.assertEqual(gen["inputs"]["images.image1"], ["2", 0])
        self.assertEqual(gen["inputs"]["clip"], ["1", 0])
        self.assertEqual(gen["inputs"]["sampling_mode"], "off")
        self.assertEqual(gen["inputs"]["prompt"], w.CAPTION_INSTRUCTION)
        save = graph["4"]
        self.assertEqual(save["class_type"], "SaveText")
        self.assertEqual(save["inputs"]["text"], ["3", 0])
        self.assertEqual(save["inputs"]["format"], "txt")

    def test_v1_graph_uses_the_plain_image_link(self):
        graph = w.build_caption_workflow("cap.png", "TextGenerate")
        gen = graph["3"]
        self.assertEqual(gen["class_type"], "TextGenerate")
        self.assertEqual(gen["inputs"]["image"], ["2", 0])
        self.assertNotIn("images.image1", gen["inputs"])
        self.assertEqual(gen["inputs"]["sampling_mode"], "off")

    def test_instruction_targets_the_whole_picture(self):
        text = w.CAPTION_INSTRUCTION.lower()
        for word in ("subject", "clothing", "pose", "setting",
                     "left and right edges", "lighting",
                     "photorealistic", "only what is actually visible"):
            self.assertIn(word, text)

    def test_caption_model_is_the_on_disk_qwen3vl(self):
        self.assertEqual(w.CAPTION_MODEL_FILE,
                         "qwen3vl_8b_int8_convrot.safetensors")
        spec = w._caption_file_spec()
        self.assertIsNotNone(spec)
        self.assertEqual(spec["folder"], "text_encoders")


class CleanCaptionTests(unittest.TestCase):
    def test_plain_prose_passes_through(self):
        self.assertEqual(w._clean_caption(CAPTION), CAPTION)

    def test_fences_whitespace_and_quotes_are_cleaned(self):
        messy = "```\n  A   woman at a counter,\n warm light.  \n```"
        self.assertEqual(w._clean_caption(messy),
                         "A woman at a counter, warm light.")
        self.assertEqual(w._clean_caption('"A cat on a mat."'),
                         "A cat on a mat.")

    def test_empty_and_tiny_answers_are_unusable(self):
        self.assertEqual(w._clean_caption(""), "")
        self.assertEqual(w._clean_caption("  \n "), "")
        self.assertEqual(w._clean_caption("ok"), "")

    def test_long_answers_are_cut_at_a_sentence(self):
        long = ("Sentence one is here. " * 100).strip()
        out = w._clean_caption(long)
        self.assertLessEqual(len(out), 1600)
        self.assertTrue(out.endswith("."))


class ToggleTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.dir = Path(self.tmp.name)

    def _write(self, text):
        (self.dir / w.AUTO_DESCRIBE_FILENAME).write_text(
            text, encoding="utf-8")

    def test_absent_file_means_on(self):
        self.assertTrue(w._auto_describe_enabled(self.dir))

    def test_saved_off_and_on_are_honoured(self):
        self._write(json.dumps({"auto_describe": False}))
        self.assertFalse(w._auto_describe_enabled(self.dir))
        self._write(json.dumps({"auto_describe": True}))
        self.assertTrue(w._auto_describe_enabled(self.dir))

    def test_damaged_file_means_on_never_silent_off(self):
        self._write("not json {")
        self.assertTrue(w._auto_describe_enabled(self.dir))
        self._write(json.dumps({"auto_describe": "no"}))
        self.assertTrue(w._auto_describe_enabled(self.dir))


class RunComfyTextTests(unittest.TestCase):
    def _fake_requests(self, entry):
        def fake(url, payload=None, timeout=None):
            if url.endswith("/prompt"):
                return {"prompt_id": "cap-1"}
            if "/history/" in url:
                return {"cap-1": entry}
            raise AssertionError(url)
        return fake

    def test_returns_the_save_text_paragraph(self):
        entry = {"status": {"status_str": "success", "completed": True},
                 "outputs": {"4": {"text": [CAPTION], "files": []}}}
        with mock.patch.object(w, "_request_json",
                               side_effect=self._fake_requests(entry)):
            self.assertEqual(w.run_comfy_text({"3": {}}), CAPTION)

    def test_error_status_raises_comfy_error(self):
        entry = {"status": {"status_str": "error",
                            "messages": [["execution_error", {
                                "node_type": "TextGenerateV2",
                                "exception_message": "boom"}]]},
                 "outputs": {}}
        with mock.patch.object(w, "_request_json",
                               side_effect=self._fake_requests(entry)):
            with self.assertRaises(w.ComfyError):
                w.run_comfy_text({"3": {}})

    def test_cancel_before_start_raises_cancelled(self):
        event = threading.Event(); event.set()
        with self.assertRaises(w.GenerationCancelled):
            w.run_comfy_text({"3": {}}, cancel_event=event)


class AutoDescribeUnitTests(unittest.TestCase):
    def setUp(self):
        w._caption_cache.clear()
        self.addCleanup(w._caption_cache.clear)

    def _run(self, **patches):
        base = {
            "_caption_model_installed": lambda: True,
            "_caption_node_class": lambda: "TextGenerateV2",
            "upload_image": lambda img, name: name,
            "run_comfy_text": lambda workflow, cancel_event=None: CAPTION,
        }
        base.update(patches)
        ctx = [mock.patch.object(w, name, fn) for name, fn in base.items()]
        for c in ctx:
            c.start(); self.addCleanup(c.stop)
        return w.auto_describe(_photo(), lambda *a, **k: None)

    def test_success_returns_the_caption(self):
        caption, note = self._run()
        self.assertEqual(caption, CAPTION)
        self.assertIsNone(note)

    def test_second_identical_photo_is_cached(self):
        calls = []
        caption, _ = self._run(run_comfy_text=(
            lambda workflow, cancel_event=None:
            calls.append(1) or CAPTION))
        again, _ = w.auto_describe(_photo(), lambda *a, **k: None)
        self.assertEqual(again, caption)
        self.assertEqual(len(calls), 1)

    def test_missing_model_is_a_plain_note_not_a_failure(self):
        caption, note = self._run(_caption_model_installed=lambda: False)
        self.assertIsNone(caption)
        self.assertIn("not installed", note)
        self.assertIn("empty prompt", note)

    def test_missing_node_is_a_plain_note(self):
        caption, note = self._run(_caption_node_class=lambda: None)
        self.assertIsNone(caption)
        self.assertIn("Generate Text node", note)

    def test_runner_failure_is_a_plain_note(self):
        def boom(workflow, cancel_event=None):
            raise w.ComfyError("node exploded")
        caption, note = self._run(run_comfy_text=boom)
        self.assertIsNone(caption)
        self.assertIn("could not describe this photo", note)
        self.assertIn("empty prompt", note)

    def test_unusable_text_is_a_plain_note(self):
        caption, note = self._run(
            run_comfy_text=lambda workflow, cancel_event=None: "  ")
        self.assertIsNone(caption)
        self.assertIn("no usable description", note)

    def test_cancel_still_cancels(self):
        def cancel(workflow, cancel_event=None):
            raise w.GenerationCancelled("Cancelled.")
        with self.assertRaises(w.GenerationCancelled):
            self._run(run_comfy_text=cancel)


ENGINES = {
    # engine -> (generator attribute, model key)
    "qwen": ("generate_qwen_one", "qwen_outpaint"),
    "flux_fill": ("generate_fill_one", "flux_fill"),
    "klein9b": ("generate_klein9b_one", "flux2_klein_9b"),
    "krea2": ("generate_krea2_one", "krea2_turbo"),
    "ideogram": ("generate_ideogram_one", "ideogram_46"),
    "moss": ("generate_moss_one", "moss_anypaint"),
    "full_frame": ("generate_fullframe_one", "qwen_full_frame"),
}


class WorkerRouteTests(unittest.TestCase):
    """_job_worker with faked generators and a faked captioner:
    the dispatch contract for every engine."""

    def _drive(self, engine, prompt, describe=None, toggle_off=False):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        gen_attr, model_key = ENGINES[engine]
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "ACTIVE_PROFILE", "PRESETS",
                "resolve_wallpaper_model", "installed_modes", gen_attr,
                "auto_describe")
        old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        root = Path(tmp.name)
        w.OUTPUT_DIR = root / "out"
        w.APP_DATA_DIR = root / "app-data"
        w.APP_DATA_DIR.mkdir(parents=True)
        if toggle_off:
            (w.APP_DATA_DIR / w.AUTO_DESCRIBE_FILENAME).write_text(
                json.dumps({"auto_describe": False}), encoding="utf-8")
        w.ACTIVE_PROFILE, w.PRESETS = "16gb", w.PRESETS_16GB
        w.resolve_wallpaper_model = lambda key=None, *a, **kw: {
            "key": model_key, "engine": engine, "label": "Fake",
            "qwen_variant": "current",
            "installed": True, "installer_toggle": "Fake pack"}
        w.installed_modes = lambda cfg=None: {"wallpaper": True}
        seen = {}

        def fake_generate(source, preset, mode, gen_prompt, *args, **kw):
            seen["prompt"] = gen_prompt
            return Image.new("RGB", (64, 64)), {
                "preset": preset, "mode": mode,
                "native_generation_resolution": [64, 64],
                "final_file_resolution": [64, 64], "outpaint_passes": 1,
                "model_key": model_key}

        setattr(w, gen_attr, fake_generate)
        if describe is not None:
            w.auto_describe = describe
        job = f"ad-{engine}-{abs(hash((prompt, toggle_off))) % 99999}"
        w.JOBS[job] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS[job] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop(job, None),
                                 w.CANCEL_EVENTS.pop(job, None)))
        buffer = io.BytesIO(); _photo().save(buffer, "PNG")
        payload = {"preset": "iphone", "prompt": prompt, "seed": 5,
                   "image_base64": base64.b64encode(
                       buffer.getvalue()).decode()}
        w._job_worker(job, payload)
        self.assertEqual(w.JOBS[job]["status"], "done", w.JOBS[job])
        results = w.JOBS[job]["results"]
        self.assertEqual(len(results), 1)
        return seen["prompt"], results[0], payload

    def _expected(self, engine, text):
        if engine == "qwen":
            return w.qwen_prompt_for_variant(text, "current")
        if engine in ("ideogram", "moss", "full_frame"):
            return text.strip() or {
                "ideogram": w.IDEOGRAM_DEFAULT_PROMPT,
                "moss": w.MOSS_DEFAULT_PROMPT,
                "full_frame": w.FULL_FRAME_DEFAULT_PROMPT}[engine]
        return w.wallpaper_prompt(text)

    def test_blank_prompt_is_captioned_for_every_engine(self):
        for engine in ENGINES:
            with self.subTest(engine=engine):
                got, result, payload = self._drive(
                    engine, "", describe=lambda s, p, c=None: (CAPTION, None))
                self.assertEqual(got, self._expected(engine, CAPTION))
                self.assertIn("lemon pie", got)
                self.assertTrue(result["prompt_auto_described"])
                self.assertIsNone(result["auto_describe_note"])
                # History's prompt is the caption: a rerun puts it
                # back in the box like any typed prompt.
                self.assertEqual(payload["prompt"], CAPTION)

    def test_default_engine_blank_prompt_sends_caption_as_scene(self):
        # The acceptance bar: Qwen's staged route receives the
        # caption in its Scene slot, trigger and all.
        got, _, _ = self._drive(
            "qwen", "", describe=lambda s, p, c=None: (CAPTION, None))
        self.assertEqual(got, w.QWEN_TRIGGER + " Scene: " + CAPTION
                         + ". " + w.EDGE_COMPLETION)

    def test_typed_prompt_is_never_captioned(self):
        def forbidden(source, progress, cancel_event=None):
            raise AssertionError("captioned over a typed prompt")
        for engine in ("qwen", "flux_fill", "ideogram"):
            with self.subTest(engine=engine):
                got, result, _ = self._drive(
                    engine, "a red barn at dusk", describe=forbidden)
                self.assertEqual(got,
                                 self._expected(engine, "a red barn at dusk"))
                self.assertFalse(result["prompt_auto_described"])

    def test_toggle_off_keeps_the_old_blank_behaviour(self):
        def forbidden(source, progress, cancel_event=None):
            raise AssertionError("captioned with the toggle off")
        got, result, _ = self._drive("qwen", "", describe=forbidden,
                                     toggle_off=True)
        self.assertEqual(got, self._expected("qwen", ""))
        self.assertFalse(result["prompt_auto_described"])
        self.assertIsNone(result["auto_describe_note"])

    def test_caption_failure_proceeds_blank_with_the_note(self):
        note = ("Auto-describe could not describe this photo (boom), "
                "so this job ran with an empty prompt.")
        got, result, _ = self._drive(
            "qwen", "", describe=lambda s, p, c=None: (None, note))
        self.assertEqual(got, self._expected("qwen", ""))
        self.assertFalse(result["prompt_auto_described"])
        self.assertEqual(result["auto_describe_note"], note)


class HistoryRecordTests(unittest.TestCase):
    def test_entry_carries_caption_flag_note_and_prompt(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        data = Path(tmp.name)
        info = {"result_id": "ad" + "0" * 30, "file": "x.png",
                "prompt": "route prompt", "prompt_sent": "sent",
                "kind": "extend", "output": "iphone", "seed": 5,
                "prompt_auto_described": True,
                "auto_describe_note": None}
        w.record_history(info, {"prompt": CAPTION}, data_dir=data)
        entries = w.load_history(data_dir=data)
        self.assertEqual(len(entries), 1)
        self.assertEqual(entries[0]["prompt"], CAPTION)
        self.assertTrue(entries[0]["prompt_auto_described"])
        self.assertIsNone(entries[0]["auto_describe_note"])


class VersionTests(unittest.TestCase):
    def test_version_is_2_7_0(self):
        self.assertEqual(w.VERSION, "2.2.11")


if __name__ == "__main__":
    unittest.main()
