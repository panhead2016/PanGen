"""PanGen 2.2.2: the Ideogram 4.6 GGUF route for 16GB cards.

molbal's GGUF builds of the backbone (Q6_K default, Q4_K_M
lighter) load through molbal's ComfyUI-GGUF fork (Dynamic VRAM
loader) so the backbone and the INT8 Qwen3-VL encoder take turns
in VRAM, instead of the INT8 route's encoder living on CPU.  The
INT8 route stays exactly as it was; neither route falls back to
the other.
"""
import io
import sys
import tempfile
import unittest
import zipfile as zip_module
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402

Q6 = "ideogram_4.6_dev-Q6_K.gguf"
Q4 = "ideogram_4.6_dev-Q4_K_M.gguf"
SHARED = ["qwen3vl_8b_int8_convrot.safetensors",
          "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
          "flux2-vae.safetensors"]


def _node_dir(comfy, nodes_text, loader_text=None):
    node = Path(comfy) / "custom_nodes" / "ComfyUI-GGUF"
    node.mkdir(parents=True)
    (node / "nodes.py").write_text(nodes_text, encoding="utf-8")
    if loader_text is not None:
        (node / "loader.py").write_text(loader_text, encoding="utf-8")
    return node


CITY96_NODES = "class UnetLoaderGGUF:\n    pass\n"
CITY96_LOADER = "IMG_ARCH_LIST = ['flux']\n"
FORK_NODES = ("class UnetLoaderGGUF:\n    pass\n"
              "class UnetLoaderGGUFDynamicVRAM(UnetLoaderGGUF):\n"
              "    pass\n")
FORK_LOADER = "IMG_ARCH_LIST = ['flux', 'ideogram', 'ideogram46']\n"


class GgufCatalogTests(unittest.TestCase):
    def test_version_and_defs(self):
        self.assertEqual(w.VERSION, "2.2.15")
        for key, file_name, route in (
                ("ideogram_46_gguf_q6_k", Q6, "gguf_q6_k"),
                ("ideogram_46_gguf_q4_k_m", Q4, "gguf_q4_k_m")):
            row = w.WALLPAPER_MODEL_DEFS[key]
            self.assertEqual(row["engine"], "ideogram")
            self.assertEqual(row["file"], file_name)
            self.assertEqual(row["ideogram_route"], route)
            self.assertEqual(row["auto_steps"], 12)
            self.assertIn(key, w.WALLPAPER_MODEL_ORDER["16gb"])
            self.assertNotIn(key, w.WALLPAPER_MODEL_ORDER["12gb"])
            self.assertNotIn(key, w.WALLPAPER_MODEL_ORDER["8gb"])
        # The INT8 def carries no route and stays in the order.
        self.assertNotIn("ideogram_route",
                         w.WALLPAPER_MODEL_DEFS["ideogram_46"])
        self.assertIn("ideogram_46", w.WALLPAPER_MODEL_ORDER["16gb"])

    def test_default_is_gguf_q6_k(self):
        self.assertEqual(
            w.default_model_key_for_engine("ideogram", "16gb"),
            "ideogram_46_gguf_q6_k")

    def test_packs(self):
        for key, file_name, total in (
                ("ideogram_46_gguf_q6_k", Q6, 18_873_092_988),
                ("ideogram_46_gguf_q4_k_m", Q4, 17_406_643_068)):
            pack = w.MODEL_PACKS[key]
            self.assertEqual(pack["label"],
                             w.WALLPAPER_MODEL_DEFS[key]
                             ["installer_toggle"])
            self.assertEqual(pack["profiles"], ["16gb"])
            self.assertEqual(pack["requires_node"], "comfyui-gguf")
            self.assertTrue(pack["requires_gguf_fork"])
            # Same Ideogram licence gate as the INT8 pack, never
            # auto-accepted.
            self.assertIs(pack["licence"],
                          w.MODEL_PACKS["ideogram_46"]["licence"])
            self.assertTrue(pack["licence"]["requires_acceptance"])
            names = [f["name"] for f in pack["files"]]
            self.assertEqual(names, [file_name] + SHARED)
            backbone = pack["files"][0]
            self.assertEqual(
                backbone["url"],
                "https://huggingface.co/molbal/Ideogram-4.6-gguf"
                "/resolve/main/" + file_name)
            self.assertEqual(backbone["folder"], "unet")
            self.assertEqual(backbone["alt_folders"],
                             ["diffusion_models"])
            self.assertEqual(backbone["hardlink_folders"],
                             ["diffusion_models"])
            self.assertFalse(backbone["shared"])
            self.assertEqual(sum(f["approx_bytes"]
                                 for f in pack["files"]), total)
            # Every shared file is marked shared in the GGUF packs,
            # so status and Remove judge them as shared (2.1.2).
            for spec in pack["files"][1:]:
                self.assertTrue(spec["shared"], spec["name"])
            # The encoder is the INT8 safetensors file, never a
            # GGUF: a GGUF Qwen3-VL encoder is silently wrong.
            encoder = pack["files"][1]
            self.assertTrue(encoder["name"].endswith(".safetensors"))
            self.assertNotIn(".gguf", encoder["url"])

    def test_required_specs_route_to_own_pack(self):
        for key, file_name in (("ideogram_46_gguf_q6_k", Q6),
                               ("ideogram_46_gguf_q4_k_m", Q4),
                               ("ideogram_46",
                                "ideogram_4.6_int8_convrot.safetensors")):
            specs = w._wallpaper_required_specs(key)
            self.assertEqual(specs[0]["name"], file_name)
            self.assertEqual([s["name"] for s in specs[1:]], SHARED)


