"""PanGen 1.6.1: full-resolution state upscale + JSON out of output.

Synthetic fixtures and mock ComfyUI only -- these prove code, geometry
and pixels, never real-GPU Remacri/RealESRGAN quality.
"""
import base64, io, json, math, os, sys, tempfile, threading, unittest, zipfile
from pathlib import Path
from unittest import mock
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw
import wallpaper_app as w
ROOT = Path(__file__).resolve().parents[1]


def png_bytes(image, **kw):
    buf = io.BytesIO(); image.save(buf, "PNG", **kw); return buf.getvalue()

def scene(size, shift=0):
    """Y-only striped room, so every layer truly continues the others."""
    width, height = size
    image = Image.new("RGB", size)
    draw = ImageDraw.Draw(image)
    for y in range(height):
        base = 225 if int(y / height * 24) % 2 else 205
        base += shift
        draw.line([(0, y), (width, y)], fill=(base, base - 4, base - 12))
    return image

class MockComfy:
    """Upload capture + graph-target Lanczos, like a perfect model shape."""
    def __init__(self, wrong=False):
        self.uploads = {}; self.wrong = wrong; self.calls = []
    def upload(self, image, name):
        self.uploads[name] = image.copy(); return name
    def run(self, workflow, progress, **kw):
        image = self.uploads[workflow["1"]["inputs"]["image"]]
        scale = workflow.get("4") if (workflow.get("4") or {}).get("class_type")=="ImageScale" else None
        target = ((scale["inputs"]["width"], scale["inputs"]["height"])
                  if scale else (image.width * 4, image.height * 4))
        self.calls.append((image.size, target))
        if self.wrong:
            return Image.new("RGB", (target[0] - 1, target[1]))
        return image.resize(target, Image.LANCZOS)
    def patches(self):
        return mock.patch.multiple(w, upload_image=self.upload, run_comfy=self.run)

def store_state(data, *, coordinate=(200, 100), original=None, frame=None,
                known=None, known_rect=None, native=None, engine="qwen",
                final=(300, 150), seam_original=None, original_bytes=None,
                crop=None, result_id=None):
    original = original or scene((100, 100))
    native = native or w.Placement(50, 0, 100, 100)
    state = {"engine": engine, "frame_image": frame or scene(coordinate, -6),
             "known_image": known, "known_rect": known_rect,
             "coordinate_size": coordinate, "frame_crop": crop,
             "comfyui_returned_size": list((frame or scene(coordinate)).size),
             "frame_interior": "test", "native_original": native,
             "generation_final_original": w.aligned_placement(native, coordinate, final),
             "qwen_stages": [] if engine == "qwen" else None,
             "flux": None if engine == "qwen" else {"mode_kind": "scaled"},
             "seam_known": None, "seam_original": seam_original,
             "route_extra": {}}
    rid = result_id or w._new_result_id()
    info = {"file": "wall.png", "kind": "extend", "mode": "full",
            "final_file_resolution": list(final), "result_id": rid}
    manifest = w._store_wallpaper_state(
        state, info, original_bytes or png_bytes(original), rid,
        data_dir=data, source_name="photo.png")
    return rid, manifest, info

def register(data, output, image, rid, generation=None, name="wall.png",
             parent=None, kind="extend"):
    output.mkdir(parents=True, exist_ok=True)
    w.save_output_png(image, output / name, result_id=rid)
    info = {"file": name, "kind": kind, "mode": "full", "result_id": rid,
            "generation_id": generation, "parent_result_id": parent,
            "final_file_resolution": list(image.size),
            "output_pixel_sha256": w._pixel_sha256(image)}
    w._write_sidecar(output / (name + ".json"), info, data_dir=data)
    return info


