"""PanGen backend contract (introduced in 1.0) and adversarial regression tests.

Synthetic images and fake ComfyUI only.  Training prompt and v1
are proved as wiring/geometry here; GPU quality is not claimed from fakes.
"""
import base64
import http.client
import io
import json
import os
import sys
import tempfile
import threading
import time
import unittest
from http.server import ThreadingHTTPServer
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw  # noqa: E402
import wallpaper_app as w  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
QWEN_KEYS = ("qwen_v2_training_prompt", "qwen_outpaint", "qwen_v1_zoom_out")


def sparse(path, size):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "wb") as stream:
        stream.truncate(size)
    return path


def install_specs(comfy, specs):
    for spec in specs:
        sparse(Path(comfy) / "models" / spec["folder"] / spec["name"],
               spec["minimum_bytes"])


def install_pack(comfy, key, only=None, omit=()):
    specs = [s for s in w.MODEL_PACKS[key]["files"]
             if (only is None or s["name"] in only) and s["name"] not in omit]
    install_specs(comfy, specs)


def png_b64(image):
    buf = io.BytesIO(); image.save(buf, "PNG")
    return base64.b64encode(buf.getvalue()).decode()


class TempDirs:
    def temp(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        return Path(tmp.name)

    def patch(self, name, value):
        old = getattr(w, name); setattr(w, name, value)
        self.addCleanup(setattr, w, name, old)
        return old


class RouteContractTests(TempDirs, unittest.TestCase):
    def test_version_order_labels_fields_and_profiles(self):
        self.assertEqual(w.VERSION, "2.2.15")
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["16gb"],
                         ("qwen_v2_training_prompt", "qwen_v2_single_pass")
                         + QWEN_KEYS[1:]
                         + ("q6_k", "q8_0", "q3_k_s", "klein_9b", "krea2_turbo", "qwen_full_frame", "ideogram_46_gguf_q6_k", "ideogram_46_gguf_q4_k_m", "ideogram_46", "moss_anypaint"))
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["12gb"], ("q3_k_s", "q6_k", "qwen_full_frame"))
        self.assertEqual(w.WALLPAPER_MODEL_ORDER["8gb"],
                         ("q3_k_s", "q6_k", "q8_0"))
        labels = {
            "qwen_outpaint": "Qwen v2 · Original — staged whole-scene (v7)",
            "qwen_v2_training_prompt": "Qwen v2 · Recommended — staged whole-scene",
            "qwen_v1_zoom_out": "Qwen v1 · Big zoom-out (test) — older LoRA for very large extensions",
        }
        variants = {"qwen_outpaint": ("current", "qwen"),
                    "qwen_v2_training_prompt": ("training", "qwen"),
                    "qwen_v1_zoom_out": ("v1", "qwen_v1")}
        for key in QWEN_KEYS:
            d = w.WALLPAPER_MODEL_DEFS[key]
            self.assertEqual(d["label"], labels[key])
            self.assertEqual((d["engine"], d["installer_toggle"], d["auto_steps"]),
                             ("qwen", "Qwen 2.1 Outpaint", 25))
            self.assertEqual((d["qwen_variant"], d["size_table"]), variants[key])
            self.assertIn("non-commercial", d["note"])
        self.assertIn("16 GB default", w.WALLPAPER_MODEL_DEFS[QWEN_KEYS[0]]["note"])
        self.assertIn("Manual fallback", w.WALLPAPER_MODEL_DEFS[QWEN_KEYS[1]]["note"])
        self.assertIn("softer", w.WALLPAPER_MODEL_DEFS[QWEN_KEYS[2]]["note"])
        for profile in ("12gb", "8gb"):
            # Every model on these profiles is FLUX except the
            # Full-frame engine's own row, which 2.1.0 adds to
            # 12GB (the Edit route has no 8GB budget, so 8GB stays
            # all-FLUX).
            self.assertTrue(all(m["engine"] == "flux"
                                for m in w.wallpaper_models(profile, {})
                                if m["key"] != "qwen_full_frame"))
        self.assertEqual(
            {m["key"]: m["engine"]
             for m in w.wallpaper_models("12gb", {})}["qwen_full_frame"],
            "full_frame")

    def test_preset_info_v1_only_16gb_and_safe_for_both(self):
        old = (w.ACTIVE_PROFILE, w.PRESETS)
        self.addCleanup(lambda: setattr(w, "ACTIVE_PROFILE", old[0]) or setattr(w, "PRESETS", old[1]))
        for profile in ("16gb", "12gb", "8gb"):
            w.ACTIVE_PROFILE = profile; w.PRESETS = w.PROFILES[profile]["presets"]
            info = w._ui_preset_info()
            for key, item in info.items():
                if profile == "16gb":
                    self.assertEqual(item["qwen_v1"],
                                     {"standard": list(w.QWEN_SIZES[key]["safe"]),
                                      "safe": list(w.QWEN_SIZES[key]["safe"])})
                else:
                    self.assertIsNone(item["qwen"]); self.assertIsNone(item["qwen_v1"])
        self.assertEqual(w.QWEN_SIZES["ultrawide"]["safe"], (1920, 544))

    def test_prompts_exact(self):
        self.assertEqual(w.qwen_prompt(""), w.QWEN_TRIGGER + " " + w.EDGE_COMPLETION)
        self.assertEqual(w.qwen_prompt("  quiet dock  "),
                         w.QWEN_TRIGGER + " Scene: quiet dock. " + w.EDGE_COMPLETION)
        self.assertEqual(w.qwen_prompt(w.OLD_BACKGROUND_PROMPT),
                         w.qwen_prompt(w.BACKGROUND_PROMPT))
        for blank in (None, "", " \n\t", w.BACKGROUND_PROMPT,
                      "  " + w.OLD_BACKGROUND_PROMPT + "  "):
            self.assertEqual(w.qwen_training_prompt(blank), w.QWEN_TRIGGER)
        custom = "A  whole-picture,\nwith odd spacing -- no full stop"
        sent = w.qwen_training_prompt("  " + custom + "\n")
        self.assertEqual(sent, w.QWEN_TRIGGER + " Scene: " + custom)
        self.assertNotIn(w.EDGE_COMPLETION, sent)
        self.assertEqual(w.qwen_prompt_for_variant(custom, "v1"), sent)
        # DEFAULT_PROMPT is not the UI background prefill, so not erased.
        self.assertEqual(w.qwen_training_prompt(w.DEFAULT_PROMPT),
                         w.QWEN_TRIGGER + " Scene: " + w.DEFAULT_PROMPT)
        with self.assertRaises(ValueError):
            w.qwen_prompt_for_variant("x", "mystery")

    def test_geometry_all_shapes_presets_modes(self):
        for source in ((800, 1200), (1600, 900), (1000, 1000), (641, 479)):
            for preset in w.QWEN_SIZES:
                for mode in ("full", "safe"):
                    current = w.qwen_outpaint_plan(source, preset, mode, variant="current")
                    training = w.qwen_outpaint_plan(source, preset, mode, variant="training")
                    a, b = dict(current), dict(training)
                    self.assertEqual((a.pop("qwen_variant"), b.pop("qwen_variant")),
                                     ("current", "training"))
                    self.assertEqual(a, b, (source, preset, mode))
                    v1 = w.qwen_outpaint_plan(source, preset, mode, variant="v1")
                    self.assertEqual((v1["mode"], v1["canvas_mode"], v1["stage_count"]),
                                     (mode, "safe", 1))
                    self.assertEqual(v1["frame_size"], w.QWEN_SIZES[preset]["safe"])
                    self.assertTrue(all(v % 32 == 0 for v in v1["frame_size"]))
                    self.assertLessEqual(v1["frame_size"][0] * v1["frame_size"][1], 1_100_000)
                    for plan in (current, v1):
                        p, frame = plan["placement"], plan["frame_size"]
                        self.assertGreaterEqual(min(p.x, p.y), 0)
                        self.assertLessEqual(p.right, frame[0]); self.assertLessEqual(p.bottom, frame[1])
                        self.assertAlmostEqual(p.width / p.height, source[0] / source[1], delta=.01)
                        self.assertTrue(p.width == frame[0] or p.height == frame[1])
        self.assertEqual(w.qwen_outpaint_plan((800,1200),"ultrawide","full",stages=3,variant="v1")["stage_count"], 1)
        plan = w.qwen_outpaint_plan((1440,1799),"ultrawide","full",variant="v1")
        placed = w.aligned_placement(plan["placement"], plan["frame_size"], (7680,2160))
        self.assertEqual(placed, w.aligned_placement(plan["placement"], (1920,544), (7680,2160)))
        self.assertLessEqual(placed.right, 7680); self.assertLessEqual(placed.bottom, 2160)

    def test_workflow_json_every_route(self):
        current = w.build_qwen_workflow("in.png", "P", 0, 25, "current")
        expected = {
            "1":{"class_type":"UNETLoader","inputs":{"unet_name":w.QWEN_FILES["unet"],"weight_dtype":"default"}},
            "2":{"class_type":"LoraLoaderModelOnly","inputs":{"model":["1",0],"lora_name":w.QWEN_FILES["lora"],"strength_model":1.0}},
            "3":{"class_type":"CLIPLoader","inputs":{"clip_name":w.QWEN_FILES["clip"],"type":"qwen_image","device":"default"}},
            "4":{"class_type":"VAELoader","inputs":{"vae_name":w.QWEN_FILES["vae"]}},
            "5":{"class_type":"LoadImage","inputs":{"image":"in.png"}},
            "6":{"class_type":"TextEncodeQwenImage21","inputs":{"clip":["3",0],"prompt":"P","negative_prompt":"","vae":["4",0],"resolution":0,"images.image_1":["5",0]}},
            "7":{"class_type":"KSampler","inputs":{"model":["2",0],"seed":0,"steps":25,"cfg":1.0,"sampler_name":"euler","scheduler":"simple","positive":["6",0],"negative":["6",1],"latent_image":["6",2],"denoise":1.0}},
            "8":{"class_type":"VAEDecode","inputs":{"samples":["7",0],"vae":["4",0]}},
            "9":{"class_type":"SplitImageWithAlpha","inputs":{"image":["8",0]}},
            "10":{"class_type":"SaveImage","inputs":{"images":["9",0],"filename_prefix":"wallpaper_qwen"}},
        }
        self.assertEqual(current, expected)
        self.assertEqual(w.build_qwen_workflow("in.png","P",0,25,"training"), current)
        v1 = w.build_qwen_workflow("in.png","P",0,25,"v1")
        changed = json.loads(json.dumps(current)); changed["2"]["inputs"]["lora_name"] = w.QWEN_V1_FILES["lora"]
        self.assertEqual(v1, changed)
        self.assertNotIn("noise_mask", json.dumps(v1))

    def test_fake_generation_route_progress_composite_and_info(self):
        source = Image.new("RGB", (600, 600), (180, 30, 40))
        ImageDraw.Draw(source).rectangle([200,200,400,400], fill=(20,80,160))
        for key, variant in (("qwen_v2_training_prompt","training"),
                             ("qwen_v1_zoom_out","v1")):
            workflows, canvases, events = [], [], []
            self.patch("upload_image", lambda image, name: canvases.append(image.copy()) or name)
            def run(workflow, progress, on_step=None, cancel_event=None, on_feed=None):
                workflows.append(workflow)
                if on_step: on_step(13, 25)
                return Image.new("RGB", canvases[-1].size, (210,205,195))
            self.patch("run_comfy", run)
            model = dict(w.WALLPAPER_MODEL_DEFS[key], key=key)
            prompt = w.qwen_training_prompt("whole square picture")
            image, info = w.generate_qwen_one(
                source, "ipad", "full", prompt, 0, 25, False,
                lambda msg, event=None: events.append((msg, event or {})), model=model)
            self.assertEqual(image.size, (1320,1760))
            self.assertEqual(info["model_key"], key)
            self.assertEqual(info["qwen_variant"], variant)
            self.assertEqual(info["prompt_sent"], prompt)
            self.assertEqual(info["prompt_route"], "training")
            self.assertEqual(info["model_files"], w.qwen_files_for(variant=variant))
            self.assertEqual(info["passes"], len(workflows))
            self.assertTrue(all(model["label"] in m for m,_ in events))
            self.assertTrue(any(e.get("stage_current") == 1 and e.get("stage_total") == info["passes"] for _,e in events))
            self.assertEqual(workflows[0]["7"]["inputs"]["seed"], 0)
            # Centre is real composited photo, not fake generated beige.
            self.assertEqual(image.getpixel((660, 1100)), (20,80,160))
            if variant == "v1":
                self.assertEqual(info["native_generation_resolution"], [864,1152])
                self.assertIn("softer", info["native_resolution_note"])