class GgufGraphTests(unittest.TestCase):
    def test_gguf_graph_swaps_only_loader_and_clip_device(self):
        base = w.build_ideogram_workflow("c.png", "extend it", 7, 12,
                                         (768, 768))
        gguf = w.build_ideogram_workflow("c.png", "extend it", 7, 12,
                                         (768, 768), gguf_unet=Q6)
        self.assertEqual(base["1"]["class_type"], "UNETLoader")
        self.assertEqual(base["1"]["inputs"]["unet_name"],
                         w.IDEOGRAM_FILES["unet"])
        self.assertEqual(base["2"]["inputs"]["device"], "cpu")
        self.assertEqual(gguf["1"],
                         {"class_type": "UnetLoaderGGUFDynamicVRAM",
                          "inputs": {"unet_name": Q6}})
        self.assertEqual(gguf["2"]["inputs"]["device"], "default")
        self.assertEqual(gguf["2"]["inputs"]["clip_name"],
                         w.IDEOGRAM_FILES["clip"])
        # Every other node is byte-identical: Magic Prompt consumes
        # the CLIP, ReferenceMultiLatent the conditioning.
        for node_id in base:
            if node_id in ("1", "2"):
                continue
            self.assertEqual(gguf[node_id], base[node_id], node_id)
        self.assertEqual(gguf["6"]["inputs"]["images.image1"], ["5", 0])
        self.assertEqual(gguf["8"]["inputs"]["images.image0"], ["5", 0])
        self.assertEqual(gguf["9"]["inputs"]["model"], ["1", 0])
        self.assertNotIn("SnapbackLatentToOriginalSize",
                         [n["class_type"] for n in gguf.values()])

    def test_route_resolution_never_crosses(self):
        self.assertIsNone(w.ideogram_gguf_unet(
            w.WALLPAPER_MODEL_DEFS["ideogram_46"]))
        self.assertIsNone(w.ideogram_gguf_unet(None))
        self.assertEqual(w.ideogram_gguf_unet(
            w.WALLPAPER_MODEL_DEFS["ideogram_46_gguf_q6_k"]), Q6)
        self.assertEqual(w.ideogram_gguf_unet(
            w.WALLPAPER_MODEL_DEFS["ideogram_46_gguf_q4_k_m"]), Q4)
        with self.assertRaisesRegex(ValueError, "Unknown Ideogram route"):
            w.ideogram_gguf_unet({"ideogram_route": "gguf_q8_0"})

    def test_no_silent_fallback_in_resolution(self):
        # Only the GGUF backbone on disk: the INT8 route refuses,
        # the GGUF route resolves; and the mirror image.  Files
        # are sparse, sized to each spec's catalog minimum, so
        # _file_status reads them as installed, not partial.
        def place(comfy, key):
            for spec in w._wallpaper_required_specs(key):
                target = comfy / "models" / spec["folder"]
                target.mkdir(parents=True, exist_ok=True)
                with open(target / spec["name"], "wb") as handle:
                    handle.truncate(spec["minimum_bytes"])

        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            place(comfy, "ideogram_46_gguf_q6_k")
            gguf = w.resolve_wallpaper_model(
                "ideogram_46_gguf_q6_k", "16gb",
                {"comfy_dir": str(comfy)})
            self.assertEqual(gguf["key"], "ideogram_46_gguf_q6_k")
            with self.assertRaisesRegex(ValueError, "not installed"):
                w.resolve_wallpaper_model(
                    "ideogram_46", "16gb", {"comfy_dir": str(comfy)})
        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            place(comfy, "ideogram_46")
            int8 = w.resolve_wallpaper_model(
                "ideogram_46", "16gb", {"comfy_dir": str(comfy)})
            self.assertEqual(int8["key"], "ideogram_46")
            with self.assertRaisesRegex(ValueError, "not installed"):
                w.resolve_wallpaper_model(
                    "ideogram_46_gguf_q6_k", "16gb",
                    {"comfy_dir": str(comfy)})


