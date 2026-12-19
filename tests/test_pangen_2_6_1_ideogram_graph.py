"""PanGen 2.6.1: the Ideogram 4.6 graph's node-input contract.

The real-Windows failure this pins: every Ideogram job died in
about 3 seconds with "ComfyUI generation failed in
Ideogram46MagicPrompt: Boolean value of Tensor with more than one
value is ambiguous".  Both Ideogram46MagicPrompt and
ReferenceMultiLatent declare their `images` input as a ComfyUI V3
Autogrow input, and ReferenceMultiLatent's `resolution` is a
DynamicCombo.  In an API prompt those are NOT plain links/values:

* Autogrow slots travel as flat dotted keys -- Magic Prompt's
  TemplateNames slots are image1..image50, Reference Multi
  Latent's TemplatePrefix slots are image0..image99 -- and the
  executor nests them into the dict the node code reads
  (`(images or {}).values()` / `sorted(images or {})`).
* A plain `"images": [node, slot]` link hands the node the raw
  image tensor instead, and the node's first statement,
  `(images or {})`, raises the ambiguous-tensor error.
* The DynamicCombo selection travels as the plain option string
  ("keep resolution"); the executor wraps it into the dict the
  node indexes (`resolution["resolution"]`).

These tests build the graph for a wallpaper job with a blank
prompt and with a user prompt (the failing report had a saved
prompt set) and validate EVERY node's inputs against the
contract the official "Ideogram 4.6: Image Edit" template and
the nodes' own schemas (comfy_extras/nodes_ideogram4.py and
comfy_extras/nodes_edit_model.py) define.  No GPU is involved:
this catches the wiring class of mismatch, and the real-node
proof remains a run on real hardware.
"""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402

# Output counts per node class in the graph (from the nodes'
# own schemas), used to check every link's output index.
OUTPUT_COUNTS = {
    "UNETLoader": 1, "CLIPLoader": 1, "VAELoader": 1,
    "LoraLoader": 2, "LoadImage": 2, "Ideogram46MagicPrompt": 1,
    "CLIPTextEncode": 1, "ReferenceMultiLatent": 3,
    "BasicGuider": 1, "Ideogram4Scheduler": 1, "KSamplerSelect": 1,
    "RandomNoise": 1, "SamplerCustomAdvanced": 2, "VAEDecode": 1,
    "SaveImage": 0,
}

# The per-node input contract: name -> (kind, expected).  Kinds:
# "link" (value is exactly [node_id, output_index]), "str",
# "int", "float", "autogrow" (the value lives under dotted keys,
# checked separately), "combo" (a DynamicCombo option string).
def contract(prompt, size):
    width, height = size
    return {
        "1": ("UNETLoader", {
            "unet_name": ("str", w.IDEOGRAM_FILES["unet"]),
            "weight_dtype": ("str", "default")}),
        "2": ("CLIPLoader", {
            "clip_name": ("str", w.IDEOGRAM_FILES["clip"]),
            "type": ("str", "ideogram4"),
            "device": ("str", "cpu")}),
        "3": ("VAELoader", {
            "vae_name": ("str", w.IDEOGRAM_FILES["vae"])}),
        "4": ("LoraLoader", {
            "model": ("link", ["1", 0]), "clip": ("link", ["2", 0]),
            "lora_name": ("str", w.IDEOGRAM_FILES["lora"]),
            "strength_model": ("float", 0.0),
            "strength_clip": ("float", 1.0)}),
        "5": ("LoadImage", {"image": ("str", "canvas.png")}),
        "6": ("Ideogram46MagicPrompt", {
            "clip": ("link", ["4", 1]),
            "prompt": ("str", prompt),
            "seed": ("int", 7),
            "width": ("int", width), "height": ("int", height),
            "max_length": ("int", 8192),
            "temperature": ("float", 0.7), "top_k": ("int", 20),
            "top_p": ("float", 0.8),
            "images": ("autogrow", {"image1": ["5", 0]})}),
        "7": ("CLIPTextEncode", {
            "text": ("link", ["6", 0]), "clip": ("link", ["2", 0])}),
        "8": ("ReferenceMultiLatent", {
            "positive": ("link", ["7", 0]),
            "vae": ("link", ["3", 0]),
            "resolution": ("combo", "keep resolution"),
            "images": ("autogrow", {"image0": ["5", 0]})}),
        "9": ("BasicGuider", {
            "model": ("link", ["1", 0]),
            "conditioning": ("link", ["8", 0])}),
        "10": ("Ideogram4Scheduler", {
            "steps": ("int", 12), "width": ("int", width),
            "height": ("int", height), "mu": ("float", 1.25),
            "std": ("float", 2.25), "alpha": ("float", 0.25)}),
        "11": ("KSamplerSelect", {"sampler_name": ("str", "euler")}),
        "12": ("RandomNoise", {"noise_seed": ("int", 7)}),
        "13": ("SamplerCustomAdvanced", {
            "noise": ("link", ["12", 0]),
            "guider": ("link", ["9", 0]),
            "sampler": ("link", ["11", 0]),
            "sigmas": ("link", ["10", 0]),
            "latent_image": ("link", ["8", 2])}),
        "14": ("VAEDecode", {
            "samples": ("link", ["13", 0]), "vae": ("link", ["3", 0])}),
        "15": ("SaveImage", {
            "images": ("link", ["14", 0]),
            "filename_prefix": ("str", "wallpaper_ideogram")}),
    }


