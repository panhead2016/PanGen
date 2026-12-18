"""Delete all (2.0.3): every result in the current output folder.

The button's backend route walks the folder through delete_result()
itself, so these tests pin the scope (this folder only, companions
and stale rows in, other folders out), the locked-file rule (kept,
with its History row, and reported -- never swallowed), the
shared-owner rule, and the preview that feeds the confirmation.
"""
import json
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image  # noqa: E402
import wallpaper_app as w  # noqa: E402


class DeleteAllTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.output = Path(self.tmp.name) / "output"; self.output.mkdir()
        self.other = Path(self.tmp.name) / "other"; self.other.mkdir()
        self.data = Path(self.tmp.name) / "app-data"

    def _png(self, folder, name):
        Image.new("RGB", (8, 8), (200, 0, 0)).save(folder / name)

    def _record(self, name, folder=None, **info):
        info.setdefault("kind", "edit")
        if folder is not None:
            info["output_dir"] = str(folder)
        entry_info = {"file": name, **info}
        return w.record_history(entry_info, {}, self.data)

    def _history_files(self):
        return sorted(e["file"] for e in
                      w.load_history(self.data, self.output))

    def test_preview_counts_and_deletes_nothing(self):
        self._png(self.output, "a.png")
        self._record("a.png", self.output)
        self._png(self.output, "loose.png")          # no History row
        self._record("gone.png", self.output)        # stale row only
        preview = w.delete_all_results(self.output, self.data,
                                       preview=True)
        self.assertEqual(preview["count"], 2)         # a.png + loose.png
        self.assertEqual(preview["history_rows"], 2)  # a.png + gone.png
        self.assertEqual(preview["folder"], str(self.output.resolve()))
        self.assertEqual(sorted(p.name for p in self.output.iterdir()),
                         ["a.png", "loose.png"])
        self.assertEqual(len(w.load_history(self.data, self.output)), 2)

    def test_deletes_files_companions_rows_and_stale(self):
        companion = "b-transparent.png"
        self._png(self.output, "a.png")
        a = self._record("a.png", self.output)
        self._png(self.output, "b.png")
        self._png(self.output, companion)
        b = self._record("b.png", self.output,
                         transparent_file=companion)
        self._png(self.output, "loose.png")
        gone = self._record("gone.png", self.output)
        result = w.delete_all_results(self.output, self.data)
        self.assertEqual(result["deleted_count"], 4)
        self.assertEqual(sorted(result["deleted_files"]),
                         ["a.png", "b-transparent.png", "b.png",
                          "loose.png"])
        self.assertEqual(result["removed_history"], 3)
        self.assertEqual(sorted(result["removed_ids"]),
                         sorted([a["id"], b["id"], gone["id"]]))
        self.assertEqual(result["failed"], [])
        self.assertEqual(list(self.output.iterdir()), [])
        self.assertEqual(w.load_history(self.data, self.output), [])

    def test_other_folder_same_name_is_untouched(self):
        self._png(self.output, "same.png")
        mine = self._record("same.png", self.output)
        self._png(self.other, "same.png")
        theirs = self._record("same.png", self.other)
        result = w.delete_all_results(self.output, self.data)
        self.assertEqual(result["deleted_files"], ["same.png"])
        self.assertEqual(result["removed_ids"], [mine["id"]])
        self.assertTrue((self.other / "same.png").is_file())
        self.assertEqual([e["id"] for e in
                          w.load_history(self.data, self.output)],
                         [theirs["id"]])

    def test_locked_file_kept_and_reported_others_still_go(self):
        self._png(self.output, "a.png")
        self._record("a.png", self.output)
        self._png(self.output, "locked.png")
        locked = self._record("locked.png", self.output)
        real_unlink = Path.unlink

        def picky(path, *args, **kwargs):
            if Path(path).name == "locked.png":
                raise PermissionError("locked")
            return real_unlink(path, *args, **kwargs)

        with mock.patch.object(Path, "unlink", picky):
            result = w.delete_all_results(self.output, self.data)
        self.assertEqual(result["deleted_files"], ["a.png"])
        self.assertEqual(len(result["failed"]), 1)
        self.assertEqual(result["failed"][0]["file"], "locked.png")
        self.assertIn("open in another program",
                      result["failed"][0]["error"])
        self.assertTrue((self.output / "locked.png").is_file())
        self.assertEqual([e["id"] for e in
                          w.load_history(self.data, self.output)],
                         [locked["id"]])

    def test_companion_owned_by_surviving_entry_is_kept(self):
        # b-comp.png is a-main's transparent companion AND its own
        # entry's result.  Its own delete is locked, so the entry
        # survives -- and a-main's delete must not take the companion
        # from under it (the single-delete shared-owner rule).
        self._png(self.output, "a-main.png")
        self._png(self.output, "b-comp.png")
        self._record("a-main.png", self.output,
                     transparent_file="b-comp.png")
        owner = self._record("b-comp.png", self.output)
        real_unlink = Path.unlink

        def picky(path, *args, **kwargs):
            if Path(path).name == "b-comp.png":
                raise PermissionError("locked")
            return real_unlink(path, *args, **kwargs)

        with mock.patch.object(Path, "unlink", picky):
            result = w.delete_all_results(self.output, self.data)
        self.assertEqual(result["deleted_files"], ["a-main.png"])
        self.assertTrue((self.output / "b-comp.png").is_file())
        self.assertEqual([e["id"] for e in
                          w.load_history(self.data, self.output)],
                         [owner["id"]])

    def test_empty_folder_is_a_clean_noop(self):
        preview = w.delete_all_results(self.output, self.data,
                                       preview=True)
        self.assertEqual((preview["count"], preview["history_rows"]),
                         (0, 0))
        result = w.delete_all_results(self.output, self.data)
        self.assertEqual((result["deleted_count"],
                          result["removed_history"], result["failed"]),
                         (0, 0, []))

    def test_non_pangen_files_are_not_ours_to_remove(self):
        (self.output / "notes.txt").write_text("keep")
        (self.output / "sidecar.json").write_text("{}")
        self._png(self.output, "a.png")
        result = w.delete_all_results(self.output, self.data)
        self.assertEqual(result["deleted_files"], ["a.png"])
        self.assertEqual(sorted(p.name for p in self.output.iterdir()),
                         ["notes.txt", "sidecar.json"])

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

        def call(path, body=None):
            request = urllib.request.Request(
                base + path, method="POST",
                data=json.dumps(body or {}).encode(),
                headers={"Content-Type": "application/json"})
            try:
                with urllib.request.urlopen(request, timeout=10) as response:
                    return response.status, json.loads(response.read())
            except urllib.error.HTTPError as exc:
                return exc.code, json.loads(exc.read())

        self._png(self.output, "a.png")
        self._record("a.png")   # legacy row: no recorded folder
        code, data = call("/delete-all", {"preview": True})
        self.assertEqual(code, 200)
        self.assertEqual((data["count"], data["history_rows"]), (1, 1))
        self.assertTrue((self.output / "a.png").is_file())
        code, data = call("/delete-all", {})
        self.assertEqual(code, 200)
        self.assertEqual(data["deleted_files"], ["a.png"])
        self.assertFalse((self.output / "a.png").exists())
        self.assertEqual(w.load_history(self.data, self.output), [])


if __name__ == "__main__":
    unittest.main()