class GeometryPlanTests(unittest.TestCase):
    def test_presets_direct_mapping_anisotropy(self):
        cases = [((2496,704),(7680,2160),0.285), ((1920,544),(7680,2160),0.741),
                 ((896,1952),(1320,2860),0.549), ((1152,1536),(1320,1760),0.0),
                 ((1632,1056),(3024,1964),-0.371), ((1760,992),(3840,2160),0.202)]
        for src, dst, expected in cases:
            sx, sy = dst[0]/src[0], dst[1]/src[1]
            self.assertAlmostEqual((sx/sy-1)*100, expected, places=2)
        for preset, sizes in w.QWEN_SIZES.items():
            for mode, size in sizes.items():
                p = w.fit_whole_photo((2730,4096), size, "center")
                final = w.PRESETS_16GB[preset]["final"]
                direct = w.aligned_placement(p, size, (final[0]*2, final[1]*2))
                self.assertTrue(0 <= direct.x < direct.right <= final[0]*2)
        # 4096 square ultrawide, direct native -> 7680
        p = w.fit_whole_photo((4096,4096), (2496,704), "center")
        self.assertEqual(p, w.Placement(896, 0, 704, 704))
        self.assertEqual(w.aligned_placement(p, (2496,704), (7680,2160)),
                         w.Placement(2756, 0, 2168, 2160))
        # FLUX profiles have padded and scaled kinds on record
        kinds = {m["kind"] for prof in w.PROFILES.values()
                 for p in prof["presets"].values() for m in p["modes"].values()}
        self.assertEqual(kinds, {"padded-full", "scaled"})

    def test_cascades_caps_custom(self):
        self.assertEqual(w._layer_pass_targets((2496,704),(15016,4224)),
                         [(3754,1056),(15016,4224)])
        for src, dst in [((896,1952),(5280,11440)), ((1152,1536),(5280,7040)),
                         ((1632,1056),(6048,3928)), ((1760,992),(7680,4320)),
                         ((1312,736),(7680,4320)), ((1248,800),(6048,3928))]:
            self.assertGreaterEqual(len(w._layer_pass_targets(src,dst)), 1)
            self.assertEqual(w._layer_pass_targets(src,dst)[-1], dst)
        self.assertEqual(len(w._layer_pass_targets((896,1952),(5280,11440))), 2)
        for size in ((3024,1964),(3840,2160)):
            with self.assertRaises(ValueError):
                w.upscale_plan(size, "4", state=True)
        self.assertEqual(w.upscale_plan((7508,2112),"2",state=True)["final"], (15016,4224))
        with self.assertRaises(ValueError):
            w.upscale_plan((7508,2112),"2")
        self.assertEqual(w.upscale_plan((1000,333),"custom",1500)["final"], (1500,500))
        for bad in (True, 1500.0, "1500", None):
            with self.assertRaises(ValueError):
                w.upscale_plan((1000,333),"custom",bad)
        self.assertEqual(w._layer_pass_targets((100,100),(100,100)), [])
        self.assertEqual(w._layer_pass_targets((100,100),(50,100)), [])

    def test_layer_methods_wrong_size_tiling(self):
        model = w.upscale_model_def("remacri")
        comfy = MockComfy()
        with comfy.patches():
            image, info = w.render_upscale_layer(Image.new("RGB",(50,40)), (50,40), model)
            self.assertEqual(info["method"], "copy")
            image, info = w.render_upscale_layer(Image.new("RGB",(50,40)), (25,20), model)
            self.assertEqual(info["method"], "lanczos")
            image, info = w.render_upscale_layer(scene((50,40)), (300,240), model)
            self.assertEqual((image.size, len(info["passes"])), ((300,240), 2))
            # external tiling: no gaps, exact size
            src = Image.new("RGB", (1700, 100))
            for x in range(1700):
                for y in (0, 99): src.putpixel((x,y),(x % 256, 40, 60))
            with mock.patch.object(w, "UPSCALE_MAX_NATIVE_PIXELS", 1000):
                tiled, tiles = w._ai_upscale_pass(src, (3400,200), model)
            self.assertEqual((tiled.size, tiles), ((3400,200), 2))
        with MockComfy(wrong=True).patches():
            with self.assertRaises(w.ComfyError):
                w.render_upscale_layer(scene((50,40)), (100,80), model)


