"""PanGen 1.6.2 (restore feature): the stored-original answer a card
put back from History compares against, and the /history facts the
pane selection trusts.  Synthetic fixtures only."""
import base64, io, shutil, sys, tempfile, unittest
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image
import wallpaper_app as w


def png_bytes(image):
    buf = io.BytesIO(); image.save(buf, "PNG"); return buf.getvalue()


class StoredOriginalPayloadTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name); self.data = self.root / "data"
        self.out = self.root / "output"; self.out.mkdir()
        self.original = Image.new("RGB", (100, 100), (40, 80, 120))
        self.rid = w._new_result_id()
        native = w.Placement(50, 0, 100, 100)
        state = {"engine": "qwen", "frame_image": Image.new("RGB", (200, 100)),
                 "known_image": None, "known_rect": None,
                 "coordinate_size": (200, 100), "frame_crop": None,
                 "comfyui_returned_size": [200, 100],
                 "frame_interior": "test", "native_original": native,
                 "generation_final_original":
                     w.aligned_placement(native, (200, 100), (300, 150)),
                 "qwen_stages": [], "flux": None,
                 "seam_known": None, "seam_original": None, "route_extra": {}}
        info = {"file": "wall.png", "kind": "extend", "mode": "full",
                "final_file_resolution": [300, 150], "result_id": self.rid}
        self.manifest = w._store_wallpaper_state(
            state, info, png_bytes(self.original), self.rid,
            data_dir=self.data, source_name="photo.png")
        self.register("wall.png", (300, 150), self.rid, self.rid)

    def register(self, name, size, rid, generation, kind="extend"):
        image = Image.new("RGB", size, (90, 90, 90))
        w.save_output_png(image, self.out / name, result_id=rid)
        w._write_sidecar(self.out / (name + ".json"),
                         {"file": name, "kind": kind, "mode": "full",
                          "result_id": rid, "generation_id": generation,
                          "final_file_resolution": list(size),
                          "output_pixel_sha256": w._pixel_sha256(image)},
                         data_dir=self.data)

    def test_exact_rectangle_and_frame_size_ride_along(self):
        payload = w.stored_original_payload(self.rid, self.data)
        self.assertTrue(payload["ok"])
        self.assertEqual(payload["source_name"], "photo.png")
        self.assertEqual(base64.b64decode(payload["image_base64"]),
                         png_bytes(self.original))
        self.assertEqual(payload["source_placement"],
                         self.manifest["placements"]["generation_final_original"])
        self.assertEqual(payload["generation_final_size"], [300, 150])

    def test_derivative_names_the_parent_frame_never_its_own(self):
        # An upscale result names its parent's generation, so the
        # size must stay the parent's: the window refuses a rectangle
        # that is not the file's own frame instead of stretching it.
        did = w._new_result_id()
        self.register("big.png", (600, 300), did, self.rid, kind="upscale")
        payload = w.stored_original_payload(did, self.data)
        self.assertEqual(payload["generation_final_size"], [300, 150])

    def test_unknown_and_cleared_are_none(self):
        self.assertIsNone(w.stored_original_payload("0" * 32, self.data))
        shutil.rmtree(w._generation_dir(self.rid, self.data))
        self.assertIsNone(w.stored_original_payload(self.rid, self.data))

    def test_history_facts_the_pane_selection_trusts(self):
        other = self.root / "elsewhere"; other.mkdir()
        (other / "kept.png").write_bytes(png_bytes(Image.new("RGB", (8, 8))))
        w.record_history({"file": "kept.png", "kind": "edit",
                          "output_dir": str(other)}, {}, self.data)
        w.record_history({"file": "wall.png", "kind": "extend",
                          "result_id": self.rid, "generation_id": self.rid,
                          "output_dir": str(self.out)}, {}, self.data)
        w.record_history({"file": "gone.png", "kind": "extend",
                          "output_dir": str(self.out)}, {}, self.data)
        rows = w.load_history(self.data, self.out)
        self.assertEqual([r["file"] for r in rows],
                         ["gone.png", "wall.png", "kept.png"])   # newest first
        self.assertEqual([r["exists"] for r in rows], [False, True, True])
        self.assertTrue(rows[1]["wallpaper_state_available"])
        self.assertEqual(rows[2]["output_dir"], str(other))