class ModelStateTests(TempDirs, unittest.TestCase):
    def cfg(self):
        root = self.temp(); (root/"models").mkdir()
        return root, {"comfy_dir": str(root)}

    def options(self, cfg):
        return {m["key"]:m for m in w.wallpaper_models("16gb", cfg)}

    def test_per_route_partial_shared_and_defaults(self):
        comfy,cfg=self.cfg(); install_pack(comfy,"qwen_outpaint",omit=(w.QWEN_V1_FILES["lora"],))
        o=self.options(cfg)
        self.assertTrue(o["qwen_outpaint"]["installed"])
        self.assertTrue(o["qwen_v2_training_prompt"]["installed"])
        self.assertFalse(o["qwen_v1_zoom_out"]["installed"])
        self.assertEqual(o["qwen_v1_zoom_out"]["missing_files"],[w.QWEN_V1_FILES["lora"]])
        self.assertEqual(w.default_wallpaper_model_key("16gb",cfg),"qwen_v2_training_prompt")

        comfy,cfg=self.cfg()
        install_pack(comfy,"qwen_outpaint",omit=(w.QWEN_FILES["lora"],))
        self.assertEqual(w.default_wallpaper_model_key("16gb",cfg),"qwen_v1_zoom_out")
        install_pack(comfy,"flux_fill_q6_k")
        self.assertEqual(w.default_wallpaper_model_key("16gb",cfg),"q6_k")

        comfy,cfg=self.cfg(); gguf=w.MODEL_PACKS["flux_fill_q6_k"]["files"][0]
        install_specs(comfy,[gguf]); o=self.options(cfg)
        self.assertFalse(o["q6_k"]["installed"]); self.assertEqual(len(o["q6_k"]["missing_files"]),3)
        with self.assertRaises(ValueError) as caught: w.resolve_wallpaper_model("q6_k","16gb",cfg)
        self.assertIn("missing:",str(caught.exception))

    def test_download_state_under_minimum_alternate_and_klein(self):
        comfy,cfg=self.cfg(); install_pack(comfy,"qwen_outpaint")
        lora=comfy/"models/loras"/w.QWEN_FILES["lora"]
        w._download_state_path(lora).write_text("{}")
        o=self.options(cfg); self.assertFalse(o["qwen_outpaint"]["installed"])
        self.assertEqual(o["qwen_outpaint"]["partial_files"],[w.QWEN_FILES["lora"]])
        w._download_state_path(lora).unlink(); sparse(lora,100)
        self.assertFalse(self.options(cfg)["qwen_outpaint"]["installed"])
        # Complete alternate copy is not poisoned by partial primary.
        spec=next(s for s in w.MODEL_PACKS["qwen_outpaint"]["files"] if s["alt_folders"])
        primary=comfy/"models"/spec["folder"]/spec["name"]; sparse(primary,10)
        w._download_state_path(primary).write_text("{}")
        sparse(comfy/"models"/spec["alt_folders"][0]/spec["name"],spec["minimum_bytes"])
        self.assertTrue(w._file_status(comfy,spec)["installed"])

        comfy,cfg=self.cfg(); install_pack(comfy,"flux2_klein_4b")
        spec=w.MODEL_PACKS["flux2_klein_4b"]["files"][0]
        w._download_state_path(comfy/"models"/spec["folder"]/spec["name"]).write_text("{}")
        with self.assertRaises(ValueError) as caught: w.require_klein(cfg)
        self.assertIn("partial",str(caught.exception))

    def test_catalog_scripts_docs_disk_and_removal_guard(self):
        pack=w.MODEL_PACKS["qwen_outpaint"]; self.assertEqual(len(pack["files"]),5)
        v1=next(s for s in pack["files"] if s["name"]==w.QWEN_V1_FILES["lora"])
        self.assertEqual(v1["url"],"https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint.safetensors")
        self.assertEqual((v1["approx_bytes"],v1["minimum_bytes"]),(159_000_000,140_000_000))
        self.assertAlmostEqual(sum(s["approx_bytes"] for s in pack["files"])/1e9,17.6,delta=.05)
        self.assertEqual(pack["profiles"],["16gb"]); self.assertIn("never bundled",pack["description"])
        for name in ("install.ps1","Download-Qwen.ps1","README.md","CHANGELOG.md"):
            text=(ROOT/name).read_text()
            self.assertIn("PanGen 2.0",text,name); self.assertIn("17.6",text,name)
            self.assertNotIn("PanGen v8",text)
        for name in ("install.ps1","Download-Qwen.ps1"):
            text=(ROOT/name).read_text(); self.assertIn(v1["url"],text); self.assertIn("140000000",text)
            # PowerShell drive-qualifier trap in double-quoted strings.
            self.assertNotRegex(text,r'"[^"\n]*\$[A-Za-z_][A-Za-z0-9_]*:')
        comfy,cfg=self.cfg(); install_pack(comfy,"qwen_outpaint",only={w.QWEN_FILES["lora"]})
        status=w.model_packs_status(comfy,profile="16gb")
        self.assertEqual(status["version"],"2.2.15")
        self.assertGreater(status["disk_total"],0); self.assertEqual(status["disk_free"],status["disk_free_bytes"])
        self.assertGreater(status["present_bytes"],0)
        self.assertGreater(next(p for p in status["packs"] if p["key"]=="qwen_outpaint")["present_bytes"],0)
        w.JOBS["active-test"]={"status":"running"}; self.addCleanup(w.JOBS.pop,"active-test",None)
        with self.assertRaises(ValueError): w.remove_model_pack("qwen_outpaint",True,comfy)
        w.JOBS.pop("active-test")
        w.MODEL_DOWNLOADS["active-test"]={"status":"running"}; self.addCleanup(w.MODEL_DOWNLOADS.pop,"active-test",None)
        with self.assertRaises(ValueError): w.remove_model_pack("qwen_outpaint",True,comfy)