def nest_autogrow(inputs, base):
    """What ComfyUI's executor does with an Autogrow input:
    fold the flat dotted keys into {base: {slot: link}}."""
    nested = {}
    for key, value in inputs.items():
        if key.startswith(base + "."):
            nested[key[len(base) + 1:]] = value
    return {base: nested} if nested else {}


class IdeogramGraphContractTests(unittest.TestCase):
    def check_graph(self, prompt):
        # The failing job: Ultrawide 3754x1056, Standard, 12 steps.
        graph = w.build_ideogram_workflow("canvas.png", prompt, 7, 12,
                                          (3754, 1056))
        expected = contract(prompt, (3754, 1056))
        self.assertEqual(set(graph), set(expected))
        for node_id, (class_type, inputs_contract) in expected.items():
            node = graph[node_id]
            self.assertEqual(node["class_type"], class_type, node_id)
            inputs = node["inputs"]
            for name, (kind, want) in inputs_contract.items():
                if kind == "autogrow":
                    # The crash shape: a bare `images` link.
                    self.assertNotIn(name, inputs,
                                     f"{node_id} {name}: plain link "
                                     "is the 2.6.0 crash")
                    nested = nest_autogrow(inputs, name)
                    self.assertEqual(nested, {name: want},
                                     f"{node_id} {name}")
                    continue
                self.assertIn(name, inputs, f"{node_id} {name}")
                value = inputs[name]
                if kind == "link":
                    self.assertEqual(value, want,
                                     f"{node_id} {name}")
                elif kind == "str":
                    self.assertIsInstance(value, str)
                    self.assertEqual(value, want)
                elif kind == "int":
                    self.assertIsInstance(value, int)
                    self.assertNotIsInstance(value, bool)
                    self.assertEqual(value, want)
                elif kind == "float":
                    self.assertIsInstance(value, (int, float))
                    self.assertNotIsInstance(value, bool)
                    self.assertEqual(float(value), want)
                elif kind == "combo":
                    # DynamicCombo: the plain option string; the
                    # executor wraps it for resolution["resolution"].
                    self.assertIsInstance(value, str)
                    self.assertIn(value, ("keep resolution", "resize"))
                    self.assertEqual(value, want)
            # No undeclared inputs sneak in.
            declared = set()
            for name, (kind, _want) in inputs_contract.items():
                if kind == "autogrow":
                    declared |= {f"{name}.{slot}" for slot in _want}
                else:
                    declared.add(name)
            self.assertEqual(set(inputs), declared,
                             f"{node_id} input keys")
        # Every link in the graph points at a real node and a
        # real output slot of that node's class.
        for node_id, node in graph.items():
            for key, value in node["inputs"].items():
                if isinstance(value, list):
                    target, slot = value
                    self.assertIn(target, graph, f"{node_id} {key}")
                    target_class = graph[target]["class_type"]
                    self.assertLess(slot, OUTPUT_COUNTS[target_class],
                                    f"{node_id} {key}")
        # No Snapback (PanGen composites the original itself).
        self.assertNotIn("Ideogram46Snapback",
                         [n["class_type"] for n in graph.values()])
        return graph

    def test_blank_prompt_graph_matches_template_contract(self):
        self.check_graph("")

    def test_user_prompt_graph_matches_template_contract(self):
        self.check_graph("a vintage 1950s diner kitchen, warm light")

    def test_autogrow_slots_use_each_nodes_own_names(self):
        # Magic Prompt's TemplateNames start at image1;
        # ReferenceMultiLatent's TemplatePrefix starts at image0.
        # Swapping them would silently drop the reference.
        graph = self.check_graph("extend the scene")
        self.assertEqual(graph["6"]["inputs"]["images.image1"],
                         ["5", 0])
        self.assertNotIn("images.image0", graph["6"]["inputs"])
        self.assertEqual(graph["8"]["inputs"]["images.image0"],
                         ["5", 0])
        self.assertNotIn("images.image1", graph["8"]["inputs"])


if __name__ == "__main__":
    unittest.main()
