"""PanGen 2.1.2: licence-gated pack downloads and the stuck [partial].

The real-Windows failure this fixes: the Ideogram 4.6 pack sat at [partial]
forever -- its two files live in Hugging Face's gated
ideogram-ai/Ideogram-4.6-dev-Comfy repo, the downloader sent no
Authorization header, and every Resume died instantly with "server
said HTTP 401 ... error 0 KB".  The FLUX.2 Klein 9B backbone (gated
black-forest-labs repo) had the same disease.  And Remove pack could
not clear the state, because the pack status counted shared files
other packs installed as this pack being present.

Everything runs in-process against a fake urlopen (no sockets).
"""
import email.message
import json
import sys
import tempfile
import threading
import unittest
import urllib.error
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w  # noqa: E402

HF_URL = ("https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy/"
          "resolve/main/diffusion_models/"
          "ideogram_4.6_int8_convrot.safetensors")
TOKEN = "hf_test_token_123"


def _headers(pairs):
    message = email.message.Message()
    for key, value in pairs.items():
        message[key] = str(value)
    return message


class _FakeResponse:
    def __init__(self, status, headers, body):
        self.status, self.headers, self.body = status, headers, body
        self.pos = 0

    def read(self, size=-1):
        if size is None or size < 0:
            size = len(self.body) - self.pos
        chunk = self.body[self.pos:self.pos + size]
        self.pos += len(chunk)
        return chunk

    def __enter__(self):
        return self

    def __exit__(self, *args):
        pass


class _GatedServer:
    """A Hugging Face stand-in: 401 unless the request carries the
    token (when one is configured), HEAD/GET over one small file."""

    def __init__(self, data=b"x" * 500, token=None, gated=True):
        self.data, self.token, self.gated = data, token, gated
        self.requests, self.lock = [], threading.Lock()

    def urlopen(self, request, timeout=None):
        method, url = request.get_method(), request.full_url
        auth = request.get_header("Authorization")
        with self.lock:
            self.requests.append({"method": method, "url": url,
                                  "authorization": auth})
        expected = f"Bearer {self.token}" if self.token else None
        if self.gated and (expected is None or auth != expected):
            raise urllib.error.HTTPError(url, 401, "Unauthorized",
                                         _headers({}), None)
        if method == "HEAD":
            return _FakeResponse(200, _headers(
                {"Content-Length": len(self.data), "ETag": '"v1"'}), b"")
        return _FakeResponse(200, _headers(
            {"Content-Length": len(self.data)}), self.data)

    def gets(self):
        return [r for r in self.requests if r["method"] == "GET"]