class WorkerTests(TempDirs, unittest.TestCase):
    def setup_dirs(self):
        root=self.temp(); self.patch("OUTPUT_DIR",root/"output"); self.patch("APP_DATA_DIR",root/"data")
        self.patch("installed_modes",lambda cfg=None:{"wallpaper":True,"logo_general":True})
        return root

    def test_oom_same_route_filename_sidecar_history_attempts(self):
        self.setup_dirs()
        for key in ("qwen_v2_training_prompt","qwen_v1_zoom_out"):
            model=dict(w.WALLPAPER_MODEL_DEFS[key],key=key,installed=True,
                       files=list(w.qwen_files_for(variant=w.WALLPAPER_MODEL_DEFS[key]["qwen_variant"]).values()))
            calls=[]
            self.patch("resolve_wallpaper_model",lambda requested=None,profile=None,cfg=None,model=model:model)
            def generate(source,preset,mode,prompt,seed,steps,ultra,progress,model=None,cancel_event=None,state_out=None,placement_spec=None):
                calls.append((mode,prompt,seed,steps,model["key"]))
                if len(calls)==1: raise RuntimeError("CUDA out of memory")
                variant=model["qwen_variant"]
                return Image.new("RGB",(40,30),(1,2,3)),{
                    "preset":preset,"mode":mode,"model":model["label"],"model_label":model["label"],
                    "model_key":key,"model_files":w.qwen_files_for(variant=variant),
                    "qwen_variant":variant,"prompt_route":"training","prompt_sent":prompt,
                    "passes":1,"outpaint_passes":1,"native_generation_resolution":[1920,544],
                    "final_file_resolution":[40,30]}
            self.patch("generate_qwen_one",generate)
            job="job-"+key; w.JOBS[job]={"status":"running","results":[]}; w.CANCEL_EVENTS[job]=threading.Event()
            self.addCleanup(w.JOBS.pop,job,None); self.addCleanup(w.CANCEL_EVENTS.pop,job,None)
            payload={"image_base64":png_b64(Image.new("RGB",(20,30))),"preset":"ultrawide",
                     "resolution":"standard","model":key,"prompt":"  whole picture  ",
                     "seed":0,"attempts":2,"source_name":"Photo.jpg",
                     "settings":{"action":"extend","output":"ultrawide","resolution":"standard","model":key}}
            w._job_worker(job,payload)
            if key=="qwen_v1_zoom_out":
                # Standard already is the Safe canvas: no identical retry.
                self.assertEqual(w.JOBS[job]["status"],"error")
                self.assertEqual(len(calls),1)
                self.assertIn("did not retry",w.JOBS[job]["message"])
                continue
            self.assertEqual(w.JOBS[job]["status"],"done",w.JOBS[job])
            self.assertEqual([c[0] for c in calls],["full","safe","safe"])
            self.assertEqual(len({c[1] for c in calls}),1); self.assertEqual([c[2] for c in calls],[0,0,1])
            self.assertTrue(all(c[3:]==(25,key) for c in calls))
            result=w.JOBS[job]["results"][0]
            self.assertIn(model["filename_token"],result["file"])
            sidecar=json.loads(w._sidecar_file(result["result_id"]).read_text())
            self.assertEqual((sidecar["version"],sidecar["model_key"],sidecar["passes"]),("2.2.15",key,1))
            entry=next(e for e in w.load_history() if e["file"]==result["file"])
            self.assertEqual(entry["settings"]["model"],key); self.assertEqual(entry["settings"]["seed"],0)
            self.assertEqual(entry["prompt"],"  whole picture  ")
            self.assertEqual(entry["prompt_sent"],w.QWEN_TRIGGER+" Scene: whole picture")

    def test_background_cancel_saves_nothing(self):
        self.setup_dirs(); job="cancel-bg"; w.JOBS[job]={"status":"running","results":[]}
        event=threading.Event(); event.set(); w.CANCEL_EVENTS[job]=event
        self.addCleanup(w.JOBS.pop,job,None); self.addCleanup(w.CANCEL_EVENTS.pop,job,None)
        w._background_worker(job,{"image_base64":png_b64(Image.new("RGB",(20,20),"white")),"background_method":"solid"})
        self.assertEqual(w.JOBS[job]["status"],"cancelled")
        self.assertEqual(list(w.OUTPUT_DIR.glob("*.png")),[])


