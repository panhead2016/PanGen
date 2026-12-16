"""Transparent previews, the stale-backend contract, ultrawide routing.

The 2026-12-14 bug: a transparent logo upscaled fine, but its result
card showed the letters over magenta/cyan/grey glitch bars -- the RGB
hiding under alpha=0, exposed by a thumbnail that dropped alpha with
convert("RGB").  Fixtures here draw that exact shape (a red block whose
green equals its blue, glitch bars under the transparency), so any
magenta or cyan bleed shows up as green != blue.

The same night, 7680x2160 upscale was refused on a machine whose
backend predated the key: the window was new, the Python process was
not.  So the backend reports its own build hash, and every route that
can send the ultrawide key is proved against this backend.
"""
import base64
import hashlib
import io
import json
import os
import re
import sys
import tempfile
import threading
import unittest
import urllib.error
import urllib.request
from http.server import ThreadingHTTPServer
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image  # noqa: E402
import wallpaper_app as w  # noqa: E402

LETTER = (200, 30, 30, 255)
BARS = ((255, 0, 255, 0), (0, 255, 255, 0), (128, 128, 128, 0))


def _glitch_logo(size=(1070, 614)):
    """A logo-like RGBA: red block, glitch-bar RGB under alpha=0."""
    image = Image.new("RGBA", size, BARS[0])
    pixels = image.load()
    for y in range(size[1]):
        for x in range(size[0]):
            pixels[x, y] = BARS[(y // 32) % 3]
    for y in range(size[1] // 3, 2 * size[1] // 3):
        for x in range(size[0] // 4, 3 * size[0] // 4):
            pixels[x, y] = LETTER
    return image


def _assert_no_glitch(test, image):
    """No magenta/cyan anywhere visible, nothing hidden under alpha=0."""
    rgba = image.convert("RGBA")
    for pixel in w._pixels(rgba):
        if pixel[3] == 0:
            test.assertEqual(pixel, (0, 0, 0, 0))
        else:
            # The letter's green equals its blue; magenta is blue far
            # above green, cyan is both far above red.
            test.assertLessEqual(abs(pixel[1] - pixel[2]), 2, pixel)
            test.assertGreaterEqual(pixel[0] + 2, pixel[1], pixel)


def _b64(image, fmt="PNG", **kwargs):
    buffer = io.BytesIO()
    image.save(buffer, fmt, **kwargs)
    return base64.b64encode(buffer.getvalue()).decode()


def _server(test):
    tmp = tempfile.TemporaryDirectory(); test.addCleanup(tmp.cleanup)
    root = Path(tmp.name)
    old = {k: getattr(w, k) for k in ("OUTPUT_DIR", "APP_DATA_DIR",
                                      "install_config")}
    test.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
    w.OUTPUT_DIR = root / "output"; w.OUTPUT_DIR.mkdir()
    w.APP_DATA_DIR = root / "app-data"
    w.install_config = lambda: {}
    server = ThreadingHTTPServer(("127.0.0.1", 0), w.Handler)
    test.addCleanup(server.server_close); test.addCleanup(server.shutdown)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    base = f"http://127.0.0.1:{server.server_address[1]}"

    def call(path, method="GET", body=None):
        request = urllib.request.Request(
            base + path, method=method,
            data=json.dumps(body).encode() if body is not None else None,
            headers={"Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(request, timeout=10) as response:
                status, kind, data = (response.status,
                                      response.headers.get_content_type(),
                                      response.read())
        except urllib.error.HTTPError as exc:
            status, kind, data = (exc.code,
                                  exc.headers.get_content_type(), exc.read())
        return status, kind, json.loads(data) if kind == "application/json" else data

    return call


class ThumbnailTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.output = Path(self.tmp.name) / "output"; self.output.mkdir()
        self.data = Path(self.tmp.name) / "app-data"
        self.thumbs = self.data / "thumbs"

    def _thumb(self, name="logo.png"):
        return w.output_thumbnail(name, self.output, self.data)

    def test_transparent_previews_transparent_and_old_cache_is_ignored(self):
        # the other install's case: the pre-fix 360px JPEG is sitting there, fresher
        # than the source, full of glitch bars.  No manual cache delete.
        _glitch_logo().save(self.output / "logo.png")
        self.thumbs.mkdir(parents=True)
        old = _glitch_logo().convert("RGB")
        old.thumbnail((360, 360), Image.LANCZOS)
        old.save(self.thumbs / "logo.jpg", format="JPEG")
        future = (self.output / "logo.png").stat().st_mtime + 60
        os.utime(self.thumbs / "logo.jpg", (future, future))

        thumb = self._thumb()
        self.assertEqual(thumb.name, "logo.v2.png")
        self.assertFalse((self.thumbs / "logo.jpg").exists())
        shown = Image.open(thumb)
        self.assertEqual((shown.format, shown.mode), ("PNG", "RGBA"))
        self.assertEqual(shown.size, (900, 516))  # card-sized, not 360
        self.assertEqual(shown.getpixel((5, 5))[3], 0)
        self.assertEqual(shown.getpixel((450, 258)), LETTER)
        _assert_no_glitch(self, shown)  # premultiplied: edges stay red
        semi = [p for p in w._pixels(shown) if 0 < p[3] < 255]
        self.assertTrue(semi)  # the edge really was resampled

        stamp = thumb.stat().st_mtime_ns  # one fresh cache is trusted
        self.assertEqual(self._thumb().stat().st_mtime_ns, stamp)

    def test_opaque_stays_jpeg_and_replaced_files_switch_format(self):
        Image.new("RGBA", (1200, 600), (10, 20, 30, 255)).save(
            self.output / "a.png")  # solid alpha is not transparency
        self.thumbs.mkdir(parents=True)
        Image.new("RGB", (360, 180)).save(self.thumbs / "a.jpg")
        thumb = self._thumb("a.png")
        self.assertEqual(thumb.name, "a.v2.jpg")
        self.assertEqual(Image.open(thumb).size, (900, 450))
        self.assertFalse((self.thumbs / "a.jpg").exists())

        def replace(image, name="a.png"):
            image.save(self.output / name)
            newest = max(p.stat().st_mtime for p in self.thumbs.iterdir()) + 60
            os.utime(self.output / name, (newest, newest))

        replace(_glitch_logo((400, 200)))  # opaque -> transparent by hand
        self.assertEqual(self._thumb("a.png").name, "a.v2.png")
        self.assertFalse((self.thumbs / "a.v2.jpg").exists())
        replace(Image.new("RGB", (400, 200), (1, 2, 3)))  # and back
        self.assertEqual(self._thumb("a.png").name, "a.v2.jpg")
        self.assertFalse((self.thumbs / "a.v2.png").exists())
        # Both formats fresh at once is a hand-copied cache: remade,
        # never guessed at.
        Image.new("RGBA", (400, 200)).save(self.thumbs / "a.v2.png")
        future = (self.output / "a.png").stat().st_mtime + 60
        for cache in self.thumbs.iterdir():
            os.utime(cache, (future, future))
        self.assertEqual(self._thumb("a.png").name, "a.v2.jpg")
        self.assertFalse((self.thumbs / "a.v2.png").exists())

    def test_palette_la_small_exact_and_exif(self):
        palette = Image.new("P", (40, 20), 0)
        palette.putpalette([255, 0, 255, 200, 30, 30] + [0] * 762)
        for x in range(10, 30):
            for y in range(5, 15):
                palette.putpixel((x, y), 1)
        palette.info["transparency"] = 0
        palette.save(self.output / "p.png")
        shown = Image.open(self._thumb("p.png"))
        self.assertEqual(shown.mode, "RGBA")
        self.assertEqual(shown.getpixel((0, 0)), (0, 0, 0, 0))
        self.assertEqual(shown.getpixel((20, 10)), LETTER)

        grey = Image.new("LA", (40, 20), (99, 0))
        grey.putpixel((20, 10), (30, 255))
        grey.save(self.output / "la.png")
        shown = Image.open(self._thumb("la.png"))
        self.assertEqual(shown.getpixel((0, 0)), (0, 0, 0, 0))
        self.assertEqual(shown.getpixel((20, 10)), (30, 30, 30, 255))

        small = _glitch_logo((80, 40))  # already fits: no rounding
        small.putpixel((40, 20), (201, 31, 31, 128))
        small.save(self.output / "s.png")
        shown = Image.open(self._thumb("s.png"))
        self.assertEqual(shown.size, (80, 40))
        self.assertEqual(shown.getpixel((40, 20)), (201, 31, 31, 128))
        _assert_no_glitch(self, shown)

        turned = _glitch_logo((40, 20))
        exif = Image.Exif(); exif[274] = 6
        turned.save(self.output / "e.png", exif=exif)
        self.assertEqual(Image.open(self._thumb("e.png")).size, (20, 40))

    def test_http_content_type_by_actual_file(self):
        call = _server(self)
        _glitch_logo((200, 100)).save(w.OUTPUT_DIR / "logo.png")
        Image.new("RGB", (200, 100)).save(w.OUTPUT_DIR / "photo.png")
        status, kind, data = call("/thumb/logo.png")
        self.assertEqual((status, kind), (200, "image/png"))
        self.assertTrue(data.startswith(b"\x89PNG"))
        _assert_no_glitch(self, Image.open(io.BytesIO(data)))
        status, kind, data = call("/thumb/photo.png")
        self.assertEqual((status, kind), (200, "image/jpeg"))
        self.assertTrue(data.startswith(b"\xff\xd8"))

    def test_delete_cleans_both_formats_and_legacy_main_and_companion(self):
        companion = "logo-transparent.png"
        for name in ("logo.png", companion):
            _glitch_logo((8, 8)).save(self.output / name)
            (self.output / (name + ".json")).write_text("{}")
        self.thumbs.mkdir(parents=True)
        for stem in ("logo", "logo-transparent"):
            for suffix in (".jpg", ".png", ".v2.jpg", ".v2.png"):
                (self.thumbs / (stem + suffix)).write_bytes(b"x")
        entry = w.record_history(
            {"file": "logo.png", "kind": "edit",
             "transparent_file": companion}, {}, self.data)
        result = w.delete_result("logo.png", entry["id"],
                                 self.output, self.data)
        self.assertTrue(result["deleted_thumbnail"])
        self.assertEqual(list(self.thumbs.iterdir()), [])
        # 1.6.1: loose output JSON is never PanGen's to delete.
        self.assertEqual(sorted(p.name for p in self.output.iterdir()),
                         ["logo-transparent.png.json", "logo.png.json"])


class AlphaPathTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        keys = ("OUTPUT_DIR", "APP_DATA_DIR", "upload_image", "run_comfy",
                "require_upscale_model", "require_background_model",
                "_birefnet_session", "remove_background_ai")
        self.old = {k: getattr(w, k) for k in keys}
        self.addCleanup(lambda: [setattr(w, k, v)
                                 for k, v in self.old.items()])
        w.OUTPUT_DIR = self.root / "output"; w.OUTPUT_DIR.mkdir()
        w.APP_DATA_DIR = self.root / "app-data"
        w.JOBS["job"] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS["job"] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop("job", None),
                                 w.CANCEL_EVENTS.pop("job", None)))

    def test_save_helper_and_flatten_keep_visible_pixels_exact(self):
        image = _glitch_logo((80, 40))
        image.putpixel((40, 20), (201, 31, 31, 128))
        w.save_output_png(image, self.root / "out.png")
        saved = Image.open(self.root / "out.png")
        self.assertEqual(saved.getpixel((40, 20)), (201, 31, 31, 128))
        _assert_no_glitch(self, saved)
        flat, had = w.flatten_on_white(_glitch_logo((80, 40)))
        self.assertTrue(had)
        self.assertEqual(flat.getpixel((0, 0)), (255, 255, 255))
        self.assertEqual(flat.getpixel((40, 20)), LETTER[:3])

    def test_upscale_model_sees_extended_edges_never_glitch(self):
        uploaded = []
        w.require_upscale_model = lambda key=None, cfg=None: \
            w.upscale_model_def(key)
        w.upload_image = lambda image, name: (uploaded.append(image), name)[1]
        # A stand-in model: Lanczos 2x of exactly what was uploaded, so
        # any glitch in the upload would land in the semi-transparent edge.
        w.run_comfy = lambda workflow, progress, cancel_event=None, **kw: \
            uploaded[0].resize((400, 200), Image.LANCZOS)
        w._upscale_worker("job", {
            "upscale_scale": "2", "source_name": "logo.png",
            "image_base64": _b64(_glitch_logo((200, 100)))})
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        sent = uploaded[0]
        self.assertEqual(sent.mode, "RGB")
        self.assertEqual(sent.getpixel((100, 50)), LETTER[:3])  # visible exact
        self.assertEqual(sent.getpixel((45, 50)), LETTER[:3])   # extended
        self.assertEqual(sent.getpixel((0, 0)), (0, 0, 0))      # far out
        for pixel in w._pixels(sent):  # no magenta/cyan reaches the model
            self.assertLessEqual(abs(pixel[1] - pixel[2]), 2, pixel)
        info = w.JOBS["job"]["results"][0]
        result = Image.open(w.OUTPUT_DIR / info["file"])
        self.assertEqual((result.mode, result.size), ("RGBA", (400, 200)))
        _assert_no_glitch(self, result)
        self.assertTrue([p for p in w._pixels(result) if 0 < p[3] < 255])

    def test_background_saves_zero_transparent_solid_and_ai(self):
        image = Image.new("RGB", (80, 40), (255, 255, 255))
        for x in range(30, 50):
            for y in range(10, 30):
                image.putpixel((x, y), LETTER[:3])
        w._background_worker("job", {"background_method": "solid",
                                     "image_base64": _b64(image)})
        result = Image.open(w.OUTPUT_DIR / w.JOBS["job"]["results"][0]["file"])
        self.assertEqual(result.getpixel((0, 0)), (0, 0, 0, 0))
        self.assertEqual(result.getpixel((40, 20)), LETTER)

        w.JOBS["job"] = {"status": "running", "message": "", "results": []}
        w.require_background_model = lambda cfg=None: Path("model.onnx")
        w._birefnet_session = lambda path: object()
        w.remove_background_ai = lambda opened, session=None: _glitch_logo((80, 40))
        w._background_worker("job", {"background_method": "ai",
                                     "image_base64": _b64(image)})
        self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
        info = w.JOBS["job"]["results"][0]
        _assert_no_glitch(self, Image.open(w.OUTPUT_DIR / info["file"]))
        self.assertIn("fully transparent pixels zeroed", info["method"])

    def test_mask_seam_and_webp_thumbnail_do_not_bleed(self):
        original = _glitch_logo((80, 40))
        original.putpixel((40, 20), (201, 31, 31, 128))
        mask = Image.new("L", (80, 40), 0)
        for x in range(40, 80):
            for y in range(40):
                mask.putpixel((x, y), 128 if x < 60 else 255)
        blended = w.composite_masked_edit(
            original, Image.new("RGB", (80, 40), (0, 0, 255)), mask)
        self.assertEqual(blended.getpixel((0, 0)), BARS[0])  # outside exact
        self.assertEqual(blended.getpixel((70, 20)), (0, 0, 255, 255))
        seam = blended.getpixel((50, 0))  # transparent original, half mask
        self.assertEqual(seam, (0, 0, 255, 128))  # paint, not magenta mix

        raw = base64.b64decode(_b64(_glitch_logo((400, 200)), "WEBP",
                                    lossless=True, exact=True))
        body = {"image_base64": base64.b64encode(raw).decode(),
                "max_width": 100, "max_height": 100}
        shown = Image.open(io.BytesIO(base64.b64decode(
            w.decode_webp_for_display(body)["png_base64"])))
        self.assertEqual(shown.size, (100, 50))
        _assert_no_glitch(self, shown)
        exact = Image.open(io.BytesIO(base64.b64decode(
            w.decode_webp_for_display(
                {"image_base64": body["image_base64"]})["png_base64"])))
        self.assertEqual(exact.size, (400, 200))  # exact decode untouched
        self.assertEqual(exact.getpixel((200, 100)), LETTER)

    def test_wallpaper_composites_on_dark_with_exif(self):
        image = _glitch_logo((80, 40))
        exif = Image.Exif(); exif[274] = 6
        image.save(self.root / "logo.png", exif=exif)
        fake = SimpleNamespace(windll=SimpleNamespace(user32=SimpleNamespace(
            SystemParametersInfoW=lambda *args: 1)))
        with mock.patch.object(w, "ctypes", fake):
            ok, _ = w.set_windows_wallpaper(self.root / "logo.png",
                                            platform="nt",
                                            data_dir=self.root / "data")
        self.assertTrue(ok)
        shown = Image.open(self.root / "data" / "current-wallpaper.jpg")
        self.assertEqual(shown.size, (40, 80))  # orientation applied
        corner = shown.getpixel((1, 1))
        for got, wanted in zip(corner, w.WALLPAPER_BACKGROUND):
            self.assertLessEqual(abs(got - wanted), 3, corner)


class UltrawideRouteTests(unittest.TestCase):
    def test_tolerance_and_caps_are_specific(self):
        for size in ((3754, 1056), (4096, 1152), (3760, 1056),
                     (5120, 1440), (2496, 704), (1920, 540)):
            with self.subTest(size=size):
                plan = w.upscale_plan(size, "ultrawide7680")
                self.assertEqual(plan["final"], (7680, 2160))
        # 7508x2112 is a 32:9 frame by aspect, but its native 4x pass
        # is 254 MP: refused by the safety cap, in those words, never
        # as an unknown preset.
        self.assertTrue(w.is_ultrawide_upscale_frame((7508, 2112)))
        with self.assertRaisesRegex(ValueError, "30032x8448.*160 MP"):
            w.upscale_plan((7508, 2112), "ultrawide7680")
        with self.assertRaisesRegex(ValueError, "smaller 32:9"):
            w.upscale_plan((3440, 1440), "ultrawide7680")
        with self.assertRaises(ValueError) as caught:
            w.upscale_plan((3754, 1056), "ultrawide9999")
        self.assertIn("'ultrawide9999'", str(caught.exception))
        self.assertIn("close it and open it again", str(caught.exception))

    def test_every_route_shape_the_window_can_send(self):
        options = {"upscale_scale": "ultrawide7680",
                   "upscale_model": "remacri"}
        # Manual pick / automatic default, single photo.
        route = w.decide_route(True, "upscale", "auto", "", (3754, 1056),
                               options=options)
        self.assertEqual((route["route"], route["preset"]), ("upscale", None))
        self.assertIn("final file 7680x2160", route["note"])
        # Batch: the route note has no one size; each job carries its own.
        route = w.decide_route(True, "upscale", "auto", "", None,
                               is_batch=True, options=options)
        self.assertIn("Each smaller 32:9 photo finishes exactly 7680x2160",
                      route["note"])
        route = w.decide_route(True, "upscale", "auto", "", (3754, 1056),
                               is_batch=True, options=options)
        self.assertEqual(route["route"], "upscale")
        # History's own token, if an older window or preset sends it back.
        self.assertEqual(w.decide_route(True, "upscale", "upscale", "",
                                        (3754, 1056),
                                        options=options)["route"], "upscale")
        # Auto can never wander into a tool, ultrawide wording or not.
        self.assertNotEqual(w.decide_route(True, "auto", "auto",
                                           "upscale this to 7680",
                                           (3754, 1056))["route"], "upscale")
        # The key is a scale, never a preset or an output size.
        with self.assertRaisesRegex(ValueError, "Unknown output size"):
            w.decide_route(True, "extend", "ultrawide7680", "", (3754, 1056))

    def test_history_and_preset_settings_keep_a_sendable_output(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        data = Path(tmp.name)
        settings = {"action": "upscale", "output": "auto",
                    "upscale_scale": "ultrawide7680",
                    "upscale_model": "remacri"}
        entry = w.record_history(
            {"file": "u.png", "kind": "upscale", "output": "upscale"},
            {"settings": settings, "prompt": ""}, data)
        self.assertEqual(entry["output"], "upscale")       # route token
        self.assertEqual(entry["settings"], dict(settings, seed=None))
        preset = w.save_preset("Monitor", "", settings, data)
        for kept in (entry["settings"], preset["settings"]):
            route = w.decide_route(True, kept["action"], kept["output"], "",
                                   (3754, 1056), options=kept)
            self.assertEqual(route["route"], "upscale")

    def test_http_route_and_unified_dispatch_reach_upscale(self):
        call = _server(self)
        status, _, route = call("/route", "POST", {
            "has_image": True, "action": "upscale", "output": "auto",
            "prompt": "", "input_size": [3754, 1056], "batch": False,
            "upscale_scale": "ultrawide7680", "upscale_model": "remacri"})
        self.assertEqual((status, route["ok"], route["route"],
                          route["preset"]), (200, True, "upscale", None))
        self.assertIn("7680x2160 ultrawide (exact)", route["note"])

        workflows = []
        old = {k: getattr(w, k) for k in
               ("upload_image", "run_comfy", "require_upscale_model")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.require_upscale_model = lambda key=None, cfg=None: \
            w.upscale_model_def(key)
        w.upload_image = lambda image, name: name
        def fake_comfy(workflow, progress, cancel_event=None, **kw):
            workflows.append(workflow)
            return Image.new("RGB", (7680, 2160), (20, 30, 40))
        w.run_comfy = fake_comfy
        w.JOBS["u"] = {"status": "running", "message": "", "results": []}
        w.CANCEL_EVENTS["u"] = threading.Event()
        self.addCleanup(lambda: (w.JOBS.pop("u", None),
                                 w.CANCEL_EVENTS.pop("u", None)))
        w._unified_worker("u", {
            "action": "upscale", "output": "auto", "batch": True,
            "prompt": "", "input_size": [3754, 1056],
            "upscale_scale": "ultrawide7680", "upscale_model": "remacri",
            "source_name": "dock.png",
            "settings": {"action": "upscale", "output": "auto",
                         "upscale_scale": "ultrawide7680"},
            "image_base64": _b64(Image.new("RGB", (3754, 1056), (20, 30, 40)))})
        job = w.JOBS["u"]
        self.assertEqual(job["status"], "done", job)
        self.assertEqual(job["route"]["route"], "upscale")  # not wallpaper
        graph = workflows[0]
        self.assertEqual(graph["3"]["class_type"], "ImageUpscaleWithModel")
        self.assertEqual((graph["4"]["inputs"]["width"],
                          graph["4"]["inputs"]["height"]), (7680, 2160))
        self.assertEqual(job["results"][0]["final_file_resolution"],
                         [7680, 2160])


class BackendBuildTests(unittest.TestCase):
    def test_health_ui_info_active_jobs_and_shutdown(self):
        call = _server(self)
        source = Path(w.__file__)
        self.assertEqual(w.BACKEND_BUILD,
                         hashlib.sha256(source.read_bytes()).hexdigest())
        self.assertRegex(w.BACKEND_BUILD, r"^[0-9a-f]{64}$")
        w.JOBS["gen"] = {"status": "running"}
        w.JOBS["old"] = {"status": "done"}
        w.MODEL_DOWNLOADS["dl"] = {"status": "running"}
        self.addCleanup(lambda: (w.JOBS.pop("gen", None),
                                 w.JOBS.pop("old", None),
                                 w.MODEL_DOWNLOADS.pop("dl", None)))
        for path in ("/health", "/ui-info"):
            with self.subTest(path=path):
                status, _, data = call(path)
                self.assertEqual(status, 200)
                self.assertEqual(data["backend_build"], w.BACKEND_BUILD)
                self.assertEqual(data["active_jobs"], 2)  # job + download
                self.assertEqual(data["pid"], os.getpid())
        # Shutdown answers with the same identity, then schedules the
        # exit -- stubbed here so the test process survives it.
        scheduled = []
        called = threading.Event()
        def schedule():
            scheduled.append(True); called.set()
        with mock.patch.object(w, "_exit_backend_soon", schedule):
            status, _, data = call("/shutdown-backend", "POST", {})
            # The handler answers first and schedules the exit after,
            # in its own thread: wait for that call before unpatching,
            # or the real os._exit can kill the whole test run.
            self.assertTrue(called.wait(5), "shutdown never scheduled")
        self.assertEqual((status, data["ok"], data["active_jobs"]),
                         (200, True, 2))
        self.assertEqual(data["backend_build"], w.BACKEND_BUILD)
        self.assertEqual(scheduled, [True])
        exited = []
        w._exit_backend_soon(delay=0, exit_process=exited.append).join(5)
        self.assertEqual(exited, [0])

    def test_missing_model_errors_name_what_to_install(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        cfg = {"comfy_dir": tmp.name, "wallpaper": False,
               "logo_general": True}
        with self.assertRaises(ValueError) as caught:  # 12GB default
            w.resolve_wallpaper_model(None, "12gb", cfg)
        self.assertIn('Download or resume "FLUX.1 Fill Q3_K_S" in Models',
                      str(caught.exception))
        with self.assertRaises(ValueError) as caught:
            w.resolve_mask_model(None, "12gb", cfg)
        self.assertIn('Download or resume "FLUX.1 Fill Q3_K_S" in Models',
                      str(caught.exception))


if __name__ == "__main__":
    unittest.main()