class _AppDataCase(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        old = w.APP_DATA_DIR
        self.addCleanup(setattr, w, "APP_DATA_DIR", old)
        w.APP_DATA_DIR = self.root / "app-data"
        w.APP_DATA_DIR.mkdir(parents=True)
        real_urlopen = w.urllib.request.urlopen
        self.addCleanup(setattr, w.urllib.request, "urlopen", real_urlopen)

    def _save_token(self, token):
        (w.APP_DATA_DIR / w.HF_TOKEN_FILENAME).write_text(
            json.dumps({"hf_token": token}), encoding="utf-8")


class HfTokenTests(_AppDataCase):
    def test_no_token_file_means_no_authorization(self):
        self.assertIsNone(w._hf_token())
        headers = w._download_headers(HF_URL)
        self.assertNotIn("Authorization", headers)

    def test_token_attached_for_huggingface_only(self):
        self._save_token(TOKEN)
        self.assertEqual(w._hf_token(), TOKEN)
        self.assertEqual(w._download_headers(HF_URL)["Authorization"],
                         f"Bearer {TOKEN}")
        self.assertEqual(w._download_headers(
            "https://hf.co/x/resolve/main/y")["Authorization"],
            f"Bearer {TOKEN}")
        for other in ("https://github.com/Comfy-Org/ComfyUI/releases/x",
                      "https://example.test/model.gguf"):
            self.assertNotIn("Authorization", w._download_headers(other))

    def test_blank_or_corrupt_token_file_means_no_token(self):
        self._save_token("   ")
        self.assertIsNone(w._hf_token())
        (w.APP_DATA_DIR / w.HF_TOKEN_FILENAME).write_text(
            "{not json", encoding="utf-8")
        self.assertIsNone(w._hf_token())
        self.assertNotIn("Authorization", w._download_headers(HF_URL))


class GatedDownloadTests(_AppDataCase):
    def _spec(self, url=HF_URL):
        return {"url": url, "minimum_bytes": 10}

    def test_401_stops_plainly_without_retrying(self):
        server = _GatedServer()  # gated, and no token saved
        w.urllib.request.urlopen = server.urlopen
        dest = self.root / "ideogram_4.6_int8_convrot.safetensors"
        with self.assertRaises(w._GatedDownloadError) as caught:
            w.download_model_file(self._spec(), dest)
        message = str(caught.exception)
        self.assertIn("ideogram_4.6_int8_convrot.safetensors", message)
        self.assertIn("licence-gated", message)
        self.assertIn("Hugging Face token", message)
        self.assertIn("Settings", message)
        self.assertIn(str(dest), message)
        self.assertNotIn("server said HTTP 401", message)
        self.assertEqual(len(server.gets()), 1)  # never retry-looped

    def test_401_on_segments_stops_plainly_without_retrying(self):
        old = {k: getattr(w, k) for k in
               ("DOWNLOAD_SEGMENT_BYTES", "DOWNLOAD_SEGMENT_THRESHOLD_BYTES",
                "DOWNLOAD_CONNECTIONS", "DOWNLOAD_RETRY_DELAY_SECONDS")}
        self.addCleanup(lambda: [setattr(w, k, v) for k, v in old.items()])
        w.DOWNLOAD_SEGMENT_BYTES = 100
        w.DOWNLOAD_SEGMENT_THRESHOLD_BYTES = 100
        w.DOWNLOAD_CONNECTIONS = 4
        w.DOWNLOAD_RETRY_DELAY_SECONDS = 0
        server = _GatedServer(data=b"x" * 1000)
        # HEAD is allowed through (so the segmented path engages); the
        # segment GETs are refused, like a token Hugging Face rejects.
        real = server.urlopen

        def urlopen(request, timeout=None):
            if request.get_method() == "HEAD":
                return _FakeResponse(200, _headers(
                    {"Content-Length": 1000, "ETag": '"v1"'}), b"")
            return real(request, timeout=timeout)

        w.urllib.request.urlopen = urlopen
        dest = self.root / "big.safetensors"
        with self.assertRaises(w._GatedDownloadError) as caught:
            w.download_model_file(self._spec(), dest)
        self.assertIn("licence-gated", str(caught.exception))
        # 10 segments, one attempt each: a 401 is never retried.
        self.assertEqual(len(server.gets()), 10)

    def test_saved_token_lets_the_gated_file_download(self):
        self._save_token(TOKEN)
        server = _GatedServer(token=TOKEN)
        w.urllib.request.urlopen = server.urlopen
        dest = self.root / "file.safetensors"
        done = w.download_model_file(self._spec(), dest)
        self.assertEqual(dest.read_bytes(), server.data)
        self.assertEqual(done["bytes"], len(server.data))
        self.assertTrue(all(
            r["authorization"] == f"Bearer {TOKEN}"
            for r in server.requests))

    def test_ungated_download_is_unchanged_without_a_token(self):
        server = _GatedServer(gated=False)
        w.urllib.request.urlopen = server.urlopen
        dest = self.root / "plain.gguf"
        w.download_model_file(
            {"url": "https://example.test/plain.gguf",
             "minimum_bytes": 10}, dest)
        self.assertEqual(dest.read_bytes(), server.data)
        self.assertTrue(all(r["authorization"] is None
                            for r in server.requests))


def _gated_packs():
    """The gated-pack situation in miniature: a gated pack whose own
    files never arrived, sharing an encoder and a VAE with a pack
    that is fully installed."""
    shared = [
        {"name": "encoder.safetensors", "folder": "text_encoders",
         "alt_folders": [], "shared": True,
         "url": "http://127.0.0.1:1/encoder", "approx_bytes": 1000,
         "minimum_bytes": 100},
        {"name": "vae.safetensors", "folder": "vae",
         "alt_folders": [], "shared": True,
         "url": "http://127.0.0.1:1/vae", "approx_bytes": 1000,
         "minimum_bytes": 100},
    ]

    def spec(name, folder, shared_flag):
        return {"name": name, "folder": folder, "alt_folders": [],
                "shared": shared_flag,
                "url": "http://127.0.0.1:1/" + name,
                "approx_bytes": 2000, "minimum_bytes": 100}

    licence = {"name": "Test Licence", "requires_acceptance": True}
    return {
        "gated": {"label": "Gated", "description": "gated",
                  "licence": licence, "requires_node": None,
                  "profiles": None,
                  "files": [spec("backbone.safetensors",
                                 "diffusion_models", False),
                            spec("lora.safetensors", "loras", False)]
                  + [dict(f) for f in shared]},
        "other": {"label": "Other", "description": "other",
                  "licence": {"name": "Apache 2.0",
                              "requires_acceptance": False},
                  "requires_node": None, "profiles": None,
                  "files": [spec("other.gguf", "unet", False)]
                  + [dict(f) for f in shared]},
    }


class RemoveUnsticksPartialTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.comfy = Path(self.tmp.name) / "ComfyUI"
        (self.comfy / "models").mkdir(parents=True)
        self.packs = _gated_packs()

    def _write(self, folder, name, size=1000):
        path = self.comfy / "models" / folder / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b"x" * size)
        return path

    def _install_shared_and_other(self):
        self._write("text_encoders", "encoder.safetensors")
        self._write("vae", "vae.safetensors")
        self._write("unet", "other.gguf")

    def _status(self, key):
        status = w.model_packs_status(self.comfy, self.packs,
                                      profile="16gb")
        return next(p for p in status["packs"] if p["key"] == key)

    def test_shared_files_alone_do_not_make_a_pack_partial(self):
        self._install_shared_and_other()
        gated = self._status("gated")
        self.assertFalse(gated["installed"])
        self.assertFalse(gated["any_present"])  # was True before 2.1.2
        self.assertTrue(self._status("other")["installed"])

    def test_remove_with_only_shared_files_present(self):
        self._install_shared_and_other()
        result = w.remove_model_pack("gated", confirm=True,
                                     comfy_dir=self.comfy,
                                     packs=self.packs, profile="16gb")
        self.assertEqual(result["own_removed"], 0)
        self.assertEqual(result["removed"], [])
        self.assertEqual({k["name"] for k in result["kept"]},
                         {"encoder.safetensors", "vae.safetensors"})
        # Shared files stay for the pack that needs them...
        self.assertTrue((self.comfy / "models/text_encoders"
                         / "encoder.safetensors").is_file())
        self.assertTrue((self.comfy / "models/vae"
                         / "vae.safetensors").is_file())
        # ...and the gated pack reads as a clean not-installed.
        gated = self._status("gated")
        self.assertFalse(gated["installed"])
        self.assertFalse(gated["any_present"])

    def test_remove_clears_a_partial_own_file_and_its_state(self):
        self._install_shared_and_other()
        backbone = self._write("diffusion_models",
                               "backbone.safetensors", 50)  # undersize
        state = w._download_state_path(backbone)
        state.write_text("{}", encoding="utf-8")
        gated = self._status("gated")
        self.assertTrue(gated["any_present"])  # a real partial counts
        result = w.remove_model_pack("gated", confirm=True,
                                     comfy_dir=self.comfy,
                                     packs=self.packs, profile="16gb")
        self.assertEqual(result["own_removed"], 1)
        self.assertFalse(backbone.exists())
        self.assertFalse(state.exists())
        gated = self._status("gated")
        self.assertFalse(gated["installed"])
        self.assertFalse(gated["any_present"])

    def test_remove_counts_an_installed_own_file(self):
        self._install_shared_and_other()
        self._write("diffusion_models", "backbone.safetensors")
        result = w.remove_model_pack("gated", confirm=True,
                                     comfy_dir=self.comfy,
                                     packs=self.packs, profile="16gb")
        self.assertEqual(result["own_removed"], 1)
        self.assertEqual(len(result["removed"]), 1)
        self.assertFalse(self._status("gated")["any_present"])


if __name__ == "__main__":
    unittest.main()