class ComfyTests(TempDirs, unittest.TestCase):
    def test_oom_words_and_sampler_progress(self):
        for text in ("CUDA out of memory","OutOfMemoryError","OOM","bad_alloc",
                     "failed to allocate memory","MemoryError","alloc_failed"):
            self.assertTrue(w.is_oom(RuntimeError(text)),text)
        for text in ("room","zoom","bloom","bedroom zoomed","memory card missing"):
            self.assertFalse(w.is_oom(RuntimeError(text)),text)
        msg=lambda node:{"type":"progress","data":{"prompt_id":"p","node":node,"value":3,"max":25}}
        self.assertEqual(w.comfy_progress_from_message(msg("7"),"p",{"7"}),(3,25))
        self.assertIsNone(w.comfy_progress_from_message(msg("8"),"p",{"7"}))
        self.assertEqual(w.comfy_progress_from_message(msg(None),"p",{"7"}),(3,25))
        state={"type":"progress_state","data":{"prompt_id":"p","nodes":{
            "7":{"state":"running","value":4,"max":25},
            "8":{"state":"running","value":90,"max":100}}}}
        self.assertEqual(w.comfy_progress_from_message(state,"p",{"7"}),(4,25))
        self.assertEqual(w._sampler_nodes(w.build_qwen_workflow("x","p",0)),{"7"})

    def fake_run(self, history, queue="running", **kwargs):
        stops=[]; calls={"history":0}
        def request(url,payload=None,timeout=30):
            if url.endswith("/prompt"): return {"prompt_id":"p"}
            calls["history"]+=1
            return history(calls["history"]) if callable(history) else history
        self.patch("_request_json",request); self.patch("_comfy_queue_state",lambda pid:queue)
        self.patch("_stop_comfy_prompt",lambda pid,state=None:stops.append((pid,state)) or {})
        return stops,lambda:w.run_comfy({},lambda m:None,poll_seconds=.001,**kwargs)

    def test_queue_delete_interrupt_cancel_timeout_inactivity_pending(self):
        deleted=[]; interrupted=[]
        self.patch("_delete_queued_comfy",lambda pid:deleted.append(pid) or True)
        self.patch("interrupt_comfy",lambda:interrupted.append(True) or True)
        self.assertFalse(w._stop_comfy_prompt("p","pending")["interrupted"])
        self.assertTrue(w._stop_comfy_prompt("p","running")["interrupted"])
        self.assertEqual((len(deleted),len(interrupted)),(2,1))

        stops,run=self.fake_run({},timeout_seconds=.01,inactivity_seconds=10)
        with self.assertRaises(w.ComfyError): run()
        self.assertTrue(stops)
        stops,run=self.fake_run({},timeout_seconds=2,inactivity_seconds=.01)
        with self.assertRaisesRegex(w.ComfyError,"no sampler"): run()
        self.assertTrue(stops)
        event=threading.Event()
        def history(n):
            event.set(); return {}
        stops,run=self.fake_run(history,queue="pending",timeout_seconds=2,
                                inactivity_seconds=10,cancel_event=event)
        with self.assertRaises(w.GenerationCancelled): run()
        self.assertTrue(stops)
        # Pending longer than inactivity limit, then completes with no image.
        started=time.monotonic()
        def pending(n):
            return ({"p":{"status":{"completed":True},"outputs":{}}}
                    if time.monotonic()-started>.04 else {})
        stops,run=self.fake_run(pending,queue="pending",timeout_seconds=2,inactivity_seconds=.01)
        with self.assertRaisesRegex(w.ComfyError,"did not return an image"): run()

    def test_completed_no_output_corrupt_and_plain_errors(self):
        stops,run=self.fake_run({"p":{"status":{"status_str":"success"},"outputs":{}}})
        with self.assertRaisesRegex(w.ComfyError,"Nothing was saved"): run()
        history={"p":{"status":{"completed":True},"outputs":{"9":{"images":[{"filename":"x.png"}]}}}}
        stops,run=self.fake_run(history)
        response=mock.MagicMock(); response.read.return_value=b"not png"
        response.__enter__.return_value=response; response.__exit__.return_value=False
        with mock.patch.object(w.urllib.request,"urlopen",return_value=response):
            with self.assertRaisesRegex(w.ComfyError,"corrupt"): run()
        detail=w._plain_comfy_detail(json.dumps({"error":{"message":"bad graph"},
            "node_errors":{"7":{"class_type":"KSampler","errors":[{"message":"seed","details":"too big"}]}}}))
        self.assertIn("KSampler: seed too big",detail); self.assertNotIn("{",detail)
        err=w._comfy_status_error({"messages":[["execution_error",
            {"node_type":"KSampler","exception_message":"CUDA out of memory"}]]})
        self.assertIn("KSampler",err); self.assertTrue(w.is_oom(RuntimeError(err)))


