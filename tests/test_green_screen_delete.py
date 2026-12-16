"""Green/blue/magenta screen cleanup and the Delete button's route.

The screen fixtures are drawn shapes, not fonts or bundled pictures:
red rings with thick black strokes and counters, a five-pixel gap, a
swoosh and a legitimately green gem, on a gradient screen with a light
halo, soft edges and a final blur.  The photographed-wordmark evidence
(BLOODSPORT shapes, bloom, spill, JPEG) lives outside the shipped tests.
"""
import base64
import io
import json
import random
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image, ImageDraw, ImageFilter  # noqa: E402
import wallpaper_app as w  # noqa: E402

SCREENS = {
    "green": ((10, 205, 35), (35, 238, 60), (150, 255, 128)),
    "blue": ((15, 60, 205), (30, 85, 240), (130, 180, 255)),
    "magenta": ((215, 10, 210), (240, 35, 235), (255, 150, 250)),
}


def _logo(size=(380, 220)):
    logo = Image.new("RGBA", size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(logo)
    for black, red, counter in (
            ((35, 40, 135, 155), (45, 50, 125, 145), (68, 75, 102, 120)),
            ((140, 40, 240, 155), (150, 50, 230, 145), (173, 75, 207, 120))):
        draw.ellipse(black, fill=(8, 8, 10, 255))
        draw.ellipse(red, fill=(215, 12, 16, 255))
        draw.ellipse(counter, fill=(0, 0, 0, 0))
    draw.rectangle((255, 40, 300, 155), fill=(8, 8, 10, 255))
    draw.rectangle((263, 48, 292, 147), fill=(215, 12, 16, 255))
    draw.line((30, 190, 200, 182, 345, 188), fill=(8, 8, 10, 255), width=13)
    draw.line((30, 190, 200, 182, 345, 188), fill=(205, 12, 14, 255), width=7)
    draw.ellipse((318, 120, 368, 170), fill=(8, 8, 10, 255))  # gem ring
    draw.ellipse((326, 128, 360, 162), fill=(0, 138, 72, 255))
    return logo


def _on_screen(logo, kind="green", soft=1.4, final_blur=0.7):
    low, high, halo = SCREENS[kind]
    corners = Image.new("RGB", (2, 2))
    corners.putdata([low, high, high, low])
    back = corners.resize(logo.size, Image.BICUBIC)
    alpha = logo.getchannel("A").filter(ImageFilter.GaussianBlur(soft))
    glow = alpha.filter(ImageFilter.GaussianBlur(6)).point(
        lambda v: round(v * 0.55))
    back.paste(Image.new("RGB", logo.size, halo), mask=glow)
    back.paste(logo.convert("RGB"), mask=alpha)
    return back.filter(ImageFilter.GaussianBlur(final_blur))


def _dominance(kind, pixel):
    return w._key_dominance(kind, *pixel[:3])


class KeyScreenDetectionTests(unittest.TestCase):
    def test_screens_detected_and_photos_are_not(self):
        for kind in SCREENS:
            key = w.detect_key_screen(_on_screen(_logo(), kind))
            self.assertIsNotNone(key, kind)
            self.assertEqual((key["kind"], key["label"]),
                             (kind, f"{kind}-screen"))
            self.assertGreaterEqual(key["dominance"], 100)
        # Green foliage with sky, a blue-sky photo, a white logo and a
        # picture that already has transparency are never hijacked.
        rng = random.Random(7)
        photo = Image.new("RGB", (400, 260), (70, 110, 60))
        draw = ImageDraw.Draw(photo)
        draw.rectangle([0, 0, 400, 45], fill=(95, 150, 215))
        for _ in range(1200):
            green = rng.randint(60, 185)
            x, y, r = rng.randint(0, 400), rng.randint(20, 260), rng.randint(4, 20)
            draw.ellipse([x, y, x + r * 2, y + r],
                         fill=(int(green * .5), green, int(green * .4)))
        draw.ellipse([150, 80, 250, 230], fill=(150, 105, 80))
        self.assertIsNone(w.detect_key_screen(
            photo.filter(ImageFilter.GaussianBlur(1.2))))
        sky = Image.new("RGB", (400, 260), (85, 145, 220))
        ImageDraw.Draw(sky).rectangle([0, 190, 400, 260], fill=(90, 120, 70))
        self.assertIsNone(w.detect_key_screen(sky))
        white = Image.new("RGB", (200, 120), (255, 255, 255))
        ImageDraw.Draw(white).rectangle([60, 30, 140, 90], fill=(200, 0, 0))
        self.assertIsNone(w.detect_key_screen(white))
        clear = _on_screen(_logo()).convert("RGBA")
        clear.putpixel((0, 0), (0, 220, 40, 0))
        self.assertIsNone(w.detect_key_screen(clear))

    def test_letters_touching_the_edges_still_detect(self):
        logo = _logo()
        draw = ImageDraw.Draw(logo)
        draw.rectangle([0, 205, 380, 220], fill=(8, 8, 10, 255))
        draw.rectangle([0, 60, 18, 160], fill=(215, 12, 16, 255))
        draw.rectangle([362, 60, 380, 160], fill=(215, 12, 16, 255))
        self.assertEqual(w.detect_key_screen(_on_screen(logo))["kind"],
                         "green")


class KeyScreenCleanupTests(unittest.TestCase):
    def test_green_outline_counters_gap_stroke_and_gem(self):
        picture = _on_screen(_logo(), "green")
        cutout, key = w.make_transparent_background(picture)
        self.assertEqual(key["kind"], "green")
        self.assertEqual(cutout.getpixel((5, 5)), (0, 0, 0, 0))
        self.assertEqual(cutout.getpixel((85, 97))[3], 0)    # counter
        self.assertEqual(cutout.getpixel((190, 97))[3], 0)   # counter
        self.assertLess(cutout.getpixel((137, 97))[3], 60)   # 5px gap
        self.assertEqual(cutout.getpixel((190, 205))[3], 0)  # under swoosh
        red = cutout.getpixel((56, 97))
        self.assertEqual(red[3], 255)
        self.assertGreater(red[0], 185)                       # red not dulled
        self.assertLess(max(red[1], red[2]), 60)
        stroke = cutout.getpixel((40, 97))
        self.assertEqual(stroke[3], 255)                      # stroke not eaten
        self.assertLess(max(stroke[:3]), 45)
        gem = cutout.getpixel((343, 145))
        self.assertEqual(gem[3], 255)
        self.assertGreater(_dominance("green", gem), 40)     # legit green kept
        pixels = w._pixels(cutout)
        semi = [p for p in pixels if 0 < p[3] < 255]
        self.assertTrue(semi)                                 # antialiasing kept
        self.assertLessEqual(max(_dominance("green", p) for p in semi), 16)
        self.assertFalse([p for p in pixels
                          if p[3] == 0 and max(p[:3]) > 0])  # no hidden green

    def test_small_soft_counter_goes_transparent(self):
        # So soft its green never reaches sure-background strength: the
        # stranded thin region a script 'o' leaves behind.
        logo = Image.new("RGBA", (300, 180), (0, 0, 0, 0))
        draw = ImageDraw.Draw(logo)
        draw.ellipse((70, 35, 230, 150), fill=(8, 8, 10, 255))
        draw.ellipse((80, 45, 220, 140), fill=(215, 12, 16, 255))
        draw.ellipse((143, 84, 157, 101), fill=(0, 0, 0, 0))
        picture = _on_screen(logo, "green", soft=1.8, final_blur=1.0)
        cutout = w.remove_key_screen(picture, w.detect_key_screen(picture))
        self.assertEqual(cutout.getpixel((150, 92))[3], 0)
        self.assertEqual(cutout.getpixel((100, 92))[3], 255)

    def test_blue_and_magenta(self):
        for kind in ("blue", "magenta"):
            picture = _on_screen(_logo(), kind)
            cutout, key = w.make_transparent_background(picture)
            self.assertEqual(key["kind"], kind)
            self.assertEqual(cutout.getpixel((85, 97))[3], 0, kind)
            self.assertEqual(cutout.getpixel((56, 97))[3], 255, kind)
            semi = [p for p in w._pixels(cutout) if 0 < p[3] < 255]
            self.assertLessEqual(max(_dominance(kind, p) for p in semi), 20,
                                 kind)

    def test_plain_solid_still_flood_fills(self):
        image = Image.new("RGB", (120, 90), (255, 255, 255))
        draw = ImageDraw.Draw(image)
        draw.ellipse((30, 15, 90, 75), fill=(200, 0, 0))
        draw.ellipse((50, 35, 70, 55), fill=(255, 255, 255))
        cutout, key = w.make_transparent_background(image)
        self.assertIsNone(key)
        self.assertEqual(cutout.getpixel((0, 0))[3], 0)
        self.assertEqual(cutout.getpixel((60, 45))[3], 255)  # enclosed stays
        self.assertEqual(cutout.getpixel((40, 45)), (200, 0, 0, 255))

    def test_worker_keys_a_screen_whichever_method_was_picked(self):
        tmp = tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup)
        old = {k: getattr(w, k) for k in
               ("OUTPUT_DIR", "APP_DATA_DIR", "require_background_model")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.OUTPUT_DIR = Path(tmp.name) / "output"
        w.APP_DATA_DIR = Path(tmp.name) / "app-data"
        # The AI pack is not even consulted for a screen.
        w.require_background_model = lambda cfg=None: (_ for _ in ()).throw(
            AssertionError("BiRefNet consulted for a green screen"))
        buffer = io.BytesIO(); _on_screen(_logo()).save(buffer, "PNG")
        payload = base64.b64encode(buffer.getvalue()).decode()
        for method in ("ai", "solid"):
            w.JOBS["job"] = {"status": "running", "message": "", "results": []}
            w.CANCEL_EVENTS["job"] = threading.Event()
            self.addCleanup(lambda: (w.JOBS.pop("job", None),
                                     w.CANCEL_EVENTS.pop("job", None)))
            w._background_worker("job", {"background_method": method,
                                         "image_base64": payload,
                                         "source_name": "bloodsport.png"})
            self.assertEqual(w.JOBS["job"]["status"], "done", w.JOBS["job"])
            info = w.JOBS["job"]["results"][0]
            self.assertEqual(info["background_cleanup"], "green-screen")
            self.assertEqual(info["background_method"], method)
            self.assertIsNone(info["model_file"])
            self.assertIn("Green-screen cleanup", info["model"])
            self.assertIn("green-screen", info["file"])
            result = Image.open(w.OUTPUT_DIR / info["file"])
            self.assertEqual(result.getpixel((85, 97))[3], 0)
        note = w.decide_route(True, "background", "auto", "", (380, 220),
                              options={"background_method": "ai"})["note"]
        self.assertIn("green, blue or magenta screen is spotted", note)


class DeleteResultTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.output = Path(self.tmp.name) / "output"; self.output.mkdir()
        self.data = Path(self.tmp.name) / "app-data"

    def _result(self, name="12gb-logo-20261214-210000-seed7.png",
                companion=None, sidecar=True, thumb=True):
        Image.new("RGB", (8, 8), (200, 0, 0)).save(self.output / name)
        self._info = {"file": name, "kind": "edit",
                      "transparent_file": companion,
                      "final_file_resolution": [8, 8]}
        if sidecar:
            w._write_sidecar(self.output / (name + ".json"), self._info,
                             data_dir=self.data)
        if thumb:
            (self.data / "thumbs").mkdir(parents=True, exist_ok=True)
            (self.data / "thumbs" / (name[:-4] + ".jpg")).write_bytes(b"jpg")
        if companion:
            Image.new("RGBA", (8, 8)).save(self.output / companion)
        return w.record_history(self._info, {}, self.data)

    def _delete(self, name, entry_id=None):
        return w.delete_result(name, entry_id, self.output, self.data)

    def test_normal_with_sidecar_thumb_and_companion(self):
        companion = "12gb-logo-20261214-210000-seed7-transparent.png"
        entry = self._result(companion=companion)
        other = self._result("12gb-edit-20261214-210100-seed8.png")
        result = self._delete(entry["file"], entry["id"])
        self.assertEqual(result, {
            "ok": True, "file": entry["file"], "deleted_file": True,
            "removed_history": 1, "deleted_sidecar": True,
            "deleted_thumbnail": True, "transparent_file": companion,
            "transparent_files": [companion],
            "deleted_transparent_file": True})
        self.assertEqual(sorted(p.name for p in self.output.iterdir()),
                         [other["file"]])
        self.assertFalse((self.output / companion).exists())
        self.assertEqual([e["id"] for e in
                          w.load_history(self.data, self.output)],
                         [other["id"]])

    def test_missing_file_still_removes_history(self):
        entry = self._result()
        (self.output / entry["file"]).unlink()
        result = self._delete(entry["file"], entry["id"])
        self.assertEqual((result["deleted_file"], result["removed_history"],
                          result["deleted_sidecar"],
                          result["deleted_thumbnail"]),
                         (False, 1, True, True))
        self.assertEqual(w.load_history(self.data, self.output), [])
        # Gone entirely is still a clean answer, not an error.
        self.assertEqual(self._delete(entry["file"])["removed_history"], 0)

    def test_refused_names_and_symlink_escape(self):
        entry = self._result()
        outside = Path(self.tmp.name) / "secret.png"
        outside.write_bytes(b"keep")
        for name in ("../secret.png", str(outside), "a/b.png", "a\\b.png",
                     ".hidden.png", "x.jpg", "x.PNG", "x.png.json", "",
                     None, 7, "..png", "x png.png"):
            with self.subTest(name=name):
                with self.assertRaises(ValueError):
                    self._delete(name)
        try:
            (self.output / "linked.png").symlink_to(outside)
        except OSError:
            self.skipTest("symlinks not allowed here")
        with self.assertRaises(ValueError):
            self._delete("linked.png")
        self.assertEqual(outside.read_bytes(), b"keep")
        self.assertTrue((self.output / entry["file"]).is_file())
        self.assertEqual(len(w.load_history(self.data, self.output)), 1)

    def test_id_mismatch_and_locked_file_keep_history(self):
        entry = self._result()
        other = self._result("12gb-edit-20261214-210100-seed8.png")
        with self.assertRaisesRegex(ValueError, "different file"):
            self._delete(entry["file"], other["id"])
        with mock.patch.object(Path, "unlink",
                               side_effect=PermissionError("locked")):
            with self.assertRaisesRegex(OSError, "open in another program"):
                self._delete(entry["file"], entry["id"])
        self.assertTrue((self.output / entry["file"]).is_file())
        self.assertTrue(w._sidecar_file(entry["id"], self.data).is_file())
        self.assertEqual(len(w.load_history(self.data, self.output)), 2)

    def test_companion_owned_elsewhere_is_kept(self):
        companion = "12gb-shared-transparent.png"
        entry = self._result(companion=companion)
        w.record_history({"file": companion, "kind": "background"}, {},
                         self.data)
        result = self._delete(entry["file"], entry["id"])
        self.assertFalse(result["deleted_transparent_file"])
        self.assertTrue((self.output / companion).is_file())

    def test_http_contract(self):
        import urllib.error
        import urllib.request
        from http.server import ThreadingHTTPServer
        old = {k: getattr(w, k) for k in ("OUTPUT_DIR", "APP_DATA_DIR")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.OUTPUT_DIR, w.APP_DATA_DIR = self.output, self.data
        server = ThreadingHTTPServer(("127.0.0.1", 0), w.Handler)
        self.addCleanup(server.server_close); self.addCleanup(server.shutdown)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        base = f"http://127.0.0.1:{server.server_address[1]}"

        def call(path, method="POST", body=None):
            request = urllib.request.Request(
                base + path, method=method,
                data=json.dumps(body).encode() if body is not None else None,
                headers={"Content-Type": "application/json"})
            try:
                with urllib.request.urlopen(request, timeout=10) as response:
                    return response.status, json.loads(response.read())
            except urllib.error.HTTPError as exc:
                return exc.code, json.loads(exc.read())

        entry = self._result()
        code, data = call("/delete-result", body={"file": "../secret.png"})
        self.assertEqual(code, 400)
        self.assertEqual(data["ok"], False); self.assertIn("error", data)
        with mock.patch.object(Path, "unlink",
                               side_effect=PermissionError("locked")):
            code, data = call("/delete-result",
                              body={"file": entry["file"], "id": entry["id"]})
        self.assertEqual((code, data["ok"]), (409, False))
        self.assertEqual(len(w.load_history(self.data, self.output)), 1)
        code, data = call("/delete-result",
                          body={"file": entry["file"], "id": entry["id"]})
        self.assertEqual(code, 200)
        self.assertEqual({k: data[k] for k in
                          ("ok", "file", "deleted_file", "removed_history",
                           "deleted_sidecar", "deleted_thumbnail")},
                         {"ok": True, "file": entry["file"],
                          "deleted_file": True, "removed_history": 1,
                          "deleted_sidecar": True, "deleted_thumbnail": True})
        self.assertFalse((self.output / entry["file"]).exists())
        # DELETE /history is still records only.
        kept = self._result("12gb-edit-20261214-210100-seed8.png")
        code, data = call(f"/history/{kept['id']}", method="DELETE")
        self.assertEqual((code, data["removed"]), (200, 1))
        self.assertTrue((self.output / kept["file"]).is_file())


if __name__ == "__main__":
    unittest.main()