class RealHistoryMatrixTests(unittest.TestCase):
    """The real backend facts behind one restore: thousands of rows,
    a transparent preview, and Delete in a recorded custom folder."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name); self.data = self.root / "data"
        self.data.mkdir(); self.out = self.root / "output"; self.out.mkdir()

    def test_five_thousand_rows_one_scan_per_folder(self):
        import json, time
        for i in range(70):
            (self.out / f"r{i:04d}.png").write_bytes(
                png_bytes(Image.new("RGB", (8, 8))))
        rows = [{"id": f"{i:032x}", "file": f"r{i:04d}.png", "route": "extend",
                 "prompt": "dock " * 20, "output_dir": str(self.out),
                 "final_file_resolution": [3754, 1056],
                 "settings": {"action": "extend", "output": "ultrawide"}}
                for i in range(5000)]
        (self.data / "history.json").write_text(json.dumps(rows))
        started = time.perf_counter()
        loaded = w.load_history(self.data, self.out)
        elapsed = time.perf_counter() - started
        print(f"\nload_history 5,000 rows: {elapsed:.3f}s")
        self.assertEqual(len(loaded), 5000)
        self.assertEqual(sum(r["exists"] for r in loaded), 70)
        self.assertLess(elapsed, 5)

    def test_transparent_thumb_and_custom_folder_delete(self):
        custom = self.root / "custom"; custom.mkdir()
        logo = Image.new("RGBA", (200, 100), (0, 0, 0, 0))
        logo.paste(Image.new("RGBA", (80, 40), (200, 40, 60, 255)), (60, 30))
        (custom / "logo.png").write_bytes(png_bytes(logo))
        (self.out / "logo.png").write_bytes(png_bytes(Image.new("RGB", (8, 8))))
        w.record_history({"file": "logo.png", "kind": "edit",
                          "output_dir": str(self.out)}, {}, self.data)
        entry = w.record_history(
            {"file": "logo.png", "kind": "logo", "output": "logo",
             "output_dir": str(custom)}, {}, self.data)
        thumb = w.output_thumbnail("logo.png", data_dir=self.data)
        self.assertEqual(thumb.suffix, ".png")   # alpha kept, never JPEG
        with Image.open(thumb) as shown:
            self.assertEqual(shown.mode, "RGBA")
            self.assertEqual(shown.getpixel((0, 0))[3], 0)
        answer = w.delete_result("logo.png", entry["id"], data_dir=self.data)
        self.assertTrue(answer["deleted_file"])
        self.assertFalse((custom / "logo.png").exists())
        self.assertTrue((self.out / "logo.png").exists())   # other folder stays
        self.assertEqual([r["output_dir"] for r in w.load_history(self.data, self.out)],
                         [str(self.out)])

    def test_review_stale_card_never_deletes_the_same_named_twin(self):
        # A restored card whose record was removed must not fall back
        # to the same-named result recorded in another folder.
        custom = self.root / "custom"; custom.mkdir()
        (custom / "same.png").write_bytes(png_bytes(Image.new("RGB", (8, 8))))
        (self.out / "same.png").write_bytes(png_bytes(Image.new("RGB", (8, 8))))
        w.record_history({"file": "same.png", "kind": "edit",
                          "output_dir": str(custom)}, {}, self.data)
        with self.assertRaises(ValueError):
            w.delete_result("same.png", "f" * 32, data_dir=self.data)
        self.assertTrue((custom / "same.png").exists())
        self.assertTrue((self.out / "same.png").exists())
        self.assertEqual(len(w.load_history(self.data, self.out)), 1)


if __name__ == "__main__":
    unittest.main()