class HistoryImageTests(TempDirs, unittest.TestCase):
    def test_history_cap_corrupt_old_and_atomic(self):
        root=self.temp(); data=root/"data"; out=root/"out"; data.mkdir(); out.mkdir()
        old=[{"id":str(i),"file":f"old-{i}.png","prompt":"old"} for i in range(5000)]
        (data/"history.json").write_text(json.dumps(old))
        entry=w.record_history({"file":"new.png","kind":"extend","model_key":"qwen_v1_zoom_out",
            "model_label":"V1","model_files":w.QWEN_V1_FILES,"qwen_variant":"v1",
            "prompt_route":"training","prompt_sent":"sent","passes":1,"seed":0},
            {"prompt":"mine","settings":{"action":"extend"}},data)
        entries=w.load_history(data,out); self.assertEqual(len(entries),5000)
        self.assertEqual(entries[0]["version"],"2.2.15"); self.assertEqual(entries[-1]["id"],"4998")
        self.assertNotIn("version",entries[-1])
        corrupt=b"{broken"; (data/"history.json").write_bytes(corrupt)
        self.assertEqual(w.load_history(data,out),[])
        backups=list(data.glob("history.json.corrupt-*.bak")); self.assertEqual(len(backups),1)
        w.record_history({"file":"again.png","kind":"extend"}, {},data)
        self.assertEqual(backups[0].read_bytes(),corrupt)
        self.assertEqual(w.load_history(data,out)[0]["file"],"again.png")
        path=out/"a.png"; path.write_bytes(b"old")
        with mock.patch.object(Image.Image,"save",side_effect=OSError("full")):
            with self.assertRaises(OSError): w.save_output_png(Image.new("RGB",(2,2)),path)
        self.assertEqual(path.read_bytes(),b"old"); self.assertEqual(list(out.glob("*.tmp")),[])
        side=out/"a.png.json"; side.write_text('{"old":true}')
        with self.assertRaises(TypeError): w._write_sidecar(side,{"bad":object()})
        self.assertEqual(json.loads(side.read_text()),{"old":True})

    def test_seeds_corrupt_16bit_flood_mask_jobs_names(self):
        self.assertEqual(w._parse_seed(0),0); self.assertEqual(w._parse_seed("0"),0)
        self.assertEqual(w._parse_seed(w.SEED_MAX),w.SEED_MAX)
        for bad in (-1,w.SEED_MAX+1,True,1.5,"x",10**30):
            with self.assertRaises(ValueError): w._parse_seed(bad)
        encoded=png_b64(Image.new("RGB",(3,2)))
        self.assertEqual(w._payload_image({"image_base64":encoded[:10]+" \n"+encoded[10:]},"Extend").size,(3,2))
        for payload in ({"image_base64":"!!!"},{"image_base64":base64.b64encode(b"no").decode()}):
            with self.assertRaises(ValueError): w._payload_image(payload,"Extend")
        image=Image.new("I;16",(5,1)); image.putdata([0,128,257,32768,65535])
        self.assertEqual(list(w._scale_16bit_grayscale(image).tobytes()),[0,0,1,128,255])
        art=Image.new("RGB",(100,80),"white"); d=ImageDraw.Draw(art)
        d.rectangle([0,0,20,20],fill=(220,0,0)); d.rectangle([45,25,75,60],outline=(0,0,220),width=4)
        cut=w._flood_fill_transparent(art)
        self.assertEqual(cut.getpixel((5,5))[3],255); self.assertEqual(cut.getpixel((99,79))[3],0)
        self.assertEqual(cut.getpixel((60,42))[3],255)
        self.assertEqual(w.mask_generation_size((10000,500),"16gb"),(2560,128))
        self.assertEqual(w.mask_generation_size((800,608),"16gb"),(800,608))
        with self.assertRaises(ValueError): w.mask_generation_size((20000,100),"16gb")
        with self.assertRaises(ValueError): w.mask_generation_size((100,100),"16gb")
        old_jobs,old_events=dict(w.JOBS),dict(w.CANCEL_EVENTS)
        self.addCleanup(lambda:(w.JOBS.clear(),w.JOBS.update(old_jobs),w.CANCEL_EVENTS.clear(),w.CANCEL_EVENTS.update(old_events)))
        w.JOBS.clear(); w.CANCEL_EVENTS.clear()
        for i in range(6):
            w.JOBS[str(i)]={"status":"running" if i==0 else "done"}; w.CANCEL_EVENTS[str(i)]=threading.Event()
        w._prune_jobs(3); self.assertIn("0",w.JOBS); self.assertLessEqual(len(w.JOBS),4)
        folder=self.temp(); names=[]
        threads=[threading.Thread(target=lambda:names.append(w.unique_output_name("same.png",folder))) for _ in range(20)]
        [t.start() for t in threads]; [t.join() for t in threads]
        self.assertEqual(len(set(names)),20)