class GgufNodeTests(unittest.TestCase):
    def test_node_url_is_the_pinned_fork(self):
        self.assertEqual(
            w.GGUF_NODE_URL,
            "https://github.com/molbal/ComfyUI-GGUF/archive/refs/"
            "tags/v26-12-09.zip")
        self.assertEqual(w.GGUF_NODE_ARCHIVE,
                         "ComfyUI-GGUF-molbal-v26-12-09.zip")

    def test_fork_detection(self):
        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            self.assertFalse(w.gguf_node_supports_ideogram(comfy))
            _node_dir(comfy, CITY96_NODES, CITY96_LOADER)
            self.assertTrue(w.gguf_node_installed(comfy))
            self.assertFalse(w.gguf_node_supports_ideogram(comfy))
        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            _node_dir(comfy, FORK_NODES, FORK_LOADER)
            self.assertTrue(w.gguf_node_supports_ideogram(comfy))
        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            # Dynamic VRAM node without the architecture is not
            # enough, and vice versa.
            _node_dir(comfy, FORK_NODES, CITY96_LOADER)
            self.assertFalse(w.gguf_node_supports_ideogram(comfy))

    def test_pack_status_reports_fork_capability(self):
        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            _node_dir(comfy, CITY96_NODES, CITY96_LOADER)
            packs = {row["key"]: row for row in
                     w.model_packs_status(comfy)["packs"]}
            self.assertTrue(packs["flux_fill_q6_k"]["node_installed"])
            self.assertFalse(
                packs["ideogram_46_gguf_q6_k"]["node_installed"])
            self.assertFalse(
                packs["ideogram_46_gguf_q4_k_m"]["node_installed"])

    def test_ensure_upgrades_city96_and_keeps_backup(self):
        with tempfile.TemporaryDirectory() as tmp:
            comfy = Path(tmp) / "ComfyUI"
            node = _node_dir(comfy, CITY96_NODES, CITY96_LOADER)
            # No upgrade asked for: city96 is left exactly as is.
            self.assertFalse(w._ensure_gguf_node(comfy))
            self.assertEqual(
                (node / "nodes.py").read_text(encoding="utf-8"),
                CITY96_NODES)
            buffer = io.BytesIO()
            with zip_module.ZipFile(buffer, "w",
                                    zip_module.ZIP_STORED) as bundle:
                bundle.writestr("ComfyUI-GGUF-26-12-09/nodes.py",
                                FORK_NODES)
                bundle.writestr("ComfyUI-GGUF-26-12-09/loader.py",
                                FORK_LOADER)
                bundle.writestr("ComfyUI-GGUF-26-12-09/pad.bin",
                                b"x" * 12000)
            payload = buffer.getvalue()
            old = w.download_model_file

            def fake_download(spec, dest, cancel_event=None):
                Path(dest).write_bytes(payload)

            w.download_model_file = fake_download
            self.addCleanup(setattr, w, "download_model_file", old)
            downloads = Path(tmp) / "downloads"
            downloads.mkdir()
            self.assertTrue(w._ensure_gguf_node(
                comfy, download_dir=downloads, require_ideogram=True))
            # Fork in place; city96 kept as a backup outside
            # custom_nodes, so ComfyUI cannot load both builds.
            self.assertTrue(w.gguf_node_supports_ideogram(comfy))
            backup = comfy / w.GGUF_NODE_BACKUP
            self.assertEqual(
                (backup / "nodes.py").read_text(encoding="utf-8"),
                CITY96_NODES)
            self.assertFalse(
                (comfy / "custom_nodes" / w.GGUF_NODE_BACKUP).exists())
            # The archive landed under the fork's own name, never
            # the old city96 one (a cached city96 zip must never be
            # resumed against the fork URL).
            self.assertTrue((downloads / w.GGUF_NODE_ARCHIVE).is_file())
            self.assertFalse(
                (downloads / "ComfyUI-GGUF-main.zip").exists())
            # Second call: the fork is already there.
            self.assertFalse(w._ensure_gguf_node(
                comfy, require_ideogram=True))


class FillRegressionTests(unittest.TestCase):
    def test_fill_graph_and_specs_unchanged(self):
        # The fork keeps city96's UnetLoaderGGUF (output 0 is the
        # MODEL); the Fill graphs must still build against it.
        graph = w.build_mask_workflow("img.png", "mask.png", "p", 7)
        self.assertEqual(graph["1"]["class_type"], "UnetLoaderGGUF")
        self.assertIn("flux1-fill-dev", graph["1"]["inputs"]["unet_name"])
        self.assertEqual(graph["9"]["inputs"]["model"], ["1", 0])
        specs = w._wallpaper_required_specs("q6_k")
        self.assertEqual(specs[0]["name"], "flux1-fill-dev-Q6_K.gguf")
        pack = w.MODEL_PACKS["flux_fill_q6_k"]
        self.assertEqual(pack["requires_node"], "comfyui-gguf")
        self.assertFalse(pack.get("requires_gguf_fork"))


if __name__ == "__main__":
    unittest.main()