class BigProofTests(unittest.TestCase):
    def test_7680_staged_full_resolution(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        data = Path(tmp.name) / "data"
        original = scene((2730,4096))
        draw = ImageDraw.Draw(original)
        for y in range(1500, 2500, 4):          # 4px fine detail, centre
            for x in range(1000, 1700, 4):
                c = 40 if ((x//4 + y//4) % 2) else 220
                draw.rectangle([x,y,x+3,y+3], fill=(c, c//2, 255-c))
        native = w.Placement(1013,0,469,704)
        frame = scene((2496,704), -8)
        frame.paste(original.resize((469,704), Image.LANCZOS), (1013,0))
        ImageDraw.Draw(frame).rectangle([600,300,700,400], fill=(220,30,30))
        known = scene((1888,928), -4)
        known.paste(original.resize((619,928), Image.LANCZOS), (634,0))
        ImageDraw.Draw(known).rectangle([200,400,300,500], fill=(20,200,60))
        rid, manifest, _ = store_state(
            data, coordinate=(2496,704), original=original, frame=frame,
            known=known, known_rect=w.Placement(533,0,1430,704),
            native=native, final=(3754,1056))
        model = w.upscale_model_def("remacri")
        with MockComfy().patches():
            image, detail = w.state_upscale(manifest, (7680,2160), model,
                                            data_dir=data)
        self.assertEqual(image.size, (7680,2160))
        self.assertEqual(detail["target_original"],
                         {"x":3116,"y":0,"width":1444,"height":2160})
        self.assertEqual(detail["target_known"],
                         {"x":1640,"y":0,"width":4400,"height":2160})
        marker = image.getpixel((2223,1048))
        self.assertGreater(marker[1], marker[0] + 60, marker)   # known, not raw red
        direct = original.resize((1444,2160), Image.LANCZOS)
        # interior beyond the 168px feather: byte-exact direct original
        box = (300, 700, 1100, 1400)
        got = image.crop((3116+box[0], box[1], 3116+box[2], box[3]))
        self.assertEqual(got.tobytes(), direct.crop(box).tobytes())
        shrunken = original.resize((706,1056), Image.LANCZOS).resize(
            (1444,2160), Image.LANCZOS)
        def hf(img):
            crop = img.crop((500,800,900,1300)).convert("L")
            px = list(crop.tobytes()); width = crop.width
            return sum(abs(px[i]-px[i-1]) for i in range(1,len(px))
                       if i % width) / len(px)
        ratio = hf(direct) / max(hf(shrunken), 1e-9)
        mae = sum(abs(a-b) for a,b in zip(direct.crop(box).tobytes(),
                                          shrunken.crop(box).tobytes())) / len(direct.crop(box).tobytes())
        print(f"\n1.6.1 proof: HF direct={hf(direct):.2f} shrunken={hf(shrunken):.2f} "
              f"ratio={ratio:.2f}x MAE={mae:.2f} marker={marker} "
              f"layers={ {k:(v['method'],len(v['passes'])) for k,v in detail['layers'].items()} } "
              f"anisotropy={detail['layers']['frame']['anisotropy_percent']}%")
        self.assertGreater(ratio, 1.35)
        self.assertGreater(mae, 2)
        # no dark rectangle: boundary columns near their neighbours
        for x in (3116, 4560):
            col = [image.getpixel((x, y))[0] for y in range(100, 2000, 50)]
            near = [image.getpixel((x-30, y))[0] for y in range(100, 2000, 50)]
            self.assertLess(sum(abs(a-b) for a,b in zip(col,near))/len(col), 35)


class SeamStateTests(unittest.TestCase):
    def test_refusal_sticky_flux_exact_narrow(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        data = Path(tmp.name)/"data"; model = w.upscale_model_def("remacri")
        original = scene((400,400))
        refused = {"generated_edges":["left","right"],
                   "tone_match":{"applied":False,"refused":"no"}}
        rid, manifest, _ = store_state(data, original=original,
                                       seam_original=refused)
        self.assertFalse(manifest["seam"]["original_redraw_allowed"])
        with MockComfy().patches():
            image, detail = w.state_upscale(manifest, (800,400), model, data_dir=data)
        at = detail["target_original"]
        direct = original.resize((at["width"],at["height"]), Image.LANCZOS)
        self.assertEqual(image.crop((at["x"],0,at["x"]+at["width"],400)).tobytes(),
                         direct.tobytes())   # hard paste, whole placement
        self.assertIn("sticky", detail["seams"]["original"]["tone_match"]["refused"])
        # FLUX exact + uncapped seam scale recorded
        rid2, man2, _ = store_state(data, original=original, engine="flux")
        with MockComfy().patches():
            image, detail = w.state_upscale(man2, (5280,2640), model, data_dir=data)
        self.assertAlmostEqual(detail["seam_scale"], 2640/1080)
        at = detail["target_original"]
        # Whole placement, unconditionally: this layer cascades, and
        # the mock model is Lanczos, so the expected pixels are the
        # original through exactly those pass targets.
        expected = original
        for size in w._layer_pass_targets(original.size,
                                          (at["width"], at["height"])):
            expected = expected.resize(size, Image.LANCZOS)
        self.assertEqual(image.crop((at["x"],at["y"],at["x"]+at["width"],
                                     at["y"]+at["height"])).tobytes(),
                         expected.tobytes())
        # no generated edges: original only
        rid3, man3, _ = store_state(data, coordinate=(100,100),
                                    native=w.Placement(0,0,100,100),
                                    original=original, final=(100,100))
        with MockComfy().patches():
            image, detail = w.state_upscale(man3, (200,200), model, data_dir=data)
        self.assertEqual(list(detail["layers"]), ["original"])


class IdentityLifecycleTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name); self.data = self.root/"data"
        self.out = self.root/"output"
        self.rid, self.manifest, _ = store_state(self.data)
        self.image = scene((300,150), 3)
        register(self.data, self.out, self.image, self.rid, self.rid)

    def identify(self, raw, explicit=None):
        return w.identify_upscale_input(raw, explicit_id=explicit, data_dir=self.data)

    def test_renamed_copied_stripped_edited_unknown(self):
        raw = (self.out/"wall.png").read_bytes()
        self.assertEqual(self.identify(raw)["method"], "wallpaper_state")
        self.assertEqual(self.identify(png_bytes(self.image))["method"],
                         "wallpaper_state")          # stripped, exact pixels
        edited = self.image.copy(); edited.putpixel((0,0),(1,2,3))
        buf = io.BytesIO(); w.save_output_png(edited, self.root/"e.png",
                                              result_id=self.rid)
        self.assertEqual(self.identify((self.root/"e.png").read_bytes())["reason"],
                         "edited")
        self.assertEqual(self.identify(png_bytes(scene((300,150),9)))["reason"],
                         "no_data")
        self.assertEqual(self.identify(raw, "0"*32)["method"], "wallpaper_state")

    def test_ambiguous_corrupt_cleared_derivative_delete(self):
        # derivative keeps generation alive
        deriv = scene((600,300), 5); did = w._new_result_id()
        register(self.data, self.out, deriv, did, self.rid, "deriv.png",
                 parent=self.rid, kind="upscale")
        w.record_history({"file":"wall.png","kind":"extend","result_id":self.rid,
                          "generation_id":self.rid,"output_dir":str(self.out)},
                         {}, self.data)
        w.delete_result("wall.png", self.rid, self.out, self.data)
        self.assertTrue((w._generation_dir(self.rid, self.data)).is_dir())
        self.assertEqual(self.identify((self.out/"deriv.png").read_bytes())["method"],
                         "wallpaper_state")          # 2x then 2x keeps state
        w.delete_result("deriv.png", None, self.out, self.data)
        self.assertFalse(w._generation_dir(self.rid, self.data).exists())

    def test_ambiguous_and_clear(self):
        rid2, _m, _ = store_state(self.data)
        register(self.data, self.out, self.image, rid2, rid2, "other.png")
        self.assertEqual(self.identify(png_bytes(self.image))["reason"], "ambiguous")
        with mock.patch.object(w, "_active_jobs", lambda: 0):
            result = w.clear_wallpaper_state(confirm=True, data_dir=self.data)
        self.assertTrue((self.out/"wall.png").exists())
        self.assertEqual(self.identify((self.out/"wall.png").read_bytes())["reason"],
                         "cleared_or_missing")
        storage = w.result_data_storage(self.data)
        self.assertEqual(storage["generations"], 0)

    def test_dedupe_history_keep_exif_webp_16bit(self):
        blobs = list((w._result_data_dir(self.data)/"originals").iterdir())
        store_state(self.data)
        self.assertEqual(len(list((w._result_data_dir(self.data)/"originals").iterdir())),
                         len(blobs))
        w.record_history({"file":"wall.png","kind":"extend","result_id":self.rid},
                         {}, self.data)
        w.delete_history(None, self.data)
        self.assertTrue(w._generation_dir(self.rid, self.data).is_dir())
        exif = Image.Exif(); exif[274] = 6
        buf = io.BytesIO(); Image.new("RGB",(20,10)).save(buf,"JPEG",exif=exif)
        self.assertEqual(w._decode_image_bytes(buf.getvalue()).size, (10,20))
        buf = io.BytesIO(); Image.new("RGB",(12,8)).save(buf,"WEBP")
        self.assertEqual(w._decode_image_bytes(buf.getvalue()).size, (12,8))
        grey = Image.new("I;16",(4,4)); grey.putpixel((0,0),65535)
        self.assertEqual(w._decode_image_bytes(png_bytes(grey)).getpixel((0,0)), 255)
        rgba = Image.new("RGBA",(10,10),(255,0,0,0))
        self.assertEqual(w.flatten_on_white(rgba)[0].getpixel((0,0)), (255,255,255))


class MigrationTests(unittest.TestCase):
    def test_migration_matrix(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        root = Path(tmp.name); data = root/"data"; out = root/"output"; out.mkdir()
        other = root/"other"; other.mkdir()
        def legacy(folder, name, **kw):
            Image.new("RGB",(40,30)).save(folder/name)
            info = {"file":name,"kind":"extend","version":"1.6","mode":"full",
                    "model":"Qwen","native_generation_resolution":[20,15],
                    "final_file_resolution":[40,30],
                    "output_dir":str(folder)}; info.update(kw)
            (folder/(name+".json")).write_text(json.dumps(info))
            return info
        legacy(out,"strict.png"); legacy(other,"strict.png")
        legacy(out,"hist.png")
        (out/"foreign.png.json").write_text('{"hello":1}')
        Image.new("RGB",(40,30)).save(out/"foreign.png")
        (out/"corrupt.png.json").write_text("{no"); Image.new("RGB",(4,4)).save(out/"corrupt.png")
        legacy(out,"wrong.png", file="nope.png")
        legacy(out,"dims.png", final_file_resolution=[9,9])
        legacy(out,"orphan.png"); (out/"orphan.png").unlink()
        try:
            (out/"link.png.json").symlink_to(out/"strict.png.json")
        except OSError:
            pass
        hid = "a"*32
        data.mkdir(); (data/"history.json").write_text(json.dumps(
            [{"id":hid,"file":"hist.png","route":"extend","output_dir":str(out),
              "final_file_resolution":[40,30]}]))
        counts = w.migrate_sidecars(data_dir=data, folders=[out, other, root/"gone"],
                                    default_dir=out)
        self.assertEqual(counts["migrated"], 3)
        self.assertEqual(counts["pending_folders"], 1)
        for kept in ("foreign.png.json","corrupt.png.json","wrong.png.json",
                     "dims.png.json","orphan.png.json"):
            self.assertTrue((out/kept).exists(), kept)
        self.assertTrue(w._sidecar_file(hid, data).is_file())
        self.assertIn("migrated=3", (data/"logs/sidecar-migration.log").read_text())
        # completed folders not rescanned; missing retries
        again = w.migrate_sidecars(data_dir=data, folders=[out, root/"gone"],
                                   default_dir=out)
        self.assertEqual((again["migrated"], again["pending_folders"]), (0,1))
        # ZIP includes app-data sidecar inside ZIP only
        dest = root/"b.zip"
        included = w.write_batch_zip(["hist.png"], dest, out, data)
        self.assertIn("hist.png.json", included)
        self.assertFalse((out/"hist.png.json").exists())

    def test_conflict_leaves_both(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        root = Path(tmp.name); data = root/"data"; out = root/"o"; out.mkdir()
        Image.new("RGB",(40,30)).save(out/"a.png")
        info = {"file":"a.png","kind":"extend","version":"1.6","mode":"full",
                "model":"Q","native_generation_resolution":[20,15],
                "final_file_resolution":[40,30],"output_dir":str(out)}
        (out/"a.png.json").write_text(json.dumps(info))
        import hashlib
        rid = hashlib.sha256((os.path.normcase(str(out))+"\na.png").encode()).hexdigest()[:32]
        dest = w._sidecar_file(rid, data); dest.parent.mkdir(parents=True)
        dest.write_text('{"different":true}')
        counts = w.migrate_sidecars(data_dir=data, folders=[out], default_dir=out)
        self.assertEqual(counts["conflicts"], 1)
        self.assertTrue((out/"a.png.json").exists() and dest.exists())


class WorkerAndGoldenTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.old = {k:getattr(w,k) for k in ("OUTPUT_DIR","APP_DATA_DIR")}
        self.addCleanup(lambda: [setattr(w,k,v) for k,v in self.old.items()])
        w.OUTPUT_DIR = self.root/"output"; w.APP_DATA_DIR = self.root/"data"

    def run_upscale(self, image, comfy=None, **payload):
        job = "j"+w._new_result_id()[:8]
        w.JOBS[job] = {"status":"running","results":[]}
        w.CANCEL_EVENTS[job] = threading.Event()
        self.addCleanup(w.JOBS.pop, job, None); self.addCleanup(w.CANCEL_EVENTS.pop, job, None)
        body = {"image_base64": base64.b64encode(png_bytes(image)).decode(),
                "upscale_scale":"2","upscale_model":"remacri"}; body.update(payload)
        with (comfy or MockComfy()).patches(), \
             mock.patch.object(w,"require_upscale_model",
                               lambda k=None: w.upscale_model_def("remacri")):
            w._upscale_worker(job, body)
        return w.JOBS[job]

    def test_plain_grayscale_transparent_wrong_no_json(self):
        grey = Image.new("RGB",(60,40),(90,90,90))
        class Cast(MockComfy):
            def run(self, workflow, progress, **kw):
                return Image.new("RGB",(120,80),(100,80,60))
        job = self.run_upscale(grey, Cast())
        self.assertEqual(job["status"], "done", job)
        out = Image.open(w.OUTPUT_DIR/job["results"][0]["file"])
        self.assertEqual(len(set(out.getpixel((0,0)))), 1)
        comfy = MockComfy()
        job = self.run_upscale(Image.new("RGBA",(30,20),(9,9,9,0)), comfy)
        self.assertEqual(job["status"], "done"); self.assertEqual(comfy.calls, [])
        job = self.run_upscale(scene((60,40)), MockComfy(wrong=True))
        self.assertEqual(job["status"], "error")
        self.assertIn("refused", job["message"])
        self.assertEqual(list(w.OUTPUT_DIR.glob("*.json")), [])

    def test_embedded_id_pixels_unchanged_and_capture(self):
        image = scene((80,60))
        w.save_output_png(image, self.root/"a.png")
        w.save_output_png(image, self.root/"b.png", result_id="b"*32)
        self.assertEqual(Image.open(self.root/"a.png").tobytes(),
                         Image.open(self.root/"b.png").tobytes())
        self.assertEqual(w._embedded_result_id((self.root/"b.png").read_bytes()), "b"*32)
        # Qwen capture vs no capture, refused correspondence = deterministic
        def fake_run(workflow, progress, **kw):
            return Image.new("RGB",(2496,704),(200,20,20))
        source = Image.new("RGB",(400,600),(20,20,200))
        with mock.patch.multiple(w, upload_image=lambda i,n: n, run_comfy=fake_run):
            plain, _ = w.generate_qwen_one(source,"ultrawide","full","p",1,25,
                                           False, lambda *a: None, stages=1)
            state = {}
            captured, info = w.generate_qwen_one(source,"ultrawide","full","p",1,25,
                                                 False, lambda *a: None, stages=1,
                                                 state_out=state)
        self.assertEqual(plain.tobytes(), captured.tobytes())
        self.assertEqual(state["frame_image"].size, (2496,704))

    def test_version_docs_no_personal_names(self):
        self.assertEqual(w.VERSION, "2.0-beta.1")
        for rel in ("CHANGELOG.md","README.md","windows/NativeDialogs.cs"):
            text = (ROOT/rel).read_text()
            for name in ("Dal"+"ton", "Gro"+"ves"):
                self.assertNotIn(name, text, rel)
        self.assertIn("1.6.1", (ROOT/"CHANGELOG.md").read_text())
        self.assertIn("2.0", (ROOT/"CHANGELOG.md").read_text())
        self.assertIn("2.0-beta", (ROOT/"CHANGELOG.md").read_text())


class ReviewFixTests(unittest.TestCase):
    """Independent-review defects: FLUX capture exactness, damaged
    manifests, foreign JSON beside a History PNG, same-named results."""

    def test_flux_padded_and_scaled_capture_exact_placement(self):
        cases = [
            # profile, preset, mode, source, coordinate, frame, crop, native, target
            ("16gb", "1920", "full", (2000, 1000), (1920, 1080), (1920, 1088),
             [0, 0, 1920, 1080], w.Placement(0, 60, 1920, 960), (3840, 2160)),
            ("12gb", "ultrawide", "safe", (2000, 1000), (2048, 576), (2048, 576),
             None, w.Placement(448, 0, 1152, 576), (7680, 2160)),
            ("8gb", "iphone", "safe", (600, 1200), (576, 1248), (576, 1248),
             None, w.Placement(0, 96, 576, 1152), (1320, 2860)),
        ]
        for profile, preset, mode, size, coord, frame_size, crop, native, target in cases:
            with self.subTest(profile=profile, preset=preset, mode=mode):
                tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
                data = Path(tmp.name) / "data"
                source = scene(size)
                state = {}
                with mock.patch.multiple(
                        w, upload_image=lambda i, n: n,
                        run_comfy=lambda *a, **k: Image.new("RGB", (64, 64), (180, 180, 180))):
                    image, info = w.generate_one(
                        source, preset, mode, "p", 1, 28, 30, False,
                        lambda *a: None, profile=profile, state_out=state)
                self.assertEqual(state["coordinate_size"], coord)
                self.assertEqual(state["frame_image"].size, frame_size)
                self.assertEqual(state["frame_crop"], crop)
                self.assertEqual(state["native_original"], native)
                self.assertEqual(state["flux"]["mode_kind"],
                                 "padded-full" if crop else "scaled")
                rid = w._new_result_id()
                info.update(file="wall.png", kind="extend", result_id=rid)
                manifest = w._store_wallpaper_state(
                    state, info, png_bytes(source), rid, data_dir=data)
                self.assertEqual(w._load_generation(rid, data)[1], None)
                with MockComfy().patches():
                    up, detail = w.state_upscale(
                        manifest, target, w.upscale_model_def("remacri"),
                        data_dir=data)
                at = w.aligned_placement(native, coord, target)
                self.assertEqual(detail["target_original"],
                                 {"x": at.x, "y": at.y, "width": at.width,
                                  "height": at.height})
                # FLUX hard paste: the WHOLE placement is the direct
                # rendering of the real original (mock model = Lanczos).
                self.assertEqual(
                    up.crop((at.x, at.y, at.right, at.bottom)).tobytes(),
                    source.resize((at.width, at.height), Image.LANCZOS).tobytes())

    def test_damaged_manifest_plain_and_stale_index_merged(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        root = Path(tmp.name); data, out = root / "data", root / "out"
        rid, manifest, _ = store_state(data)
        register(data, out, scene((300, 150), 3), rid, rid)
        raw = (out / "wall.png").read_bytes()
        # Stale but valid index (crash after sidecar): sidecar wins.
        (w._result_data_dir(data) / "index.json").write_text(
            json.dumps({"schema": 1, "results": {}}))
        self.assertEqual(w.identify_upscale_input(raw, data_dir=data)["method"],
                         "wallpaper_state")
        # Lossless non-PNG exact pixels match; transparency never does.
        buf = io.BytesIO(); scene((300, 150), 3).save(buf, "BMP")
        self.assertEqual(w.identify_upscale_input(buf.getvalue(), data_dir=data)["method"],
                         "wallpaper_state")
        rgba = scene((300, 150), 3).convert("RGBA"); rgba.putpixel((0, 0), (0, 0, 0, 0))
        self.assertEqual(w.identify_upscale_input(png_bytes(rgba), data_dir=data)["reason"],
                         "transparent")
        path = w._generation_dir(rid, data) / "manifest.json"
        good = path.read_text()
        for damage in (lambda m: m.pop("coordinate_size"),
                       lambda m: m.update(generation_id="0" * 32),
                       lambda m: m["original"].update(sha256="../../history"),
                       lambda m: m["placements"]["native_original"].update(width=99999),
                       lambda m: m["frame"].update(file="../frame.png")):
            broken = json.loads(good); damage(broken)
            path.write_text(json.dumps(broken))
            self.assertEqual(
                w.identify_upscale_input(raw, data_dir=data)["reason"], "corrupt")
        path.write_text(good)

    def test_foreign_json_beside_history_png_and_same_name_folders(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        root = Path(tmp.name); data = root / "data"
        out, other = root / "out", root / "other"; out.mkdir(); other.mkdir()
        Image.new("RGB", (40, 30)).save(out / "hist.png")
        (out / "hist.png.json").write_text("{}")
        data.mkdir()
        (data / "history.json").write_text(json.dumps(
            [{"id": "a" * 32, "file": "hist.png", "route": "extend",
              "output_dir": str(out), "final_file_resolution": [40, 30]}]))
        counts = w.migrate_sidecars(data_dir=data, folders=[out], default_dir=out)
        self.assertEqual(counts["migrated"], 0)
        self.assertTrue((out / "hist.png.json").exists())
        # Same filename, two folders, two generations: Delete and the
        # recorded-PNG lookup act on the named result only.
        ids = []
        for folder, shift in ((out, 3), (other, 9)):
            rid, _m, _ = store_state(data)
            register(data, folder, scene((300, 150), shift), rid, rid, "same.png")
            w.record_history({"file": "same.png", "kind": "extend",
                              "result_id": rid, "generation_id": rid,
                              "output_dir": str(folder)}, {}, data)
            ids.append(rid)
        row = w._load_result_index(data)["results"][ids[0]]
        self.assertEqual(w._safe_file_in(row["output_dir"], row["file"]),
                         (out / "same.png").resolve())
        w.delete_result("same.png", ids[0], data_dir=data)
        self.assertFalse((out / "same.png").exists())
        self.assertTrue((other / "same.png").exists())
        self.assertTrue(w._generation_dir(ids[1], data).is_dir())
        self.assertIn(ids[1], w._load_result_index(data)["results"])
        self.assertEqual([e["id"] for e in w.load_history(data, out)
                          if e.get("file") == "same.png"], [ids[1]])
        # Cleared data is labelled missing, not stored.
        self.assertTrue(w.load_history(data, out)[0]["wallpaper_state_available"])
        with mock.patch.object(w, "_active_jobs", lambda: 0):
            w.clear_wallpaper_state(confirm=True, data_dir=data)
        self.assertFalse(w.load_history(data, out)[0]["wallpaper_state_available"])


if __name__ == "__main__":
    unittest.main()