class HttpTests(TempDirs, unittest.TestCase):
    def server(self):
        root=self.temp(); self.patch("OUTPUT_DIR",root/"output"); self.patch("APP_DATA_DIR",root/"data")
        w.OUTPUT_DIR.mkdir(); config={}
        self.patch("install_config",lambda:dict(config))
        self.patch("CONFIG_FINGERPRINT",w._config_fingerprint({}))
        server=ThreadingHTTPServer(("127.0.0.1",0),w.Handler)
        self.addCleanup(server.server_close); self.addCleanup(server.shutdown)
        threading.Thread(target=server.serve_forever,daemon=True).start()
        port=server.server_address[1]
        def call(path,method="GET",body=None,headers=None,host=None,raw_headers=None):
            conn=http.client.HTTPConnection("127.0.0.1",port,timeout=10)
            data=body if isinstance(body,(bytes,str)) or body is None else json.dumps(body)
            all_headers={"Content-Type":"application/json",**(headers or {})}
            if host is not None or raw_headers is not None:
                conn.putrequest(method,path,skip_host=True,skip_accept_encoding=True)
                conn.putheader("Host",host or f"127.0.0.1:{port}")
                for k,v in all_headers.items(): conn.putheader(k,v)
                for k,v in (raw_headers or {}).items(): conn.putheader(k,v)
                if data is not None and "Content-Length" not in (raw_headers or {}):
                    conn.putheader("Content-Length",str(len(data.encode() if isinstance(data,str) else data)))
                conn.endheaders(data.encode() if isinstance(data,str) else data)
            else:
                conn.request(method,path,body=data,headers=all_headers)
            response=conn.getresponse(); raw=response.read(); kind=response.getheader("Content-Type")
            status=response.status; conn.close()
            return status,kind,(json.loads(raw) if kind=="application/json" and raw else raw)
        return call,config,root

    def test_version_health_origin_host_and_bad_posts(self):
        call,config,root=self.server()
        self.assertEqual(call("/")[2]["version"],"2.2.15")
        health=call("/health")[2]
        self.assertEqual((health["version"],health["profile"],health["config_changed"]),
                         ("2.2.15",w.ACTIVE_PROFILE,False))
        self.assertEqual(health["config_fingerprint"],health["startup_config_fingerprint"])
        config["comfy_dir"]="/changed"
        health=call("/health")[2]; self.assertTrue(health["config_changed"])
        self.assertNotEqual(health["current_config_fingerprint"],health["startup_config_fingerprint"])
        self.assertEqual(call("/ui-info")[2]["version"],"2.2.15")
        self.assertEqual(call("/",headers={"Origin":"https://evil.example"})[0],403)
        self.assertEqual(call("/",headers={"Origin":"null"})[0],403)
        self.assertEqual(call("/",headers={"Origin":"http://127.0.0.1:8765"})[0],200)
        self.assertEqual(call("/",host="evil.example")[0],403)
        self.assertEqual(call("/history","POST",[])[0],400)
        self.assertEqual(call("/history","POST","{bad")[0],400)
        self.assertEqual(call("/history","POST",None,raw_headers={"Content-Length":"abc"})[0],400)
        self.assertEqual(call("/history","POST",None,raw_headers={"Content-Length":"-1"})[0],400)
        self.assertEqual(call("/batch-zip","POST","files=%7Bbad",
                              headers={"Content-Type":"application/x-www-form-urlencoded"})[0],400)
        self.assertEqual(call("/batch-zip","POST",{"files":"a.png"})[0],400)

    def test_output_and_thumbnail_guards_alpha(self):
        call,config,root=self.server()
        image=Image.new("RGBA",(1000,500),(255,0,0,0))
        ImageDraw.Draw(image).rectangle([400,150,600,350],fill=(0,80,200,255))
        image.save(w.OUTPUT_DIR/"a.png")
        (w.OUTPUT_DIR/".hidden.png").write_bytes(b"x")
        (w.OUTPUT_DIR/"a.png.json").write_text("{}")
        (root/"secret.png").write_bytes(b"secret")
        try: os.symlink(root/"secret.png",w.OUTPUT_DIR/"link.png")
        except OSError: pass
        self.assertEqual(call("/output/a.png")[0],200)
        for path in ("/output/.hidden.png","/output/a.png.json","/output/link.png",
                     "/output/%2e%2e%2fsecret.png","/output/sub%2fa.png",
                     "/output/..%5csecret.png"):
            self.assertEqual(call(path)[0],404,path)
        for size in (160,900):
            status,kind,raw=call(f"/thumb/a.png?size={size}")
            self.assertEqual((status,kind),(200,"image/png"))
            with Image.open(io.BytesIO(raw)) as thumb:
                self.assertLessEqual(max(thumb.size),size)
                self.assertEqual(thumb.getchannel("A").getextrema(),(0,255))
        self.assertEqual(call("/thumb/a.png?size=161")[0],400)
        self.assertEqual(call("/thumb/a.png?size=nope")[0],400)
        self.assertTrue((w.APP_DATA_DIR/"thumbs/a.v2.png").exists())
        self.assertTrue((w.APP_DATA_DIR/"thumbs/a.v2.160.png").exists())


