"""Segmented model downloads: the shared on-disk spec with Setup.

Everything runs in-process against a fake urlopen (no sockets), with the
segment size, threshold, connection budget and retry delay shrunk via the
module constants, so the whole file is fast and deterministic.
"""
import email.message
import json
import re
import sys
import tempfile
import threading
import time
import unittest
import urllib.error
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w  # noqa: E402

URL = "https://example.test/model.gguf"


def _data(size, seed=11):
    return bytes((i * 37 + seed) % 256 for i in range(size))


def _headers(pairs):
    message = email.message.Message()
    for key, value in pairs.items():
        message[key] = str(value)
    return message


class _FakeResponse:
    def __init__(self, server, status, headers, body, counted=False):
        self.server, self.status = server, status
        self.headers, self.body = headers, body
        self.counted, self.pos, self.closed = counted, 0, False

    def read(self, size=-1):
        if self.server.read_delay:
            time.sleep(self.server.read_delay)
        if size is None or size < 0:
            size = len(self.body) - self.pos
        if self.server.read_chunk:
            size = min(size, self.server.read_chunk)
        chunk = self.body[self.pos:self.pos + size]
        self.pos += len(chunk)
        if chunk and self.server.on_read:
            self.server.on_read(len(chunk))
        return chunk

    def close(self):
        if self.counted and not self.closed:
            self.closed = True
            with self.server.lock:
                self.server.active -= 1

    def __enter__(self):
        return self

    def __exit__(self, *args):
        self.close()


class _FakeServer:
    """HEAD (size + ETag) and Range GETs, with failure injection."""

    def __init__(self, data=None, etag='"v1"'):
        self.data, self.etag, self.files = data, etag, {}
        self.requests, self.lock = [], threading.Lock()
        self.ignore_range = False     # answer every GET 200, full body
        self.wrong_range = 0          # this many 206s lie about the range
        self.failures = []            # "urlerror" or (code, headers) per GET
        self.head_length = True
        self.star_total = False
        self.read_chunk = self.read_delay = self.on_read = None
        self.active = self.max_active = 0

    def gets(self):
        return [r for r in self.requests if r["method"] == "GET"]

    def ranges(self):
        return [r["range"] for r in self.gets()]

    def starts(self):
        return [int(re.fullmatch(r"bytes=(\d+)-(\d*)", r).group(1))
                for r in self.ranges() if r]

    def _counted(self, status, headers, body):
        with self.lock:
            self.active += 1
            self.max_active = max(self.max_active, self.active)
        return _FakeResponse(self, status, headers, body, counted=True)

    def urlopen(self, request, timeout=None):
        method, url = request.get_method(), request.full_url
        range_header = request.get_header("Range")
        data = self.files.get(url, self.data)
        with self.lock:
            self.requests.append({"method": method, "url": url,
                                  "range": range_header})
        if method == "HEAD":
            headers = {}
            if self.head_length:
                headers["Content-Length"] = len(data)
            if self.etag:
                headers["ETag"] = self.etag
            return _FakeResponse(self, 200, _headers(headers), b"")
        with self.lock:
            failure = self.failures.pop(0) if self.failures else None
            wrong = failure is None and self.wrong_range > 0 and range_header
            if wrong:
                self.wrong_range -= 1
        if failure == "urlerror":
            raise urllib.error.URLError("connection reset")
        if failure is not None:
            code, headers = failure
            raise urllib.error.HTTPError(url, code, "no", _headers(headers),
                                         None)
        match = re.fullmatch(r"bytes=(\d+)-(\d*)", range_header or "")
        if self.ignore_range or not match:
            return self._counted(200, _headers(
                {"Content-Length": len(data)}), data)
        start = int(match.group(1))
        if start >= len(data):
            raise urllib.error.HTTPError(url, 416, "no", _headers({}), None)
        end = int(match.group(2)) if match.group(2) else len(data) - 1
        if wrong:
            return self._counted(206, _headers({
                "Content-Range": f"bytes {start + 1}-{end}/{len(data)}",
                "Content-Length": end - start + 1}),
                b"!" * (end - start + 1))
        total = "*" if self.star_total else len(data)
        return self._counted(206, _headers({
            "Content-Range": f"bytes {start}-{end}/{total}",
            "Content-Length": end - start + 1}), data[start:end + 1])


class ProductionConstantTests(unittest.TestCase):
    def test_shared_spec_constants(self):
        self.assertEqual(w.DOWNLOAD_SEGMENT_BYTES, 67108864)
        self.assertEqual(w.DOWNLOAD_SEGMENT_THRESHOLD_BYTES, 67108864)
        self.assertEqual(w.DOWNLOAD_CONNECTIONS, 12)


class SegmentedDownloadTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        old = {k: getattr(w, k) for k in
               ("DOWNLOAD_SEGMENT_BYTES", "DOWNLOAD_SEGMENT_THRESHOLD_BYTES",
                "DOWNLOAD_CONNECTIONS", "DOWNLOAD_RETRY_DELAY_SECONDS")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.DOWNLOAD_SEGMENT_BYTES = 100
        w.DOWNLOAD_SEGMENT_THRESHOLD_BYTES = 100
        w.DOWNLOAD_CONNECTIONS = 4
        w.DOWNLOAD_RETRY_DELAY_SECONDS = 0
        real_urlopen = w.urllib.request.urlopen
        self.addCleanup(setattr, w.urllib.request, "urlopen", real_urlopen)

    def _install(self, data=None, **kwargs):
        self.server = _FakeServer(data, **kwargs)
        w.urllib.request.urlopen = self.server.urlopen
        return self.server

    def _spec(self, url=URL, minimum=10):
        return {"url": url, "minimum_bytes": minimum}

    def _write_state(self, destination, remote, prefix=0, assembled=0,
                     url=URL, etag='"v1"', segment=100):
        state = {"version": 1, "url": url, "remote_bytes": remote,
                 "etag": etag, "prefix_bytes": prefix,
                 "segment_bytes": segment, "assembled_segments": assembled}
        w._download_state_path(destination).write_text(json.dumps(state))
        w._download_parts_dir(destination).mkdir(exist_ok=True)
        return state

    def _assert_no_sidecars(self, destination):
        self.assertFalse(w._download_state_path(destination).exists())
        self.assertFalse(w._download_parts_dir(destination).exists())

    def test_segmented_assembly_byte_for_byte_and_progress_exact(self):
        data = _data(1050)
        server = self._install(data)
        destination = self.root / "model.gguf"
        seen = []
        done = w.download_model_file(
            self._spec(), destination,
            on_progress=lambda n, t: seen.append((n, t)))
        self.assertEqual(destination.read_bytes(), data)
        self.assertEqual(done, {"bytes": 1050, "remote_bytes": 1050,
                                "skipped": False})
        self.assertEqual(set(server.ranges()),
                         {f"bytes={s}-{min(s + 99, 1049)}"
                          for s in range(0, 1050, 100)})
        self.assertEqual(seen[0], (0, 1050))
        self.assertEqual(seen[-1], (1050, 1050))
        self.assertEqual([n for n, _ in seen],
                         sorted(n for n, _ in seen))  # monotonic
        self._assert_no_sidecars(destination)