class AdversarialQaTests(TempDirs, unittest.TestCase):
    def test_identity_oom_seed_and_full_prompt(self):
        self.assertEqual(w._backend_identity()["install_root"], str(w.ROOT_DIR))
        for text in ("insufficient memory", "failed to allocate tensor",
                     "allocation failed", "CUDA out of memory"):
            self.assertTrue(w.is_oom(RuntimeError(text)), text)
        self.assertFalse(w.is_oom(RuntimeError("a quiet room, zoom, bloom")))
        self.assertEqual(w._seed_offset(w.SEED_MAX, 2), 1)
        data = self.temp(); long_prompt = "x" * 5000
        entry = w.record_history(
            {"file": "a.png", "kind": "extend", "output": "ultrawide"},
            {"prompt": long_prompt}, data_dir=data)
        self.assertEqual(entry["prompt"], long_prompt)

    def test_cancel_is_queue_aware_and_v1_oom_not_retried(self):
        src = (ROOT / "app" / "wallpaper_app.py").read_text()
        self.assertNotIn("_stop_comfy_prompt(prompt_id, queue_state)", src)
        self.assertIn("No blind /interrupt here", src)
        self.assertIn("did not retry the", src)
        self.assertIn("PanGen-Setup-2.0.exe", src)
        self.assertNotIn("PanGen-Setup.exe", src.replace("PanGen-Setup-2.0.exe", ""))


if __name__ == "__main__":
    unittest.main()