    def test_star_total_in_content_range_is_accepted(self):
        data = _data(250)
        self._install(data).star_total = True
        destination = self.root / "model.gguf"
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)

    def test_contiguous_prefix_resume_never_requests_the_prefix(self):
        data = _data(1050)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(data[:250])  # an old single-stream partial
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertTrue(server.starts())
        self.assertTrue(all(start >= 250 for start in server.starts()))

    def test_cancel_keeps_partials_then_resume_is_exact(self):
        data = _data(1000)
        server = self._install(data)
        server.read_chunk = 10
        cancel, served, lock = threading.Event(), [0], threading.Lock()

        def on_read(count):
            with lock:
                served[0] += count
                if served[0] >= 150:
                    cancel.set()
        server.on_read = on_read
        destination = self.root / "model.gguf"
        with self.assertRaises(w.ModelDownloadCancelled):
            w.download_model_file(self._spec(), destination,
                                  cancel_event=cancel)
        state = json.loads(w._download_state_path(destination).read_text())
        self.assertEqual(set(state), {"version", "url", "remote_bytes",
                                      "etag", "prefix_bytes",
                                      "segment_bytes", "assembled_segments"})
        self.assertEqual((state["version"], state["remote_bytes"],
                          state["etag"], state["prefix_bytes"],
                          state["segment_bytes"]), (1, 1000, '"v1"', 0, 100))
        # Assembly only happens with every part exact, so the destination
        # is still just the prefix and the parts hold the progress.
        self.assertEqual(destination.stat().st_size, 0)
        self.assertTrue(0 < w._download_bytes_on_disk(destination) < 1000)
        server.on_read = server.read_chunk = None
        done = w.download_model_file(self._spec(), destination,
                                     cancel_event=threading.Event())
        self.assertEqual(destination.read_bytes(), data)
        self.assertFalse(done["skipped"])
        self._assert_no_sidecars(destination)

    def test_crash_state_partial_part_extra_append_and_oversized_part(self):
        data = _data(550)
        server = self._install(data)
        destination = self.root / "model.gguf"
        # Prefix 100 + segment 0 assembled, then a crash mid-assembly
        # left 60 uncommitted (here garbage) bytes appended.
        destination.write_bytes(data[:200] + b"X" * 60)
        self._write_state(destination, 550, prefix=100, assembled=1)
        parts = w._download_parts_dir(destination)
        (parts / "000001.part").write_bytes(data[200:240])   # partial
        (parts / "000002.part").write_bytes(data[300:400])   # exact
        (parts / "000003.part").write_bytes(b"Y" * 150)      # oversized
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        # The garbage was truncated, the partial resumed at its length,
        # the exact part was not refetched, the oversized one was.
        self.assertEqual(set(server.ranges()),
                         {"bytes=240-299", "bytes=400-499", "bytes=500-549"})
        self._assert_no_sidecars(destination)

    def test_destination_shorter_than_assembled_rolls_back(self):
        data = _data(550)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(data[:200] + b"Z" * 70)  # state claims 300
        self._write_state(destination, 550, prefix=100, assembled=2)
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertIn(200, server.starts())  # rolled-back segment refetched

    def test_destination_shorter_than_prefix_resegments_the_remainder(self):
        data = _data(550)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(data[:50])
        self._write_state(destination, 550, prefix=100, assembled=1)
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertTrue(all(start >= 50 for start in server.starts()))

    def test_state_exists_means_partial_and_never_skipped(self):
        data = _data(300)
        server = self._install(data)
        comfy = self.root / "ComfyUI"
        destination = comfy / "models/unet/model.gguf"
        destination.parent.mkdir(parents=True)
        destination.write_bytes(data)  # exact size, but a state file exists
        self._write_state(destination, 300, assembled=1)
        (w._download_parts_dir(destination) / "000001.part").write_bytes(
            data[100:140])
        spec = {"name": "model.gguf", "folder": "unet", "alt_folders": [],
                "url": URL, "approx_bytes": 300, "minimum_bytes": 100,
                "shared": False}
        status = w._file_status(comfy, spec)
        self.assertEqual(status["state"], "partial")
        self.assertFalse(status["installed"])
        self.assertEqual(status["size_bytes"], 140)  # assembled + part
        done = w.download_model_file(spec, destination)
        self.assertFalse(done["skipped"])
        self.assertEqual(set(server.ranges()),
                         {"bytes=140-199", "bytes=200-299"})
        self.assertEqual(destination.read_bytes(), data)
        self.assertEqual(w._file_status(comfy, spec)["state"], "installed")

    def test_range_ignored_falls_back_to_single_stream(self):
        data = _data(450)
        server = self._install(data)
        server.ignore_range = True
        destination = self.root / "model.gguf"
        destination.write_bytes(data[:100])
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertIn("bytes=100-", server.ranges())  # the single stream
        self._assert_no_sidecars(destination)

    def test_wrong_content_range_writes_nothing_and_retries(self):
        data = _data(450)
        self._install(data).wrong_range = 3
        destination = self.root / "model.gguf"
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)  # no "!" bytes

    def test_transient_429_and_503_retries_succeed(self):
        data = _data(450)
        server = self._install(data)
        server.failures = ["urlerror", (429, {"Retry-After": "0"}),
                           (503, {"Retry-After": "0"})]
        destination = self.root / "model.gguf"
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertGreater(len(server.gets()), 5)  # retries really happened

    def test_retries_exhausted_keep_partials_for_the_next_press(self):
        data = _data(450)
        server = self._install(data)
        server.failures = ["urlerror"] * 100
        destination = self.root / "model.gguf"
        with self.assertRaisesRegex(RuntimeError, "resumes"):
            w.download_model_file(self._spec(), destination, retries=2)
        self.assertTrue(w._download_state_path(destination).is_file())
        server.failures.clear()
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)

    def test_404_is_reported_plainly(self):
        self._install(_data(450)).failures = [(404, {})] * 20
        with self.assertRaisesRegex(RuntimeError, "HTTP 404"):
            w.download_model_file(self._spec(), self.root / "model.gguf")

    def test_exact_size_skip_makes_no_get(self):
        data = _data(450)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(data)
        done = w.download_model_file(self._spec(), destination)
        self.assertTrue(done["skipped"])
        self.assertEqual(server.gets(), [])

    def test_small_file_stays_single_stream_with_no_state(self):
        data = _data(50)
        server = self._install(data)
        destination = self.root / "model.gguf"
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertEqual(server.ranges(), [None])
        self._assert_no_sidecars(destination)

    def test_unknown_size_stays_single_stream(self):
        data = _data(450)
        server = self._install(data)
        server.head_length = False
        destination = self.root / "model.gguf"
        done = w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertEqual(done["remote_bytes"], 450)
        self.assertEqual(server.ranges(), [None])
        self._assert_no_sidecars(destination)

    def test_etag_change_restarts_from_scratch(self):
        data = _data(450)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(b"G" * 100)
        self._write_state(destination, 450, prefix=100, etag='"old"')
        (w._download_parts_dir(destination) / "000000.part").write_bytes(
            b"G" * 100)
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertIn("bytes=0-99", server.ranges())

    def test_size_change_restarts_from_scratch(self):
        data = _data(450)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(b"G" * 100)
        self._write_state(destination, 900, prefix=100)
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertIn("bytes=0-99", server.ranges())

    def test_url_change_restarts_from_scratch(self):
        data = _data(450)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(b"G" * 100)
        self._write_state(destination, 450, prefix=100,
                          url="https://example.test/other.gguf")
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertIn("bytes=0-99", server.ranges())

    def test_corrupt_state_keeps_the_contiguous_prefix(self):
        data = _data(550)
        server = self._install(data)
        destination = self.root / "model.gguf"
        destination.write_bytes(data[:250])
        w._download_state_path(destination).write_text("{nope")
        w._download_parts_dir(destination).mkdir()
        (w._download_parts_dir(destination) / "000000.part").write_bytes(
            b"G" * 100)
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertTrue(all(start >= 250 for start in server.starts()))
        self._assert_no_sidecars(destination)

    def test_connection_budget_is_shared_across_files(self):
        server = self._install()
        w.DOWNLOAD_CONNECTIONS = 3
        server.read_chunk, server.read_delay = 50, 0.01
        jobs = []
        for i in range(4):
            url = f"https://example.test/{i}.gguf"
            server.files[url] = _data(600, seed=11 + i)
            jobs.append((url, self.root / f"{i}.gguf"))
        threads = [threading.Thread(
            target=w.download_model_file, args=(self._spec(url), path))
            for url, path in jobs]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()
        for url, path in jobs:
            self.assertEqual(path.read_bytes(), server.files[url])
        self.assertLessEqual(server.max_active, 3)
        self.assertGreaterEqual(server.max_active, 2)  # really parallel

    def test_valid_state_continues_segmented_when_head_says_no_size(self):
        data = _data(450)
        server = self._install(data)
        server.head_length = False
        destination = self.root / "model.gguf"
        destination.write_bytes(data[:100])
        self._write_state(destination, 450, prefix=100)
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self.assertIn("bytes=100-199", server.ranges())

    def test_missing_destination_with_state_rolls_back_and_refetches(self):
        data = _data(450)
        self._install(data)
        destination = self.root / "model.gguf"
        self._write_state(destination, 450, assembled=2)
        (w._download_parts_dir(destination) / "000002.part").write_bytes(
            data[200:300])
        w.download_model_file(self._spec(), destination)
        self.assertEqual(destination.read_bytes(), data)
        self._assert_no_sidecars(destination)

    def test_remove_model_pack_deletes_state_and_parts(self):
        comfy = self.root / "ComfyUI"
        destination = comfy / "models/unet/model.gguf"
        destination.parent.mkdir(parents=True)
        destination.write_bytes(b"x" * 100)
        self._write_state(destination, 450, prefix=100)
        (w._download_parts_dir(destination) / "000000.part").write_bytes(
            b"x" * 40)
        packs = {"one": {"label": "One", "files": [
            {"name": "model.gguf", "folder": "unet", "alt_folders": [],
             "shared": False, "url": URL, "approx_bytes": 450,
             "minimum_bytes": 100}]}}
        w.remove_model_pack("one", confirm=True, comfy_dir=comfy, packs=packs)
        self.assertFalse(destination.exists())
        self._assert_no_sidecars(destination)

    def test_worker_resumes_a_segmented_partial(self):
        data = _data(450)
        self._install(data)
        comfy = self.root / "ComfyUI"
        destination = comfy / "models/unet/model.gguf"
        destination.parent.mkdir(parents=True)
        destination.write_bytes(data[:100])
        self._write_state(destination, 450, prefix=100)
        (w._download_parts_dir(destination) / "000000.part").write_bytes(
            data[100:140])
        packs = {"one": {"label": "One", "description": "", "licence": {},
                         "requires_node": None, "profiles": None,
                         "pip_packages": [], "files": [
                             {"name": "model.gguf", "folder": "unet",
                              "alt_folders": [], "shared": False, "url": URL,
                              "approx_bytes": 450, "minimum_bytes": 100}]}}
        job_id = w.start_model_download("one", comfy_dir=comfy, packs=packs)
        deadline = time.time() + 15
        job = w._model_job_snapshot(job_id)
        while job["status"] == "running" and time.time() < deadline:
            time.sleep(0.02)
            job = w._model_job_snapshot(job_id)
        self.assertEqual(job["status"], "done", job)
        self.assertEqual((job["bytes_done"], job["bytes_total"]), (450, 450))
        self.assertEqual(destination.read_bytes(), data)
        self._assert_no_sidecars(destination)


if __name__ == "__main__":
    unittest.main()
