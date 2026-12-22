#!/usr/bin/env python3
"""PanGen backend: edit, create, extend, and tools.

The invisible local backend for the native Windows app.  It answers only
that program on 127.0.0.1 (JSON and image files, never a webpage, and it
never opens anything itself) and sends workflows to a local ComfyUI
instance.  Qwen-Image 2.1 (16GB, and an optional 12GB pack) or FLUX.2 Klein
handles reference edits and Cut out a logo; Klein alone does text-to-image
creation, and Qwen 2.1 Outpaint or FLUX.1 Fill handles specialised extension,
where the whole source photo is fitted without cropping and composited
back over its exact final-frame rectangle afterwards.  FLUX.1 Fill also
does painted-mask edits (the original is composited back outside the
feathered mask), ComfyUI core nodes do AI upscale, and BiRefNet ONNX
background removal runs on CPU in this process.

Generation never contacts a cloud service.  The one exception is the
in-app model manager: it downloads model files only when the user picks
a pack and presses Download (the same URLs the installer uses).
"""

from __future__ import annotations

import base64
import concurrent.futures
import ctypes
import hashlib
import http.client
import io
import json
import math
import os
import random
import re
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import zipfile
from array import array
from collections import Counter, deque
from dataclasses import asdict, dataclass
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from PIL import Image, ImageChops, ImageFilter, ImageOps, PngImagePlugin

APP_DIR = Path(__file__).resolve().parent
ROOT_DIR = APP_DIR.parent
OUTPUT_DIR = ROOT_DIR / "output"
APP_DATA_DIR = ROOT_DIR / "app-data"  # history/presets/thumbs; never output/
COMFY_URL = os.environ.get("COMFYUI_URL", "http://127.0.0.1:8188").rstrip("/")
HOST = "127.0.0.1"
PORT = int(os.environ.get("WALLPAPER_APP_PORT", "8765"))
# The one backend version.  The native program carries the same release
# as Windows metadata 2.2.8; BACKEND_BUILD below still distinguishes
# stale code within a version, because a version string alone cannot.
VERSION = "2.2.15"

# This file's hash, taken once at import.  The launcher hashes the
# installed app/wallpaper_app.py on disk and compares, so a backend left
# running from before an update keeps reporting its own old hash even
# after Setup overwrites the file -- recomputing per request would make
# a stale process look current, which is exactly the 2026-12-14 bug
# (a new window offering 7680x2160 upscale to a backend that predated
# the key and refused it).  A backend too old to send the field at all
# is stale by the same comparison.
BACKEND_BUILD = hashlib.sha256(Path(__file__).read_bytes()).hexdigest()

# The window's wallpaper prefill, mirrored here only so an exact copy
# of the pre-v6 default restored from History or a saved batch can be
# recognised.  "Empty background" contradicted the edge-completion
# instruction appended below: the model was told the new area was empty
# and to finish a cut-off subject in it at the same time.  Only this
# exact known default is ever mapped; arbitrary user words are not
# rewritten.
BACKGROUND_PROMPT = (
    "the same scene and background continuing naturally in every "
    "direction, matching the exact location, architecture, landscape, "
    "furniture, surfaces, colors, lighting, shadows, perspective, "
    "focus, depth of field, and photographic grain, realistic geometry "
    "and scale, plain uncluttered continuation, no unrelated objects, "
    "text, logos, or repeated elements")
OLD_BACKGROUND_PROMPT = (
    "the same empty background continuing naturally in every direction, "
    "matching the exact location, architecture, landscape, furniture, "
    "surfaces, colors, lighting, shadows, perspective, focus, depth of "
    "field, and photographic grain, realistic geometry and scale, plain "
    "uncluttered continuation, no unrelated objects, text, logos, or "
    "repeated elements")


def upgrade_background_prompt(text=""):
    """Exact pre-v6 prefill -> current prefill; anything else as-is."""
    text = (text or "").strip()
    return BACKGROUND_PROMPT if text == OLD_BACKGROUND_PROMPT else text


DEFAULT_PROMPT = (
    "plain natural background scenery continuing the picture, anything "
    "cut off at the edges continued at the same scale with correct "
    "anatomy and separate limbs, plain quiet setting, "
    "soft daylight, matching colours and texture, photorealistic"
)

# The Full-frame engine's built-in scene instruction when the
# prompt is blank (2.1.0): the Edit model gets one plain sentence
# saying what Gemini-style regeneration should do with the frame.
FULL_FRAME_DEFAULT_PROMPT = (
    "Extend the scene naturally to fill the whole frame, keeping "
    "the same person, the same outfit and the same photographic "
    "style, with matching light and colours.")

# The Ideogram engine's built-in instruction when the prompt is
# blank (2.1.0): describe the change (fill the grey/stretched pad
# with the scene continuing) and what must not move, which is how
# Ideogram's own edit template says to prompt it.
IDEOGRAM_DEFAULT_PROMPT = (
    "Extend the scene naturally to fill the whole frame, keeping "
    "the person, the outfit and everything already in the picture "
    "exactly as they are, with matching light, colours and "
    "photographic style.")

def wallpaper_prompt(text=""):
    """FLUX Fill wants a description of the missing picture, not Gemini-style
    instructions.  It still has to finish what the crop cut off -- a
    finger, a chair leg, a roofline -- so the description says so in
    general terms, then keeps everything else plain background."""
    text = upgrade_background_prompt(text)
    if not text:
        return DEFAULT_PROMPT
    return (text.rstrip(". ") + ", anything cut off at the edges continued "
            "naturally at the same scale, never stretched to fill the "
            "frame, correct anatomy and separate limbs, no added "
            "accessories, plain continuing background scenery, "
            "photorealistic, matching light, colours and texture")

# Generation canvases are multiples of 16.  "Full" for iPhone/iPad is the
# final frame rounded UP to a multiple of 16, never down: the few extra
# pixels are generated padding on the right/bottom and only that generated
# padding is trimmed.  The source photo is never cropped.
PRESETS_16GB = {
    "iphone": {
        "label": "iPhone",
        "final": (1320, 2860),
        "anchor": "bottom",
        "modes": {
            "full": {
                "label": "Full Res — native generation 1328x2864, final file 1320x2860",
                "generation": (1328, 2864),
                "kind": "padded-full",
            },
            "safe": {
                "label": "Safe — native generation 960x2080, final file 1320x2860",
                "generation": (960, 2080),
                "kind": "scaled",
            },
        },
    },
    "ipad": {
        "label": "iPad",
        "final": (1320, 1760),
        "anchor": "bottom",
        "modes": {
            "full": {
                "label": "Full Res — native generation 1328x1760, final file 1320x1760",
                "generation": (1328, 1760),
                "kind": "padded-full",
            },
            "safe": {
                "label": "Safe — native generation 1008x1344, final file 1320x1760",
                "generation": (1008, 1344),
                "kind": "scaled",
            },
        },
    },
    "ultrawide": {
        "label": "Ultrawide",
        "final": (3754, 1056),
        "anchor": "center",
        "modes": {
            "full": {
                "label": "Working Res — native generation 3760x1056, final file 3754x1056",
                "generation": (3760, 1056),
                "kind": "padded-full",
            },
            "safe": {
                "label": "Safe — native generation 2560x720, final file 3754x1056",
                "generation": (2560, 720),
                "kind": "scaled",
            },
        },
    },
    # Desktop frames are centre-anchored.  FLUX Fill builds them from
    # limited context windows, so a large total canvas does not mean one
    # large model pass -- it means more passes, and it can still be slow.
    # Full rounds the final frame UP to a multiple of 16 where needed and
    # trims only that generated padding.
    "mac": {
        "label": "Mac", "final": (3024, 1964), "anchor": "center",
        "modes": {
            "full": {"label": "Full Res — native generation 3024x1968, final file 3024x1964",
                     "generation": (3024, 1968), "kind": "padded-full"},
            "safe": {"label": "Safe — native generation 1760x1152, final file 3024x1964",
                     "generation": (1760, 1152), "kind": "scaled"}}},
    "3840": {
        "label": "3840x2160", "final": (3840, 2160), "anchor": "center",
        "modes": {
            "full": {"label": "Full Res — native generation 3840x2160, final file 3840x2160",
                     "generation": (3840, 2160), "kind": "padded-full"},
            "safe": {"label": "Safe — native generation 1920x1088, final file 3840x2160",
                     "generation": (1920, 1088), "kind": "scaled"}}},
    "2560": {
        "label": "2560x1440", "final": (2560, 1440), "anchor": "center",
        "modes": {
            "full": {"label": "Full Res — native generation 2560x1440, final file 2560x1440",
                     "generation": (2560, 1440), "kind": "padded-full"},
            "safe": {"label": "Safe — native generation 1792x1008, final file 2560x1440",
                     "generation": (1792, 1008), "kind": "scaled"}}},
    "1920": {
        "label": "1920x1080", "final": (1920, 1080), "anchor": "center",
        "modes": {
            "full": {"label": "Full Res — native generation 1920x1088, final file 1920x1080",
                     "generation": (1920, 1088), "kind": "padded-full"},
            "safe": {"label": "Safe — native generation 1280x720, final file 1920x1080",
                     "generation": (1280, 720), "kind": "scaled"}}},
}

# 8GB profile: deliberately NOT full-res. A 5.24 GB Q3_K_S transformer,
# text encoders on CPU, tiled VAE decode, and about 1.2 megapixels native.
# Final files are resized to the wallpaper size and the real photo is
# composited back at final size, so the subject stays the original photo.
PRESETS_8GB = {
    "iphone": {"label": "iPhone", "final": (1320, 2860), "anchor": "bottom", "modes": {
        "standard": {"label": "8GB Standard — native generation 768x1664, final file 1320x2860 (not full-res generation)", "generation": (768, 1664), "kind": "scaled"},
        "safe": {"label": "8GB Safe — native generation 576x1248, final file 1320x2860", "generation": (576, 1248), "kind": "scaled"}}},
    "ipad": {"label": "iPad", "final": (1320, 1760), "anchor": "bottom", "modes": {
        "standard": {"label": "8GB Standard — native generation 960x1280, final file 1320x1760 (not full-res generation)", "generation": (960, 1280), "kind": "scaled"},
        "safe": {"label": "8GB Safe — native generation 768x1024, final file 1320x1760", "generation": (768, 1024), "kind": "scaled"}}},
    "ultrawide": {"label": "Ultrawide", "final": (3754, 1056), "anchor": "center", "modes": {
        "standard": {"label": "8GB Standard — native generation 2048x576, final file 3754x1056", "generation": (2048, 576), "kind": "scaled"},
        "safe": {"label": "8GB Safe — native generation 1536x432, final file 3754x1056", "generation": (1536, 432), "kind": "scaled"}}},
    "mac": {"label": "Mac", "final": (3024, 1964), "anchor": "center", "modes": {
        "standard": {"label": "8GB Standard — native generation 1360x880, final file 3024x1964 (not full-res generation)", "generation": (1360, 880), "kind": "scaled"},
        "safe": {"label": "8GB Safe — native generation 1056x688, final file 3024x1964", "generation": (1056, 688), "kind": "scaled"}}},
    "3840": {"label": "3840x2160", "final": (3840, 2160), "anchor": "center", "modes": {
        "standard": {"label": "8GB Standard — native generation 1456x816, final file 3840x2160 (not full-res generation)", "generation": (1456, 816), "kind": "scaled"},
        "safe": {"label": "8GB Safe — native generation 1136x640, final file 3840x2160", "generation": (1136, 640), "kind": "scaled"}}},
    "2560": {"label": "2560x1440", "final": (2560, 1440), "anchor": "center", "modes": {
        "standard": {"label": "8GB Standard — native generation 1456x816, final file 2560x1440 (not full-res generation)", "generation": (1456, 816), "kind": "scaled"},
        "safe": {"label": "8GB Safe — native generation 1136x640, final file 2560x1440", "generation": (1136, 640), "kind": "scaled"}}},
    "1920": {"label": "1920x1080", "final": (1920, 1080), "anchor": "center", "modes": {
        "standard": {"label": "8GB Standard — native generation 1456x816, final file 1920x1080 (not full-res generation)", "generation": (1456, 816), "kind": "scaled"},
        "safe": {"label": "8GB Safe — native generation 1136x640, final file 1920x1080", "generation": (1136, 640), "kind": "scaled"}}},
}

# 12GB profile (RTX 3060 12GB, confirmed 2026-12-14): Qwen wallpaper
# stays 16GB-only (1.6 adds an optional about-1 MP Qwen Edit/logo pack
# only) and FLUX Fill stays Q3_K_S --
# Q6_K is 9.86 GB before VAE/activations, so on 12GB it would spill.  The
# headroom goes into native size instead: roughly 1.7 MP Extend, Safe = the 8GB Standard canvases, CPU text
# encoders, tiled VAE, but no ComfyUI --lowvram.  Untested on a real 3060 until the other user runs it.
PRESETS_12GB = {
    "iphone": {"label": "iPhone", "final": (1320, 2860), "anchor": "bottom", "modes": {
        "standard": {"label": "12GB Standard — native generation 896x1952, final file 1320x2860 (not full-res generation)", "generation": (896, 1952), "kind": "scaled"},
        "safe": {"label": "12GB Safe — native generation 768x1664, final file 1320x2860", "generation": (768, 1664), "kind": "scaled"}}},
    "ipad": {"label": "iPad", "final": (1320, 1760), "anchor": "bottom", "modes": {
        "standard": {"label": "12GB Standard — native generation 1152x1536, final file 1320x1760 (not full-res generation)", "generation": (1152, 1536), "kind": "scaled"},
        "safe": {"label": "12GB Safe — native generation 960x1280, final file 1320x1760", "generation": (960, 1280), "kind": "scaled"}}},
    "ultrawide": {"label": "Ultrawide", "final": (3754, 1056), "anchor": "center", "modes": {
        "standard": {"label": "12GB Standard — native generation 2496x704, final file 3754x1056", "generation": (2496, 704), "kind": "scaled"},
        "safe": {"label": "12GB Safe — native generation 2048x576, final file 3754x1056", "generation": (2048, 576), "kind": "scaled"}}},
    "mac": {"label": "Mac", "final": (3024, 1964), "anchor": "center", "modes": {
        "standard": {"label": "12GB Standard — native generation 1632x1056, final file 3024x1964 (not full-res generation)", "generation": (1632, 1056), "kind": "scaled"},
        "safe": {"label": "12GB Safe — native generation 1360x880, final file 3024x1964", "generation": (1360, 880), "kind": "scaled"}}},
    "3840": {"label": "3840x2160", "final": (3840, 2160), "anchor": "center", "modes": {
        "standard": {"label": "12GB Standard — native generation 1760x992, final file 3840x2160 (not full-res generation)", "generation": (1760, 992), "kind": "scaled"},
        "safe": {"label": "12GB Safe — native generation 1456x816, final file 3840x2160", "generation": (1456, 816), "kind": "scaled"}}},
    "2560": {"label": "2560x1440", "final": (2560, 1440), "anchor": "center", "modes": {
        "standard": {"label": "12GB Standard — native generation 1760x992, final file 2560x1440 (not full-res generation)", "generation": (1760, 992), "kind": "scaled"},
        "safe": {"label": "12GB Safe — native generation 1456x816, final file 2560x1440", "generation": (1456, 816), "kind": "scaled"}}},
    "1920": {"label": "1920x1080", "final": (1920, 1080), "anchor": "center", "modes": {
        "standard": {"label": "12GB Standard — native generation 1760x992, final file 1920x1080", "generation": (1760, 992), "kind": "scaled"},
        "safe": {"label": "12GB Safe — native generation 1456x816, final file 1920x1080", "generation": (1456, 816), "kind": "scaled"}}},
}

PROFILES = {
    "16gb": {"label": "16GB+ VRAM", "presets": PRESETS_16GB,
             "unet": "flux1-fill-dev-Q6_K.gguf", "clip_device": "cpu",  # Q6 recommended; Q8 spilled badly in a real 16GB test
             "tiled_vae": False},
    "12gb": {"label": "12GB VRAM", "presets": PRESETS_12GB,
             "unet": "flux1-fill-dev-Q3_K_S.gguf", "clip_device": "cpu",
             "tiled_vae": True},
    "8gb": {"label": "8GB VRAM", "presets": PRESETS_8GB,
            "unet": "flux1-fill-dev-Q3_K_S.gguf", "clip_device": "cpu",
            "tiled_vae": True},
}

# Wallpaper model chooser.  These are all the same FLUX.1 Fill model at
# different GGUF quantisations.  A real 16GB test on 2026-12-14 was still
# on pass 1 of 16 after 300 seconds with Q8_0 (12.7 GB) -- almost certainly
# VRAM spilling/offloading.  Later that day the FLUX strip method banded
# badly on a portrait-to-ultrawide dock photo (visible vertical seams,
# repeated dock sections), while Qwen 2.1 Outpaint did the same photo in
# one coherent whole-scene pass -- so Qwen is the 16GB default whenever
# it is installed, with Q6_K as the fallback when it is not.  Switching
# between files that are already installed never downloads anything.
WALLPAPER_MODEL_DEFS = {
    "q6_k": {
        "file": "flux1-fill-dev-Q6_K.gguf", "installer_toggle": "FLUX.1 Fill Q6_K",
        "engine": "flux", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 28, "prompt_route": "flux", "filename_token": None,
        "label": "FLUX.1 Fill Q6_K \u2014 single-pass extension",
        "note": "9.86 GB. The FLUX Fill engine (2.1.0): one inpaint pass over the whole canvas, no staged passes -- the route to try when Qwen's stages seam on a plain or patterned surface. The same GGUF the Paint an area tool uses; nothing extra to download.",
    },
    "q8_0": {
        "file": "flux1-fill-dev-Q8_0.gguf", "installer_toggle": "FLUX.1 Fill Q8_0",
        "engine": "flux", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 28, "prompt_route": "flux", "filename_token": None,
        "label": "FLUX.1 Fill Q8_0 \u2014 highest quality, may crawl",
        "note": "12.7 GB. Highest quality quant, but on 16GB it can spill/offload and be extremely slow. Single-pass Fill route (2.1.0), one pass over the whole canvas.",
    },
    "q3_k_s": {
        "file": "flux1-fill-dev-Q3_K_S.gguf", "installer_toggle": "FLUX.1 Fill Q3_K_S",
        "engine": "flux", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 28, "prompt_route": "flux", "filename_token": None,
        "label": "FLUX.1 Fill Q3_K_S \u2014 Light / 8-12GB",
        "note": "5.24 GB. The 8GB and 12GB default (Q6_K at 9.86 GB would spill on 12GB). Softer generated detail, much less VRAM.",
    },
    # FLUX.2 Klein 9B (2.1.0): a third route, on the official
    # ComfyUI outpainting template -- the placed canvas is the
    # reference, one distilled pass (4 steps, CFG 1) regenerates the
    # whole frame, and finish_result composites the original back
    # exactly like the Fill route.  16GB only: the fp8 model is
    # 9.43 GB and its Qwen3 8B encoder 8.66 GB, so on a 12GB card
    # the pair leaves too little room for the canvas activations --
    # the same call that keeps Q6_K off 12GB.  Its own pack, under
    # the FLUX Non-Commercial License.
    "klein_9b": {
        "file": "flux-2-klein-9b-fp8.safetensors", "installer_toggle": "FLUX.2 Klein 9B Wallpaper",
        "engine": "klein9b", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 4, "prompt_route": "klein9b", "filename_token": "klein-9b",
        "label": "FLUX.2 Klein 9B — single-pass extension",
        "note": "About 18.4 GB with its Qwen3 8B encoder and the shared FLUX.2 VAE. The Klein 9B engine (2.1.0): ComfyUI's official outpainting template -- one distilled pass over the whole canvas with the photo as reference, original composited back. 16GB profile only. FLUX Non-Commercial License: non-commercial use only.",
    },
    # Krea 2 Turbo (2.1.0): a fourth route, and the first one not
    # built by the model's own maker for this job.  Krea 2 is
    # natively text-to-image only; extension uses the community
    # yijunwang2/krea2-outpaint rank-32 LoRA (Apache-2.0) through
    # the registered-outpaint mechanism (RealRebelAI's MIT ComfyUI
    # nodes): the source is registered into the target canvas at
    # the placement box, the model generates the rest in one
    # 8-step pass (CFG 1, euler), and finish_result composites the
    # original back exactly like the Fill route.  16GB only: the
    # int8 Turbo build alone is 13.49 GB, more than a whole 12GB
    # card.  Its own pack, under the Krea Community License.  The
    # prompt is a description of the whole finished picture, sent
    # as written.
    "krea2_turbo": {
        "file": "krea2_turbo_int8_convrot.safetensors", "installer_toggle": "Krea 2 Wallpaper (community outpaint LoRA)",
        "engine": "krea2", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 8, "prompt_route": "krea2", "filename_token": "krea2",
        "label": "Krea 2 Turbo \u2014 single-pass extension (community outpaint LoRA)",
        "note": "About 19.2 GB with its Qwen3-VL encoder, the Qwen Image VAE and the outpaint LoRA. The Krea 2 engine (2.1.0): Krea 2 Turbo extended by the community krea2-outpaint LoRA through registered outpainting -- one 8-step pass, original composited back. A young community adapter, not an official Krea route. 16GB profile only. Krea Community License: see the licence terms. This route reads the prompt as a description of the whole finished picture.",
    },
    # Full-frame (2.1.0): the Gemini-style route, and the one
    # engine that does NOT composite the original back.  The photo
    # is placed on the target canvas per Placement and Qwen-Image-
    # Edit 2.1 regenerates the ENTIRE frame in one pass from the
    # prompt as scene instruction -- the person is repainted, not
    # preserved.  No new download: the Edit pack's base trio, which
    # is the Qwen 2.1 Outpaint pack on 16GB and the Qwen 2.1 Edit
    # (12GB) pack on 12GB (the toggle name is set per profile in
    # wallpaper_models).  No generation state is stored, so a
    # later upscale is a plain AI upscale of the generated frame.
    "qwen_full_frame": {
        "file": "qwen_image_2.1_int8_convrot.safetensors", "installer_toggle": "Qwen 2.1 Outpaint",
        "engine": "full_frame", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 25, "prompt_route": "full_frame", "filename_token": "full-frame",
        "label": "Qwen Full-frame \u2014 whole picture regenerated (Qwen Edit)",
        "note": "No extra download: it runs on the Qwen Edit model. This engine redraws the WHOLE picture, including the person -- the photo is repainted, not preserved, and no original pixels are composited back. One Qwen Edit pass at the Edit route's size for the frame, then sized to the exact target (Remacri upscale when the target is bigger). Pick it when you want the Gemini-style result and accept the repaint.",
    },
    # Ideogram 4.6 dev (2.1.0): a sixth route, editor-class like
    # Full-frame but with the original composited back.  The placed
    # canvas goes in as the reference image, Magic Prompt expands
    # the instruction, one 12-step pass (no CFG) regenerates the
    # frame, and finish_result composites the original back -- the
    # template's Snapback node is deliberately not used, because
    # its reference would be the padded canvas and it would restore
    # grey pad pixels; PanGen's composite is the guarantee here.
    # 16GB only, and the text encoder runs on CPU: the int8 pair
    # (9.59 GB backbone + 9.35 GB encoder) is positioned by ComfyUI
    # for 24GB cards, so on 16GB the encoder is offloaded and the
    # magic-prompt rewrite is slower.  Gated weights under the
    # Ideogram 4.6 Non-Commercial License.
    "moss_anypaint": {
        "file": "moss_image_base_int8_convrot.safetensors", "installer_toggle": "MOSS AnyPaint Wallpaper",
        "engine": "moss", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 8, "prompt_route": "moss", "filename_token": "moss-anypaint",
        "label": "MOSS AnyPaint \u2014 known pixels held, one pass",
        "note": "About 16.7 GB: MOSS-Image-Base (5B) plus its encoder and VAE, the community AnyPaint outpaint adapter and the 8-step DMD2 LoRA, all Apache 2.0. The MOSS engine (2.1.0): known pixels are held during sampling with a 32 px redraw band at the photo's edges, then PanGen composites your original photo back pixel-real. Unofficial community adapter; it reads your photo through a 384 px semantic reference, so fine detail in the invented area is its weak point. 16GB profile only.",
    },
    "ideogram_46": {
        "file": "ideogram_4.6_int8_convrot.safetensors", "installer_toggle": "Ideogram 4.6 Wallpaper",
        "engine": "ideogram", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 12, "prompt_route": "ideogram", "filename_token": "ideogram-4-6",
        "label": "Ideogram 4.6 dev \u2014 precise-edit extension",
        "note": "About 19.1 GB with its Qwen3-VL encoder (the same file the Qwen pack installs), Magic Prompt LoRA and the shared FLUX.2 VAE. The Ideogram 4.6 engine (2.1.0): Ideogram's precise-editing model regenerates the placed canvas in one 12-step pass from your instruction (Magic Prompt expands it), then PanGen composites your original photo back pixel-real. 16GB profile only, and the text encoder runs on CPU there -- the int8 pair is a 24GB-card set, so expect a slower start than the other engines. Ideogram 4.6 Non-Commercial License: the weights are gated, accept the terms on Hugging Face first.",
    },
    # Ideogram 4.6 GGUF (2.2.2): the same engine on molbal's GGUF
    # builds of the backbone, for the 16GB profile the INT8 pair
    # cannot serve -- there the pair's encoder lives on CPU and the
    # job crawls.  The GGUF backbone loads through the ComfyUI-GGUF
    # fork's Dynamic VRAM loader, so backbone and encoder take
    # turns in VRAM.  The encoder deliberately stays the INT8
    # safetensors file: a GGUF Qwen3-VL encoder is silently wrong
    # (conditioning cosine ~0.84) without a third-party patch, and
    # PanGen does not ship silently-wrong conditioning.  Q6_K is
    # the default quant (quality), Q4_K_M the lighter pick.  The
    # INT8 route above stays exactly as it was; a GGUF route never
    # falls back to it, nor it to a GGUF file.
    "ideogram_46_gguf_q6_k": {
        "file": "ideogram_4.6_dev-Q6_K.gguf", "installer_toggle": "Ideogram 4.6 GGUF Q6_K",
        "engine": "ideogram", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 12, "prompt_route": "ideogram", "filename_token": "ideogram-4-6-gguf-q6-k",
        "ideogram_route": "gguf_q6_k",
        "label": "Ideogram 4.6 dev (GGUF Q6_K) \u2014 precise-edit extension, the 16GB route",
        "note": "About 18.9 GB with the Qwen3-VL encoder, Magic Prompt LoRA and FLUX.2 VAE it shares with the Ideogram INT8 pack (counted once). The GGUF route (2.2.2): molbal's Q6_K build of the same Ideogram 4.6 dev backbone through the ComfyUI-GGUF fork's Dynamic VRAM loader, so on 16GB the backbone and encoder take turns in VRAM instead of the encoder living on CPU -- the route that makes Ideogram run properly on a 16GB card. Same 12-step precise-edit pass, original composited back. Ideogram 4.6 Non-Commercial License: the GGUF file is ungated, but the encoder and LoRA are gated -- accept the terms on Hugging Face first.",
    },
    "ideogram_46_gguf_q4_k_m": {
        "file": "ideogram_4.6_dev-Q4_K_M.gguf", "installer_toggle": "Ideogram 4.6 GGUF Q4_K_M",
        "engine": "ideogram", "qwen_variant": None, "size_table": "flux",
        "auto_steps": 12, "prompt_route": "ideogram", "filename_token": "ideogram-4-6-gguf-q4-k-m",
        "ideogram_route": "gguf_q4_k_m",
        "label": "Ideogram 4.6 dev (GGUF Q4_K_M) \u2014 precise-edit extension, lighter 16GB route",
        "note": "About 17.4 GB with the shared Qwen3-VL encoder, Magic Prompt LoRA and FLUX.2 VAE. The lighter GGUF route (2.2.2): molbal's Q4_K_M build (6.88 GB backbone) through the same Dynamic VRAM loader as Q6_K. Pick it when the disk or the download matters more than the last of the fine detail -- lettering and small textures are where a smaller quant gives ground first. Ideogram 4.6 Non-Commercial License: the GGUF file is ungated, but the encoder and LoRA are gated -- accept the terms on Hugging Face first.",
    },
    # Three explicit Qwen routes.  Qwen v2 (called Training prompt
    # until 1.5.1, display name only; labelled Qwen v2 · Recommended
    # from 2.0.1, still display only) became the 16 GB
    # default in 1.1 after real-GPU hard tests; Qwen v2 · Original keeps
    # the development-v7/1.0 Current behaviour byte for byte in prompt,
    # geometry and workflow as a manual fallback.  V1 remains a test.
    # Internal keys and variants deliberately do not change, so old
    # History entries restore the exact route that made them.
    "qwen_outpaint": {
        "file": "qwen_image_2.1_int8_convrot.safetensors", "installer_toggle": "Qwen 2.1 Outpaint",
        "engine": "qwen", "qwen_variant": "current", "size_table": "qwen",
        "auto_steps": 25, "prompt_route": "current",
        "filename_token": "qwen-current",
        "label": "Qwen v2 \u00b7 Original \u2014 staged whole-scene (v7)",
        "note": "Manual fallback: the exact v7/1.0 Current route. Whole-scene v2 extension at about 1.75 MP a stage (Safe about 1 MP), staged automatically inside the LoRA training range (a measured plain background inside that range extends in one stage instead), with PanGen's edge-completion instruction. Extreme frames can still invent objects or stretch a subject, and the generated area is lower resolution than the final file. Qwen Research License: non-commercial use only.",
    },
    "qwen_v2_training_prompt": {
        "file": "qwen_image_2.1_int8_convrot.safetensors", "installer_toggle": "Qwen 2.1 Outpaint",
        "engine": "qwen", "qwen_variant": "training", "size_table": "qwen",
        "auto_steps": 25, "prompt_route": "training",
        "filename_token": "qwen-training-prompt",
        "label": "Qwen v2 \u00b7 Recommended \u2014 staged whole-scene",
        "note": "The 16 GB default after real-GPU hard tests. The Qwen v2 · Original LoRA, geometry, seeds, steps and workflow; the prompt changes to ausboss's training format. A blank or untouched default prompt sends the trigger alone, plus one plain-background Scene sentence when the photo measures plain beside a large extension (which also extends in one stage when inside the training kept range); your own words are sent verbatim after 'Scene:' (a description of the whole picture fits the training captions best), with no PanGen edge-completion instruction. Extreme frames can still need another seed. Qwen Research License: non-commercial use only.",
    },
    # Single pass (trial, 2.2.15): the same engine, pack, LoRA and
    # prompt route as Qwen v2 - Recommended, run the way ausboss's
    # own recipe for the v2 LoRA reads -- the photo on the grey
    # canvas at the FULL target aspect, ONE pass over the whole
    # frame at the route's usual working size (the QWEN_SIZES
    # canvas, about 1-2 MP), instead of the staged route's strip
    # passes.  The finished frame is then AI-upscaled to the
    # requested size and the original composited back through the
    # same seam/grain finish.  A separate def (not a new
    # qwen_variant: QWEN_VARIANT_KEYS is pinned) so the staged
    # route's plan, seeds and History stay byte-identical; the
    # "qwen_route" field is the only dispatch difference, and the
    # cross-mode isolation is test-pinned both ways.
    "qwen_v2_single_pass": {
        "file": "qwen_image_2.1_int8_convrot.safetensors", "installer_toggle": "Qwen 2.1 Outpaint",
        "engine": "qwen", "qwen_variant": "training", "qwen_route": "single_pass",
        "size_table": "qwen",
        "auto_steps": 25, "prompt_route": "training",
        "filename_token": "qwen-single-pass",
        "label": "Qwen v2 \u00b7 Single pass (trial) \u2014 whole frame in one pass",
        "note": "A trial mode (2.2.15), not a replacement: the same Qwen-Image 2.1 + ausboss v2 LoRA, pack and prompt behaviour as Qwen v2 - Recommended, but the whole target frame is generated in ONE pass at the route's usual working size (about 1-2 MP) -- the LoRA maker's own recipe -- instead of stage by stage, then AI-upscaled to the requested size with the Remacri upscale model (the AI Upscale pack, the same delivery upscale Full-frame uses) and composited back pixel-for-pixel with the same seam repair and grain match. Unproven until it is A/B'd against the staged route on dark, low-detail photos, where one whole-frame pass can plan a scene the staged passes only ever see in strips. The known trade is a softer generated field on detailed photos: the staged route generates at native resolution stage by stage and stays the default. Qwen Research License: non-commercial use only.",
    },
    "qwen_v1_zoom_out": {
        "file": "qwen_image_2.1_int8_convrot.safetensors", "installer_toggle": "Qwen 2.1 Outpaint",
        "engine": "qwen", "qwen_variant": "v1", "size_table": "qwen_v1",
        "auto_steps": 25, "prompt_route": "training",
        "filename_token": "qwen-v1-zoom-out",
        "label": "Qwen v1 \u00b7 Big zoom-out (test) \u2014 older LoRA for very large extensions",
        "note": "Test only, not proven better. The older ausboss v1 LoRA saw 924 pairs including extreme small-window zoom-outs, but trained at no more than about 1 MP. PanGen therefore runs one pass on the Safe canvas (about 1 MP; ultrawide 1920x544) even on Standard, so the generated area is softer and lower native resolution than v2. ausboss's prompt format, original photo composited back. Needs the extra 159 MB v1 file in the Qwen pack. Qwen Research License: non-commercial use only.",
    },
}
WALLPAPER_MODEL_ORDER = {"16gb": ("qwen_v2_training_prompt", "qwen_v2_single_pass",
                                  "qwen_outpaint",
                                  "qwen_v1_zoom_out", "q6_k", "q8_0", "q3_k_s",
                                  "klein_9b", "krea2_turbo", "qwen_full_frame",
                                  "ideogram_46_gguf_q6_k", "ideogram_46_gguf_q4_k_m",
                                  "ideogram_46", "moss_anypaint"),
                         "12gb": ("q3_k_s", "q6_k", "qwen_full_frame"),
                         "8gb": ("q3_k_s", "q6_k", "q8_0")}
DEFAULT_WALLPAPER_MODEL = {"16gb": "qwen_v2_training_prompt", "12gb": "q3_k_s", "8gb": "q3_k_s"}

# Qwen-Image-2.1 + ausboss Outpaint LoRA v2, core ComfyUI nodes only
# (TextEncodeQwenImage21 landed in ComfyUI v0.37.0; the installer fetches
# the latest portable, v0.48.x in December 2026).  The LoRA card's recipe:
# flat #808080 pad on a 32px grid at 1-2 MP, trigger prompt first,
# resolution 0, 25 steps CFG 1 euler/simple, no latent noise mask, paste
# the original back.  Padding/compositing is done here in Python, so no
# AusBoss custom nodes are needed.  Wallpaper is 16GB only; the same
# base trio (no LoRA) is the 1.6 Edit model on 16GB and, as an
# optional about-1 MP pack, on 12GB.  8GB is not offered: the INT8
# text encoder alone is 9.35 GB.
QWEN_FILES = {
    "unet": "qwen_image_2.1_int8_convrot.safetensors",
    "clip": "qwen3vl_8b_int8_convrot.safetensors",
    "vae": "qwen_image_2.1_vae_bf16.safetensors",
    "lora": "qwen-image-2.1-outpaint-v2.safetensors",
}
QWEN_FILE_FOLDERS = {"unet": "diffusion_models", "clip": "text_encoders",
                     "vae": "vae", "lora": "loras"}
QWEN_V1_FILES = dict(QWEN_FILES,
                     lora="qwen-image-2.1-outpaint.safetensors")
QWEN_VARIANT_KEYS = {"current": "qwen_outpaint",
                     "training": "qwen_v2_training_prompt",
                     "v1": "qwen_v1_zoom_out"}


def _qwen_variant(model=None, variant=None):
    """A route name from an explicit variant, a model dict, or a key.

    Minimal model dicts from older callers (just ``qwen_outpaint``)
    still mean Qwen v2 · Original; an unknown explicit variant is refused rather
    than quietly running a different model.
    """
    wanted = variant
    if wanted is None and isinstance(model, dict):
        wanted = model.get("qwen_variant")
        if wanted is None:
            key = model.get("key")
            wanted = next((name for name, model_key
                           in QWEN_VARIANT_KEYS.items()
                           if model_key == key), None)
    if wanted is None and isinstance(model, str):
        wanted = next((name for name, key in QWEN_VARIANT_KEYS.items()
                       if key == model), model)
    wanted = str(wanted or "current").strip().lower()
    if wanted not in QWEN_VARIANT_KEYS:
        raise ValueError(f"Unknown Qwen route: {wanted!r}")
    return wanted


def qwen_files_for(model=None, variant=None):
    return dict(QWEN_V1_FILES if _qwen_variant(model, variant) == "v1"
                else QWEN_FILES)
QWEN_TRIGGER = ("Outpaint the image: replace the solid gray areas with a "
                "seamless continuation of the scene, keeping the existing "
                "picture unchanged.")
# App-added to Original-prompt Qwen wallpapers, after the user's own scene words
# (which stay verbatim).  Deliberately general: the 2026-12-15 retest
# was fingertips, but the same flat cut happens to hair, clothing,
# furniture, buildings and landscape, on any edge, and a scene prompt
# that only describes surroundings must not talk the model out of
# finishing what the crop cut off.  Completing cut-off content is the
# only new content allowed; everything else stays plain continuation.
EDGE_COMPLETION = (
    "Continue anything cut off by an edge -- people and body parts, "
    "hair, clothing, animals, objects, furniture, plants, buildings "
    "and landscape -- only as far as it would really go, at the same "
    "scale, pose, materials, colours, lighting and perspective. The "
    "extra frame is more surroundings: never stretch or enlarge a "
    "subject to fill it, and leave no flat cut, stump or ghost. People "
    "and animals keep correct anatomy, the right number of separate "
    "limbs and natural limb length; hands and feet are complete when "
    "in frame, otherwise they leave it naturally. Add no accessories "
    "or clothing details that are not visible, and merge nothing into "
    "the surroundings. Otherwise plain continuation only, with no new "
    "or duplicated people, faces, hands, objects or buildings.")
# Multiples of 32, v2's 1-2 MP training range. Full about 1.75 MP, Safe
# about 1 MP; final files are resized up and the real photo composited
# back at final size, labelled honestly in the UI and sidecar.
QWEN_SIZES = {
    "iphone": {"full": (896, 1952), "safe": (672, 1472)},
    "ipad": {"full": (1152, 1536), "safe": (864, 1152)},
    "ultrawide": {"full": (2496, 704), "safe": (1920, 544)},
    "mac": {"full": (1632, 1056), "safe": (1248, 800)},
    "3840": {"full": (1760, 992), "safe": (1312, 736)},
    "2560": {"full": (1760, 992), "safe": (1312, 736)},
    "1920": {"full": (1760, 992), "safe": (1312, 736)},
}

# Staged v2 extension (2026-12-15).  ausboss's own v2 card/workflow:
# training kept 45-93% of the frame, extend at most about the
# picture's own size on one side in one run, and run it again on the
# result for more.  A 1440x1799 portrait in the ultrawide canvas keeps
# only 22.6%, with 1.71x the photo's width to invent on EACH side --
# far outside both rules, which is why prompt words alone kept
# stretching the subject toward the edges.  So a frame outside the
# rules is reached through nested whole-scene stages, each inside
# them; a frame already inside them is the old single pass, canvas
# and finish unchanged.  PanGen 1.1 makes the training-prompt
# wording the v2 default without changing this geometry, keeps the
# original wording as a fallback, and v1 only as an explicit test.
QWEN_MIN_KEPT_FRACTION = 0.45   # v2 training floor, per stage
QWEN_MAX_SIDE_EXTENSION = 1.0   # x the known dimension, any one side

# Unified-workspace output vocabulary.  Fixed outputs are exact final
# files (extension presets, or a Lanczos sizing of a disclosed Klein
# native generation when creating); shapes are Create-only native sizes.
FIXED_OUTPUTS = ("iphone", "ipad", "ultrawide", "mac", "3840", "2560", "1920")
SHAPE_OUTPUTS = ("square", "landscape", "portrait")
OUTPUT_LABELS = {
    "auto": "Auto", "original": "Original size",
    "iphone": "iPhone 1320x2860", "ipad": "iPad 1320x1760",
    "ultrawide": "Ultrawide 3754x1056", "mac": "Mac 3024x1964",
    "3840": "3840x2160", "2560": "2560x1440", "1920": "1920x1080",
    "square": "Square", "landscape": "Landscape", "portrait": "Portrait",
}
KLEIN_INSTALLER_TOGGLE = "FLUX.2 Klein 4B Edit + Create"
KLEIN9B_INSTALLER_TOGGLE = "FLUX.2 Klein 9B Wallpaper"
KREA2_INSTALLER_TOGGLE = "Krea 2 Wallpaper (community outpaint LoRA)"
IDEOGRAM_INSTALLER_TOGGLE = "Ideogram 4.6 Wallpaper"
IDEOGRAM_GGUF_Q6_INSTALLER_TOGGLE = "Ideogram 4.6 GGUF Q6_K"
IDEOGRAM_GGUF_Q4_INSTALLER_TOGGLE = "Ideogram 4.6 GGUF Q4_K_M"
MOSS_INSTALLER_TOGGLE = "MOSS AnyPaint Wallpaper"

# Painted-mask edit, AI upscale, AI background removal (verified against
# primary sources 2026-12-14).  Masked edit is FLUX.1 Fill only: there is
# no verified Klein mask graph, so a Klein-only install gets a clear error
# naming the FLUX Fill pack, never a silent whole-frame Klein edit.
MASK_MAX_PIXELS = {"16gb": 1_500_000, "12gb": 1_250_000, "8gb": 1_000_000}
MASK_SAFE_PIXELS = {"16gb": 900_000, "12gb": 750_000, "8gb": 600_000}
MASK_GROW_PX = 8          # generation pixels, so the seam sits in new paint
MASK_DEFAULT_FEATHER = 4  # Gaussian radius, generation pixels
UPSCALE_INSTALLER_TOGGLE = "AI Upscale"
UPSCALE_MAX_FINAL_PIXELS = 64_000_000
UPSCALE_MAX_NATIVE_PIXELS = 160_000_000
UPSCALE_ULTRAWIDE_SCALE = "ultrawide7680"
UPSCALE_ULTRAWIDE_TARGET = (7680, 2160)
UPSCALE_ULTRAWIDE_TOLERANCE = 0.01  # aspect within 1% of 32:9
UPSCALE_MODELS = {
    "realesrgan": {
        "file": "RealESRGAN_x4plus.pth",
        "label": "RealESRGAN x4plus",
        "licence": "BSD-3-Clause",
        "url": "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.1.0/RealESRGAN_x4plus.pth",
        "approx_bytes": 67_040_989, "minimum_bytes": 60_000_000},
    "remacri": {
        "file": "4x_foolhardy_Remacri.pth",
        "label": "4x foolhardy Remacri (non-commercial)",
        "licence": "CC BY-NC-SA 4.0 - non-commercial use only",
        "url": "https://huggingface.co/FacehugmanIII/4x_foolhardy_Remacri/resolve/main/4x_foolhardy_Remacri.pth?download=true",
        "approx_bytes": 67_025_055, "minimum_bytes": 60_000_000},
}
BACKGROUND_INSTALLER_TOGGLE = "AI Background Removal"
BACKGROUND_MODEL_FILE = "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx"
BACKGROUND_MODEL_FOLDER = "background_removal"  # under ComfyUI models/
BACKGROUND_MODEL_URL = ("https://github.com/danielgatis/rembg/releases/"
                        "download/v0.0.0/" + BACKGROUND_MODEL_FILE)
TOOL_ACTIONS = ("mask_edit", "upscale", "background", "logo")
# "Cut out a logo" (1.3): Klein isolates the logo on one of the key
# colours the cleanup below already supports, then that background is
# removed in the same job.  Trimming keeps this much fully transparent
# padding around the visible logo, clamped to the canvas.
LOGO_TRIM_PADDING = 8
LOGO_KEY_COLOURS = {
    "green": ("bright green", "#00FF00", (0, 255, 0)),
    "blue": ("bright blue", "#0000FF", (0, 0, 255)),
    "magenta": ("bright magenta", "#FF00FF", (255, 0, 255)),
}


def qwen_prompt(scene=""):
    scene = upgrade_background_prompt(scene)
    prompt = QWEN_TRIGGER
    if scene:
        prompt += f" Scene: {scene}"
        if not scene.endswith((".", "!", "?")):
            prompt += "."
    return prompt + " " + EDGE_COMPLETION


def qwen_training_prompt(scene=""):
    """ausboss's training format, with no PanGen words added.

    Training captions were the trigger, with ``Scene:`` plus a whole-
    picture description on 75% of pairs.  Blank and PanGen's exact
    current/old background prefills therefore send the trigger alone:
    the prefill describes the missing background in PanGen's words, not
    the whole picture, and sending it would not be the test the label
    promises.  Anything else is the user's, outer-trimmed and otherwise
    verbatim -- no punctuation, anatomy or edge-completion rewrite.
    """
    text = "" if scene is None else scene.strip() if isinstance(scene, str) else str(scene).strip()
    if not text or text in (BACKGROUND_PROMPT, OLD_BACKGROUND_PROMPT):
        return QWEN_TRIGGER
    return QWEN_TRIGGER + " Scene: " + text


def qwen_prompt_for_variant(scene="", variant="current"):
    return (qwen_prompt(scene) if _qwen_variant(variant=variant) == "current"
            else qwen_training_prompt(scene))


def install_config():
    try:
        return json.loads((ROOT_DIR / "install.json").read_text(encoding="utf-8-sig"))
    except Exception:
        return {}


def _load_profile():
    chosen = os.environ.get("WALLPAPER_PROFILE", "").strip().lower()
    if chosen not in PROFILES:
        chosen = str(install_config().get("profile", "")).strip().lower()
    # Unknown never becomes 16GB: that silently offered Qwen and
    # full-resolution sizes to a card nobody had verified.
    return chosen if chosen in PROFILES else "8gb"

ACTIVE_PROFILE = _load_profile()
PRESETS = PROFILES[ACTIVE_PROFILE]["presets"]


def _config_fingerprint(cfg=None, profile=None):
    """Stable hash of the install choices this process depends on.

    Paths are hashed, never exposed by the fingerprint itself.  The
    startup value is kept beside a current value in /health, so the
    launcher can tell that install.json changed under a running
    backend instead of trusting its old profile or ComfyUI folder.
    """
    cfg = install_config() if cfg is None else cfg
    if not isinstance(cfg, dict):
        cfg = {}
    relevant = {key: cfg.get(key) for key in
                ("profile", "comfy_dir", "python", "wallpaper",
                 "logo_general", "qwen_edit", "install_mode", "model_file",
                 "gpu_name", "vram_mib")}
    payload = json.dumps(
        {"active_profile": profile or ACTIVE_PROFILE, "install": relevant,
         "comfy_url": COMFY_URL},
        sort_keys=True, separators=(",", ":"), default=str)
    return hashlib.sha256(payload.encode("utf-8")).hexdigest()


CONFIG_FINGERPRINT = _config_fingerprint()

SEED_MAX = 2**31 - 1


def _parse_seed(supplied=None):
    """A real seed, including 0, or a plain refusal.

    Blank means random.  The old ``int(seed or random)`` quietly threw
    seed 0 away, and a negative or enormous manual seed reached
    ComfyUI as a raw validation error.  Candidate/stage offsets may go
    a few thousand past this base range; ComfyUI accepts those.
    """
    if supplied is None or (isinstance(supplied, str)
                            and not supplied.strip()):
        return random.randint(0, SEED_MAX)
    if isinstance(supplied, bool):
        raise ValueError("Seed must be a whole number from 0 to "
                         f"{SEED_MAX}, or blank for random.")
    try:
        if isinstance(supplied, float) and not supplied.is_integer():
            raise ValueError
        seed = int(str(supplied).strip(), 10) if isinstance(supplied, str) else int(supplied)
    except (TypeError, ValueError, OverflowError):
        raise ValueError("Seed must be a whole number from 0 to "
                         f"{SEED_MAX}, or blank for random.") from None
    if not 0 <= seed <= SEED_MAX:
        raise ValueError("Seed must be a whole number from 0 to "
                         f"{SEED_MAX}, or blank for random.")
    return seed



def _seed_offset(seed, offset):
    """Candidate/stage seeds stay in range (wrap, never overflow)."""
    return (int(seed) + int(offset)) % (SEED_MAX + 1)


def _check_cancelled(cancel_event):
    if cancel_event is not None and cancel_event.is_set():
        raise GenerationCancelled("Cancelled.")

def installed_modes(cfg=None):
    """Which modes the installer downloaded. Missing keys mean a legacy
    install from before mode choices existed, so default to installed."""
    if cfg is None:
        cfg = install_config()
    return {"wallpaper": cfg.get("wallpaper") is not False,
            "logo_general": cfg.get("logo_general") is not False,
            "qwen_edit": cfg.get("qwen_edit") is True}


def _wallpaper_required_specs(key):
    """Catalog specs one chooser route really needs.

    This is the partial-model fix in one place: Qwen routes share the
    base files but not each other's LoRA, and a FLUX GGUF without its
    shared text encoders/VAE is not installed.  MODEL_PACKS and
    _file_status are defined below and looked up at call time, so the
    chooser, Models panel and downloader can never carry different
    minimum sizes or download-state rules.
    """
    info = WALLPAPER_MODEL_DEFS[key]
    if info.get("engine") == "qwen":
        names = list(qwen_files_for(variant=info["qwen_variant"]).values())
        by_name = {spec["name"]: spec
                   for spec in MODEL_PACKS["qwen_outpaint"]["files"]}
        return [by_name[name] for name in names]
    if info.get("engine") == "klein9b":
        return list(MODEL_PACKS["flux2_klein_9b"]["files"])
    if info.get("engine") == "krea2":
        return list(MODEL_PACKS["krea2"]["files"])
    if info.get("engine") == "ideogram":
        # The route names its own pack: a GGUF route is installed
        # only when its GGUF backbone (plus the shared encoder,
        # LoRA and VAE) is on disk, and the INT8 route only when
        # its INT8 backbone is -- neither route's files ever stand
        # in for the other's (the 2.1.0 cross-default lesson,
        # inside one engine).
        return list(MODEL_PACKS[IDEOGRAM_MODEL_PACKS.get(
            key, "ideogram_46")]["files"])
    if info.get("engine") == "moss":
        return list(MODEL_PACKS["moss_anypaint"]["files"])
    if info.get("engine") == "full_frame":
        # The Qwen Edit base trio, by name from the Outpaint pack
        # (the same three specs the Edit pack carries on 12GB).
        by_name = {spec["name"]: spec
                   for spec in MODEL_PACKS["qwen_outpaint"]["files"]}
        return [by_name[QWEN_FILES[name]]
                for name in ("unet", "clip", "vae")]
    return list(MODEL_PACKS["flux_fill_" + key]["files"])


def wallpaper_models(profile=None, cfg=None):
    """Chooser options with honest, per-route installed state.

    ``installed`` is True/False when install.json points at a real
    ComfyUI folder we can inspect, and None when we cannot tell -- in
    which case the UI leaves the choice enabled rather than locking
    the user out on a guess.  A download state file, a file under its
    catalog minimum, or a missing shared file is partial/missing,
    never installed merely because a filename exists.
    """
    profile = profile or ACTIVE_PROFILE
    if cfg is None:
        cfg = install_config()
    comfy = cfg.get("comfy_dir") if isinstance(cfg, dict) else None
    known = bool(comfy) and Path(comfy).is_dir()
    options = []
    for key in WALLPAPER_MODEL_ORDER[profile]:
        info = dict(WALLPAPER_MODEL_DEFS[key])
        info["key"] = key
        if key == "qwen_full_frame":
            # The Edit trio rides in different packs per profile:
            # name the one this profile actually downloads, so a
            # missing-pack refusal points at a real toggle.
            info["installer_toggle"] = (
                "Qwen 2.1 Outpaint" if profile == "16gb"
                else "Qwen 2.1 Edit (12GB)")
        info["default"] = key == DEFAULT_WALLPAPER_MODEL[profile]
        info.setdefault("engine", "flux")
        specs = _wallpaper_required_specs(key)
        info["files"] = [spec["name"] for spec in specs]
        if known:
            states = [_file_status(Path(comfy), spec) for spec in specs]
            info["installed"] = all(state["installed"] for state in states)
            info["any_present"] = any(state["state"] != "missing"
                                      for state in states)
            info["missing_files"] = [state["name"] for state in states
                                     if state["state"] == "missing"]
            info["partial_files"] = [state["name"] for state in states
                                     if state["state"] == "partial"]
            info["file_states"] = [
                {field: state.get(field) for field in
                 ("name", "folder", "state", "installed", "size_bytes",
                  "minimum_bytes", "shared")}
                for state in states]
        else:
            info.update(installed=None, any_present=None, missing_files=[],
                        partial_files=[], file_states=[])
        options.append(info)
    return options


def default_wallpaper_model_key(profile=None, cfg=None):
    """Profile default, then FLUX, then another route only if alone.

    The v1 test must never become the default just because it sits
    before FLUX in the chooser.  It is used only when it is the only
    usable wallpaper route on disk (for example the v1 LoRA and base
    files are complete but v2 and FLUX are not).
    """
    profile = profile or ACTIVE_PROFILE
    options = wallpaper_models(profile, cfg)
    wanted = DEFAULT_WALLPAPER_MODEL[profile]
    for option in options:
        if option["key"] == wanted and option["installed"] is not False:
            return wanted
    for option in options:
        if option.get("engine") == "flux" and option["installed"]:
            return option["key"]
    for option in options:
        if option["installed"]:
            return option["key"]
    return wanted


def resolve_wallpaper_model(requested=None, profile=None, cfg=None):
    profile = profile or ACTIVE_PROFILE
    options = {o["key"]: o for o in wallpaper_models(profile, cfg)}
    key = (requested or "").strip().lower() or default_wallpaper_model_key(profile, cfg)
    if key not in options:
        raise ValueError(f"Unknown wallpaper model: {requested!r}")
    option = options[key]
    if option["installed"] is False:
        installed = ", ".join(o["label"] for o in options.values() if o["installed"]) or "none found"
        problems = []
        if option.get("missing_files"):
            problems.append("missing: " + ", ".join(option["missing_files"]))
        if option.get("partial_files"):
            problems.append("partial: " + ", ".join(option["partial_files"]))
        detail = (" (" + "; ".join(problems) + ")") if problems else ""
        raise ValueError(
            f'"{option["label"]}" is not installed{detail}. '
            f'Download or resume "{option["installer_toggle"]}" in Models, or '
            f"run PanGen-Setup-2.0.exe again and turn it on there. "
            f"Installed wallpaper models: {installed}.")
    return option


def default_model_key_for_engine(engine, profile=None):
    """The model an engine choice means when a job names the
    engine but no model (2.1.0): the first of that engine's models
    in the profile's order -- Qwen's recommended route, or FLUX
    Fill's primary quant (Q6_K on 16GB, Q3_K_S below it, mirroring
    Paint an area).  Without this, an engine picked in the UI with
    its pack missing would silently fall back to the OTHER
    engine's default model and run that instead of refusing."""
    profile = profile or ACTIVE_PROFILE
    want = {"qwen": "qwen", "flux_fill": "flux",
            "klein9b": "klein9b", "krea2": "krea2",
            "full_frame": "full_frame",
            "ideogram": "ideogram", "moss": "moss"}.get(engine, "flux")
    for key in WALLPAPER_MODEL_ORDER[profile]:
        if WALLPAPER_MODEL_DEFS[key].get("engine", "flux") == want:
            return key
    return default_wallpaper_model_key(profile)


def resolve_mode_key(preset_key, requested=None, engine="flux", profile=None):
    """Map the UI's Standard/Safe onto each engine's real mode keys.

    Legacy direct keys (full/standard/safe) still work.  Standard means
    Qwen full (~1.75 MP), 16GB FLUX full/working, or 8GB standard.
    """
    wanted = (requested or "standard").strip().lower()
    if wanted not in ("standard", "safe", "full"):
        raise ValueError(f"Unknown resolution mode: {requested!r}")
    if engine == "qwen":
        return "safe" if wanted == "safe" else "full"
    modes = get_presets(profile)[preset_key]["modes"]
    if wanted in modes:
        return wanted
    if wanted == "standard" and "full" in modes:
        return "full"
    if wanted == "full" and "standard" in modes:
        return "standard"
    return "safe"


MODEL_FILES = {
    "t5": "t5xxl_fp8_e4m3fn_scaled.safetensors",
    "clip_l": "clip_l.safetensors",
    "vae": "ae.safetensors",
}

# FLUX.2 Klein 4B distilled (Apache 2.0) powers Edit and Create (and the
# legacy Logo/General endpoints).  FLUX.1 Fill above is outpainting only.
KLEIN_FILES={"unet":"flux-2-klein-4b-fp8.safetensors","clip":"qwen_3_4b.safetensors","vae":"flux2-vae.safetensors"}
# FLUX.2 Klein 9B distilled (FLUX Non-Commercial License) as a
# Wallpaper engine (2.1.0): the official ComfyUI "Image Outpainting:
# FLUX.2 Klein 9B" template's files -- BFL's fp8 model, Comfy-Org's
# Qwen3 8B encoder repackaging, and the FLUX.2 VAE the 4B pack
# already installs under the same name.
KLEIN9B_FILES={"unet":"flux-2-klein-9b-fp8.safetensors","clip":"qwen_3_8b_fp8mixed.safetensors","vae":"flux2-vae.safetensors"}
KREA2_FILES={"unet":"krea2_turbo_int8_convrot.safetensors","clip":"qwen3vl_4b_fp8_scaled.safetensors","vae":"qwen_image_vae.safetensors","lora":"krea2_outpaint_rank32.safetensors"}
IDEOGRAM_FILES={"unet":"ideogram_4.6_int8_convrot.safetensors","clip":"qwen3vl_8b_int8_convrot.safetensors","vae":"flux2-vae.safetensors","lora":"qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors"}
# Ideogram 4.6 GGUF routes (2.2.2): molbal's GGUF builds of the
# backbone, keyed by the chooser def's own route field.  molbal's
# files declare the 'ideogram46' architecture molbal's loader
# registers; other repos' GGUFs declare 'ideogram' and are a
# different, unverified pairing, so they are never listed here.
IDEOGRAM_GGUF_FILES={"gguf_q6_k":"ideogram_4.6_dev-Q6_K.gguf","gguf_q4_k_m":"ideogram_4.6_dev-Q4_K_M.gguf"}
IDEOGRAM_MODEL_PACKS={"ideogram_46":"ideogram_46","ideogram_46_gguf_q6_k":"ideogram_46_gguf_q6_k","ideogram_46_gguf_q4_k_m":"ideogram_46_gguf_q4_k_m"}


def ideogram_gguf_unet(model=None):
    """The GGUF backbone file a chooser route names, or None for
    the INT8 route.  Keyed off the def's own ``ideogram_route``
    field, never the engine alone: the INT8 def carries no route,
    so it can never drift onto a GGUF file, and a GGUF def can
    never drift onto the INT8 file.  An unknown route is refused,
    not guessed."""
    if not isinstance(model, dict):
        return None
    route = model.get("ideogram_route")
    if route is None:
        return None
    if route not in IDEOGRAM_GGUF_FILES:
        raise ValueError(f"Unknown Ideogram route: {route!r}")
    return IDEOGRAM_GGUF_FILES[route]
MOSS_FILES={"unet":"moss_image_base_int8_convrot.safetensors","clip":"qwen3.5_9b_int8_convrot.safetensors","vae":"flux2-vae_small.safetensors","anypaint":"moss_anypaint_rank32.safetensors","dmd2":"lora_dmd2.safetensors"}
MOSS_DEFAULT_PROMPT=("The complete scene, photorealistic, extended naturally "
                     "beyond the photo on every side: the same person, "
                     "outfit, pose and surroundings, continuing the same "
                     "light, colours and detail to the edges of the frame.")
MOSS_MAX_PIXELS=2_100_000
LOGO_STYLES={
 "retro_pinball":"original retro 1970s and 1980s pinball backglass lettering, bold painted display type, period arcade artwork",
 "chrome":"polished chrome arcade lettering with clean bevels and strong highlights",
 "neon":"neon arcade sign lettering, glowing tubes, dark arcade mood",
 "horror":"original vintage horror pinball lettering, dramatic but clean and readable",
 "scifi":"original retro science-fiction pinball lettering, sleek space-age shapes",
 "western":"original western pinball lettering, carved wood and wanted-poster character",
 "vector":"clean flat vector-style emblem, simple shapes, crisp edges, minimal shading"}
LOGO_BACKGROUNDS={"white":"plain solid pure white background","black":"plain solid pure black background",
 "dark":"plain solid very dark charcoal background","plain":"one plain solid flat background colour with nothing else in it"}
GENERAL_STYLES={"none":"","photo":"photorealistic photograph, natural light, detailed",
 "illustration":"detailed illustration","3d":"polished 3D render","anime":"anime artwork",
 "poster":"bold poster artwork","pinball":"original pinball table and backglass artwork, rich arcade colour"}
# (standard, safe) native sizes; all multiples of 16. Final PNG = native.
LOGO_SIZES={
 "12gb":{"square":((1248,1248),(1024,1024)),"wide":((1568,672),(1344,576)),"tall":((896,1344),(768,1152))},
 "8gb":{"square":((1024,1024),(768,768)),"wide":((1344,576),(1008,432)),"tall":((768,1152),(576,864))},
 "16gb":{"square":((1440,1440),(1024,1024)),"wide":((1792,768),(1344,576)),"tall":((1024,1536),(768,1152))}}
GENERAL_SIZES={
 "12gb":{"square":((1248,1248),(1024,1024)),"landscape":((1632,912),(1280,720)),
        "portrait":((1008,1472),(832,1216)),"phone":((832,1808),(704,1520)),"ultrawide":((2272,640),(1536,432))},
 "8gb":{"square":((1024,1024),(768,768)),"landscape":((1280,720),(1024,576)),
        "portrait":((832,1216),(640,928)),"phone":((704,1520),(544,1184)),"ultrawide":((1536,432),(1152,320))},
 "16gb":{"square":((1440,1440),(1024,1024)),"landscape":((1920,1088),(1280,720)),
         "portrait":((1088,1568),(832,1216)),"phone":((960,2080),(704,1520)),"ultrawide":((2560,720),(1536,432))}}

# Create at a fixed output: Klein generates the disclosed native size
# below (standard, safe), then the file is Lanczos-sized to the exact
# final frame.  That resize is not native generation and not an AI
# upscale, and both numbers are shown in the UI and the sidecar.
CREATE_FIXED_SIZES = {
 "16gb": {"iphone": ((960,2080),(704,1520)), "ipad": ((1232,1648),(864,1152)),
          "ultrawide": ((2560,720),(1536,432)), "mac": ((1744,1136),(1232,800)),
          "3840": ((1920,1088),(1280,720)), "2560": ((1920,1088),(1280,720)),
          "1920": ((1920,1088),(1280,720))},
 "12gb": {"iphone": ((832,1808),(704,1520)), "ipad": ((1072,1424),(864,1152)),
          "ultrawide": ((2272,640),(1536,432)), "mac": ((1552,1008),(1232,800)),
          "3840": ((1632,912),(1280,720)), "2560": ((1632,912),(1280,720)),
          "1920": ((1632,912),(1280,720))},
 "8gb": {"iphone": ((704,1520),(544,1184)), "ipad": ((864,1152),(672,896)),
         "ultrawide": ((1536,432),(1152,320)), "mac": ((1232,800),(960,624)),
         "3840": ((1280,720),(1024,576)), "2560": ((1280,720),(1024,576)),
         "1920": ((1280,720),(1024,576))}}


def create_size_plan(output="auto", profile=None, resolution="standard"):
    """Native/final sizes for a Create output.  Pure and testable."""
    profile = profile or ACTIVE_PROFILE
    output = (output or "auto").strip().lower()
    resolution = (resolution or "standard").strip().lower()
    if resolution not in ("standard", "safe"):
        raise ValueError(f"Unknown resolution mode: {resolution!r}")
    if output == "auto":
        output = "square"
    index = 1 if resolution == "safe" else 0
    if output in SHAPE_OUTPUTS:
        sizes = GENERAL_SIZES[profile][output]
        return {"output": output, "kind": "shape", "mode": resolution,
                "native": sizes[index], "safe_native": sizes[1],
                "final": sizes[index]}
    if output in FIXED_OUTPUTS:
        sizes = CREATE_FIXED_SIZES[profile][output]
        return {"output": output, "kind": "fixed", "mode": resolution,
                "native": sizes[index], "safe_native": sizes[1],
                "final": PRESETS_16GB[output]["final"]}
    raise ValueError(f"Unknown create output size: {output!r}")


def create_model_plan(output, model_key, profile=None,
                      resolution="standard"):
    """Native/final sizes and steps for one Create run.  Pure.

    Klein keeps its disclosed native table and 4 distilled steps.
    Qwen is the base Qwen-Image 2.1 text-to-image model at the
    official template recipe -- 25 steps, CFG 1, euler/simple, no
    ausboss LoRA, no reference image, no prompt enhancer (the
    enhancer is a separate optional model and off by default in
    the template; the prompt goes in verbatim).  Its native size
    is the output's aspect at the same pixel budget Qwen Edit
    uses on this profile (16GB Standard 1536, about 2.36 MP;
    Safe and 12GB Standard 992, about 0.98 MP; 12GB Safe 768),
    on the 32px grid.  A fixed frame is then Lanczos-sized to the
    exact final file, disclosed exactly as Klein's resize is.
    """
    profile = profile or ACTIVE_PROFILE
    mode = _edit_resolution_mode(resolution)
    base = create_size_plan(output, profile, mode)
    if model_key == "klein_edit":
        return {"model_key": model_key, "output": base["output"],
                "kind": base["kind"], "profile": profile, "mode": mode,
                "steps": 4, "grid": 16, "native": list(base["native"]),
                "safe_native": list(base["safe_native"]),
                "final": list(base["final"]),
                "megapixels": round(base["native"][0] * base["native"][1]
                                    / 1_000_000, 3)}
    if model_key != "qwen_edit":
        raise ValueError(f"Unknown create model: {model_key!r}. "
                         "Pick Qwen or Klein (fast).")
    if profile not in QWEN_EDIT_BUDGETS:
        raise ValueError(
            "Qwen Create is not offered on the 8GB profile: its text "
            "encoder alone is 9.35 GB. Pick Klein (fast), or use a "
            "12GB or 16GB install. Nothing was generated.")
    budget = QWEN_EDIT_BUDGETS[profile][mode]
    _, native = _qwen_edit_native(base["final"], budget)
    _, safe_native = _qwen_edit_native(
        base["final"], QWEN_EDIT_BUDGETS[profile]["safe"])
    final = base["final"] if base["kind"] == "fixed" else native
    return {"model_key": model_key, "output": base["output"],
            "kind": base["kind"], "profile": profile, "mode": mode,
            "steps": 25, "grid": 32, "native": list(native),
            "safe_native": list(safe_native), "final": list(final),
            "budget_resolution": budget,
            "megapixels": round(native[0] * native[1] / 1_000_000, 3)}


def require_klein(cfg=None):
    """Name the exact installer toggle when Klein is missing/partial.

    The catalog's minimum sizes and segmented-download state decide,
    exactly as in Models; a one-byte or still-downloading file is not
    a model.  When the ComfyUI folder is unknown, the install flag is
    the only evidence and a guess does not lock the user out.
    """
    if cfg is None:
        cfg = install_config()
    comfy = cfg.get("comfy_dir") if isinstance(cfg, dict) else None
    problems = []
    if comfy and Path(comfy).is_dir():
        for spec in MODEL_PACKS["flux2_klein_4b"]["files"]:
            state = _file_status(Path(comfy), spec)
            if not state["installed"]:
                problems.append(f"{state['name']} ({state['state']})")
        if not problems:
            return True
    if problems or not installed_modes(cfg)["logo_general"]:
        detail = (" Missing or partial: " + ", ".join(problems) + ".") if problems else ""
        raise ValueError(
            f'"{KLEIN_INSTALLER_TOGGLE}" is not installed, so work '
            f"picked for Klein, and Create, cannot run.{detail} "
            "Qwen Edit is unaffected when its own pack is installed. "
            "Download or resume Klein in Models, "
            f"or run PanGen-Setup-2.0.exe again and turn on "
            f'"{KLEIN_INSTALLER_TOGGLE}".')
    return True

# ---------------------------------------------------------------------------
# Edit / Cut out a logo models (1.6).  The backend owns this catalog
# whole -- keys, labels, installed state, packs, licences, sizes and
# steps -- so the window never mirrors the geometry or guesses which
# model a dynamic default means.  Qwen is the base Qwen-Image 2.1
# instruction-edit model: the exact INT8 trio the 16GB wallpaper pack
# already installs (7.26 + 9.35 + 0.68 = 17.29 GB), with NO ausboss
# LoRA, prompt enhancer, mask or negative prompt.  On 12GB the same
# trio is an optional, unticked Edit/logo-only pack at about 1 MP
# (measured on real RTX 3060 12GB cards in core ComfyUI, 32 GB system
# RAM tested and 16 GB untested, but not yet run in PanGen itself).
# 8GB is not offered: the INT8 text encoder alone is 9.35 GB.
# Wallpaper on 12GB stays FLUX.1 Fill -- a 1 MP edit being credible
# does not prove the staged outpaint there.
EDIT_MODEL_KEYS = ("qwen_edit", "klein_edit")
EDIT_MODEL_ORDER = {"16gb": ("qwen_edit", "klein_edit"),
                    "12gb": ("qwen_edit", "klein_edit"),
                    "8gb": ("klein_edit",)}
EDIT_MODEL_LABELS = {"qwen_edit": "Qwen", "klein_edit": "Klein (fast)"}
# TextEncodeQwenImage21's own `resolution` pixel-budget side (each
# reference becomes about resolution^2 pixels on a 32px grid).
# 16GB Standard 1536 is about 2.36 MP -- above the about-1.75 MP
# Qwen wallpaper already proven on that card class, well under the
# native about-4 MP ceiling -- and Safe 992 is about 0.98 MP.  12GB
# Standard 992 is the measured 3060 size; Safe 768 is about 0.59 MP.
QWEN_EDIT_BUDGETS = {"16gb": {"standard": 1536, "safe": 992},
                     "12gb": {"standard": 992, "safe": 768}}
KLEIN_EDIT_MEGAPIXELS = {"standard": 1.0, "safe": 0.6}
EDIT_MIN_SHORT_SIDE = 128


class RouteRefusal(ValueError):
    """A route the backend decided, then refused for a named reason.

    The route kind (and the edit model, when that is the problem)
    rides along so the window can keep the right picker on screen --
    an Auto edit whose explicit Qwen is missing must not lose the
    very control that would let the user pick Klein.
    """

    def __init__(self, message, route=None, edit_model_key=None):
        super().__init__(message)
        self.route = route
        self.edit_model_key = edit_model_key


def _edit_resolution_mode(requested=None):
    wanted = str(requested or "standard").strip().lower()
    if wanted == "safe":
        return "safe"
    if wanted in ("standard", "full", ""):
        return "standard"
    raise ValueError(f"Unknown resolution mode: {requested!r}")


def _qwen_edit_native(size, resolution):
    """(node resolution, native size) by TextEncodeQwenImage21's formula.

    The node scales the reference to about ``resolution^2`` pixels,
    aspect kept, each side rounded to the 32px grid (minimum 32).
    One guard on top: a computed side of exactly 1024 has an open
    ComfyUI speckle/over-sharpen bug report (#16435, configuration-
    specific and possibly already fixed), and avoiding it costs a
    32px budget step -- repeated if one step still lands on 1024,
    which a 1536 budget can.  The returned resolution is the one
    actually sent to the node, never the nominal budget in disguise.
    """
    width, height = int(size[0]), int(size[1])
    if min(width, height) <= 0:
        raise ValueError("Image dimensions must be positive")
    ratio = width / height
    budget = int(resolution)
    while True:
        native = (max(32, round(math.sqrt(budget ** 2 * ratio) / 32) * 32),
                  max(32, round(math.sqrt(budget ** 2 / ratio) / 32) * 32))
        if 1024 not in native or budget <= 128:
            return budget, native
        budget -= 32


def edit_model_plan(model_key, kind="edit", profile=None,
                    resolution="standard", input_size=None, validate=True):
    """Sizes and steps for one edit/logo run.  Pure and testable.

    ``native_estimate`` is only an estimate (None for a batch, where
    every photo has its own shape); sidecars record the size ComfyUI
    actually returned.  Steps are fixed -- Qwen Edit 25 (the official
    template), Qwen logo 40 (Qwen's own default; detailed areas
    settle), Klein 4 (distilled) -- so a wallpaper steps override
    never leaks in here.  ``validate=False`` is the one-shot OOM Safe
    retry, which runs at the smaller size exactly as Klein always
    did instead of refusing a shape Standard had already accepted.
    """
    profile = profile or ACTIVE_PROFILE
    kind = "logo" if kind == "logo" else "edit"
    mode = _edit_resolution_mode(resolution)
    size = None
    if input_size is not None:
        try:
            size = (int(input_size[0]), int(input_size[1]))
        except (TypeError, ValueError, IndexError):
            raise ValueError("Image dimensions must be positive") from None
        if min(size) <= 0:
            raise ValueError("Image dimensions must be positive")
    if model_key == "qwen_edit":
        if profile not in QWEN_EDIT_BUDGETS:
            raise ValueError(
                "Qwen Edit is not offered on the 8GB profile: its text "
                "encoder alone is 9.35 GB. Pick Klein (fast), or use a "
                "12GB or 16GB install. Nothing was generated.")
        budget = QWEN_EDIT_BUDGETS[profile][mode]
        node_resolution, native = budget, None
        if size is not None:
            node_resolution, native = _qwen_edit_native(size, budget)
            if validate and min(native) < EDIT_MIN_SHORT_SIDE:
                raise ValueError(
                    f"That image is too extreme in shape for a Qwen "
                    f"edit: at the {budget} budget its short side would "
                    f"be about {min(native)}px (native about "
                    f"{native[0]}x{native[1]}), below the "
                    f"{EDIT_MIN_SHORT_SIDE}px floor. Use a less extreme "
                    "image, or Extend it into a fixed frame instead.")
        return {"model_key": model_key, "kind": kind, "profile": profile,
                "mode": mode, "steps": 40 if kind == "logo" else 25,
                "grid": 32, "resolution": node_resolution,
                "budget_resolution": budget,
                "megapixels": round((native[0] * native[1] if native
                                     else budget ** 2) / 1_000_000, 3),
                "native_estimate": list(native) if native else None,
                "input_size": list(size) if size else None}
    if model_key == "klein_edit":
        megapixels = KLEIN_EDIT_MEGAPIXELS[mode]
        native = None
        if size is not None:
            native = (validate_edit_size(size, megapixels) if validate
                      else edit_native_estimate(size, megapixels))
        return {"model_key": model_key, "kind": kind, "profile": profile,
                "mode": mode, "steps": 4, "grid": 16, "resolution": None,
                "budget_resolution": None, "megapixels": megapixels,
                "native_estimate": list(native) if native else None,
                "input_size": list(size) if size else None}
    raise ValueError(f"Unknown edit model: {model_key!r}. "
                     "Pick Qwen or Klein (fast).")


def _edit_pack_key(model_key, profile):
    if model_key == "klein_edit":
        return "flux2_klein_4b"
    return "qwen_outpaint" if profile == "16gb" else "qwen_edit"


def _edit_required_specs(model_key, profile):
    """Catalog specs one edit model really needs -- Qwen's trio only.

    A 16GB install whose LoRAs are missing or partial can still edit:
    the outpaint LoRA is a wallpaper specialisation, not what makes
    the base model follow an instruction.
    """
    pack = MODEL_PACKS[_edit_pack_key(model_key, profile)]
    if model_key == "klein_edit":
        return list(pack["files"])
    names = [QWEN_FILES[role] for role in ("unet", "clip", "vae")]
    by_name = {spec["name"]: spec for spec in pack["files"]}
    return [by_name[name] for name in names]


def _edit_model_note(model_key, profile, installed=None):
    if model_key == "klein_edit":
        return ("Fast 4-step edit. Can ignore fiddly instructions; "
                "the whole frame is regenerated.")
    if profile == "16gb":
        state = ("The Qwen pack already installed for wallpapers — "
                 "no new download. " if installed is True else
                 "Not installed yet: it uses the Qwen 2.1 Outpaint "
                 "pack in Models (the same files as Qwen wallpapers, "
                 "no extra Edit download once that pack is in). "
                 if installed is False else
                 "Uses the same Qwen 2.1 Outpaint pack as wallpapers; "
                 "no extra Edit download once that pack is installed. ")
        return ("Smarter instructions and text, slower. " + state +
                "The whole frame is regenerated; check faces and spelling.")
    state = ("The optional pack is installed. " if installed is True else
             "Not installed yet: optional 17.29 GB pack in Models. "
             if installed is False else "Optional 17.29 GB pack. ")
    return ("Smarter instructions and text, slower. " + state +
            "Edit, Cut out a logo and Create only, about 1 MP; 32 GB RAM "
            "tested, 16 GB untested, and not yet run in PanGen on a "
            "real 3060. The whole frame is regenerated.")


def edit_models(profile=None, cfg=None):
    """Edit/logo picker rows with honest installed state.

    Same rules as the wallpaper chooser: ``installed`` is True/False
    when install.json points at a ComfyUI folder we can inspect and
    None when we cannot tell, a partial or still-downloading file is
    never installed, and each row carries its pack, licence, files
    and size plans so the window displays backend truth only.
    ``default_edit`` / ``default_logo`` are the dynamic defaults for
    a pick nobody made explicitly.
    """
    profile = profile or ACTIVE_PROFILE
    if cfg is None:
        cfg = install_config()
    comfy = cfg.get("comfy_dir") if isinstance(cfg, dict) else None
    known = bool(comfy) and Path(comfy).is_dir()
    options = []
    for key in EDIT_MODEL_ORDER[profile]:
        pack_key = _edit_pack_key(key, profile)
        pack = MODEL_PACKS[pack_key]
        specs = _edit_required_specs(key, profile)
        info = {
            "key": key, "label": EDIT_MODEL_LABELS[key],
            "engine": "qwen" if key == "qwen_edit" else "klein",
            "note": _edit_model_note(key, profile),
            "pack": pack_key, "pack_label": pack["label"],
            "installer_toggle": pack["label"],
            "licence": pack.get("licence") or {},
            "files": [spec["name"] for spec in specs],
            "plans": {kind: {mode: edit_model_plan(key, kind, profile, mode)
                             for mode in ("standard", "safe")}
                      for kind in ("edit", "logo")},
        }
        if known:
            states = [_file_status(Path(comfy), spec) for spec in specs]
            info["installed"] = all(state["installed"] for state in states)
            info["any_present"] = any(state["state"] != "missing"
                                      for state in states)
            info["missing_files"] = [state["name"] for state in states
                                     if state["state"] == "missing"]
            info["partial_files"] = [state["name"] for state in states
                                     if state["state"] == "partial"]
            info["file_states"] = [
                {field: state.get(field) for field in
                 ("name", "folder", "state", "installed", "size_bytes",
                  "minimum_bytes", "shared")}
                for state in states]
        else:
            info.update(installed=None, any_present=None, missing_files=[],
                        partial_files=[], file_states=[])
        info["note"] = _edit_model_note(key, profile, info["installed"])
        info["create_note"] = _create_model_note(
            key, profile, info["installed"])
        options.append(info)
    for kind in ("edit", "logo"):
        default = default_edit_model_key(kind, profile, cfg, options)
        for info in options:
            info["default_" + kind] = info["key"] == default
    default = default_create_model_key(profile, cfg, options)
    for info in options:
        info["default_create"] = info["key"] == default
    return options


def _create_model_note(model_key, profile, installed=None):
    if model_key == "klein_edit":
        return ("Fast 4-step create. Weaker with text and fiddly "
                "detail than Qwen.")
    if profile == "16gb":
        state = ("The Qwen pack already installed for wallpapers — "
                 "no new download. " if installed is True else
                 "Not installed yet: it uses the Qwen 2.1 Outpaint "
                 "pack in Models. " if installed is False else
                 "Uses the same Qwen 2.1 Outpaint pack as wallpapers. ")
        return ("Smarter prompt following and text, slower (25 steps). "
                + state + "Your prompt goes in exactly as typed.")
    state = ("The optional pack is installed. " if installed is True else
             "Not installed yet: optional 17.29 GB pack in Models. "
             if installed is False else "Optional 17.29 GB pack. ")
    return ("Smarter prompt following and text, slower (25 steps). "
            + state + "About 1 MP on this profile; 32 GB RAM tested, "
            "16 GB untested, not yet run in PanGen on a real 3060. "
            "Your prompt goes in exactly as typed.")


def default_create_model_key(profile=None, cfg=None, models=None):
    """Create default for a pick nobody made explicitly.

    16GB: Qwen when the trio is really installed, else Klein.
    12GB: Klein stays the default (fast, proven); Qwen Create is
    an explicit pick once the optional pack is in, at the reduced
    about-1 MP budget.  8GB: Klein, the only row there is.
    """
    profile = profile or ACTIVE_PROFILE
    if models is None:
        models = edit_models(profile, cfg)
    qwen = next((m for m in models if m["key"] == "qwen_edit"), None)
    if profile == "16gb" and qwen is not None \
            and qwen["installed"] is True:
        return "qwen_edit"
    return "klein_edit"


def resolve_create_model(requested=None, profile=None, cfg=None):
    """One create model row, or a plain refusal -- never a swap."""
    profile = profile or ACTIVE_PROFILE
    options = edit_models(profile, cfg)
    by_key = {o["key"]: o for o in options}
    key = str(requested or "").strip().lower() or \
        default_create_model_key(profile, cfg, options)
    if key not in EDIT_MODEL_KEYS:
        raise ValueError(f"Unknown create model: {requested!r}. "
                         "Pick Qwen or Klein (fast).")
    if key not in by_key:
        raise ValueError(
            "Qwen Create is not offered on the 8GB profile: its text "
            "encoder alone is 9.35 GB. Pick Klein (fast), or use a "
            "12GB or 16GB install. Nothing was generated.")
    option = by_key[key]
    if key == "klein_edit":
        require_klein(cfg)
        return option
    if option["installed"] is False:
        problems = []
        if option.get("missing_files"):
            problems.append("missing: " + ", ".join(option["missing_files"]))
        if option.get("partial_files"):
            problems.append("partial: " + ", ".join(option["partial_files"]))
        detail = (" (" + "; ".join(problems) + ")") if problems else ""
        raise ValueError(
            f'"Qwen" is not installed{detail}. Download or resume '
            f'"{option["pack_label"]}" in Models, or run '
            f"PanGen-Setup-{VERSION}.exe again and turn it on there. "
            "PanGen will not quietly use Klein instead.")
    return option


def default_edit_model_key(kind="edit", profile=None, cfg=None, models=None):
    """The dynamic default for a pick nobody made explicitly.

    16GB: Qwen for Whole image and Cut out a logo when the trio is
    really installed, else Klein.  12GB: Klein stays the Whole-image
    default (fast, proven), but Cut out a logo defaults to Qwen once
    the optional pack is installed -- lettering is exactly what it
    was downloaded for.  8GB: Klein, the only row there is.  Only a
    proven True counts as installed here; unknown never promotes
    Qwen, and an explicit pick is the resolver's business, not this.
    """
    profile = profile or ACTIVE_PROFILE
    if models is None:
        models = edit_models(profile, cfg)
    qwen = next((m for m in models if m["key"] == "qwen_edit"), None)
    if qwen is not None and qwen["installed"] is True and (
            profile == "16gb" or kind == "logo"):
        return "qwen_edit"
    return "klein_edit"


def resolve_edit_model(requested=None, kind="edit", profile=None, cfg=None):
    """One edit/logo model row, or a plain Models refusal.

    Blank means the dynamic default above.  An explicit pick is
    respected exactly: a missing Qwen is an error naming its pack,
    never a silent Klein, and Qwen on 8GB says why it is not offered
    instead of running something else.  Klein goes through
    require_klein, so its file-level message and install-flag
    fallback stay the ones Create already had.
    """
    profile = profile or ACTIVE_PROFILE
    kind = "logo" if kind == "logo" else "edit"
    options = edit_models(profile, cfg)
    by_key = {o["key"]: o for o in options}
    key = str(requested or "").strip().lower() or default_edit_model_key(
        kind, profile, cfg, options)
    if key not in EDIT_MODEL_KEYS:
        raise ValueError(f"Unknown edit model: {requested!r}. "
                         "Pick Qwen or Klein (fast).")
    if key not in by_key:
        raise ValueError(
            "Qwen Edit is not offered on the 8GB profile: its text "
            "encoder alone is 9.35 GB. Pick Klein (fast), or use a "
            "12GB or 16GB install. Nothing was generated.")
    option = by_key[key]
    if key == "klein_edit":
        require_klein(cfg)
        return option
    if option["installed"] is False:
        problems = []
        if option.get("missing_files"):
            problems.append("missing: " + ", ".join(option["missing_files"]))
        if option.get("partial_files"):
            problems.append("partial: " + ", ".join(option["partial_files"]))
        detail = (" (" + "; ".join(problems) + ")") if problems else ""
        raise ValueError(
            f'"Qwen" is not installed{detail}. Download or resume '
            f'"{option["pack_label"]}" in Models, or run '
            f"PanGen-Setup-2.0.exe again and turn it on there. "
            "PanGen will not quietly use Klein instead.")
    return option


def _payload_edit_model(payload, field):
    """Top-level pick first, then the nested settings copy."""
    if not isinstance(payload, dict):
        return None
    if payload.get(field):
        return payload[field]
    settings = payload.get("settings")
    return settings.get(field) if isinstance(settings, dict) else None


def _edit_models_payload(profile=None, cfg=None):
    models = edit_models(profile, cfg)
    return {"edit_models": models,
            "default_edit_model": default_edit_model_key(
                "edit", profile, cfg, models),
            "default_logo_model": default_edit_model_key(
                "logo", profile, cfg, models),
            "default_create_model": default_create_model_key(
                profile, cfg, models)}


_EXTENSION_PATTERNS = (
    r"\boutpaint\w*\b",
    r"\bwallpaper\b",
    r"\b(lock|home)\s*screen\b",
    r"\b(extend|extends|extending|expand|expands|expanding|continue|continues|continuing|widen|widening)\b(\s+\w+){0,3}?\s+(image|photo|picture|canvas|frame|background|scene|screen|edges?|sides?|top|bottom)\b",
    # Descriptive background prompts, not only instructions: PanGen's
    # general prompt says "the same empty background continuing
    # naturally in every direction ... plain uncluttered continuation".
    # The extension word must belong to the background/scene/frame, so
    # ordinary edits ("change/remove/blur the background") stay Edit.
    r"\b(background|scene|landscape|photo|image|picture|canvas|frame)\b(\s+\w+){0,3}?\s+(continuing|continues|continuation|extending|extends|extension|expanding|expands)\b",
    r"\b(continuation|extension)\s+of\s+(the\s+|this\s+)?(background|scene|landscape|photo|image|picture)\b",
    r"\b(extend|expand)\s+(this|it)\b",
    r"\bfill\s+(the\s+|in\s+the\s+|out\s+the\s+)?(frame|screen|canvas|background|edges?|sides?)\b",
    r"\bmore\s+background\b",
    r"\bbackground\s+(around|above|below|on\s+the\s+(left|right|sides?))\b",
    r"\bmake\s+(it|this|the\s+(image|photo|picture))\b[^.]{0,40}\b(wider|taller|ultrawide|iphone|ipad|mac|16:9|32:9)\b",
    r"\bfit\s+(my\s+|the\s+)?(iphone|ipad|ultrawide|mac|screen|monitor|phone)\b",
    r"\b(1320\s*x\s*2860|1320\s*x\s*1760|3754\s*x\s*1056|7680\s*x\s*2160|3024\s*x\s*1964|3840\s*x\s*2160|2560\s*x\s*1440|1920\s*x\s*1080)\b",
    r"\b(generate|add)\b(\s+\w+){0,3}?\s+background\s+(around|above|below)\b",
)


def extension_wording(prompt=""):
    text = (prompt or "").lower()
    return any(re.search(pattern, text) for pattern in _EXTENSION_PATTERNS)


def preset_from_prompt(prompt=""):
    """Fixed preset named in the prompt, or None.  Dimensions first."""
    text = (prompt or "").lower()
    checks = (
        ("ultrawide", r"7680|3754|ultra[- ]?wide|32:9"),
        ("ipad", r"1320\s*x\s*1760|\bipad\b|\btablet\b"),
        ("mac", r"3024|\bmacbook\b|\bmac\b"),
        ("3840", r"3840|\b4k\b"),
        ("2560", r"2560|1440p"),
        ("1920", r"1920|1080p"),
        ("iphone", r"1320\s*x\s*2860|\biphone\b|\bphone\b|lock\s*screen"),
    )
    for key, pattern in checks:
        if re.search(pattern, text):
            return key
    return None


def _trim_logo_option(value=None):
    """Cut out a logo trims by default; only a real bool says otherwise."""
    if value is None:
        return True
    if not isinstance(value, bool):
        raise ValueError("Trim to the logo must be on or off.")
    return value


def decide_route(has_image, action="auto", output="auto", prompt="",
                 input_size=None, has_mask=False, is_batch=False,
                 options=None, profile=None, cfg=None):
    """Deterministic routing for the unified workspace.

    Chips and the selected output size outrank prompt wording; wording
    is only consulted in Auto with an image and no fixed size selected.
    The Paint area / Upscale / Remove background tools are explicit
    actions of their own, so a prompt can never wander into them (or out
    of them).  The UI asks this same function (POST /route) for its route
    note, so what is shown before Generate is what the server will do.
    """
    action = (action or "auto").strip().lower()
    output = (output or "auto").strip().lower()
    options = options or {}
    if action not in ("auto", "edit", "create", "extend") + TOOL_ACTIONS:
        raise ValueError(f"Unknown action: {action!r}")
    if action in TOOL_ACTIONS and output in TOOL_ACTIONS:
        # History recorded the route token itself ("upscale") as the
        # output before record_history stopped doing that; a tool keeps
        # the image's own shape, so its own token can only mean Auto.
        # The window maps this too -- the backend must not refuse its
        # own vocabulary if an older window or preset sends it.
        output = "auto"
    if output not in OUTPUT_LABELS:
        raise ValueError(f"Unknown output size: {output!r}")
    dims = ""
    if input_size and len(input_size) == 2:
        dims = f" {int(input_size[0])}x{int(input_size[1])}"

    def edit_choice(kind):
        # The backend resolver is authoritative: an explicit missing
        # Qwen refuses here (route kind attached, so the window keeps
        # the picker up) instead of quietly becoming Klein.  A batch
        # has no one shape, so its plan carries the budget and steps
        # with no native estimate; each photo is validated alone.
        field = "logo_model" if kind == "logo" else "edit_model"
        requested = _payload_edit_model(options, field)
        try:
            model = resolve_edit_model(requested, kind, profile, cfg)
            size = (tuple(int(v) for v in input_size)
                    if input_size and len(input_size) == 2
                    and not is_batch else None)
            plan = edit_model_plan(model["key"], kind, profile,
                                   options.get("resolution"), size)
        except ValueError as exc:
            raise RouteRefusal(
                str(exc), route=kind,
                edit_model_key=(str(requested).strip().lower()
                                if requested else None)) from None
        return model, plan

    def edit(ignored=""):
        model, plan = edit_choice("edit")
        megapixels = f"{plan['megapixels']:.2f}".rstrip("0").rstrip(".")
        if model["key"] == "qwen_edit":
            note = ("Edit with Qwen — original size exact" + dims +
                    f", generated at about {megapixels} MP first "
                    f"({plan['steps']} steps, slower and smarter with "
                    "instructions and text), then sized back. The whole "
                    "frame is regenerated from your image, so faces, "
                    "exact text and details can drift; check at zoom.")
        else:
            note = ("Edit with FLUX.2 Klein — original size exact" + dims +
                    f", generated at about {megapixels} MP first, then "
                    "sized back. The whole frame is regenerated from "
                    "your image, so exact details can drift.")
        return {"route": "edit", "output": "original", "preset": None,
                "image_ignored": False,
                "edit_model_key": model["key"],
                "edit_model_label": model["label"], "edit_plan": plan,
                "note": note + ignored}

    def create(resolved, ignored=False):
        requested = _payload_edit_model(options, "create_model")
        try:
            model = resolve_create_model(requested, profile, cfg)
            plan = create_model_plan(resolved, model["key"], profile,
                                     options.get("resolution"))
        except ValueError as exc:
            raise RouteRefusal(
                str(exc), route="create",
                edit_model_key=(str(requested).strip().lower()
                                if requested else None)) from None
        native, final = plan["native"], plan["final"]
        sizing = (f"native {native[0]}x{native[1]}, final file "
                  f"{final[0]}x{final[1]} exact"
                  + (" (Lanczos-sized from the native generation)"
                     if native != final else ""))
        if model["key"] == "qwen_edit":
            note = (f"Create with Qwen text-to-image — "
                    f"{OUTPUT_LABELS[resolved]}, {sizing}, "
                    f"{plan['steps']} steps, slower and smarter with "
                    "text. Your prompt goes in exactly as typed.")
        else:
            note = (f"Create with FLUX.2 Klein text-to-image — "
                    f"{OUTPUT_LABELS[resolved]}, {sizing}, 4 steps, fast.")
        return {"route": "create", "output": resolved, "preset": None,
                "image_ignored": ignored,
                "create_model_key": model["key"],
                "create_model_label": model["label"],
                "create_plan": plan,
                "note": note + (" The input image will be ignored."
                                if ignored else "")}

    def extend(preset):
        return {"route": "extend", "output": preset, "preset": preset,
                "image_ignored": False,
                "note": ("Extend with the specialised outpaint pipeline — " +
                         OUTPUT_LABELS[preset] + ", whole photo uncropped, "
                         "original composited back over its rectangle. Describe only "
                         "the background to generate.")}

    if action in TOOL_ACTIONS:
        labels = {"mask_edit": "Paint area", "upscale": "Upscale",
                  "background": "Remove background",
                  "logo": "Cut out a logo"}
        if not has_image:
            raise ValueError(f"Add an image first — {labels[action]} "
                             "needs one.")
        ignored = ("" if output in ("auto", "original") else
                   f" {OUTPUT_LABELS[output]} is ignored: this tool "
                   "keeps the image's own shape.")
        if action == "mask_edit":
            if is_batch:
                raise ValueError("Painted-mask edit is one image at a "
                                 "time — a painted area does not transfer "
                                 "to a batch. Clear the batch, or pick "
                                 "another tool.")
            if not has_mask:
                raise ValueError("Paint the area to change first — brush "
                                 "or ellipse over the image, then describe "
                                 "what should be in that area.")
            return {"route": "mask_edit", "output": "original",
                    "preset": None, "image_ignored": False,
                    "note": ("Masked edit with FLUX.1 Fill — only the "
                             "painted area (grown a little, feathered) is "
                             "regenerated, the original is composited "
                             "back exactly outside it, final file the "
                             "original size exact" + dims + ". Describe "
                             "what should be IN the painted area, not an "
                             "instruction like 'remove this'." + ignored)}
        if action == "upscale":
            model = upscale_model_def(options.get("upscale_model"))
            detail = ""
            scale = options.get("upscale_scale", "2")
            plan = None
            identification = None
            if input_size and len(input_size) == 2 and not is_batch:
                size = tuple(int(v) for v in input_size)
                # The window may name the result it identified; the
                # worker always reverifies the exact pixel hash, so a
                # client ID alone never authorizes state.
                source_id = _valid_result_id(options.get("source_result_id"))
                row = (_load_result_index()["results"].get(source_id)
                       if source_id else None)
                manifest = None
                if row and row.get("generation_id") and row.get("size") == list(size):
                    manifest, _problem = _load_generation(row["generation_id"])
                plan = upscale_plan(size, scale, options.get("upscale_width"),
                                    state=manifest is not None)
                if manifest is not None:
                    coord = manifest["coordinate_size"]
                    orig = manifest["original"]["oriented_size"]
                    passes = len(_layer_pass_targets(tuple(coord), plan["final"]))
                    identification = {"method": "wallpaper_state",
                                      "result_id": source_id,
                                      "generation_id": row["generation_id"],
                                      "coordinate_size": coord,
                                      "original_size": orig,
                                      "frame_model_passes": passes}
                    detail = (f" Full-resolution wallpaper data found: "
                              f"native frame {coord[0]}x{coord[1]} and your "
                              f"original {orig[0]}x{orig[1]} photo, each "
                              f"rendered from its real source"
                              + (f" ({passes} cascaded model passes on the "
                                 f"frame, because the target is over 4x the "
                                 f"native frame)" if passes > 1 else "")
                              + f". Target {plan['label']}, final file "
                                f"{plan['final'][0]}x{plan['final'][1]}. "
                                f"Large targets need substantial RAM.")
                else:
                    identification = {"method": "plain",
                                      "reason": options.get("upscale_reason")}
                    detail = (f" No full-resolution wallpaper data matches "
                              f"this exact file, so this uses the finished "
                              f"pixels only. Target {plan['label']}. Native "
                              f"{plan['native'][0]}x{plan['native'][1]} (4x "
                              f"model), final file {plan['final'][0]}x"
                              f"{plan['final'][1]}.")
            elif is_batch:
                detail = (" Each photo is checked on its own: wallpapers "
                          "with full-resolution data use it, the rest use "
                          "their finished pixels, and one failure fails "
                          "alone.")
                if str(scale).strip().lower() == UPSCALE_ULTRAWIDE_SCALE:
                    detail += (" Each smaller 32:9 photo finishes exactly "
                               "7680x2160; a photo that is not a smaller "
                               "32:9 frame fails alone, never stretched "
                               "to fit.")
            structured = None
            if plan is not None:
                structured = {k: (list(v) if isinstance(v, tuple) else v)
                              for k, v in plan.items()}
            return {"route": "upscale", "output": "upscale",
                    "preset": None, "image_ignored": False,
                    "upscale_plan": structured,
                    "upscale_identification": identification,
                    "note": (f"AI upscale with {model['label']} — a real "
                             f"4x model pass in ComfyUI, sized down to the "
                             f"target when the target is under 4x. No "
                             f"prompt needed; candidates and seed do not "
                             f"apply." + detail + ignored)}
        if action == "logo":
            # Explicit only: Auto never lands here, so ordinary edits
            # that mention a logo stay ordinary edits.  No prompt is
            # needed; anything typed is extra instructions on top of
            # the built-in extraction prompt.  BiRefNet is checked now,
            # before Klein ever runs, so a missing pack is a disclosed
            # fallback in this note, never a surprise late failure.
            model, plan = edit_choice("logo")
            qwen = model["key"] == "qwen_edit"
            trim = _trim_logo_option(options.get("trim_logo"))
            cutout = ("a confident key screen is cleaned up first, "
                      "otherwise BiRefNet (CPU) cuts it out"
                      if _installed_background_model() else
                      "a confident key screen is cleaned up first; "
                      "BiRefNet is not installed, so anything else "
                      "falls back to the solid-background flood fill")
            return {"route": "logo", "output": "logo", "preset": None,
                    "image_ignored": False,
                    "edit_model_key": model["key"],
                    "edit_model_label": model["label"],
                    "logo_model_key": model["key"], "edit_plan": plan,
                    "note": ("Cut out a logo, one press, two stages — "
                             + (f"1 of 2 Qwen isolates the main logo "
                                f"({plan['steps']} steps, slower, better "
                                "with lettering) " if qwen else
                                "1 of 2 FLUX.2 Klein isolates the main logo ")
                             + "on a plain flat key colour (green, blue or "
                             "magenta, whichever is least present in "
                             "your image), sized back to the original"
                             + dims + "; 2 of 2 removes that background ("
                             + cutout + "). Transparent PNG"
                             + (f", trimmed to the logo with "
                                f"{LOGO_TRIM_PADDING}px of transparent "
                                "padding" if trim else
                                " on the original canvas, untrimmed")
                             + (", and the opaque Qwen picture is kept "
                                if qwen else
                                ", and the opaque Klein picture is kept ")
                             + "beside it as a fallback. No prompt "
                               "needed; anything you type is added as "
                               "extra instructions. "
                             + ("Qwen isolates in place, and the "
                                "saved lettering is the photo's own "
                                "pixels when the isolation lines up "
                                "with it — the result records which "
                                "happened; when the redraw is kept, "
                                "proofread the spelling and colours."
                                if qwen else
                                "Klein regenerates "
                                "the whole frame, so this is not "
                                "pixel-exact — proofread the spelling "
                                "and colours.") + ignored)}
        method = str(options.get("background_method") or "ai").lower()
        if method not in ("ai", "solid"):
            raise ValueError(f"Unknown background method: {method!r}")
        return {"route": "background", "output": "background",
                "preset": None, "image_ignored": False,
                "note": (("Remove background, solid-background flood "
                          "fill — the first choice for logos on one flat "
                          "colour: only background connected to an edge "
                          "goes, no model needed."
                          if method == "solid" else
                          "Remove background with BiRefNet (AI cutout, "
                          "CPU) — original colours kept, transparent PNG "
                          "at the original size" + dims + ". For a logo "
                          "on one flat colour, try the solid-background "
                          "flood fill first.")
                         + " A green, blue or magenta screen is "
                           "spotted automatically and cleaned up "
                           "instead, outline and all, whichever method "
                           "is picked. No prompt needed." + ignored)}

    if action == "create":
        if output == "original":
            raise ValueError("Original size is for Edit. Pick Auto, a fixed "
                             "size, or a shape for Create.")
        return create("square" if output == "auto" else output,
                      ignored=bool(has_image))
    if not has_image:
        if action in ("edit", "extend"):
            raise ValueError(f"Add an image first — {action.title()} needs one.")
        if output == "original":
            raise ValueError("Original size needs an input image. Add one, "
                             "or pick another output size.")
        return create("square" if output == "auto" else output)
    if action == "edit":
        ignored = ("" if output in ("auto", "original") else
                   f" {OUTPUT_LABELS[output]} is ignored: Edit is always "
                   "the original size. Use Extend for a fixed frame.")
        return edit(ignored)
    if action == "extend":
        if output in FIXED_OUTPUTS:
            return extend(output)
        if output == "auto":
            return extend(preset_from_prompt(prompt) or "iphone")
        raise ValueError("Extend needs a fixed output size (iPhone, iPad, "
                         "Ultrawide, Mac, 3840x2160, 2560x1440, or "
                         "1920x1080), or Auto.")
    # Auto with an image.
    if output in FIXED_OUTPUTS:
        return extend(output)
    if output in SHAPE_OUTPUTS:
        raise ValueError("Square, Landscape, and Portrait are Create sizes. "
                         "With an image, pick Edit for the original size, a "
                         "fixed size to Extend, or the Create chip to ignore "
                         "the image.")
    if output == "original":
        return edit()
    if extension_wording(prompt):
        return extend(preset_from_prompt(prompt) or "iphone")
    return edit()


def logo_prompt(text,theme="",style="retro_pinball",colours="",background="white"):
    text=(text or "").strip()
    if not text: raise ValueError("Enter the exact logo text first")
    parts=[f'Original logo design. The only text in the image is exactly "{text}", spelled exactly that way, appearing once, large, centred and perfectly readable.']
    if theme.strip(): parts.append("Theme: "+theme.strip()+".")
    parts.append("Style: "+LOGO_STYLES.get(style,LOGO_STYLES["retro_pinball"])+".")
    if colours.strip(): parts.append("Colours: "+colours.strip()+".")
    parts.append(LOGO_BACKGROUNDS.get(background,LOGO_BACKGROUNDS["white"]).capitalize()+
      ". Clean edges, generous empty margin, flat logo artwork only. No extra words, no gibberish letters, "
      "no watermark, no mockup, no pinball table, no photograph of a scene, no people unless the theme explicitly asks for a character.")
    return " ".join(parts)

def general_prompt(prompt,style="none"):
    prompt=(prompt or "").strip()
    if not prompt: raise ValueError("Enter a prompt first")
    extra=GENERAL_STYLES.get(style,"")
    return prompt+(". "+extra if extra else "")

def build_klein_workflow(prompt,seed,steps,size,profile=None,prefix="klein"):
    """Official ComfyUI FLUX.2 Klein graph: CLIPLoader flux2, Flux2Scheduler,
    CFGGuider CFG 1 (distilled), EmptyFlux2LatentImage, SamplerCustomAdvanced."""
    profile=profile or ACTIVE_PROFILE; w,h=size
    wf={
     "1":{"class_type":"UNETLoader","inputs":{"unet_name":KLEIN_FILES["unet"],"weight_dtype":"default"}},
     "2":{"class_type":"CLIPLoader","inputs":{"clip_name":KLEIN_FILES["clip"],"type":"flux2",
          "device":"cpu" if profile in ("8gb","12gb") else "default"}},
     "3":{"class_type":"VAELoader","inputs":{"vae_name":KLEIN_FILES["vae"]}},
     "4":{"class_type":"CLIPTextEncode","inputs":{"text":prompt,"clip":["2",0]}},
     "5":{"class_type":"CLIPTextEncode","inputs":{"text":"","clip":["2",0]}},
     "6":{"class_type":"ConditioningZeroOut","inputs":{"conditioning":["5",0]}},
     "7":{"class_type":"CFGGuider","inputs":{"model":["1",0],"positive":["4",0],"negative":["6",0],"cfg":1.0}},
     "8":{"class_type":"Flux2Scheduler","inputs":{"steps":int(steps),"width":int(w),"height":int(h)}},
     "9":{"class_type":"EmptyFlux2LatentImage","inputs":{"width":int(w),"height":int(h),"batch_size":1}},
     "10":{"class_type":"RandomNoise","inputs":{"noise_seed":int(seed)}},
     "11":{"class_type":"KSamplerSelect","inputs":{"sampler_name":"euler"}},
     "12":{"class_type":"SamplerCustomAdvanced","inputs":{"noise":["10",0],"guider":["7",0],
           "sampler":["11",0],"sigmas":["8",0],"latent_image":["9",0]}},
     "13":{"class_type":"VAEDecode","inputs":{"samples":["12",0],"vae":["3",0]}},
     "14":{"class_type":"SaveImage","inputs":{"images":["13",0],"filename_prefix":prefix}}}
    if profile in ("8gb","12gb"):
        wf["13"]={"class_type":"VAEDecodeTiled","inputs":{"samples":["12",0],"vae":["3",0],
          "tile_size":512,"overlap":64,"temporal_size":64,"temporal_overlap":8}}
    return wf

def build_klein_edit_workflow(image_name, prompt, seed, profile=None,
                              megapixels=1.0, prefix="klein_edit"):
    """ComfyUI's official FLUX.2 Klein 4B distilled image-edit graph.

    ReferenceLatent conditioning, not inpainting: Klein regenerates the
    whole frame from the reference, so there are no meaningful strength,
    denoise, negative-prompt, or CFG controls to expose.  Steps are the
    distilled template's 4.  The reference is scaled to about 1 MP on a
    16px grid inside the graph and GetImageSize feeds the scheduler and
    latent, so the native size follows the input aspect ratio.  Normal
    VAEDecode on both profiles; an OOM retries at 0.6 MP instead.
    """
    profile = profile or ACTIVE_PROFILE
    return {
     "1": {"class_type": "UNETLoader", "inputs": {
         "unet_name": KLEIN_FILES["unet"], "weight_dtype": "default"}},
     "2": {"class_type": "CLIPLoader", "inputs": {
         "clip_name": KLEIN_FILES["clip"], "type": "flux2",
         "device": "cpu" if profile in ("8gb", "12gb") else "default"}},
     "3": {"class_type": "VAELoader", "inputs": {"vae_name": KLEIN_FILES["vae"]}},
     "4": {"class_type": "LoadImage", "inputs": {"image": image_name}},
     "5": {"class_type": "ImageScaleToTotalPixels", "inputs": {
         "image": ["4", 0], "upscale_method": "lanczos",
         "megapixels": float(megapixels), "resolution_steps": 16}},
     "6": {"class_type": "GetImageSize", "inputs": {"image": ["5", 0]}},
     "7": {"class_type": "CLIPTextEncode", "inputs": {
         "text": prompt, "clip": ["2", 0]}},
     "8": {"class_type": "ConditioningZeroOut", "inputs": {"conditioning": ["7", 0]}},
     "9": {"class_type": "VAEEncode", "inputs": {"pixels": ["5", 0], "vae": ["3", 0]}},
     "10": {"class_type": "ReferenceLatent", "inputs": {
         "conditioning": ["7", 0], "latent": ["9", 0]}},
     "11": {"class_type": "ReferenceLatent", "inputs": {
         "conditioning": ["8", 0], "latent": ["9", 0]}},
     "12": {"class_type": "CFGGuider", "inputs": {
         "model": ["1", 0], "positive": ["10", 0], "negative": ["11", 0],
         "cfg": 1.0}},
     "13": {"class_type": "KSamplerSelect", "inputs": {"sampler_name": "euler"}},
     "14": {"class_type": "Flux2Scheduler", "inputs": {
         "steps": 4, "width": ["6", 0], "height": ["6", 1]}},
     "15": {"class_type": "EmptyFlux2LatentImage", "inputs": {
         "width": ["6", 0], "height": ["6", 1], "batch_size": 1}},
     "16": {"class_type": "RandomNoise", "inputs": {"noise_seed": int(seed)}},
     "17": {"class_type": "SamplerCustomAdvanced", "inputs": {
         "noise": ["16", 0], "guider": ["12", 0], "sampler": ["13", 0],
         "sigmas": ["14", 0], "latent_image": ["15", 0]}},
     "18": {"class_type": "VAEDecode", "inputs": {
         "samples": ["17", 0], "vae": ["3", 0]}},
     "19": {"class_type": "SaveImage", "inputs": {
         "images": ["18", 0], "filename_prefix": prefix}}}


def edit_native_estimate(size, megapixels=1.0):
    """About what ImageScaleToTotalPixels will do: 1 MP on a 16px grid.

    Only a guard and a UI estimate -- the sidecar records the actual
    size ComfyUI returned.
    """
    width, height = int(size[0]), int(size[1])
    if min(width, height) <= 0:
        raise ValueError("Image dimensions must be positive")
    scale = (float(megapixels) * 1_000_000 / (width * height)) ** 0.5
    return tuple(max(16, round(v * scale / 16) * 16) for v in (width, height))


def validate_edit_size(size, megapixels=1.0):
    native = edit_native_estimate(size, megapixels)
    if min(native) < 128:
        raise ValueError(
            f"That image is too extreme in shape for a Klein edit: at "
            f"{megapixels:g} MP its short side would be about "
            f"{min(native)}px (native about {native[0]}x{native[1]}), "
            "below the 128px floor. Use a less extreme image, or Extend "
            "it into a fixed frame instead.")
    return native


def build_qwen_edit_workflow(image_name, prompt, seed, resolution,
                             steps=25, prefix="qwen_edit"):
    """Official core ComfyUI Qwen-Image 2.1 base Image Edit graph.

    The base model itself is the instruction editor: no ausboss LoRA,
    no prompt enhancer, no mask, no EmptyLatentImage and no zeroed
    conditioning -- TextEncodeQwenImage21 returns positive, negative
    and the reference latent, and KSampler regenerates the whole
    frame at CFG 1, Euler/simple, denoise 1.  The prompt goes in
    exactly as typed (the model was trained on plain instructions;
    a PanGen wrapper would be one more thing to obey).  The text
    encoder stays on the default device on 12GB too: measured 3060
    runs used core dynamic VRAM, and pinning it to CPU would be an
    unmeasured change to the proven recipe.  QwenImage21Cache is
    the official template's own cache node, auto/default.
    """
    return {
        "1": {"class_type": "UNETLoader", "inputs": {
            "unet_name": QWEN_FILES["unet"], "weight_dtype": "default"}},
        "2": {"class_type": "QwenImage21Cache", "inputs": {
            "model": ["1", 0], "device": "auto", "dtype": "default"}},
        "3": {"class_type": "CLIPLoader", "inputs": {
            "clip_name": QWEN_FILES["clip"], "type": "qwen_image",
            "device": "default"}},
        "4": {"class_type": "VAELoader", "inputs": {"vae_name": QWEN_FILES["vae"]}},
        "5": {"class_type": "LoadImage", "inputs": {"image": image_name}},
        "6": {"class_type": "TextEncodeQwenImage21", "inputs": {
            "clip": ["3", 0], "prompt": prompt, "negative_prompt": "",
            "vae": ["4", 0], "resolution": int(resolution),
            "images.image_1": ["5", 0]}},
        "7": {"class_type": "KSampler", "inputs": {
            "model": ["2", 0], "seed": int(seed), "steps": int(steps),
            "cfg": 1.0, "sampler_name": "euler", "scheduler": "simple",
            "positive": ["6", 0], "negative": ["6", 1],
            "latent_image": ["6", 2], "denoise": 1.0}},
        "8": {"class_type": "VAEDecode", "inputs": {
            "samples": ["7", 0], "vae": ["4", 0]}},
        "9": {"class_type": "SplitImageWithAlpha", "inputs": {"image": ["8", 0]}},
        "10": {"class_type": "SaveImage", "inputs": {
            "images": ["9", 0], "filename_prefix": prefix}},
    }


def build_qwen_create_workflow(prompt, seed, size, steps=25,
                               prefix="qwen_create"):
    """Official core ComfyUI Qwen-Image 2.1 base text-to-image graph.

    Same trio as Qwen Edit/wallpapers, no ausboss LoRA, no
    reference image, no prompt enhancer: TextEncodeQwenImage21
    encodes the prompt exactly as typed (empty negative; at CFG 1
    there is no negative pass), and the canvas is an
    EmptyLatentImage at the disclosed native size -- the template's
    custom-size route, since the encode node's own latent is
    square without a reference.  25 steps, CFG 1, euler/simple,
    denoise 1, per the official base template.  SplitImageWithAlpha
    matches Qwen Edit: the saved PNG is the RGB picture.
    """
    width, height = int(size[0]), int(size[1])
    return {
        "1": {"class_type": "UNETLoader", "inputs": {
            "unet_name": QWEN_FILES["unet"], "weight_dtype": "default"}},
        "2": {"class_type": "QwenImage21Cache", "inputs": {
            "model": ["1", 0], "device": "auto", "dtype": "default"}},
        "3": {"class_type": "CLIPLoader", "inputs": {
            "clip_name": QWEN_FILES["clip"], "type": "qwen_image",
            "device": "default"}},
        "4": {"class_type": "VAELoader", "inputs": {
            "vae_name": QWEN_FILES["vae"]}},
        "5": {"class_type": "TextEncodeQwenImage21", "inputs": {
            "clip": ["3", 0], "prompt": prompt, "negative_prompt": "",
            "resolution": 1024}},
        "6": {"class_type": "EmptyLatentImage", "inputs": {
            "width": width, "height": height, "batch_size": 1}},
        "7": {"class_type": "KSampler", "inputs": {
            "model": ["2", 0], "seed": int(seed), "steps": int(steps),
            "cfg": 1.0, "sampler_name": "euler", "scheduler": "simple",
            "positive": ["5", 0], "negative": ["5", 1],
            "latent_image": ["6", 0], "denoise": 1.0}},
        "8": {"class_type": "VAEDecode", "inputs": {
            "samples": ["7", 0], "vae": ["4", 0]}},
        "9": {"class_type": "SplitImageWithAlpha", "inputs": {
            "image": ["8", 0]}},
        "10": {"class_type": "SaveImage", "inputs": {
            "images": ["9", 0], "filename_prefix": prefix}},
    }


def require_qwen_edit_nodes():
    """Plain refusal when a reused ComfyUI predates Qwen Edit's cache.

    Setup downloads the latest official ComfyUI portable, and
    QwenImage21Cache shipped in the same Qwen-Image 2.1 work as the
    TextEncodeQwenImage21 node wallpaper already needs (ComfyUI
    v0.37.0) -- but Setup reuses an existing ComfyUI folder rather
    than upgrading it, so an older folder could lack it.  Asking
    ComfyUI itself before uploading anything turns that into one
    named update message; the cache is never silently dropped and
    Klein is never quietly substituted.
    """
    try:
        info = _request_json(COMFY_URL + "/object_info/QwenImage21Cache",
                             timeout=10)
    except ComfyError as exc:
        if "HTTP 404" not in str(exc):
            raise
        info = {}
    if not isinstance(info, dict) or "QwenImage21Cache" not in info:
        raise ValueError(
            "This ComfyUI is too old for Qwen Edit: it has no "
            "QwenImage21Cache node (ComfyUI v0.37 or newer has it). "
            "Update ComfyUI, or pick Klein (fast) for this edit. "
            "Nothing was generated, and PanGen did not quietly use "
            "another model.")
    return True


def require_rebels_krea_nodes():
    """Plain refusal when ComfyUI has not loaded the Krea 2
    outpaint nodes -- the pack download installs them, but a
    running ComfyUI only picks up a new custom node at startup.
    Asking ComfyUI itself before uploading anything turns that
    into one named fix (restart PanGen) instead of a raw node
    error mid-job; no other engine is quietly substituted."""
    try:
        info = _request_json(
            COMFY_URL + "/object_info/RebelsKrea2OutpaintCanvas",
            timeout=10)
    except ComfyError as exc:
        if "HTTP 404" not in str(exc):
            raise
        info = {}
    if not isinstance(info, dict) or "RebelsKrea2OutpaintCanvas" not in info:
        raise ValueError(
            "ComfyUI has not loaded the Krea 2 outpaint nodes "
            "(ComfyUI-Rebels-Krea2-Outpaint). They install with the "
            "Krea 2 pack in Models; if the pack is downloaded, close "
            "and reopen PanGen so ComfyUI loads the node, then run "
            "this again. Nothing was generated, and PanGen did not "
            "quietly use another model.")
    return True

def require_moss_nodes():
    """Plain refusal when ComfyUI has not loaded the MOSS AnyPaint
    nodes -- same pattern as the Krea 2 nodes: installed with the
    pack, loaded only at ComfyUI startup, no quiet substitution."""
    try:
        info = _request_json(
            COMFY_URL + "/object_info/MOSSAnyPaintPrepare", timeout=10)
    except ComfyError as exc:
        if "HTTP 404" not in str(exc):
            raise
        info = {}
    if not isinstance(info, dict) or "MOSSAnyPaintPrepare" not in info:
        raise ValueError(
            "ComfyUI has not loaded the MOSS AnyPaint nodes "
            "(moss-anypaint). They install with the MOSS AnyPaint "
            "pack in Models; if the pack is downloaded, close and "
            "reopen PanGen so ComfyUI loads the node, then run this "
            "again. Nothing was generated, and PanGen did not "
            "quietly use another model.")
    return True


def require_ideogram_gguf_node():
    """Plain refusal when ComfyUI has not loaded the Dynamic
    VRAM GGUF loader -- the Ideogram GGUF route (2.2.2) runs on
    molbal's ComfyUI-GGUF fork, and the older city96 build loads
    FLUX Fill GGUFs but has no Ideogram architecture and no
    Dynamic VRAM node, so it cannot run this route at all.
    Asking ComfyUI itself before uploading anything turns that
    into one named fix (restart PanGen) instead of a raw node
    error mid-job; the INT8 route is never quietly substituted."""
    try:
        info = _request_json(
            COMFY_URL + "/object_info/UnetLoaderGGUFDynamicVRAM",
            timeout=10)
    except ComfyError as exc:
        if "HTTP 404" not in str(exc):
            raise
        info = {}
    if not isinstance(info, dict) or "UnetLoaderGGUFDynamicVRAM" not in info:
        raise ValueError(
            "ComfyUI has not loaded the GGUF loader the Ideogram "
            "GGUF route needs (UnetLoaderGGUFDynamicVRAM, from "
            "molbal's ComfyUI-GGUF fork). It installs -- or "
            "replaces the older city96 build -- with the Ideogram "
            "4.6 GGUF packs in Models; if a pack is downloaded, "
            "close and reopen PanGen so ComfyUI loads the node, "
            "then run this again. Nothing was generated, and "
            "PanGen did not quietly use another model.")
    return True


# Transparency, handled in one place.  The RGB under a fully transparent
# pixel is undefined -- a real upscaled logo (2026-12-14) carried magenta,
# cyan and grey bars there, and the thumbnail's plain convert("RGB")
# dropped the alpha and showed them as glitch bars over a fine PNG.  So
# nothing here drops alpha bare: real transparency is detected (RGBA, LA,
# palette or tRNS transparency), resizes are premultiplied so hidden RGB
# cannot bleed into a semi-transparent edge, flattening composites onto a
# named colour, and PNGs this app saves carry zero under alpha=0.


def _scale_16bit_grayscale(image):
    """16-bit grayscale to 8-bit by value, never by clipping at 255.

    Pillow's bare I;16/I convert("L") clips, so everything above a
    near-black 255/65535 used to become white.  (v+128)/257 is rounded
    65535 -> 255 scaling; other modes are returned untouched.
    """
    if image.mode.startswith("I;16"):
        return image.point(lambda v: (v + 128) / 257).convert("L")
    if image.mode == "I":
        low, high = image.getextrema()
        if low < 0 or high > 255:
            return image.point(lambda v: (v + 128) / 257).convert("L")
    return image


def _decode_image_bytes(raw, label="image"):
    """One oriented, loaded first frame, or a plain corrupt-file error."""
    try:
        with Image.open(io.BytesIO(raw)) as opened:
            opened.seek(0)
            opened.load()
            image = ImageOps.exif_transpose(opened)
            image.load()
            return _scale_16bit_grayscale(image.copy())
    except Image.DecompressionBombError:
        raise ValueError(f"That {label} is too large to open safely.") from None
    except Exception:
        raise ValueError(
            f"That {label} could not be read — it may be corrupt, "
            "incomplete, or not an image file. Try opening it again or "
            "use another copy.") from None


def _transparent_rgba(image):
    """The image as RGBA when it has real transparency, else None.

    An alpha band that is solid everywhere is not transparency, so an
    opaque RGBA photo still thumbnails to a small JPEG.
    """
    if "A" not in image.getbands() and "transparency" not in image.info:
        return None
    rgba = image.convert("RGBA")
    return rgba if rgba.getchannel("A").getextrema()[0] < 255 else None


def _zero_transparent_rgb(image):
    """Zero the colour under alpha=0; visible pixels stay pixel-exact."""
    if image.mode not in ("RGBA", "LA"):
        return image
    alpha = image.getchannel("A")
    if alpha.getextrema()[0] > 0:
        return image
    cleaned = image.copy()
    cleaned.paste((0,) * len(image.getbands()),
                  mask=alpha.point(lambda v: 255 if v == 0 else 0))
    return cleaned


def save_output_png(image, path, result_id=None):
    """The one way an output PNG is written: atomic, and no hidden RGB
    under alpha=0.

    A crash or full disk during the encode leaves the previous file
    (or no file) rather than a truncated PNG with the final name.
    1.6.1: a main result may carry one small PNG text chunk,
    PanGen-Result-ID.  It changes no pixel and is never proof on its
    own -- identification still requires the known size and pixel hash.
    """
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    handle, temp = tempfile.mkstemp(dir=path.parent, prefix=path.name + ".",
                                    suffix=".tmp")
    os.close(handle)
    try:
        pnginfo = None
        if isinstance(result_id, str) and re.fullmatch(r"[0-9a-f]{32}", result_id):
            pnginfo = PngImagePlugin.PngInfo()
            pnginfo.add_text("PanGen-Result-ID", result_id)
        _zero_transparent_rgb(_scale_16bit_grayscale(image)).save(
            temp, format="PNG", pnginfo=pnginfo)
        with open(temp, "r+b") as stream:
            os.fsync(stream.fileno())
        os.replace(temp, path)
    except BaseException:
        Path(temp).unlink(missing_ok=True)
        raise

def _premultiplied_thumbnail(rgba, bounds):
    """Shrink RGBA in premultiplied space (Pillow's RGBa), or return it
    as it is when it already fits -- no rounding a picture that does not
    need resizing.  Straight-alpha Lanczos would average the garbage
    RGB under transparent pixels into the semi-transparent edges."""
    if rgba.width <= bounds[0] and rgba.height <= bounds[1]:
        return rgba
    premultiplied = rgba.convert("RGBa")
    premultiplied.thumbnail(tuple(bounds), Image.LANCZOS)
    return _zero_transparent_rgb(premultiplied.convert("RGBA"))


def _flatten_on_colour(image, colour):
    """(RGB image, had real transparency), composited, never alpha-dropped."""
    image = _scale_16bit_grayscale(image)
    rgba = _transparent_rgba(image)
    if rgba is None:
        return image.convert("RGB"), False
    background = Image.new("RGB", rgba.size, colour)
    background.paste(rgba, mask=rgba.getchannel("A"))
    return background, True


def flatten_on_white(image):
    """(RGB image, had real transparency).  Klein output is opaque, so a
    transparent input is composited onto white before the edit."""
    return _flatten_on_colour(image, (255, 255, 255))


# ---------------------------------------------------------------------------
# Green/blue/magenta screen cleanup
#
# Klein cannot make transparency, so asked for a cut-out logo it often
# paints the logo on a bright green screen instead.  Neither old route
# cleans that up: the AI matte is made at 1024x1024 and keeps a green
# outline around and between the letters (its RGB is untouched on
# purpose), and the flood fill stops at the first antialiased pixel and
# never reaches the green inside a counter.  So a confident key screen
# is spotted from the picture itself and keyed properly, whichever
# background method was picked -- no extra control to learn.
#
# Detection is deliberately hard to trip by accident.  At least 40% of
# the border (a tight logo can touch every edge) must be one saturated
# screen colour (its key channel at least 100 above the others at the
# median, the 90th-percentile border pixel
# within 85 of that median in every channel) and at least 15% of the
# whole picture must be that screen.  Natural greens fail it: foliage
# and grass are far less saturated and far less even, and a blue sky's
# blue is only about 80 above its green.  A picture that already has
# real transparency is never re-keyed.
#
# The keyer is a trimap, not a colour threshold, because a threshold
# cannot tell a half-transparent red edge (olive, barely green-dominant)
# from the letter, and eats black outlines that green light has spilled
# onto.  Sure background is strongly screen-coloured anywhere in the
# frame, so counters and the gaps between letters go too.  Everything
# screen-tinted connected to that background (the glow/bloom halo, soft
# antialiased edges, JPEG noise, a gradient screen) plus a few pixels
# of letter edge is "unknown"; the rest is sure letter and is never
# touched, which is what keeps a legitimately green jewel inside a
# chrome letter green -- unlike a soft script counter, whose blurred
# screen colour is a thin stranded region, a jewel has a deep interior.
# Each
# unknown pixel is then unmixed from its nearest sure-letter colour and
# its nearest local screen colour (least squares for alpha, so a
# gradient screen and a complementary red edge both solve correctly),
# the screen colour is taken back out of what remains, and any leftover
# screen dominance is clamped away.  Faint pixels are clipped to
# transparent and near-solid ones to solid, so the outline is crisp
# without the letters being chewed.  Transparent pixels are zeroed, so
# no green hides under the alpha to halo again on a later resize.
#
# The honest limit is the usual chroma one: artwork the same colour as
# the screen, or green lettering with no outline between it and a green
# screen, is background as far as any keyer can tell.
#
# Pillow and the standard library only: numpy ships with ComfyUI's
# Python in practice, but the installer only promises Pillow, and the
# flood-fill route must keep working on a machine with no AI pack.
# ---------------------------------------------------------------------------

KEY_SCREEN_KINDS = ("green", "blue", "magenta")


def _key_dominance(kind, red, green, blue):
    """How far the screen colour stands above the rest of the pixel."""
    if kind == "green":
        return green - max(red, blue)
    if kind == "blue":
        return blue - max(red, green)
    return min(red, blue) - green  # magenta


def _key_channel(kind, red, green, blue):
    if kind == "green":
        return green
    if kind == "blue":
        return blue
    return min(red, blue)


def detect_key_screen(image):
    """The confident key screen in a picture, or None.

    Returns {"kind", "label", "colour", "dominance", "border_fraction"}
    where colour is the median screen colour on the border.  See the
    section comment for the thresholds and why a normal photo -- green
    foliage, grass, a blue sky -- does not trip them.
    """
    rgba = image.convert("RGBA")
    width, height = rgba.size
    if min(width, height) < 8 or rgba.getchannel("A").getextrema()[0] < 250:
        return None
    pixels = rgba.convert("RGB").load()
    border = []
    step = max(1, (2 * width + 2 * height) // 5000)
    for x in range(0, width, step):
        border.append(pixels[x, 0]); border.append(pixels[x, height - 1])
    for y in range(0, height, step):
        border.append(pixels[0, y]); border.append(pixels[width - 1, y])
    kind, screen = None, []
    for candidate in KEY_SCREEN_KINDS:
        found = [c for c in border
                 if _key_dominance(candidate, *c) >= 55
                 and _key_channel(candidate, *c) >= 95]
        if len(found) > len(screen):
            kind, screen = candidate, found
    fraction = len(screen) / len(border)
    if fraction < 0.40:
        return None
    colour = tuple(sorted(c[i] for c in screen)[len(screen) // 2]
                   for i in range(3))
    dominance = _key_dominance(kind, *colour)
    if dominance < 100:
        return None
    deviations = sorted(max(abs(c[i] - colour[i]) for i in range(3))
                        for c in screen)
    if deviations[min(len(deviations) - 1, int(len(deviations) * 0.9))] > 85:
        return None  # too uneven to be a screen: foliage, not a key
    # The screen must be a real part of the picture, not just a frame.
    core = max(60, round(0.60 * dominance))
    total = hits = 0
    for y in range(0, height, max(1, height // 240)):
        for x in range(0, width, max(1, width // 240)):
            total += 1
            hits += _key_dominance(kind, *pixels[x, y]) >= core
    if hits / total < 0.15:
        return None
    return {"kind": kind, "label": f"{kind}-screen", "colour": colour,
            "dominance": dominance, "border_fraction": round(fraction, 3)}


def _despill(kind, red, green, blue, allowed):
    """Clamp leftover screen dominance to what the letter itself has."""
    if kind == "green":
        green = min(green, max(red, blue) + allowed)
    elif kind == "blue":
        blue = min(blue, max(red, green) + allowed)
    else:  # magenta: take the excess off red and blue together
        excess = min(red, blue) - green - allowed
        if excess > 0:
            red -= excess; blue -= excess
    return red, green, blue


def remove_key_screen(image, key):
    """Key a detected screen out cleanly; see the section comment."""
    kind = key["kind"]
    rgba = image.convert("RGBA")
    width, height = rgba.size
    count = width * height
    data = rgba.convert("RGB").tobytes()
    dominance = array("h", [0]) * count
    for i in range(count):
        dominance[i] = _key_dominance(kind, data[3 * i], data[3 * i + 1],
                                      data[3 * i + 2])
    core_at = max(60, round(0.60 * key["dominance"]))
    spill_at = max(12, round(0.08 * key["dominance"]))
    core = bytearray(1 if d >= core_at else 0 for d in dominance)
    # A few pixels of letter edge join the unknown band, wider on a
    # larger picture because its soft edges and glow are wider too.
    band = 3 if min(width, height) <= 400 else 4 if min(width, height) <= 900 else 5
    reach = max(12, min(32, round(min(width, height) * 0.045)))

    def neighbours(i):
        x = i % width
        if x:
            yield i - 1
        if x < width - 1:
            yield i + 1
        if i >= width:
            yield i - width
        if i < count - width:
            yield i + width

    def propagate(visited, enter, limit=None):
        """Breadth-first out of a mask: nearest source pixel, distance,
        and everything reached.  Only the mask's boundary is queued, so
        a screen covering half the frame costs its edge, not its area."""
        source = array("i", [-1]) * count
        distance = array("h", [-1]) * count
        seen = bytearray(visited)
        queue = deque()
        for i in range(count):
            if visited[i] and any(enter[j] and not seen[j]
                                  for j in neighbours(i)):
                source[i] = i; distance[i] = 0; queue.append(i)
        while queue:
            i = queue.popleft()
            if limit is not None and distance[i] >= limit:
                continue
            for j in neighbours(i):
                if enter[j] and not seen[j]:
                    seen[j] = 1; source[j] = source[i]
                    distance[j] = distance[i] + 1; queue.append(j)
        return source, distance, seen

    # Everything screen-tinted connected to sure background: the halo,
    # the soft edges, spill on the outline.  A green jewel enclosed in
    # a letter is not connected, so it is not in here.
    tinted = bytearray(1 if d > spill_at else 0 for d in dominance)
    _, _, spill = propagate(core, tinted)
    # A small script counter can be so soft that its screen colour
    # never reaches sure-background strength -- blurred dark by the
    # stroke around it, it is connected to nothing.  A stranded tinted
    # region with no deep interior is that counter (or a narrow gap),
    # not artwork: a green jewel or blue-tinted chrome letter has an
    # interior well away from its edge, and those are kept whole.
    stranded = bytearray(1 if tinted[i] and not spill[i] else 0
                         for i in range(count))
    if any(stranded):
        deep_at = max(7, min(10, round(min(width, height) * 0.018)))
        _, _, shell = propagate(bytearray(0 if s else 1 for s in stranded),
                                stranded, limit=deep_at)
        deep = bytearray(1 if stranded[i] and not shell[i] else 0
                         for i in range(count))
        kept = propagate(deep, stranded)[2] if any(deep) else bytearray(count)
        counters = [i for i in range(count) if stranded[i] and not kept[i]]
        if counters:
            for i in counters:
                core[i] = 1
            _, _, spill = propagate(core, tinted)
    _, _, reached = propagate(
        spill, bytearray(0 if s else 1 for s in spill), limit=band)
    unknown = bytearray(1 if reached[i] and not core[i] else 0
                        for i in range(count))
    letter = bytearray(0 if reached[i] else 1 for i in range(count))
    out = bytearray(rgba.tobytes())
    if not any(letter):
        return Image.new("RGBA", rgba.size, (0, 0, 0, 0))
    # Local screen colours come from screen eroded a few pixels, so an
    # antialiased edge pixel never poses as the background; a narrow
    # counter with no eroded screen of its own borrows the nearest.
    _, _, near_edge = propagate(bytearray(0 if c else 1 for c in core),
                                core, limit=4)
    seeds = bytearray(1 if core[i] and not near_edge[i] else 0
                      for i in range(count))
    if not any(seeds):
        seeds = core
    letter_source, letter_distance, _ = propagate(letter, unknown)
    screen_source, _, _ = propagate(
        seeds, bytearray(1 if core[i] or unknown[i] else 0
                         for i in range(count)))

    def colour_at(i):
        return data[3 * i], data[3 * i + 1], data[3 * i + 2]

    for i in range(count):
        if core[i]:
            out[4 * i:4 * i + 4] = b"\x00\x00\x00\x00"
            continue
        if not unknown[i]:
            continue  # sure letter: never touched
        near = letter_source[i]
        if near < 0 or letter_distance[i] > reach:
            # Screen-tinted but nowhere near a letter (a gradient
            # corner, noise): background, not a faint haze of letter.
            out[4 * i:4 * i + 4] = b"\x00\x00\x00\x00"
            continue
        pixel, front = colour_at(i), colour_at(near)
        back = (colour_at(screen_source[i]) if screen_source[i] >= 0
                else key["colour"])
        span = [front[c] - back[c] for c in range(3)]
        squared = sum(v * v for v in span)
        alpha = (sum((pixel[c] - back[c]) * span[c] for c in range(3))
                 / squared) if squared else 0.0
        alpha = max(0.0, min(1.0, alpha))
        # Clip the ends: a glow pixel solves to a few percent and a
        # spilled-on outline to most of solid, and neither should stay
        # that way.  The middle keeps its antialiasing.
        solid = max(0.0, min(1.0, (alpha - 0.07) / 0.75))
        if solid <= 0:
            out[4 * i:4 * i + 4] = b"\x00\x00\x00\x00"
            continue
        # Take the screen back out of the colour.  At low alpha that
        # unmix is mostly noise (and a glow is not a mixture at all),
        # so it leans on the nearest letter colour instead.
        divisor = max(alpha, 0.15)
        lean = 0.85 * max(0.0, (0.5 - alpha) / 0.5)
        cleaned = []
        for c in range(3):
            unmixed = (pixel[c] - (1 - alpha) * back[c]) / divisor
            unmixed = max(0.0, min(255.0, unmixed))
            cleaned.append(unmixed * (1 - lean) + front[c] * lean)
        allowed = max(0, _key_dominance(kind, *front)) + 8
        red, green, blue = _despill(kind, *cleaned, allowed)
        out[4 * i] = max(0, min(255, round(red)))
        out[4 * i + 1] = max(0, min(255, round(green)))
        out[4 * i + 2] = max(0, min(255, round(blue)))
        out[4 * i + 3] = round(solid * out[4 * i + 3])
    return Image.frombytes("RGBA", rgba.size, bytes(out))


def _flood_fill_transparent(image, tolerance=32, cancel_event=None):
    """Flood-fill the one solid border colour, not every corner colour.

    The old version trusted all four corners, so a red subject touching
    one corner made red a "background" colour and deleted the connected
    subject.  Here the border itself votes: the candidate colour that
    covers most of the border within tolerance is the background, every
    matching border pixel seeds the flood, and enclosed areas stay.
    A subject that genuinely covers most of the border in one flat
    colour is still ambiguous -- no flood fill can tell that from a
    background -- but one corner or one edge no longer decides it.
    """
    img = _scale_16bit_grayscale(image).convert("RGBA")
    w, h = img.size
    if not w or not h:
        return img
    px = img.load()
    border_points = ([(x, 0) for x in range(w)]
                     + [(x, h - 1) for x in range(w)]
                     + [(0, y) for y in range(1, h - 1)]
                     + [(w - 1, y) for y in range(1, h - 1)])
    opaque = [point for point in border_points if px[point][3] > 0]
    if not opaque:
        return img
    # Vote on a bounded sample; seed from the whole border below.
    step = max(1, len(opaque) // 8000)
    sample = [px[point][:3] for point in opaque[::step]]
    candidates = [colour for colour, _ in Counter(sample).most_common(32)]
    for point in ((0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1)):
        if px[point][3] > 0 and px[point][:3] not in candidates:
            candidates.append(px[point][:3])

    def close(colour, reference):
        return max(abs(colour[i] - reference[i]) for i in range(3)) <= tolerance

    reference = max(candidates,
                    key=lambda c: sum(close(colour, c) for colour in sample))
    seen = bytearray(w * h)
    q = deque()
    for x, y in opaque:
        if close(px[x, y][:3], reference) and not seen[y * w + x]:
            seen[y * w + x] = 1; q.append((x, y))
    checked = 0
    while q:
        x, y = q.popleft()
        checked += 1
        if checked % 65536 == 0:
            _check_cancelled(cancel_event)
        red, green, blue, alpha = px[x, y]
        if not alpha or not close((red, green, blue), reference):
            continue
        px[x, y] = (red, green, blue, 0)
        for nx, ny in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)):
            if 0 <= nx < w and 0 <= ny < h and not seen[ny * w + nx]:
                seen[ny * w + nx] = 1; q.append((nx, ny))
    return img

def make_transparent_background(image, tolerance=32):
    """(transparent image, key screen or None).

    A confident green/blue/magenta screen is keyed cleanly; anything
    else keeps the plain flood fill it always had.
    """
    key = detect_key_screen(image)
    if key:
        return remove_key_screen(image, key), key
    return _flood_fill_transparent(image, tolerance), None


def transparent_from_solid_background(image,tolerance=32):
    """A key screen cleaned up, or the border flood fill.  Klein asked
    for transparency paints a green screen often enough that the
    transparent companion of an edit or a logo goes through the same
    cleanup as Remove background, with no prompt rewritten to get it."""
    return make_transparent_background(image, tolerance)[0]


def choose_logo_key_colour(image):
    """The key colour least present in the source, deterministically.

    A pixel counts for a colour when it is saturated in that colour by
    exactly the test detect_key_screen() uses for a border pixel (key
    dominance at least 55, key channel at least 95), so "present" here
    means "could be mistaken for that screen", not merely tinted.
    Fully transparent pixels do not vote.  Large screenshots are
    sampled on a fixed stride (at most about 500,000 pixels), never
    resized, so a small saturated letter is not averaged away.  Ties
    break in KEY_SCREEN_KINDS order -- green first, the screen Klein
    knows best -- so the same image always picks the same colour.
    """
    rgba = _scale_16bit_grayscale(image).convert("RGBA")
    data = rgba.tobytes()
    total = rgba.width * rgba.height
    stride = max(1, -(-total // 500_000))
    counts = {kind: 0 for kind in KEY_SCREEN_KINDS}
    sampled = 0
    for i in range(0, total, stride):
        red, green, blue, alpha = data[4 * i:4 * i + 4]
        if not alpha:
            continue
        sampled += 1
        for kind in KEY_SCREEN_KINDS:
            if (_key_dominance(kind, red, green, blue) >= 55
                    and _key_channel(kind, red, green, blue) >= 95):
                counts[kind] += 1
    kind = min(KEY_SCREEN_KINDS, key=lambda k: counts[k])
    label, hex_colour, colour = LOGO_KEY_COLOURS[kind]
    return {"kind": kind, "label": label, "hex": hex_colour,
            "colour": colour, "sampled_pixels": sampled,
            "saturated_pixels": counts,
            "saturated_fractions": {
                k: round(counts[k] / sampled, 6) if sampled else 0.0
                for k in KEY_SCREEN_KINDS}}


# A stage-1 picture whose non-screen share is under this is a blank:
# the model painted the screen and no logo on it (2.2.8).  The
# screen test is the exact one choose_logo_key_colour and
# detect_key_screen share (dominance at least 55, key channel at
# least 95), so "not the screen" here means the same thing it means
# everywhere else in this pipeline.  The limit sits far below
# anything a real logo can be: detect_key_screen will not even
# trust a screen under 15% of the whole picture, a logo that was
# actually drawn is the picture's subject and covers whole percent
# by itself, and at the about-1 MP logo working size 0.5% is about
# 5,000 pixels -- a mark smaller than that could not survive
# keying and trimming as a usable cutout anyway.  The failure this
# guards measured 0.000 non-screen on two seeds in a row: a pure
# solid screen, no logo at all.
LOGO_BLANK_NON_KEY_LIMIT = 0.005


def logo_blank_check(image, key_kind):
    """Did stage 1 draw a logo, or only the screen it belongs on?

    Returns {"non_key_fraction", "sampled_pixels", "blank"} for the
    stage-1 picture against the key colour it was asked to paint.
    Sampled on the same bounded stride as choose_logo_key_colour
    (at most about 500,000 pixels, never resized), so a small logo
    is not averaged away.  Fully transparent pixels do not vote;
    stage 1 is opaque by the time this runs, so in practice every
    pixel votes.
    """
    rgba = image.convert("RGBA")
    data = rgba.tobytes()
    total = rgba.width * rgba.height
    stride = max(1, -(-total // 500_000))
    sampled = 0
    non_key = 0
    for i in range(0, total, stride):
        red, green, blue, alpha = data[4 * i:4 * i + 4]
        if not alpha:
            continue
        sampled += 1
        if not (_key_dominance(key_kind, red, green, blue) >= 55
                and _key_channel(key_kind, red, green, blue) >= 95):
            non_key += 1
    fraction = (non_key / sampled) if sampled else 0.0
    return {"non_key_fraction": round(fraction, 6),
            "sampled_pixels": sampled,
            "blank": fraction < LOGO_BLANK_NON_KEY_LIMIT}


# ---------------------------------------------------------------------------
# Pixel-real colour for the Qwen logo route (2.2.8).
#
# A generative redraw of a logo redraws its lettering, and redrawn
# lettering is gibberish often enough that the redraw cannot be
# the product -- the same lesson Wallpaper learned: the original
# pixels are the product.  Qwen's logo prompt is in-place by
# design ("same position, same size"), so its stage 1 can be
# trusted with exactly one thing: deciding what is logo.  The
# alpha comes from stage 2 as it always has; the COLOUR under
# that alpha is the source photo's own, so the saved spelling,
# letter shapes and colours are the photo's, never redrawn.
#
# The mapping is exact, not estimated: stage 1 is generated from
# the source and the worker sizes it back to the source's exact
# size before stage 2, so stage 1 and the source share one frame
# and the only possible offset between them is a small
# translation, which logo_colour_alignment measures over the
# cutout's opaque pixels.  Verification is by colour agreement,
# deliberately conservative: a redraw that moved the logo, or
# recoloured it wholesale, cannot be verified in place and the
# cutout keeps the redrawn pixels (the pre-2.2.8 behaviour) with
# the proofread warning -- a failed check costs the improvement,
# never correctness, and the measured values ride in the result
# record either way.  Klein's stage 1 is a centred redraw with
# no spatial correspondence to the photo, so none of this applies
# to it: its cutouts keep the redrawn pixels.
#
# The limits: an 8px window (a faithful in-place isolation does
# not wander further; beyond it the model moved the logo, which
# is a different failure than a shift), a mean per-channel
# difference of 32 (flat logo art redrawn in place differs by
# regeneration noise at edges and near zero in flat interiors;
# lettering redrawn in the wrong place or the wrong colours
# differs at near full scale across the letter shapes), and a
# non-zero shift must buy at least 4 points of mean difference
# before it is believed (a real translation snapping lettering
# edges back onto themselves is worth far more than that;
# noise-level gains mean the argmin is arbitrary).  A constant
# colour offset between redraw and photo dilutes any relative
# gain, so the gain is absolute, not a ratio.
LOGO_ALIGN_LIMIT_PX = 8
LOGO_ALIGN_MAE_LIMIT = 32.0
LOGO_ALIGN_MIN_GAIN = 4.0
LOGO_ALIGN_MIN_SAMPLES = 200


def logo_colour_alignment(stage1, source, alpha):
    """The small translation laying the source over stage 1.

    Samples are the cutout's opaque pixels (alpha at least 250),
    stride-sampled to at most about 20,000.  Returns {"shift":
    (dx, dy), "mae": the best mean per-channel difference,
    "mae_zero": the difference at no shift, "samples": n}, where
    (dx, dy) is how far the redraw's content moved from the
    source's: the source pixel matching stage-1 pixel (x, y) is
    (x - dx, y - dy).  None when there are too few opaque pixels
    to judge by.
    """
    stage1 = stage1.convert("RGB")
    source = source.convert("RGB")
    width, height = stage1.size
    box = alpha.getbbox()
    if box is None:
        return None
    spx, apx, src = stage1.load(), alpha.load(), source.load()
    area = (box[2] - box[0]) * (box[3] - box[1])
    stride = max(1, math.ceil(math.sqrt(area / 20_000)))
    samples = []
    for y in range(box[1], box[3], stride):
        for x in range(box[0], box[2], stride):
            if apx[x, y] >= 250:
                samples.append((x, y) + spx[x, y])
    if len(samples) < LOGO_ALIGN_MIN_SAMPLES:
        return None

    def mae(dx, dy):
        total = 0
        count = 0
        for (x, y, r, g, b) in samples:
            sx, sy = x - dx, y - dy
            if 0 <= sx < width and 0 <= sy < height:
                sr, sg, sb = src[sx, sy]
                total += abs(r - sr) + abs(g - sg) + abs(b - sb)
                count += 1
        if count < LOGO_ALIGN_MIN_SAMPLES:
            return None
        return total / (3.0 * count)

    zero = mae(0, 0)
    if zero is None:
        return None
    best, best_mae = (0, 0), zero
    limit = LOGO_ALIGN_LIMIT_PX
    for dy in range(-limit, limit + 1, 2):
        for dx in range(-limit, limit + 1, 2):
            value = mae(dx, dy)
            if value is not None and value < best_mae:
                best, best_mae = (dx, dy), value
    for dy in range(best[1] - 1, best[1] + 2):
        for dx in range(best[0] - 1, best[0] + 2):
            if max(abs(dx), abs(dy)) > limit:
                continue
            value = mae(dx, dy)
            if value is not None and value < best_mae:
                best, best_mae = (dx, dy), value
    return {"shift": best, "mae": round(best_mae, 3),
            "mae_zero": round(zero, 3), "samples": len(samples)}


def pixel_real_logo_colour(cutout, stage1, source):
    """The cutout with the photo's own colour under its alpha.

    (image, record).  The record's "source" is "original" when
    the alignment verified -- the image is then the cutout's
    alpha over the source's pixels, translated by the measured
    shift, with the redraw's pixels left only in the strip a
    non-zero shift uncovers at the frame's edge (the only
    information there), the alpha grown back over the
    photo's thin detail the redraw's silhouette lost
    (logo_thin_feature_recovery; the record's "recovered"
    counts those pixels), and the boundary band then defringed
    against the source's local background, so the rim of
    background the silhouette ran fat over does not ride into
    the cutout (logo_defringe; the record's "defringed" counts
    the pixels it lowered or unmixed), and the logo's faint
    elements finally stood back up where their source colour
    is unambiguously one of the logo's own (logo_solidify;
    the record's "solidified" counts the pixels it raised).
    The finishing passes run in that order -- recovery, then
    defringe, then solidify -- each judging the cutout the
    previous one left.  It is "redrawn" when
    verification failed -- too few opaque pixels, no shift
    inside the window matching under the limit, or a best shift
    that barely beats no shift -- and the image is the cutout
    unchanged.
    """
    rgba = cutout.convert("RGBA")
    found = logo_colour_alignment(stage1, source, rgba.getchannel("A"))
    if found is None:
        return rgba, {"source": "redrawn", "shift": None, "mae": None,
                      "mae_zero": None, "samples": 0, "recovered": 0,
                      "defringed": 0, "solidified": 0}
    record = {"source": "redrawn", "shift": list(found["shift"]),
              "mae": found["mae"], "mae_zero": found["mae_zero"],
              "samples": found["samples"], "recovered": 0,
              "defringed": 0, "solidified": 0}
    dx, dy = found["shift"]
    clean = found["mae"] <= LOGO_ALIGN_MAE_LIMIT and (
        (dx, dy) == (0, 0)
        or found["mae_zero"] - found["mae"] >= LOGO_ALIGN_MIN_GAIN)
    if not clean:
        return rgba, record
    shifted = stage1.convert("RGB")
    shifted.paste(source.convert("RGB"), (dx, dy))
    out = shifted.convert("RGBA")
    out.putalpha(rgba.getchannel("A"))
    record["source"] = "original"
    out, record["recovered"] = logo_thin_feature_recovery(
        out, source, (dx, dy))
    out, record["defringed"] = logo_defringe(out, source, (dx, dy))
    out, record["solidified"] = logo_solidify(out, source, (dx, dy))
    return out, record


# ---------------------------------------------------------------------------
# Thin-feature recovery for the Qwen logo route (2.2.11).
#
# The swap above restores the photo's colour UNDER the redraw's
# alpha -- but the alpha itself is the redraw's silhouette, and
# at logo working sizes the silhouette runs thin exactly where
# the logo does.  The loss has two shapes, both proven on real
# runs: the redraw paints a one-to-two-pixel outline a pixel
# narrower (or stage 2's cleanup solves a small element's
# screen-mixed pixels away), so the photo's outline pixels fall
# OUTSIDE the final alpha; and stage 2's key removal hands the
# silhouette's boundary ring back at partial alpha, so the
# outline that did survive sits washed and half-transparent
# over whatever the cutout is placed on.  The photo's own
# outline pixels are still there -- a pixel or two outside the
# kept alpha, or under that faint ring; they were never the
# redraw's to lose.
#
# Recovery grows the verified cutout's alpha back over those
# pixels, judged on the SOURCE alone, through the same measured
# shift the swap used.  "Kept" here means stage 2 substantially
# kept the pixel (alpha at least half): the palette and the
# growth both start from those, partial ring included.  A pixel
# below full alpha joins -- or a partial pixel is raised to
# full -- when BOTH of these hold for its source colour:
#
# - It matches the logo's own colours: within the match limit
#   of a colour the source wears under the kept alpha (the
#   palette).  The lost outline is the logo's outline colour,
#   which the kept lettering still wears; a background or scene
#   colour the logo does not wear is nowhere near the palette.
# - It does not match the picture's background: within the
#   match limit of a colour on the source frame's own border.
#   A colour the frame's edge wears is the scene's, however
#   logo-like it looks -- white lettering on a white background
#   cannot grow into the background, because white is a border
#   colour there and the test refuses it.  (The same refusal
#   costs the outline of a logo whose own edge colour reaches
#   the frame's border; that trade is deliberate -- annexing
#   background is the failure being guarded against, and a
#   missed rind is the smaller one.)
#
# Growth is breadth-first from the kept alpha and bounded to a
# few pixels, so even a scene element that happens to wear a
# logo colour can only ever gain a thin rind where it directly
# touches the cutout.  Recovered pixels take the source's own
# colour at full alpha -- they are the photo's pixels, like
# everything else the swap saved.  The recovery runs only on a
# verified swap: an unverified redraw has no trusted mapping to
# judge source colours through, and its cutout is untouched.
LOGO_RECOVER_RADIUS_PX = 3
LOGO_RECOVER_MATCH_LIMIT = 96
LOGO_RECOVER_PALETTE_LIMIT = 512
LOGO_RECOVER_KEPT_ALPHA = 128


def _channel_distance(first, second):
    return max(abs(first[i] - second[i]) for i in range(3))


def _frequent_colours(counter):
    return [colour for colour, _count in
            counter.most_common(LOGO_RECOVER_PALETTE_LIMIT)]


def logo_thin_feature_recovery(rgba, source, shift):
    """(image, recovered count): the verified cutout with the
    photo's thin detail restored to full alpha.

    ``rgba`` is the post-swap cutout (its RGB is already the
    shifted source everywhere the source covers), ``source`` the
    route's source picture and ``shift`` the measured alignment
    the swap pasted by: the source colour belonging at output
    pixel (x, y) is the source's pixel at (x - dx, y - dy), and
    outside that mapping there is nothing to judge by, so
    nothing is recovered there.  The count covers every pixel
    this raised to full alpha -- the ring stage 2 left partial
    and the detail grown back outside the silhouette alike.
    """
    width, height = rgba.size
    alpha = rgba.getchannel("A")
    box = alpha.getbbox()
    if box is None:
        return rgba, 0
    apx = alpha.load()
    spx = source.convert("RGB").load()
    dx, dy = shift

    def source_at(x, y):
        sx, sy = x - dx, y - dy
        if 0 <= sx < width and 0 <= sy < height:
            return spx[sx, sy]
        return None

    def kept(x, y):
        return apx[x, y] >= LOGO_RECOVER_KEPT_ALPHA

    # The palette: the colours the source wears under the kept
    # alpha, most frequent first.  Flat logo art wears a handful
    # of colours; the cap keeps a photographic logo's palette at
    # its dominant colours, which are the ones its outlines use.
    counts = Counter()
    area = (box[2] - box[0]) * (box[3] - box[1])
    stride = max(1, math.ceil(math.sqrt(area / 200_000)))
    for y in range(box[1], box[3], stride):
        for x in range(box[0], box[2], stride):
            if kept(x, y):
                colour = source_at(x, y)
                if colour is not None:
                    counts[colour] += 1
    palette = _frequent_colours(counts)
    if not palette:
        return rgba, 0
    # The background: the colours the source frame's own border
    # wears, sampled the same bounded way.
    border_counts = Counter()
    border = ([(x, 0) for x in range(width)]
              + [(x, height - 1) for x in range(width)]
              + [(0, y) for y in range(height)]
              + [(width - 1, y) for y in range(height)])
    step = max(1, len(border) // 4096)
    for (x, y) in border[::step]:
        border_counts[spx[x, y]] += 1
    border_colours = _frequent_colours(border_counts)

    def passes(x, y):
        own = source_at(x, y)
        if own is None:
            return False
        if not any(_channel_distance(own, known) <=
                   LOGO_RECOVER_MATCH_LIMIT for known in palette):
            return False  # not a colour the logo wears
        if any(_channel_distance(own, known) <=
               LOGO_RECOVER_MATCH_LIMIT for known in border_colours):
            return False  # a colour the background wears too
        return True

    radius = LOGO_RECOVER_RADIUS_PX
    x0, x1 = max(0, box[0] - radius), min(width, box[2] + radius)
    y0, y1 = max(0, box[1] - radius), min(height, box[3] + radius)
    grown = bytearray(width * height)
    for y in range(box[1], box[3]):
        row = y * width
        for x in range(box[0], box[2]):
            if kept(x, y):
                grown[row + x] = 1
    candidates = [(x, y) for y in range(y0, y1) for x in range(x0, x1)
                  if apx[x, y] < 250]
    settled = bytearray(width * height)
    recovered = []
    for _layer in range(radius + 1):
        newly = []
        for (x, y) in candidates:
            index = y * width + x
            if settled[index]:
                continue
            if not kept(x, y) and not any(
                    0 <= qx < width and 0 <= qy < height
                    and grown[qy * width + qx]
                    for qx, qy in ((x - 1, y), (x + 1, y),
                                   (x, y - 1), (x, y + 1))):
                continue  # not reached yet; a later layer may
            settled[index] = 1
            if passes(x, y):
                newly.append((x, y))
        if not newly:
            break
        for (x, y) in newly:
            grown[y * width + x] = 1
            recovered.append((x, y))
    if not recovered:
        return rgba, 0
    out_alpha = alpha.copy()
    opx = out_alpha.load()
    for (x, y) in recovered:
        opx[x, y] = 255
    out = rgba.copy()
    out.putalpha(out_alpha)
    return out, len(recovered)


# ---------------------------------------------------------------------------
# Source-referenced defringe for the Qwen logo route (2.2.13).
#
# The recovery above fixes the silhouette running THIN; the
# 2.2.12 rerun on the backglass photo showed the opposite flaw:
# the silhouette also runs FAT in places, so the final alpha
# keeps a rim of the source photo's own background -- and the
# JPEG-ringed edge pixels just inside it -- and the pixel-real
# swap faithfully copies that rim into the cutout, where it
# reads against transparency as dark splotches hugging the
# artwork.  The rim is not a stage-2 leftover: stage 2's
# key-screen path already unmixes the screen colour from the
# redraw's edges; the background enters only when the swap
# re-homes that alpha onto the source photo, so the fix belongs
# here, in the swap's cleanup, working from the source itself.
#
# Method.  The LOCAL background is estimated per edge region
# from the source colours of the transparent pixels just
# outside the alpha (median per small grid cell over a
# surrounding window; a cell buried inside a thick part of
# the silhouette inherits the nearest judged cell's estimate)
# -- nothing names a colour, so any logo on any fairly
# uniform local background works.  The logo's
# own colours (the support palette) are the colours under the
# kept alpha, with two refusals: a colour the photo's frame
# edge wears -- the background itself -- may not vouch, and a
# colour worn only in the silhouette's outer ring that is
# explainable as a blend of the background and a real logo
# colour (the JPEG halo's exact shape) is fringe, not
# artwork.  A thin outline's flat colour is no blend and
# stays; a colour worn deeper in stays however it sits.  So
# the rim's colours cannot vouch for themselves.
#
#   * In the boundary band (kept pixels within
#     LOGO_DEFRINGE_BAND_PX of transparency): a pixel whose
#     source colour IS the local background becomes
#     transparent, however confidently the silhouette claimed
#     it; a pixel wearing a palette colour keeps its claim --
#     a logo colour that merely APPROACHES the background,
#     beyond the background limit, is kept, not eroded;
#     anything else is a blend, and its coverage is re-derived
#     as the projection of (colour - background) onto (nearest
#     palette colour - background), the alpha lowered to that
#     coverage (never raised) and the colour unmixed, so no
#     background tint rides into the composite.
#   * Beyond the band, a background pocket the fat silhouette
#     enclosed -- the notch between a star's points is the
#     shape that proved it -- is still background: pixels that
#     are background-coloured, are not a palette colour, and
#     connect to the outside through such pixels are removed
#     at any depth.  A background-coloured element the logo
#     genuinely wears (a palette colour) blocks that flood,
#     and a background-coloured region fully enclosed by
#     artwork is never reached.
#
# Interior pixels are never visited.  When the geometry cannot
# judge -- no local background sample, no palette colour, a
# degenerate colour span -- the pixel is kept: the defringe
# degrades to the 2.2.12 result rather than guessing at
# artwork.  The one deliberate trade, the recovery's own: a
# colour the logo shares with its background, worn only at the
# very edge, reads as background there.

LOGO_DEFRINGE_BAND_PX = 3        # boundary band depth, in pixels
LOGO_DEFRINGE_BG_RADIUS_PX = 6   # local background window radius
LOGO_DEFRINGE_BG_GRID_PX = 8     # local background estimate cell size
LOGO_DEFRINGE_BG_MIN_SAMPLES = 4  # samples before an estimate is trusted
LOGO_DEFRINGE_BG_LIMIT = 28      # "this pixel is the background" limit
LOGO_DEFRINGE_PALETTE_LIMIT = 48  # "the logo wears this colour" limit
LOGO_DEFRINGE_SUPPORT_DEPTH = 3  # steps in that count as "worn deep"
LOGO_DEFRINGE_SUPPORT_SHARE = 0.25  # below this share a colour is ring-only
LOGO_DEFRINGE_BLEND_LIMIT = 24   # distance from the blend segment that counts
LOGO_DEFRINGE_BLEND_MIN_SHARE = 0.15  # a blend sits fractionally on the segment
LOGO_DEFRINGE_BLEND_MAX_SHARE = 0.85
LOGO_DEFRINGE_MIN_ALPHA = 8      # below this a lowered alpha becomes 0
LOGO_DEFRINGE_MIN_SPAN = 24      # smallest trustworthy colour span


def _logo_depth_layers(alpha, width, height):
    """Steps-to-transparency for every kept pixel, capped at 4.

    Layer 1 is a kept pixel beside a transparent one (outside
    the frame counts as transparent); a kept pixel the search
    never reaches is at least 4 steps in.  The defringe reads
    the boundary band and its support depths off this map.
    """
    depth = bytearray(width * height)
    frontier = []
    for y in range(height):
        base = y * width
        for x in range(width):
            if alpha[base + x] <= 0:
                continue
            if (x == 0 or y == 0 or x == width - 1 or y == height - 1
                    or alpha[base + x - 1] <= 0
                    or alpha[base + x + 1] <= 0
                    or alpha[base - width + x] <= 0
                    or alpha[base + width + x] <= 0):
                depth[base + x] = 1
                frontier.append((x, y))
    layer = 1
    while frontier and layer < 4:
        layer += 1
        following = []
        for (x, y) in frontier:
            for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
                if 0 <= nx < width and 0 <= ny < height:
                    idx = ny * width + nx
                    if alpha[idx] > 0 and depth[idx] == 0:
                        depth[idx] = layer
                        following.append((nx, ny))
        frontier = following
    # A kept pixel the search never reached is further in than
    # the cap: it wears the capped value, so "deep" tests see
    # it and only transparent pixels read 0.
    for idx in range(width * height):
        if alpha[idx] > 0 and depth[idx] == 0:
            depth[idx] = 4
    return depth


def _logo_border_colours(source):
    """The colours the source frame's own border wears, most
    frequent first: the background's colours, which no logo
    palette may claim (the recovery's border rule)."""
    width, height = source.size
    src_px = source.load()
    border_counts = Counter()
    for x in range(width):
        border_counts[src_px[x, 0]] += 1
        border_counts[src_px[x, height - 1]] += 1
    for y in range(height):
        border_counts[src_px[0, y]] += 1
        border_counts[src_px[width - 1, y]] += 1
    return _frequent_colours(border_counts)


def _logo_support_palette(rgba, source, shift, border_colours):
    """The support palette: the colours the source wears under
    the kept alpha of ``rgba``, with two refusals.

    A colour the photo's frame edge wears (the background
    itself, within the kill limit) may not vouch: it is the
    thing being removed.  And a colour worn only in the
    silhouette's outer ring that is explainable as a blend of
    the background and another candidate colour -- the JPEG
    halo's exact shape, a fractional mix sitting on the
    segment between the two -- is fringe, not artwork.  A thin
    outline's flat colour is no blend and stays; a colour worn
    deeper in stays however it sits.  So the rim's colours
    cannot vouch for themselves.  The fallback keeps a logo
    the refusals would empty on the plainer palette rather
    than none.  The defringe (2.2.13) and the solidify pass
    (2.2.14) judge colour by this one palette, so the two can
    never disagree about what the logo's own colours are.
    """
    width, height = rgba.size
    alpha = rgba.getchannel("A")
    alpha_px = alpha.load()
    box = alpha.getbbox()
    if box is None:
        return []
    dx, dy = shift
    src_px = source.load()

    def source_at(x, y):
        sx, sy = x - dx, y - dy
        if 0 <= sx < width and 0 <= sy < height:
            return src_px[sx, sy]
        return None

    depth = _logo_depth_layers(alpha.tobytes(), width, height)

    def border_worn(colour):
        # Only a colour that IS the background, within the same
        # limit the kill test uses, is refused: a logo colour
        # that merely approaches the background (beyond that
        # limit) stays the logo's own and keeps its claim.
        return any(_channel_distance(colour, worn) <= LOGO_DEFRINGE_BG_LIMIT
                   for worn in border_colours)

    totals = Counter()
    deep = Counter()
    stride = 1
    area = (box[2] - box[0]) * (box[3] - box[1])
    while area // (stride * stride) > 200000:
        stride += 1
    for y in range(box[1], box[3], stride):
        for x in range(box[0], box[2], stride):
            if alpha_px[x, y] >= LOGO_RECOVER_KEPT_ALPHA:
                colour = source_at(x, y)
                if colour is not None:
                    totals[colour] += 1
                    if depth[y * width + x] >= LOGO_DEFRINGE_SUPPORT_DEPTH:
                        deep[colour] += 1
    candidates = [colour for colour, _count in
                  totals.most_common(LOGO_RECOVER_PALETTE_LIMIT)]

    def blend_like(colour):
        for base in border_colours[:16]:
            for other in candidates[:64]:
                if other == colour:
                    continue
                span = (other[0] - base[0], other[1] - base[1],
                        other[2] - base[2])
                denom = span[0] ** 2 + span[1] ** 2 + span[2] ** 2
                if denom < LOGO_DEFRINGE_MIN_SPAN ** 2:
                    continue
                numer = ((colour[0] - base[0]) * span[0]
                         + (colour[1] - base[1]) * span[1]
                         + (colour[2] - base[2]) * span[2])
                share = numer / denom
                if not (LOGO_DEFRINGE_BLEND_MIN_SHARE <= share
                        <= LOGO_DEFRINGE_BLEND_MAX_SHARE):
                    continue
                point = tuple(base[i] + share * span[i] for i in range(3))
                if _channel_distance(colour, point) <= LOGO_DEFRINGE_BLEND_LIMIT:
                    return True
        return False

    palette = []
    for colour in candidates:
        if border_worn(colour):
            continue
        count = totals[colour]
        ring_only = deep[colour] < LOGO_DEFRINGE_SUPPORT_SHARE * count
        if ring_only and blend_like(colour):
            continue
        palette.append(colour)
    if not palette:
        palette = [colour for colour in candidates
                   if not border_worn(colour)]
    if not palette:
        palette = candidates
    return palette


def _logo_local_background(rgba, source, shift):
    """The local background estimator for a cutout: a function
    giving the estimated background colour at a pixel, or None
    where the geometry cannot judge.

    The estimate is per grid cell: the median source colour of
    the transparent pixels in a window around the cell.  A
    cell buried inside a thick part of the silhouette has no
    outside pixels of its own; it inherits the nearest judged
    cell's estimate -- the background the method assumes is
    fairly uniform, and the nearest judged cell is that
    background at the pocket's own rim.  Only an image with no
    judged cell anywhere leaves pixels unjudged.
    """
    width, height = rgba.size
    alpha_px = rgba.getchannel("A").load()
    dx, dy = shift
    src_px = source.load()

    def source_at(x, y):
        sx, sy = x - dx, y - dy
        if 0 <= sx < width and 0 <= sy < height:
            return src_px[sx, sy]
        return None

    raw_estimates = {}

    def raw_estimate(cell):
        if cell in raw_estimates:
            return raw_estimates[cell]
        cx = cell[0] * LOGO_DEFRINGE_BG_GRID_PX + LOGO_DEFRINGE_BG_GRID_PX // 2
        cy = cell[1] * LOGO_DEFRINGE_BG_GRID_PX + LOGO_DEFRINGE_BG_GRID_PX // 2
        radius = LOGO_DEFRINGE_BG_RADIUS_PX
        reds, greens, blues = [], [], []
        for yy in range(max(0, cy - radius),
                        min(height, cy + radius + 1)):
            for xx in range(max(0, cx - radius),
                            min(width, cx + radius + 1)):
                if alpha_px[xx, yy] <= 0:
                    colour = source_at(xx, yy)
                    if colour is not None:
                        reds.append(colour[0])
                        greens.append(colour[1])
                        blues.append(colour[2])
        estimate = None
        if len(reds) >= LOGO_DEFRINGE_BG_MIN_SAMPLES:
            reds.sort()
            greens.sort()
            blues.sort()
            mid = len(reds) // 2
            estimate = (reds[mid], greens[mid], blues[mid])
        raw_estimates[cell] = estimate
        return estimate

    estimates = {}

    def local_background(x, y):
        cell = (x // LOGO_DEFRINGE_BG_GRID_PX,
                y // LOGO_DEFRINGE_BG_GRID_PX)
        if cell in estimates:
            return estimates[cell]
        estimate = raw_estimate(cell)
        if estimate is None:
            ring = 1
            while estimate is None and ring <= 64:
                for ddx in range(-ring, ring + 1):
                    for ddy in range(-ring, ring + 1):
                        if max(abs(ddx), abs(ddy)) != ring:
                            continue
                        estimate = raw_estimate(
                            (cell[0] + ddx, cell[1] + ddy))
                        if estimate is not None:
                            break
                    if estimate is not None:
                        break
                ring += 1
        estimates[cell] = estimate
        return estimate

    return local_background


def logo_defringe(rgba, source, shift):
    """Take the source background's rim back out of a swapped logo.

    rgba is the pixel-real cutout (its colour already the
    source's, placed by shift); source is the photo the colour
    came from.  Returns (image, changed): the cutout with the
    boundary band's background rim removed, its blended edge
    pixels lowered and unmixed, and any enclosed background
    pocket flooded away, plus how many pixels changed.
    Interior pixels are byte-identical, and a cutout the
    defringe cannot judge comes back unchanged.
    """
    width, height = rgba.size
    if source.size != (width, height):
        return rgba, 0
    alpha = rgba.getchannel("A")
    alpha_px = alpha.load()
    box = alpha.getbbox()
    if box is None:
        return rgba, 0
    dx, dy = shift
    src_px = source.load()

    def source_at(x, y):
        sx, sy = x - dx, y - dy
        if 0 <= sx < width and 0 <= sy < height:
            return src_px[sx, sy]
        return None

    depth = _logo_depth_layers(alpha.tobytes(), width, height)

    # The support palette and the local background estimates
    # are shared helpers (above): the defringe and the
    # solidify pass judge colour by the same palette and the
    # same background estimate, so the two can never disagree
    # about what the logo's own colours are.
    border_colours = _logo_border_colours(source)
    palette = _logo_support_palette(rgba, source, shift, border_colours)
    if not palette:
        return rgba, 0

    def nearest_palette(colour):
        nearest, nearest_d = None, None
        for worn in palette:
            d = _channel_distance(colour, worn)
            if nearest_d is None or d < nearest_d:
                nearest, nearest_d = worn, d
        return nearest, nearest_d

    local_background = _logo_local_background(rgba, source, shift)

    def is_background(colour, x, y):
        """(judged, is_bg): the pixel's colour against its local
        background; unjudged when there is no estimate."""
        background = local_background(x, y)
        if background is None:
            return False, False
        return True, _channel_distance(colour, background) <= LOGO_DEFRINGE_BG_LIMIT

    out = rgba.copy()
    out_px = out.load()
    changed = 0
    touched = set()

    # The boundary band.
    for y in range(box[1], box[3]):
        for x in range(box[0], box[2]):
            if not 1 <= depth[y * width + x] <= LOGO_DEFRINGE_BAND_PX:
                continue
            own = source_at(x, y)
            if own is None:
                continue
            judged, is_bg = is_background(own, x, y)
            if not judged:
                continue
            if is_bg:
                out_px[x, y] = (own[0], own[1], own[2], 0)
                changed += 1
                touched.add((x, y))
                continue
            nearest, nearest_d = nearest_palette(own)
            if nearest_d <= LOGO_DEFRINGE_PALETTE_LIMIT:
                continue  # the logo's own colour: full claim stands
            background = local_background(x, y)
            span = (nearest[0] - background[0],
                    nearest[1] - background[1],
                    nearest[2] - background[2])
            denom = span[0] ** 2 + span[1] ** 2 + span[2] ** 2
            if denom < LOGO_DEFRINGE_MIN_SPAN ** 2:
                continue
            numer = ((own[0] - background[0]) * span[0]
                     + (own[1] - background[1]) * span[1]
                     + (own[2] - background[2]) * span[2])
            claim = numer / denom
            current = alpha_px[x, y]
            if claim <= 0:
                out_px[x, y] = (own[0], own[1], own[2], 0)
                changed += 1
                touched.add((x, y))
                continue
            if claim >= 1:
                continue
            new_alpha = int(round(claim * 255))
            if new_alpha >= current:
                continue  # the defringe only ever lowers a claim
            if new_alpha < LOGO_DEFRINGE_MIN_ALPHA:
                out_px[x, y] = (own[0], own[1], own[2], 0)
                changed += 1
                touched.add((x, y))
                continue
            frac = new_alpha / 255.0
            clean = tuple(
                max(0, min(255, int(round(
                    (own[i] - (1.0 - frac) * background[i]) / frac))))
                for i in range(3))
            out_px[x, y] = (clean[0], clean[1], clean[2], new_alpha)
            changed += 1
            touched.add((x, y))

    # Background pockets beyond the band, at any depth: pixels
    # that are the local background and not a palette colour,
    # where they connect back to the outside through their own
    # kind or through pixels the band pass already lowered or
    # cleared (a star's notch, walled by the halo ring the band
    # pass unmixed, is the shape that proved the need).  A
    # palette colour blocks the flood, and a background region
    # the artwork fully encloses is never reached.
    pure_bg = set()
    for y in range(box[1], box[3]):
        for x in range(box[0], box[2]):
            if alpha_px[x, y] <= 0:
                continue
            if out_px[x, y][3] <= 0 or (x, y) in touched:
                continue
            own = source_at(x, y)
            if own is None:
                continue
            judged, is_bg = is_background(own, x, y)
            if not judged or not is_bg:
                continue
            _nearest, nearest_d = nearest_palette(own)
            if nearest_d > LOGO_DEFRINGE_PALETTE_LIMIT:
                pure_bg.add((x, y))
    passable = bytearray(width * height)
    for y in range(height):
        for x in range(width):
            if alpha_px[x, y] <= 0:
                passable[y * width + x] = 1
    for (x, y) in touched:
        passable[y * width + x] = 1
    for (x, y) in pure_bg:
        passable[y * width + x] = 1
    reached = set()
    seen = bytearray(width * height)
    stack = []
    for x in range(width):
        for y in (0, height - 1):
            idx = y * width + x
            if passable[idx] and not seen[idx]:
                seen[idx] = 1
                stack.append((x, y))
    for y in range(height):
        for x in (0, width - 1):
            idx = y * width + x
            if passable[idx] and not seen[idx]:
                seen[idx] = 1
                stack.append((x, y))
    while stack:
        x, y = stack.pop()
        if (x, y) in pure_bg:
            reached.add((x, y))
        for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
            if 0 <= nx < width and 0 <= ny < height:
                idx = ny * width + nx
                if passable[idx] and not seen[idx]:
                    seen[idx] = 1
                    stack.append((nx, ny))
    for (x, y) in reached:
        own = source_at(x, y)
        out_px[x, y] = (own[0], own[1], own[2], 0)
        changed += 1
    return out, changed


# ---------------------------------------------------------------------------
# Alpha solidify for the Qwen logo route (2.2.14).
#
# The recovery (2.2.11) and the defringe (2.2.13) leave the
# cutout honest -- and on the backglass rerun honesty read as
# faintness.  The thinnest elements of the logo -- the script
# lettering, the subsidiary title line, the smallest stars --
# came out washed, some small stars hollow: at logo working
# sizes those elements are nearly all edge, and stage 2 hands
# its boundary ring back at partial alpha, so an element the
# redraw kept small can sit at half alpha across its whole
# body even though every pixel of it wears the logo's own
# flat colour.  The recovery cannot start on such an element
# (nothing in it is kept solidly enough to grow from), and
# the defringe rightly leaves palette-coloured pixels alone.
# What remains is coverage uncertainty: the pixel's colour
# says logo, its alpha says maybe.
#
# Solidify resolves that uncertainty in the logo's favour
# exactly where the colour evidence is confident, judged --
# like every other stage of the swap -- on the source photo's
# own pixel, never on the redraw's.  A kept pixel at partial
# alpha whose source colour is one of the logo's own colours
# (the support palette the defringe built: a colour the logo
# wears under kept alpha, with the frame-edge and ring-blend
# refusals) is raised toward opaque, scaled by the closeness
# of the match: an exact match restores full alpha, a looser
# one restores part.  Only the alpha moves; the pixel's
# colour is never touched.
#
# The halo does not revive.  Three locks keep it down, any
# one of them sufficient on its own.  A pixel the defringe
# lowered is a pixel whose source colour matched no palette
# colour within the match limit, so solidify never reaches
# it.  A pixel whose source colour IS the local background
# (the defringe's kill test) is background, not artwork, and
# is never raised.  And a pixel whose source colour is
# explainable as a blend of the local background and a logo
# colour -- the halo's exact shape -- gets no raise at all,
# however near a palette colour it sits, unless the colour
# is essentially a palette colour itself; then the raise is
# at most half the distance to opaque, because genuinely
# ambiguous evidence buys partial confidence, never full.
# Fully transparent pixels stay transparent and opaque
# pixels are untouched: solidify only raises partial-alpha
# kept pixels.  A cutout solidify cannot judge (no palette,
# no source mapping) comes back unchanged.  A logo element
# so thin the photo holds it only as background blends keeps
# its coverage matte -- it is indistinguishable from the
# halo, and the halo rule wins.
LOGO_SOLIDIFY_MATCH_LIMIT = 48   # the defringe's "the logo wears this colour" limit
LOGO_SOLIDIFY_EXACT_LIMIT = 12   # this close to a palette colour, the colour is that colour


def logo_solidify(rgba, source, shift):
    """Stand a swapped logo's faint elements back up.

    rgba is the pixel-real cutout after the defringe (its
    colour already the source's, placed by shift); source is
    the photo the colour came from.  Returns (image, raised):
    the cutout with partial-alpha kept pixels whose source
    colour is unambiguously one of the logo's own colours
    raised toward opaque, plus how many pixels were raised.
    Only alpha ever changes; a cutout solidify cannot judge
    comes back unchanged.
    """
    width, height = rgba.size
    if source.size != (width, height):
        return rgba, 0
    alpha = rgba.getchannel("A")
    alpha_px = alpha.load()
    box = alpha.getbbox()
    if box is None:
        return rgba, 0
    dx, dy = shift
    src_px = source.load()

    def source_at(x, y):
        sx, sy = x - dx, y - dy
        if 0 <= sx < width and 0 <= sy < height:
            return src_px[sx, sy]
        return None

    border_colours = _logo_border_colours(source)
    palette = _logo_support_palette(rgba, source, shift, border_colours)
    if not palette:
        return rgba, 0
    local_background = _logo_local_background(rgba, source, shift)

    out = rgba.copy()
    out_px = out.load()
    raised = 0
    for y in range(box[1], box[3]):
        for x in range(box[0], box[2]):
            current = alpha_px[x, y]
            if current <= 0 or current >= 255:
                continue
            own = source_at(x, y)
            if own is None:
                continue
            nearest, nearest_d = None, None
            for worn in palette:
                d = _channel_distance(own, worn)
                if nearest_d is None or d < nearest_d:
                    nearest, nearest_d = worn, d
            if nearest_d > LOGO_SOLIDIFY_MATCH_LIMIT:
                continue
            background = local_background(x, y)
            if background is None:
                continue
            if _channel_distance(own, background) <= LOGO_DEFRINGE_BG_LIMIT:
                continue
            # Explainable as a blend of the local background
            # and a logo colour?  That is the halo's shape:
            # no raise, unless the colour is essentially a
            # palette colour itself, and then at most half
            # the distance to opaque.
            blend_like = False
            for worn in palette:
                span = (worn[0] - background[0],
                        worn[1] - background[1],
                        worn[2] - background[2])
                denom = (span[0] ** 2 + span[1] ** 2
                         + span[2] ** 2)
                if denom < LOGO_DEFRINGE_MIN_SPAN ** 2:
                    continue
                numer = ((own[0] - background[0]) * span[0]
                         + (own[1] - background[1]) * span[1]
                         + (own[2] - background[2]) * span[2])
                share = numer / denom
                if not (LOGO_DEFRINGE_BLEND_MIN_SHARE <= share
                        <= LOGO_DEFRINGE_BLEND_MAX_SHARE):
                    continue
                point = tuple(background[i] + share * span[i]
                              for i in range(3))
                if (_channel_distance(own, point)
                        <= LOGO_DEFRINGE_BLEND_LIMIT):
                    blend_like = True
                    break
            if blend_like:
                if nearest_d > LOGO_SOLIDIFY_EXACT_LIMIT:
                    continue
                target = current + (255 - current) // 2
            else:
                closeness = 1.0 - nearest_d / LOGO_SOLIDIFY_MATCH_LIMIT
                target = round(current + (255 - current) * closeness)
            if target > current:
                red, green, blue, _old = out_px[x, y]
                out_px[x, y] = (red, green, blue, target)
                raised += 1
    return out, raised


# ---------------------------------------------------------------------------
# Locate, crop, then extract (2.2.9).
#
# The Qwen logo route's remaining failure was never the cutout --
# it was the aim.  Asked to isolate a logo in place on a busy
# full-scene photo (a pinball backglass listing picture: the
# wordmark small at the top of a packed backglass, wall, frame and
# caption around it), stage 1 produced a solid blank screen twice
# on one machine and a hallucinated ZOOMED fragment -- giant
# letterforms that exist nowhere in the photo -- on another.  A
# zoomed hallucination has no valid alignment, so 2.2.8's
# pixel-real swap, working exactly as designed, had nothing true
# to rescue.  The fix is to stop asking the editor to find the
# logo and isolate it in the same pass: the Qwen3-VL already on
# disk (the auto-describe model, through the same core Generate
# Text nodes) locates the logo first, PanGen crops that region
# with a margin, and the existing pipeline -- in-place stage 1,
# blank check, stage 2, pixel-real swap -- runs on the crop,
# where the logo is the picture's subject instead of a corner of
# it.  The crop rectangle is PanGen's own arithmetic, so the swap
# maps back through an exact transform, not an estimate.
#
# Locating is advice, never a gate: a vision model that is not
# installed, a call that fails, a reply with no readable box, or a
# box that cannot be the logo (a sliver, or effectively the whole
# frame -- a dominant-logo photo, which the full-frame route
# already serves) all land on the full-frame route unchanged, and
# if the crop route itself produces no logo, the job makes one
# full-frame attempt before it fails.  The Klein route is
# untouched: its stage 1 is a centred redraw with no spatial
# correspondence to the photo, so there is nothing to crop to.
# ---------------------------------------------------------------------------
# One lockup definition (2.2.11), shared by the locate request
# and Qwen's stage-1 extraction prompt.
#
# The 2.2.10 rerun on the clean backglass art produced the
# first full-lockup success of this whole effort -- both
# wordmark lines and the stars, pixel-real -- and still ended
# one line short: the title's subsidiary line, the smaller
# lettering that completes the title and sits below the main
# wordmark across a gap (in that backglass, between the score
# windows), was dropped.  The locate definition 2.2.10 wrote
# covered stacked lettering lines and flanking decoration, but
# stage 1's extraction prompt still carried its own older,
# narrower idea of "the main logo", and a line the locate
# never boxed -- or the editor never kept -- cannot be rescued
# downstream.  So there is now ONE definition of what the
# lockup is, stated once here and carried verbatim by both
# prompts that decide what the logo is: the vision model that
# boxes it and the editor that isolates it.
#
# The definition is structural only -- it names no title, no
# lettering style, no decoration and no colours, because it
# has to hold for every logo, not the one that proved the
# defect: the main lettering; the title's own subsidiary
# line(s) completing it, wherever they sit relative to it;
# and decoration integral to the logo.  Its second half draws
# the other line just as deliberately: lettering that merely
# sits NEAR a logo -- a caption, a sign, words on an object, a
# different name -- is not annexed.  A subsidiary line counts
# when it belongs to the same title, set with the main
# lettering as one designed unit; proximity alone is not
# membership.
LOGO_LOCKUP_SCOPE = (
    "The lockup also includes the title's own subsidiary "
    "lettering: a smaller line of lettering that belongs to "
    "the same title and completes it, sitting directly above "
    "or below the main lettering, is part of the logo -- even "
    "when a gap, or other elements of the picture, sit between "
    "that line and the main lettering. A line belongs to the "
    "title only when it reads as part of the same name, set "
    "with the main lettering as one designed unit; words that "
    "merely sit nearby -- a caption, a sign, lettering on an "
    "object, a different name -- are not part of the logo.")

LOCATE_INSTRUCTION = (
    "Find the main logo in this image: the complete logo "
    "lockup — the main brand name, title or wordmark "
    "lettering in full, together with any artwork, symbol or "
    "decoration that is part of that logo itself. The "
    "lettering may be stacked in more than one line: the box "
    "covers the WHOLE lockup as one unit, every line of its "
    "lettering from the topmost element to the bottommost "
    "element — never just the largest line or the top line. "
    "Decorative elements that belong to the logo's own "
    "artwork and sit immediately around or flanking its "
    "lettering — stars are the common case — are part of the "
    "lockup too and go inside the box. "
    + LOGO_LOCKUP_SCOPE
    + " Reply with ONLY a "
    "JSON object in exactly this form: "
    "{\"x_min\": 0, \"y_min\": 0, \"x_max\": 0, \"y_max\": 0} — "
    "the tight box around the whole logo, as integers from 0 to "
    "1000 relative to the image's width and height (0 is the "
    "left or top edge, 1000 is the right or bottom edge). Every "
    "letter of the logo, every line of it and all of its own "
    "artwork goes inside the box; everything else stays "
    "outside it — the scene around the logo (players, objects, "
    "score displays, the surrounding picture), the product, "
    "people, frames and captions, and any text that is not "
    "part of the logo. Write nothing else in the reply.")

# A located side under 2% of the photo's own side is a sliver: no
# real wordmark is that thin against its photo, and a crop that
# thin would hand the editor a ribbon, not a logo.  A box over
# 92% of the frame's area is the whole frame wearing a box's
# clothes; the full-frame route is the honest path for it.  Both
# failures cost only the optimisation -- the job runs full-frame
# exactly as it did before 2.2.9.
LOCATE_MIN_SIDE_FRACTION = 0.02
LOCATE_WHOLE_FRAME_FRACTION = 0.92
# The crop's margins, as a share of the box: sideways, 15% of
# the box's width per side — the editor gets the logo with
# clear room around it, never touching the crop's edge, which
# is where an in-place edit goes wrong first.  Vertically the
# margin is a full box height per side (2.2.10), and the
# reason is the stacked lockup: the vision model can snap its
# box to the dominant line of a multi-line wordmark — on the
# Globetrotters backglass it boxed HARLEM and left
# GLOBETROTTERS, the line directly beneath it, outside — and
# the missed line of a lockup sits immediately against the
# boxed one and is never the taller of the two (measured on
# that photo: the second line is about two-thirds the first
# line's height, with effectively no gap).  One full line
# height above and below therefore puts the neighbouring
# line inside the crop with room to spare, while the crop
# stays within three times the box's height.  A box that
# already holds the whole lockup simply gets a line's worth
# of scene above and below it, which the extraction ignores
# as it always has; the routing decision itself is made on
# the box, before any margin, and does not move.
LOCATE_CROP_MARGIN_FRACTION = 0.15
LOCATE_CROP_MARGIN_Y_FRACTION = 1.0


def build_locate_workflow(image_name, node_class, extra=""):
    """The locate graph: the caption graph's shape with a
    groundskeeper's question.  Same on-disk Qwen3-VL (CLIPLoader
    type ideogram4, no LoRA), same Generate Text node contract --
    the flat dotted autogrow key on TextGenerateV2, the plain
    link on the older node -- same greedy decoding, so the same
    photo earns the same box every time.  The user's own logo
    instructions ride along: what they say the logo is (\"keep
    only logo and stars\") is what gets located, as one unit."""
    instruction = LOCATE_INSTRUCTION
    if extra and extra.strip():
        instruction += (
            " The person asking adds these instructions about "
            "what the logo is: " + extra.strip()
            + " — locate everything those words describe, "
              "together, as the one logo.")
    generate = {"clip": ["1", 0], "prompt": instruction,
                "max_length": 256, "sampling_mode": "off"}
    if node_class == "TextGenerateV2":
        generate["images.image1"] = ["2", 0]
    else:
        generate["image"] = ["2", 0]
    return {
        "1": {"class_type": "CLIPLoader",
              "inputs": {"clip_name": CAPTION_MODEL_FILE,
                         "type": "ideogram4"}},
        "2": {"class_type": "LoadImage", "inputs": {"image": image_name}},
        "3": {"class_type": node_class, "inputs": generate},
        "4": {"class_type": "SaveText",
              "inputs": {"text": ["3", 0],
                         "filename_prefix": "pangen_locate",
                         "format": "txt"}},
    }


def _locate_box_values(text):
    """The four raw box numbers from a locate reply, or None.

    Accepts, in order: a JSON object carrying any of the usual
    key spellings; keyed numbers in prose (\"x_min: 123\"); a JSON
    list of numbers; or a reply that is exactly four numbers.
    Anything richer is ambiguous -- a paragraph that happens to
    mention sizes is not a box -- and reads as no box rather than
    a guessed one.
    """
    if not text:
        return None
    text = str(text)
    for match in re.finditer(r"\{[^{}]*\}", text):
        try:
            data = json.loads(match.group(0))
        except Exception:
            continue
        if isinstance(data, dict):
            lowered = {str(k).lower().replace("-", "_"): v
                       for k, v in data.items()}

            def pick(*names):
                for name in names:
                    value = lowered.get(name)
                    if isinstance(value, (int, float)):
                        return float(value)
                return None

            values = (pick("x_min", "xmin", "left"),
                      pick("y_min", "ymin", "top"),
                      pick("x_max", "xmax", "right"),
                      pick("y_max", "ymax", "bottom"))
            if all(v is not None for v in values):
                return values
    keyed = []
    for name in ("x_min", "y_min", "x_max", "y_max"):
        found = re.search(name + r"\D{0,4}?(\d+(?:\.\d+)?)", text)
        keyed.append(float(found.group(1)) if found else None)
    if all(v is not None for v in keyed):
        return tuple(keyed)
    for match in re.finditer(r"\[[^\[\]]*\]", text):
        try:
            data = json.loads(match.group(0))
        except Exception:
            continue
        if (isinstance(data, list) and len(data) >= 4
                and all(isinstance(v, (int, float))
                        for v in data[:4])):
            return tuple(float(v) for v in data[:4])
    numbers = re.findall(r"\d+(?:\.\d+)?", text)
    if len(numbers) == 4:
        return tuple(float(n) for n in numbers)
    return None


def parse_logo_locate_box(text, size):
    """(box, status): the located logo's box in source pixels.

    status is \"located\", \"no_box\" (nothing parseable in the
    reply), \"implausible\" (a box was read but cannot be the
    logo: degenerate, or a sliver) or \"whole_frame\" (a box was
    read and it is effectively the whole photo).  Coordinates
    are read as 0..1000 relative -- the scale the instruction
    asks for -- unless they cannot be (a value over 1000), when
    they are read as the pixels they must be.  Corners are
    ordered, rounded and clamped into the frame before judging.
    """
    width, height = int(size[0]), int(size[1])
    values = _locate_box_values(text)
    if values is None:
        return None, "no_box"
    if max(values) > 1000:
        raw = values  # pixels, as sent
    else:
        raw = (values[0] * width / 1000.0, values[1] * height / 1000.0,
               values[2] * width / 1000.0, values[3] * height / 1000.0)
    box = (max(0, min(width, round(min(raw[0], raw[2])))),
           max(0, min(height, round(min(raw[1], raw[3])))),
           max(0, min(width, round(max(raw[0], raw[2])))),
           max(0, min(height, round(max(raw[1], raw[3])))))
    box_w, box_h = box[2] - box[0], box[3] - box[1]
    if box_w * box_h > (LOCATE_WHOLE_FRAME_FRACTION * width * height):
        return None, "whole_frame"
    if (box_w < 8 or box_h < 8
            or box_w < LOCATE_MIN_SIDE_FRACTION * width
            or box_h < LOCATE_MIN_SIDE_FRACTION * height):
        return None, "implausible"
    return box, "located"


def logo_crop_rect(box, size):
    """The crop PanGen works on: the located box plus a clear
    margin, clamped to the photo.  Sideways the margin is 15%
    of the box's width per side; vertically it is a full box
    height per side, so a box that snapped to one line of a
    stacked lockup still hands the editor the line above or
    below it (see LOCATE_CROP_MARGIN_Y_FRACTION).  Each margin
    is at least 4px, so a big logo gets big breathing room and
    a small one a small one."""
    width, height = int(size[0]), int(size[1])
    margin_x = max(4, round((box[2] - box[0])
                            * LOCATE_CROP_MARGIN_FRACTION))
    margin_y = max(4, round((box[3] - box[1])
                            * LOCATE_CROP_MARGIN_Y_FRACTION))
    return (max(0, box[0] - margin_x), max(0, box[1] - margin_y),
            min(width, box[2] + margin_x), min(height, box[3] + margin_y))


def logo_route_input(route_source, plan):
    """(image to upload, scale) for the crop route's stage 1.

    A crop smaller than the plan's native size -- the size the
    edit actually runs at -- is Lanczos-upscaled to it, so the
    editor is handed a working-size, logo-dominant picture
    instead of a thumbnail of one.  The route's own frame never
    changes: stage 1 is sized back to the crop exactly, and the
    pixel-real swap reads the untouched crop, so the upscale
    touches only what the model sees, never what the photo
    contributes.  A crop already at working size goes up as it
    is (scale 1.0), and so does a plan with no native estimate.
    """
    native = plan.get("native_estimate") if plan else None
    if not native:
        return route_source, 1.0
    target = (int(native[0]), int(native[1]))
    if (route_source.width >= target[0]
            and route_source.height >= target[1]):
        return route_source, 1.0
    scale = max(target[0] / route_source.width,
                target[1] / route_source.height)
    return (route_source.resize(target, Image.LANCZOS),
            round(scale, 4))


def locate_logo(source, extra="", progress=None, cancel_event=None):
    """Ask the on-disk Qwen3-VL where the main logo is.

    Returns {\"status\", \"box\", \"raw\"}: box is the validated
    box in source pixels (a list) when status is \"located\",
    else None, with status one of \"unavailable\" (the vision
    model or its Generate Text node is not on this PC),
    \"failed\" (the call itself errored or timed out),
    \"no_box\", \"whole_frame\" or \"implausible\".  Every
    non-\"located\" outcome is the caller's cue to run the
    full-frame route exactly as before: locating is an
    optimisation of where the pipeline looks, never a new way
    for a logo job to fail.  Only a cancel raises.  Like the
    captioner, the vision model only ever sees a 1024px
    thumbnail; the box comes back relative, so the thumbnail
    costs the box nothing.
    """
    if progress is None:
        def progress(message, state=None):
            pass
    if not _caption_model_installed():
        return {"status": "unavailable", "box": None, "raw": None}
    node_class = _caption_node_class()
    if node_class is None:
        return {"status": "unavailable", "box": None, "raw": None}
    thumb = source.copy()
    thumb.thumbnail((1024, 1024), Image.LANCZOS)
    try:
        progress("Looking for the logo in the photo…",
                 {"phase": "locating", "label": "Locating logo"})
        image_name = upload_image(
            thumb, f"pangen_locate_{uuid.uuid4().hex[:12]}.png")
        text = run_comfy_text(
            build_locate_workflow(image_name, node_class, extra),
            cancel_event=cancel_event)
    except GenerationCancelled:
        raise
    except Exception:
        return {"status": "failed", "box": None, "raw": None}
    box, status = parse_logo_locate_box(text, source.size)
    raw = " ".join(str(text or "").split())[:300] or None
    return {"status": status,
            "box": list(box) if box is not None else None,
            "raw": raw}


def logo_extraction_prompt(key_kind, extra=""):
    """The built-in Klein prompt for Cut out a logo, plus the user's own
    optional instructions verbatim when they typed any."""
    label, hex_colour, _colour = LOGO_KEY_COLOURS[key_kind]
    prompt = (
        "Extract only the main logo from this image. Keep only the "
        "complete main logo or wordmark, together with any artwork and "
        "outline that are an integral part of that logo. Remove the "
        "pinball table, the scene, the background, the screen, any "
        "user interface, menus, scores, other text, other logos, "
        "objects and people. Preserve the logo itself as faithfully as "
        "possible: the exact spelling, the exact letter shapes, "
        "colours, outline and proportions, in its original style. Do "
        "not redesign it, do not add or change any letters, and add no "
        "text, watermark, mockup, shadow, glow or reflection. Show the "
        "whole logo complete and uncropped, centred, with a clear "
        "margin on all sides and no part touching or running off the "
        f"edge, on a completely plain, flat, uniform, solid {label} "
        f"({hex_colour}) background: one single colour edge to edge, "
        "like a chroma key screen, with no gradient, texture, "
        "vignette or lighting change. That "
        f"{label} must appear nowhere in the logo itself.")
    if extra and extra.strip():
        prompt += " Additional instructions: " + extra
    return prompt


def qwen_logo_extraction_prompt(key_kind, extra=""):
    """Qwen's Cut out a logo prompt: fidelity first, same place, same size.

    Unlike Klein's centre-and-margin wording, Qwen is told to keep the
    logo exactly where and how big it already is -- the least change
    that still removes everything else, which is what an instruction
    editor is best at.  PanGen still picks the least-present key
    colour and runs its proven cleanup/BiRefNet/flood/trim stage, so
    trim, not the model, decides the final canvas.
    """
    label, hex_colour, _colour = LOGO_KEY_COLOURS[key_kind]
    prompt = (
        "Remove everything in this image except the complete main "
        "logo. Keep only the main logo or wordmark, with any artwork "
        "and outline that are an integral part of it, exactly as it "
        "appears: same position, same size, exact spelling, exact "
        "letter shapes, colours, outline and proportions, in its "
        "original style. "
        + LOGO_LOCKUP_SCOPE
        + " Do not redesign it, redraw the lettering, or "
        "add, remove or change any letters. Replace everything else "
        "— the pinball table, scene, background, screen, user "
        "interface, menus, scores, other text, other logos, objects "
        "and people — with a completely plain, flat, uniform, solid "
        f"{label} ({hex_colour}) background, one single colour edge "
        "to edge like a chroma key screen, with no gradient, texture, "
        "vignette, shadow, glow, reflection, watermark or added text. "
        f"That {label} must appear nowhere in the logo itself.")
    if extra and extra.strip():
        prompt += " Additional instructions: " + extra
    return prompt


def _visible_alpha_box(rgba):
    """The alpha>0 bounds, or the one plain all-transparent error."""
    box = rgba.getchannel("A").getbbox()
    if box is None:
        raise ValueError(
            "The background removal left nothing visible, so there is "
            "no logo to save. The opaque stage-1 picture is kept in the "
            "output folder; try again, or run Remove background on "
            "that picture yourself.")
    return box


def trim_transparent_margins(image, padding=LOGO_TRIM_PADDING):
    """(trimmed image, actually trimmed) for a transparent cutout.

    Only fully transparent margins go: the box is the alpha channel's
    own non-zero bounds, so no alpha>0 pixel -- not even a faint
    antialiased one -- is ever cut, and the padding is clamped to the
    canvas.  An all-transparent cutout is a plain error, never a file.
    """
    rgba = image.convert("RGBA")
    box = _visible_alpha_box(rgba)
    left = max(0, box[0] - padding)
    top = max(0, box[1] - padding)
    right = min(rgba.width, box[2] + padding)
    bottom = min(rgba.height, box[3] + padding)
    if (left, top, right, bottom) == (0, 0, rgba.width, rgba.height):
        return rgba, False
    return rgba.crop((left, top, right, bottom)), True


def get_presets(profile=None):
    return PROFILES[profile or ACTIVE_PROFILE]["presets"]


@dataclass(frozen=True)
class Placement:
    x: int
    y: int
    width: int
    height: int

    @property
    def right(self) -> int:
        return self.x + self.width

    @property
    def bottom(self) -> int:
        return self.y + self.height


def fit_whole_photo(source_size, frame_size, anchor="bottom") -> Placement:
    """Largest whole-photo placement inside a frame.  Never crops.

    The scale is min(frame_w/source_w, frame_h/source_h), so at least one
    dimension touches the frame and the other can only leave generated
    space.  Horizontal placement is centred.  ``bottom`` anchors iPhone/iPad
    photos to the bottom, leaving the top for the clock when the aspect
    ratio allows it.
    """
    sw, sh = (int(source_size[0]), int(source_size[1]))
    fw, fh = (int(frame_size[0]), int(frame_size[1]))
    if min(sw, sh, fw, fh) <= 0:
        raise ValueError("Image and frame dimensions must be positive")
    scale = min(fw / sw, fh / sh)
    width = max(1, min(fw, round(sw * scale)))
    height = max(1, min(fh, round(sh * scale)))
    x = (fw - width) // 2
    if anchor == "bottom":
        y = fh - height
    elif anchor == "top":
        y = 0
    elif anchor == "center":
        y = (fh - height) // 2
    else:
        raise ValueError(f"Unknown anchor: {anchor}")
    return Placement(x, y, width, height)


# ---------------------------------------------------------------------------
# Large subject placement (2.0.4).  Whole-photo placement fits a wide
# photo inside a tall frame by width, so a 16:9 photo on iPhone fills
# only about a quarter of the frame height and the subject reads tiny.
# Large subject instead scales the photo UP until it fills about two
# thirds of the frame height; the frame then keeps a window of the
# placed photo and the sides outside the frame are trimmed from the
# final image.  The pipeline downstream only ever sees the VISIBLE
# rectangle (the placed rect clipped to the frame) plus the visible
# crop of the photo at the placed scale, so every existing seam and
# stage rule keeps working on an in-frame rectangle, and the visible
# pixels are the original's own pixels at the placed scale -- the
# same pixel-real guarantee as whole-photo mode, at a larger scale.
# ---------------------------------------------------------------------------

PLACEMENT_WHOLE = "whole"
PLACEMENT_LARGE = "large"
# The placed photo's height as a fraction of the frame height in
# Large subject mode: big enough to fix "stupid small" (whole-photo
# gives a 16:9 photo about 26% on iPhone), short of filling the frame
# (100% would be a plain cover-crop with nothing left to generate and
# the subject's head in the clock).
LARGE_SUBJECT_HEIGHT_FRACTION = 0.65


def normalize_placement_spec(spec):
    """(mode, offset) from a payload/settings value, or None.

    Anything unrecognised is whole-photo: a payload from an older
    window, a history entry or a hand-written request can never turn
    the new placement on by accident.  Offset is the fraction of the
    trimmable slack kept on the left: 0 keeps the photo's left edge,
    1 its right edge, 0.5 centres it.
    """
    if not isinstance(spec, dict):
        return None
    mode = spec.get("mode")
    if mode not in (PLACEMENT_WHOLE, PLACEMENT_LARGE):
        return None
    try:
        offset = float(spec.get("offset", 0.5))
    except (TypeError, ValueError):
        offset = 0.5
    return {"mode": mode, "offset": max(0.0, min(1.0, offset))}


def fit_large_subject(source_size, frame_size, offset=0.5):
    """Large-subject placement: (placed, visible, fell_back).

    ``placed`` is the photo's rectangle at the large scale in frame
    coordinates -- it can extend past the left/right edges (negative
    x).  ``visible`` is that rectangle clipped to the frame: the only
    part that reaches the final image.  ``fell_back`` is True when the
    whole-photo placement was used instead, either because the photo
    already fills at least the target height whole (a portrait photo
    on iPhone is already big) or because at the target height the
    photo would be too narrow to cover the frame's width, which
    would leave generated gaps at the sides.
    """
    sw, sh = (int(source_size[0]), int(source_size[1]))
    fw, fh = (int(frame_size[0]), int(frame_size[1]))
    if min(sw, sh, fw, fh) <= 0:
        raise ValueError("Image and frame dimensions must be positive")
    whole = fit_whole_photo(source_size, frame_size, "bottom")
    target_scale = LARGE_SUBJECT_HEIGHT_FRACTION * fh / sh
    whole_scale = min(fw / sw, fh / sh)
    if target_scale <= whole_scale or sw * target_scale < fw:
        return whole, whole, True
    width = round(sw * target_scale)
    height = round(sh * target_scale)
    slack = width - fw
    x = -round(max(0.0, min(1.0, offset)) * slack)
    placed = Placement(x, fh - height, width, height)
    visible = Placement(0, placed.y, fw, height)
    return placed, visible, False


def resolve_placement(source_size, frame_size, anchor, spec):
    """(placed, visible, info) for one frame and placement spec.

    Whole-photo (no spec, mode "whole", or a non-bottom anchor --
    Large subject is a vertical-frame idea and the composer only
    offers it there) is exactly fit_whole_photo, placed == visible.
    The info dict is JSON-ready and is what the sidecar, the stored
    generation state and the result details all record.
    """
    spec = normalize_placement_spec(spec)
    whole = fit_whole_photo(source_size, frame_size, anchor)
    if spec is None or spec["mode"] != PLACEMENT_LARGE or anchor != "bottom":
        return whole, whole, {"mode": PLACEMENT_WHOLE,
                              "offset": spec["offset"] if spec else 0.5,
                              "fell_back": False,
                              "placed": asdict(whole),
                              "visible": asdict(whole)}
    placed, visible, fell_back = fit_large_subject(
        source_size, frame_size, spec["offset"])
    return placed, visible, {"mode": PLACEMENT_LARGE,
                             "offset": spec["offset"],
                             "fell_back": fell_back,
                             "placed": asdict(placed),
                             "visible": asdict(visible)}


def visible_crop(source, placed, visible):
    """The visible part of the photo at the placed scale.

    The photo is resized ONCE to the placed size (the same single
    Lanczos resample whole-photo mode performs) and the frame's
    window is cut out of it, so the returned image's pixels are the
    original's pixels at the placed scale, and its size is exactly
    the visible rectangle's size.
    """
    resized = source.resize((placed.width, placed.height), Image.LANCZOS)
    box = (visible.x - placed.x, visible.y - placed.y,
           visible.right - placed.x, visible.bottom - placed.y)
    if box == (0, 0, placed.width, placed.height):
        return resized
    return resized.crop(box)


def scaled_placement(placement, from_size, to_size):
    """Edge-for-edge mapping with NO clamping to the target frame.

    aligned_placement's rounding (floor for left/top, ceil for
    right/bottom, edges on the source frame's boundary stay exact),
    but a rectangle that extends past the source frame keeps
    extending past the target frame: a stored Large-subject placed
    rectangle must reproduce its overflow at an upscale target, or
    the recomposite would frame a different window of the photo.
    """
    sx = to_size[0] / from_size[0]
    sy = to_size[1] / from_size[1]
    eps = 1e-9
    x = math.floor(placement.x * sx + eps)
    y = math.floor(placement.y * sy + eps)
    right = math.ceil(placement.right * sx - eps)
    bottom = math.ceil(placement.bottom * sy - eps)
    return Placement(x, y, right - x, bottom - y)


def generation_placement(final_placement, final_size, generation_size, kind):
    """Map the final-frame photo rectangle onto the generation canvas."""
    if kind == "padded-full":
        # Generation canvas is the final frame plus generated padding at
        # the right/bottom, at 1:1 scale.
        return final_placement
    sx = generation_size[0] / final_size[0]
    sy = generation_size[1] / final_size[1]
    x = round(final_placement.x * sx)
    y = round(final_placement.y * sy)
    right = round(final_placement.right * sx)
    bottom = round(final_placement.bottom * sy)
    x = max(0, min(x, generation_size[0] - 1))
    y = max(0, min(y, generation_size[1] - 1))
    right = max(x + 1, min(right, generation_size[0]))
    bottom = max(y + 1, min(bottom, generation_size[1]))
    return Placement(x, y, right - x, bottom - y)


def aligned_placement(placement, from_size, to_size):
    """The generation-canvas photo rectangle in final-file coordinates.

    This is deliberately NOT a fresh fit_whole_photo() at final size.
    Independent rounding at the two sizes can leave a few final pixels
    of the model's redrawn photo (and its boundary artefact) exposed
    beside the real photo: on the 2026-12-14 Qwen ultrawide retest the
    native right edge mapped about 2.1 final pixels beyond the freshly
    fitted rectangle, which showed as a thin dark vertical line through
    pale bedding even after tone matching.  Scaling the actual native
    edges instead, and rounding generated edges outward (floor for
    left/top, ceil for right/bottom), covers the whole redrawn
    rectangle.  Edges that touch the generation frame stay exact.  The
    price is at most a few pixels of aspect rounding inherited from the
    native rectangle -- the photo is still whole, uncropped and pasted
    pixel-exact at that rectangle.
    """
    sx = to_size[0] / from_size[0]
    sy = to_size[1] / from_size[1]
    eps = 1e-9
    x = 0 if placement.x <= 0 else math.floor(placement.x * sx + eps)
    y = 0 if placement.y <= 0 else math.floor(placement.y * sy + eps)
    right = (to_size[0] if placement.right >= from_size[0]
             else math.ceil(placement.right * sx - eps))
    bottom = (to_size[1] if placement.bottom >= from_size[1]
              else math.ceil(placement.bottom * sy - eps))
    x = max(0, min(x, to_size[0] - 1))
    y = max(0, min(y, to_size[1] - 1))
    right = max(x + 1, min(right, to_size[0]))
    bottom = max(y + 1, min(bottom, to_size[1]))
    return Placement(x, y, right - x, bottom - y)


@dataclass(frozen=True)
class OutpaintSegment:
    strip: Placement      # new pixels kept from this generation
    context: Placement    # known pixels shown to the model

@dataclass(frozen=True)
class OutpaintPass:
    side: str
    before: Placement
    after: Placement
    segments: tuple

# Quality first.  The failed 2026-12-14 ultrawide test asked FLUX Fill to
# invent roughly 1,500 px on each side of a portrait in ONE 4-megapixel
# pass, and it filled the huge blank area with blurry clones.  ComfyUI's
# official FLUX Fill template pads about 400 px a side with feathering 24;
# this goes smaller still: one side at a time, 192 px of new background,
# a limited context window near the edge (so each canvas stays near the
# model's native size instead of a 32:9 panorama), then the next strip
# builds on the background just generated.
MAX_EXPANSION_PER_PASS = 192
CONTEXT_DEPTH = 512
CONTEXT_MARGIN = 256
MAX_SEGMENT = 1280
FEATHERING = 24

def _segments(length):
    if length <= MAX_SEGMENT:
        return [(0, length)]
    count = -(-length // 640)
    bounds = [round(i * length / count) for i in range(count + 1)]
    return [(bounds[i], bounds[i+1]) for i in range(count)]

def expansion_plan(placement, target_size, max_per_pass=MAX_EXPANSION_PER_PASS):
    """One-side-at-a-time strips from the photo rectangle to the exact
    generation canvas.  Rectangles are in generation-canvas coordinates;
    the photo rectangle itself never moves or shrinks."""
    tw, th = target_size
    current = placement
    passes = []
    while (current.x, current.y, current.width, current.height) != (0, 0, tw, th):
        remaining = {"left": current.x, "right": tw - current.right,
                     "top": current.y, "bottom": th - current.bottom}
        side = max(remaining, key=lambda k: remaining[k])
        depth = min(max_per_pass, remaining[side])
        if depth <= 0:
            break
        if side == "left":
            after = Placement(current.x-depth, current.y, current.width+depth, current.height)
        elif side == "right":
            after = Placement(current.x, current.y, current.width+depth, current.height)
        elif side == "top":
            after = Placement(current.x, current.y-depth, current.width, current.height+depth)
        else:
            after = Placement(current.x, current.y, current.width, current.height+depth)
        segments = []
        horizontal = side in ("left", "right")
        length = current.height if horizontal else current.width
        for a, b in _segments(length):
            lo = max(0, a - CONTEXT_MARGIN); hi = min(length, b + CONTEXT_MARGIN)
            ctx_depth = min(CONTEXT_DEPTH, current.width if horizontal else current.height)
            if side == "left":
                strip = Placement(after.x, current.y+a, depth, b-a)
                context = Placement(current.x, current.y+lo, ctx_depth, hi-lo)
            elif side == "right":
                strip = Placement(current.right, current.y+a, depth, b-a)
                context = Placement(current.right-ctx_depth, current.y+lo, ctx_depth, hi-lo)
            elif side == "top":
                strip = Placement(current.x+a, after.y, b-a, depth)
                context = Placement(current.x+lo, current.y, hi-lo, ctx_depth)
            else:
                strip = Placement(current.x+a, current.bottom, b-a, depth)
                context = Placement(current.x+lo, current.bottom-ctx_depth, hi-lo, ctx_depth)
            segments.append(OutpaintSegment(strip, context))
        passes.append(OutpaintPass(side, current, after, tuple(segments)))
        current = after
    return passes

def pass_padding(segment):
    """ImagePadForOutpaint amounts for a segment, plus throwaway alignment
    padding on the right/bottom so the model canvas is a multiple of 16.
    Alignment pixels are masked, generated, and cropped away."""
    c, e = segment.context, segment.strip
    x0, y0 = min(c.x, e.x), min(c.y, e.y)
    x1, y1 = max(c.right, e.right), max(c.bottom, e.bottom)
    pads = {"left": c.x-x0, "top": c.y-y0, "right": x1-c.right, "bottom": y1-c.bottom}
    pads["right"] += (-(x1-x0)) % 16
    pads["bottom"] += (-(y1-y0)) % 16
    return pads, Placement(x0, y0, x1-x0, y1-y0)

# Compositing the real photo back without drawing its rectangle.
#
# A real Qwen ultrawide on 2026-12-14 came back coherent, but with a
# clear vertical line through white bedding at the photo's right edge,
# which the later AI upscale then sharpened.  That is not the prompt:
# Qwen redraws the whole frame, so its copy of the photo (and the
# background generated to match that copy) sits at a slightly different
# brightness, contrast and colour from the real photo, and a hard paste
# turns that tone step into a straight line -- worst on pale, striped
# bedding, where there is nothing to hide it.
#
# The fix moves the generated side, never the photo, in three steps.
# (Before any of them, the final rectangle is the generation rectangle
# scaled edge-for-edge -- see aligned_placement -- so no sliver of the
# redrawn photo is left exposed by independent rounding.)
#
# 1. Tone match, Qwen only.  A robust per-channel gain/offset is fitted
#    from the redrawn photo to the real one and applied to the generated
#    frame as a LUT, so the background arrives at the seam at the
#    photo's own tone.  Only bands just inside the generated edges are
#    sampled: that is the tone the seam has to meet, and it keeps a
#    redrawn face or dress in the middle of the picture from steering
#    the background.  Samples are blurred and box-averaged first (the
#    redraw is softer and its texture is a few pixels out of register),
#    pairs that plainly are not the same thing are dropped, the fit is
#    reweighted against outliers, and gain, offset and the total move
#    of any value are all clamped.  If too little of the band
#    corresponds at all, no tone match is applied rather than wrecking
#    the background.  FLUX skips this step on purpose: its finish frame
#    still holds the original pixels inside the photo rectangle (only
#    the strips outside were generated), so an overlap fit there would
#    measure resampling softness, not a model tone shift.
#
# 2. A low-frequency boundary correction on the generated side only.
#    Along each edge that actually has generated background beyond it,
#    the tone just inside the photo is compared with the tone just
#    outside, both smoothed hard along the edge so stripes and grain
#    cancel out and only the shade step remains.  That residual is
#    added to the generated background, full at the seam and fading to
#    nothing on a cosine over about 80 final pixels -- a one-sided,
#    Poisson-style harmonisation, not a fill and not a blur of the
#    picture.  Where the two sides differ by far more than tone (a hand
#    or hair ending at the crop, with bedding generated beyond it) the
#    correction fades out instead of painting a halo of the subject
#    into the background.
#
# 3. A narrow boundary-line repair, generated side only.  Tone work
#    cannot remove a 1-3 generation-pixel dark or light line the model
#    (or Lanczos ringing at its rectangle) leaves in the first generated
#    pixels -- the 2026-12-14 retest still had exactly that line after
#    steps 1-2.  So the first few generated pixels (about 3.5 generation
#    pixels, scaled to the final file) are rebuilt scanline by scanline:
#    where the photo edge and the clean generated pixels beyond the line
#    are the same kind of thing, a short ramp between them (per scanline,
#    so horizontal stripes keep their own row's tone and are not ghosted);
#    where they differ by far more than tone (a hand, hair or dress ending
#    at the crop, bedding beyond), the clean generated side is extrapolated
#    back to the edge instead, so no subject halo is painted into the
#    background.  The choice fades continuously between the two.  This is
#    a seam repair a few pixels wide, not a fill: everything beyond it is
#    the generated scene, and the photo interior is never touched.
#
# V3 (the second real retest, 2026-12-15): the thin line was gone, but
# the straight rectangle was still awful.  That was the 0px-feather
# dogma failing, not a tone line: Qwen's native frame is sized UP to
# the final file, so its bedding is smooth with faint stripes, while
# the real photo is sized DOWN and arrives grainy, sharper and higher
# contrast.  No tone correction hides a sharpness/grain step that ends
# in one pixel, and correcting only the generated side of the edge
# leaves the redraw inside it uncorrected.  panhead2016's proven desktop
# composites (2026-12-09) already knew the answer: a plain feather,
# even 300px, shows lines when frame tone differs, and a global
# mean/std match is not enough -- what worked was a LOCAL tone match
# (per-channel blurred gain map, frame-with-photo-pasted vs frame,
# sigma 60 at 2160px, gain capped 0.78-1.28) applied to the whole
# frame, plus a narrower 150px feather.  So a redrawn interior now
# gets: the global fit, that local gain map, the boundary correction
# applied to BOTH sides of the edge (full through the overlap, long
# decay outside), the boundary line repaired across the edge, the
# generated layer's texture brought up toward the photo's (measured
# unsharp + fine grain, only when it really is softer), and the whole
# uncropped photo pasted through a wide smooth feather.  Where the
# real photo and the redraw plainly are not the same thing (hand, hair,
# dress, face at the crop) a smoothed mismatch map raises the mask so
# the real subject stays opaque instead of ghosting with the model's
# redraw of it.  Beyond the feather the photo is pixel-exact; a seam
# feather is a transition between two real layers, not a background
# fill.  FLUX has no redrawn interior to feather against, so it keeps
# the generated-side correction and line repair.  If the redraw does
# not correspond to the photo at all, v3 is refused and the hard
# composite is kept rather than blending two different pictures.
#
# V4 (the third real retest, 2026-12-15): "It's CLOSE" -- the bedding
# seam was essentially gone, but two fingertips ended in flat vertical
# cuts.  Three general causes, none of them about that photo: the
# scene prompt asked for empty background, so the model was talked
# out of finishing what the crop cut off (EDGE_COMPLETION now says to
# complete it, for any content on any edge); the boundary repair
# flat-filled every scanline whose two sides differed, extrapolating
# background over the first generated pixels and erasing exactly the
# continuation the model had painted; and subject protection kept the
# real subject opaque right to the rectangle, a razor edge against
# the softer generated layer.  So the repair now only rebuilds
# scanlines that correspond, and on the rest it keeps the model's
# pixels and removes just the measured boundary-line offset (the
# median line deviation of the corresponding scanlines, per column),
# while protection hands over to the generated layer across a narrow
# transition at the edge instead of ending in one pixel.  No content,
# colour or photo is special-cased anywhere in this.
#
# V5 (2.0.4, the ultrawide wall retest of 2026-12-18): the rectangle
# was STILL visible on plain and patterned walls -- fine real grain
# on one side, a smoother generated surface on the other, and a thin
# hard line between.  Two measured causes.  (1) Subject protection
# compared |photo - redraw| blurred AFTER the difference, so every
# edge of a periodic pattern the model redrew a few pixels out of
# register (beadboard grooves, dotted paper) stayed at full mismatch
# strength along the whole seam, protection pinned the photo opaque
# and the feather collapsed to the 10px transition: a hard seam on
# exactly the surfaces that show seams worst.  Protection now
# compares low-frequency content (both sides blurred BEFORE the
# difference): a shifted pattern has the same blurred tone as
# itself and feathers; a real subject difference is a large-area
# tone difference and still protects.  (2) The texture match
# measured the redraw INSIDE the rectangle against the photo, but
# the step the eye catches is between the photo's grain inside the
# edge and the generated band OUTSIDE it, which a sized-up
# generation leaves smoother even when the redraw measured fine.
# Each generated edge now gets its own band measurement and, when
# the outside really is softer, a local unsharp + grain treatment
# fading out over about a feather's depth (_match_boundary_texture).
# The feather itself also follows the frame's width on wide frames
# (_feather_px): a 3754-wide ultrawide seam blends over ~146px, not
# the 82 its short side alone would give.
SEAM_TONE_BAND_PX = 80      # inside the photo, at a 1080px short side
SEAM_CORRECTION_PX = 80     # outside it, same scale; cosine to nothing
SEAM_TONE_GAIN = (0.85, 1.18)
SEAM_TONE_OFFSET = 32.0
SEAM_TONE_MAX_MOVE = 40.0   # no value is moved further than this
SEAM_CORRECTION_MAX = 40.0
SEAM_CORRECTION_FULL = 36.0   # residual up to here is tone, corrected whole
SEAM_CORRECTION_NONE = 80.0   # beyond here it is a different thing, left alone
SEAM_REPAIR_GENERATION_PX = 3.5  # model/Lanczos boundary line, generation px
SEAM_REPAIR_SAME = 40.0       # edge vs clean background: same thing, ramp
SEAM_REPAIR_DIFFERENT = 90.0  # beyond here: keep the model's own pixels
SEAM_LINE_MAX = 48.0          # measured boundary-line offset, clamped
SEAM_SUBJECT_TRANSITION_PX = 10  # protected subject hands over, 1080 scale
SEAM_FEATHER_PX = 84        # at 1080px short side; ~150px on a 2160 file
SEAM_GAIN_SIGMA = 30        # local gain map; 60 at 2160, as proven 2026-12-09
SEAM_GAIN_CAP = (0.78, 1.28)
SEAM_QWEN_CORRECTION_PX = 300  # long outside decay; 80 left a visible band
SEAM_PROTECT_LO = 22.0      # blurred real-vs-redraw mismatch: background
SEAM_PROTECT_HI = 48.0      # beyond here the real subject stays opaque


def _median(values):
    ordered = sorted(values)
    middle = len(ordered) // 2
    if len(ordered) % 2:
        return float(ordered[middle])
    return (ordered[middle - 1] + ordered[middle]) / 2.0


def _pixels(image):
    """8-bit pixels from bytes, avoiding Pillow's deprecated accessor."""
    bands = len(image.getbands())
    data = image.tobytes()
    if bands == 1:
        return list(data)
    return list(zip(*(data[offset::bands] for offset in range(bands))))


def _rgb_pixels(image):
    return _pixels(image.convert("RGB"))


_GAIN_MAP_TABLES = {}


def _gain_map_tables(lo, hi):
    """Exact 8-bit pair lookups for the local gain map.

    The first table is the old capped gain arithmetic,
    ``((reference + 10) * 128) // (frame + 10)``; the second applies
    it as ``value * gain // 128``, clipped to a byte.  Integer division
    preserves the truncation of the removed Pillow expression API for
    every one of the 65,536 possible channel pairs.
    """
    key = (lo, hi)
    if key not in _GAIN_MAP_TABLES:
        gain = [max(lo, min(hi, ((reference + 10) * 128) // (frame + 10)))
                for frame in range(256) for reference in range(256)]
        apply_gain = [min(255, (value * gain_value) // 128)
                      for gain_value in range(256) for value in range(256)]
        _GAIN_MAP_TABLES[key] = (gain, apply_gain)
    return _GAIN_MAP_TABLES[key]


def _lookup_channel_pair(first, second, table):
    """Map two L channels through a 65,536-entry Pillow point table.

    Packing the bytes as ``first + 256 * second`` lets Pillow's
    documented I-to-L point lookup do the whole channel in C, with no
    numpy and no removed expression evaluator.  ``I;16`` is Pillow's
    explicit little-endian 16-bit raw mode, so this does not depend on
    the host byte order.
    """
    if first.size != second.size:
        raise ValueError("channel pair sizes do not match")
    packed = bytearray(first.width * first.height * 2)
    packed[0::2] = first.tobytes()
    packed[1::2] = second.tobytes()
    return Image.frombytes("I", first.size, bytes(packed),
                           "raw", "I;16").point(table, "L")


def _seam_scale(frame_size):
    """Seam widths follow the final file, so a direct 7680x2160 finish
    gets twice the correction depth of the 3754x1056 one it is sized
    from, and an iPhone file a little more than an ultrawide."""
    return max(0.5, min(2.5, min(frame_size) / 1080.0))


def _feather_px(frame_size, scale):
    """Feather width for a composite, in frame pixels.

    The historical rule is 84px at the seam scale (which follows the
    frame's SHORT side).  On a wide frame the seam is a long line
    the eye tracks across the whole picture, so the width follows
    the frame's width too: 2160px of width earns the base 84, the
    3754-wide ultrawide about 146, a 7680 file the capped 210.
    Portrait frames are unchanged -- their short-side scale already
    exceeds the width rule (iPhone 1320 wide: 1.22 against 0.61).
    """
    return max(12, round(SEAM_FEATHER_PX * max(
        scale, min(2.5, frame_size[0] / 2160.0))))


def _boundary_repair_px(from_size, to_size):
    """Boundary-line repair width in final pixels for a frame generated
    at ``from_size`` and sized to ``to_size``: the artefact is a few
    generation pixels wide, so it grows with the sizing."""
    scale = max(to_size[0] / from_size[0], to_size[1] / from_size[1])
    return max(4, min(16, math.ceil(SEAM_REPAIR_GENERATION_PX * scale)))


def _generated_edges(frame_size, placement):
    """Only the photo edges with generated background beyond them.  A
    fitted photo always touches the frame on at least one axis, and a
    bottom-anchored iPhone photo usually has just the top."""
    edges = []
    if placement.x > 0:
        edges.append("left")
    if placement.right < frame_size[0]:
        edges.append("right")
    if placement.y > 0:
        edges.append("top")
    if placement.bottom < frame_size[1]:
        edges.append("bottom")
    return tuple(edges)


def _seam_tone(frame, photo, placement, edges, scale):
    """(per-channel (gain, offset) or None, what was measured).

    None means the redraw did not correspond well enough to trust a
    fit -- the caller then leaves the generated tone alone and lets the
    boundary correction do what it safely can.
    """
    inset = round(8 * scale)   # past any boundary artefact of the redraw
    depth = round(SEAM_TONE_BAND_PX * scale)
    cell = max(4, round(10 * scale))
    pairs = []
    for edge in edges:
        along_photo = photo.height if edge in ("left", "right") else photo.width
        across = photo.width if edge in ("left", "right") else photo.height
        start = min(inset, max(0, (across - 1) // 4))
        if edge in ("left", "top"):
            lo, hi = start, min(across, start + depth)
        else:
            lo, hi = max(0, across - start - depth), across - start
        if hi <= lo:
            continue
        box = ((lo, 0, hi, along_photo) if edge in ("left", "right")
               else (0, lo, along_photo, hi))
        real = photo.crop(box)
        redrawn = frame.crop((placement.x + box[0], placement.y + box[1],
                              placement.x + box[2], placement.y + box[3]))
        # The same blur on both, then box averages: the redraw is softer
        # than the photo and its texture is out of register, and fitting
        # sharp pixels against soft ones inflates the gain.
        blur = ImageFilter.GaussianBlur(5 * scale)
        size = (max(1, round(real.width / cell)),
                max(1, round(real.height / cell)))
        pairs += list(zip(_rgb_pixels(redrawn.filter(blur).resize(size, Image.BOX)),
                          _rgb_pixels(real.filter(blur).resize(size, Image.BOX))))
    # Pairs far apart in any channel are the model having drawn something
    # else there, not a tone shift.
    kept = [(g, o) for g, o in pairs
            if max(abs(g[c] - o[c]) for c in range(3)) <= 64]
    measured = {"samples": len(pairs), "corresponding": len(kept)}
    if len(kept) < 40 or len(kept) < 0.35 * len(pairs):
        return None, measured
    coefficients = []
    for channel in range(3):
        xs = [g[channel] for g, _ in kept]
        ys = [o[channel] for _, o in kept]
        ordered = sorted(xs)
        spread = (ordered[min(len(ordered) - 1, 9 * len(ordered) // 10)]
                  - ordered[len(ordered) // 10])
        if spread < 32:
            # A band of plain wall or bedding says how much brighter the
            # photo is, but nothing trustworthy about contrast.
            gain, offset = 1.0, _median([y - x for x, y in zip(xs, ys)])
        else:
            gain, offset, weights = 1.0, 0.0, [1.0] * len(xs)
            for _ in range(8):   # reweighted fit; redrawn detail loses
                total = sum(weights)
                mean_x = sum(w * x for w, x in zip(weights, xs)) / total
                mean_y = sum(w * y for w, y in zip(weights, ys)) / total
                variance = sum(w * (x - mean_x) ** 2
                               for w, x in zip(weights, xs))
                if variance <= 0:
                    break
                gain = sum(w * (x - mean_x) * (y - mean_y)
                           for w, x, y in zip(weights, xs, ys)) / variance
                gain = max(SEAM_TONE_GAIN[0], min(SEAM_TONE_GAIN[1], gain))
                offset = mean_y - gain * mean_x
                residuals = [y - (gain * x + offset) for x, y in zip(xs, ys)]
                centre = _median(residuals)
                mad = _median([abs(r - centre) for r in residuals])
                # Bisquare, not Huber: a redrawn subject in the band is
                # not a noisy version of the tone line, it is off it, and
                # a third of a vote from it still bends the gain.
                limit = max(10.0, 3.0 * 1.4826 * mad)
                reweighted = [(1 - (r / limit) ** 2) ** 2
                              if abs(r) < limit else 0.0 for r in residuals]
                if sum(reweighted) < 20:
                    break
                weights = reweighted
            inliers = [y - gain * x for x, y, w in zip(xs, ys, weights)
                       if w > 0.3]
            offset = _median(inliers or [y - gain * x for x, y in zip(xs, ys)])
        offset = max(-SEAM_TONE_OFFSET, min(SEAM_TONE_OFFSET, offset))
        # A fit that lands no closer to the photo than doing nothing is
        # not a tone match, whatever the arithmetic said.
        if (_median([abs(y - (gain * x + offset)) for x, y in zip(xs, ys)])
                > _median([abs(y - x) for x, y in zip(xs, ys)]) + 0.5):
            gain, offset = 1.0, 0.0
        coefficients.append((gain, offset))
    measured.update({"gain": [round(g, 4) for g, _ in coefficients],
                     "offset": [round(o, 2) for _, o in coefficients]})
    return coefficients, measured


def _harmonise_edge(frame, photo, placement, edge, scale, repair_px=0,
                    inside_depth=0, decay_px=None):
    """Fade the low-frequency tone step out through the generated side
    of one edge, in place.  Bands only, never the whole frame, and the
    band stops at the photo's own span so corners are left to the tone
    match.  The generated tone is measured beyond the boundary-line
    repair band, so a dark model line at the rectangle cannot skew the
    residual it is about to be repaired out of."""
    p = placement
    depth = max(3, round(6 * scale))       # tone right at the seam
    decay = max(8, round((decay_px or SEAM_CORRECTION_PX) * scale))
    available = {"left": p.x, "right": frame.width - p.right,
                 "top": p.y, "bottom": frame.height - p.bottom}[edge]
    if available <= 0:
        return
    skip = repair_px if available >= repair_px + 2 else 0
    band = min(depth, available - skip)
    if edge == "left":
        inside = photo.crop((0, 0, min(depth, p.width), p.height))
        outside = frame.crop((p.x - skip - band, p.y, p.x - skip, p.bottom))
    elif edge == "right":
        inside = photo.crop((p.width - min(depth, p.width), 0, p.width, p.height))
        outside = frame.crop((p.right + skip, p.y,
                              p.right + skip + band, p.bottom))
    elif edge == "top":
        inside = photo.crop((0, 0, p.width, min(depth, p.height)))
        outside = frame.crop((p.x, p.y - skip - band, p.right, p.y - skip))
    else:
        inside = photo.crop((0, p.height - min(depth, p.height), p.width, p.height))
        outside = frame.crop((p.x, p.bottom + skip, p.right,
                              p.bottom + skip + band))
    vertical = edge in ("left", "right")
    length = p.height if vertical else p.width
    # Averaged across the seam and smoothed hard along it: stripes,
    # grain and a few pixels of misregistration cancel, the shade step
    # does not.  Scanlines where the two sides are different things (a
    # hand or hair at the crop) are masked out BEFORE smoothing and
    # filled from the nearest background scanline, so the subject can
    # neither steer the correction nor leave a smudge at its corners,
    # and the background in front of it is corrected like the rest.
    def profile(strip):
        size = (1, length) if vertical else (length, 1)
        return _rgb_pixels(strip.resize(size, Image.BOX))

    real, generated = profile(inside), profile(outside)
    residuals = [[float(real[i][c] - generated[i][c]) for c in range(3)]
                 for i in range(length)]
    # Validity is judged at the edge pixel itself, not the band average:
    # a band half hand, half bedding averages to a plausible tone and
    # would still smudge the corners.
    frame_px, photo_px = frame.load(), photo.load()
    def semantic(i):
        if edge == "left":
            a, b = photo_px[0, i], frame_px[p.x - 1 - skip, p.y + i]
        elif edge == "right":
            a, b = photo_px[p.width - 1, i], frame_px[p.right + skip, p.y + i]
        elif edge == "top":
            a, b = photo_px[i, 0], frame_px[p.x + i, p.y - 1 - skip]
        else:
            a, b = photo_px[i, p.height - 1], frame_px[p.x + i, p.bottom + skip]
        return max(abs(a[c] - b[c]) for c in range(3)) >= SEAM_CORRECTION_NONE

    masked = [semantic(i) or max(abs(v) for v in residuals[i])
              >= SEAM_CORRECTION_NONE for i in range(length)]
    valid = [i for i in range(length) if not masked[i]]
    if not valid:
        return
    # Smooth over valid scanlines only (a nearest-row fill would carry
    # that row's stripe phase into a blob beside the subject), then
    # interpolate the masked gaps between the smoothed background.
    radius = max(4, round(28 * scale))
    counts = [0.0]
    totals = [[0.0] for _ in range(3)]
    for i in range(length):
        counts.append(counts[-1] + (0 if masked[i] else 1))
        for c in range(3):
            totals[c].append(totals[c][-1]
                             + (0.0 if masked[i] else residuals[i][c]))
    smoothed = {}
    for i in valid:
        lo, hi = max(0, i - radius), min(length, i + radius + 1)
        n = counts[hi] - counts[lo]
        smoothed[i] = [(totals[c][hi] - totals[c][lo]) / n for c in range(3)]
    residuals = []
    for i in range(length):
        if i in smoothed:
            residuals.append(smoothed[i])
            continue
        before = max((k for k in valid if k < i), default=None)
        after = min((k for k in valid if k > i), default=None)
        if before is None:
            residuals.append(list(smoothed[after]))
        elif after is None:
            residuals.append(list(smoothed[before]))
        else:
            t = (i - before) / (after - before)
            residuals.append([smoothed[before][c]
                              + (smoothed[after][c] - smoothed[before][c]) * t
                              for c in range(3)])
    # Full at the seam, nothing at the far end, flat at both: no new
    # edge where the correction stops.  An extension narrower than the
    # decay keeps its correction to the frame edge instead of tapering
    # back to the model's tone in a few pixels.
    band = min(decay, available)
    weights = [0.5 * (1 + math.cos(math.pi * (d + 0.5) / decay))
               for d in range(band)]
    pixels = frame.load()
    for i in range(length):
        residual = residuals[i]
        worst = max(abs(v) for v in residual)
        trust = (1.0 if worst <= SEAM_CORRECTION_FULL else
                 (SEAM_CORRECTION_NONE - worst)
                 / (SEAM_CORRECTION_NONE - SEAM_CORRECTION_FULL))
        residual = [max(-SEAM_CORRECTION_MAX, min(SEAM_CORRECTION_MAX, v)) * trust
                    for v in residual]
        if not any(residual):
            continue
        if edge == "left":
            x, y, step = p.x - 1, p.y + i, (-1, 0)
        elif edge == "right":
            x, y, step = p.right, p.y + i, (1, 0)
        elif edge == "top":
            x, y, step = p.x + i, p.y - 1, (0, -1)
        else:
            x, y, step = p.x + i, p.bottom, (0, 1)
        for weight in weights:
            was = pixels[x, y]
            pixels[x, y] = tuple(
                max(0, min(255, round(was[c] + residual[c] * weight)))
                for c in range(3))
            x += step[0]
            y += step[1]
        if inside_depth:
            # The redraw INSIDE the edge gets the same correction, full
            # through the feather overlap and fading deeper in (where
            # the real photo is opaque anyway).  Correcting only the
            # outside manufactures a fresh tone step exactly at the
            # seam -- measured on the v3 prototype.
            span = p.width if vertical else p.height
            depth_in = min(inside_depth, span)
            fade = max(8, depth_in // 3)
            for d in range(depth_in):
                weight = (1.0 if d < depth_in - fade else
                          0.5 * (1 + math.cos(
                              math.pi * (d - (depth_in - fade)) / fade)))
                if edge == "left":
                    x, y = p.x + d, p.y + i
                elif edge == "right":
                    x, y = p.right - 1 - d, p.y + i
                elif edge == "top":
                    x, y = p.x + i, p.y + d
                else:
                    x, y = p.x + i, p.bottom - 1 - d
                was = pixels[x, y]
                pixels[x, y] = tuple(
                    max(0, min(255, round(was[c] + residual[c] * weight)))
                    for c in range(3))


def _seam_repair_weight(worst):
    """How much of a scanline the boundary repair may rebuild.

    Clean pixels on the two sides that are the same kind of thing
    (bedding against bedding, sky against sky) rebuild whole.  Sides
    that plainly differ -- anything the crop cut off, ending or
    turning inside the strip -- rebuild not at all: the model's own
    continuation stays.  Smoothstep between, so there is no mode edge
    along the seam.
    """
    if worst <= SEAM_REPAIR_SAME:
        return 1.0
    if worst >= SEAM_REPAIR_DIFFERENT:
        return 0.0
    t = (SEAM_REPAIR_DIFFERENT - worst) / (
        SEAM_REPAIR_DIFFERENT - SEAM_REPAIR_SAME)
    return t * t * (3 - 2 * t)


def _boundary_line_offsets(rows, strip):
    """The measured model/Lanczos line, per strip column and channel.

    On corresponding scanlines the ramp between the clean sides is
    what the strip should read, so ramp-minus-original there is the
    line itself (a dark or light offset, strongest at the rectangle).
    The median over those scanlines is robust against stripes, grain
    and detail, and it is the only thing removed from scanlines the
    repair may not rebuild -- a cut-off finger, chair leg or roofline
    keeps its painted shape and loses just the line drawn over it.
    Too few corresponding scanlines to measure from means no offset,
    never a guessed one.
    """
    offsets = {}
    for d in strip:
        samples = [[ramp[d][c] - original[d][c] for c in range(3)]
                   for weight, original, ramp in rows if weight >= 0.8]
        if len(samples) < 4:
            offsets[d] = (0.0, 0.0, 0.0)
        else:
            offsets[d] = tuple(
                max(-SEAM_LINE_MAX, min(SEAM_LINE_MAX,
                                        _median([v[c] for v in samples])))
                for c in range(3))
    return offsets


def _apply_boundary_repair(pixels, coord, rows, strip):
    """Rebuilt where the sides correspond, the model's own pixels
    (minus the measured line) where they do not, faded between.

    A rebuilt pixel is the tone ramp PLUS the scanline's own
    grain: the part of (original - ramp + line offset) that is
    not smooth along the strip.  The measured offset takes the
    line out of that difference first -- the line is the part
    that is the same on every corresponding scanline, which is
    exactly what the offset measures -- and a moving average
    along the strip takes out the row's own smooth tone
    deviation, which is the ramp's business.  What remains is
    the grain, and it is present at every repair weight, so a
    rebuilt row is no longer a smooth row.  Smooth rows
    alternating with textured kept rows at full texture
    amplitude were the dashed zipper on real sand (2.2.3,
    measured 4.3-5.2x on the real beach file): an alternation
    in the rows' base values, which grain added over the whole
    field afterwards (2.2.1) could not hide.  On a smooth
    redraw the difference is ~zero and the rebuilt row is the
    ramp as before, with the line in neither."""
    offsets = _boundary_line_offsets(rows, strip)
    window = max(5, len(strip) + 1)
    if window % 2 == 0:
        window += 1
    half = window // 2
    for i, (weight, original, ramp) in enumerate(rows):
        raw = {d: tuple(original[d][c] - ramp[d][c] + offsets[d][c]
                        for c in range(3)) for d in strip}
        texture = {}
        for j, d in enumerate(strip):
            lo = strip[max(0, j - half)]
            hi = strip[min(len(strip) - 1, j + half)]
            span = [raw[k] for k in strip if lo <= k <= hi]
            texture[d] = tuple(
                raw[d][c] - sum(px[c] for px in span) / len(span)
                for c in range(3))
        for d in strip:
            pixels[coord(i, d)] = tuple(
                max(0, min(255, round(
                    weight * (ramp[d][c] + texture[d][c])
                    + (1 - weight) * (original[d][c] + offsets[d][c]))))
                for c in range(3))


def _repair_boundary_line(frame, photo, placement, edge, repair_px):
    """Rebuild the first few generated pixels of one edge, in place.

    Removes the thin dark/light rectangle line a whole-frame model (and
    Lanczos ringing at its rectangle) can leave exactly where the photo
    ends -- the line tone matching alone left on the 2026-12-14 retest.
    Scanline by scanline, so each row of striped bedding keeps its own
    tone: a short ramp from the photo edge to the clean generated pixels
    beyond the line where the two are the same kind of thing.  Where
    they are not -- anything cut off at the crop, ending or turning in
    the strip -- the generated pixels stay exactly as painted, minus
    the measured line offset, so a continuation is never erased or
    smeared into the background.  Only the photo's own span is
    touched, never corners, never the photo.
    """
    p = placement
    available = {"left": p.x, "right": frame.width - p.right,
                 "top": p.y, "bottom": frame.height - p.bottom}[edge]
    if available <= 0 or repair_px <= 0:
        return 0
    vertical = edge in ("left", "right")
    length = p.height if vertical else p.width
    frame_px, photo_px = frame.load(), photo.load()

    def inside(i):
        if edge == "left":
            return photo_px[0, i]
        if edge == "right":
            return photo_px[p.width - 1, i]
        if edge == "top":
            return photo_px[i, 0]
        return photo_px[i, p.height - 1]

    def coord(i, d):
        if edge == "left":
            return p.x - 1 - d, p.y + i
        if edge == "right":
            return p.right + d, p.y + i
        if edge == "top":
            return p.x + i, p.y - 1 - d
        return p.x + i, p.bottom + d

    if available == 1:
        # A one-pixel extension has no clean side to measure; extending
        # the photo edge is the only line-free answer.
        for i in range(length):
            frame_px[coord(i, 0)] = inside(i)
        return 1
    width = min(repair_px, available - 1)
    strip = list(range(width))
    rows = []
    for i in range(length):
        edge_px = inside(i)
        clean = frame_px[coord(i, width)]
        worst = max(abs(edge_px[c] - clean[c]) for c in range(3))
        rows.append((_seam_repair_weight(worst),
                     {d: frame_px[coord(i, d)] for d in strip},
                     {d: tuple(edge_px[c] + (clean[c] - edge_px[c])
                               * (d + 1) / (width + 1) for c in range(3))
                      for d in strip}))
    _apply_boundary_repair(frame_px, coord, rows, strip)
    return width


def _local_gain_map(frame, photo, placement, scale):
    """panhead2016's proven 2026-12-09 local tone match, adapted.

    Per-channel blurred gain map: the frame with the real photo pasted
    in, blurred hard, divided by the frame alone blurred the same way,
    capped 0.78-1.28 and applied to the whole frame.  A global fit
    cannot follow tone that drifts across a room (pale bedding one way,
    dark headboard another); this map does, locally, and returns to 1
    far from the photo.  Sigma 60 at a 2160px file, scaled here.
    """
    sigma = max(8.0, SEAM_GAIN_SIGMA * scale)
    reference = frame.copy()
    reference.paste(photo, (placement.x, placement.y))
    blur = ImageFilter.GaussianBlur(sigma)
    blurred_frame = frame.filter(blur)
    blurred_ref = reference.filter(blur)
    lo, hi = (round(SEAM_GAIN_CAP[0] * 128), round(SEAM_GAIN_CAP[1] * 128))
    gain_table, apply_table = _gain_map_tables(lo, hi)
    channels = []
    for ref_c, frame_c, original in zip(blurred_ref.split(),
                                        blurred_frame.split(),
                                        frame.split()):
        gain = _lookup_channel_pair(ref_c, frame_c, gain_table)
        channels.append(_lookup_channel_pair(original, gain, apply_table))
    return Image.merge("RGB", channels), {"sigma_px": round(sigma, 1),
                                          "gain_cap": list(SEAM_GAIN_CAP)}


def _repair_boundary_across(frame, placement, edge, repair_px):
    """Rebuild the boundary strip of the GENERATED layer, both sides.

    The model/Lanczos line sits in the redraw inside the rectangle as
    well as the background outside it, and a feather would show either
    half.  Scanline by scanline: a ramp between the clean generated
    pixels on each side where they are the same kind of thing.  Where
    they are not -- anything cut off at the crop, ending or turning in
    the strip -- the generated layer stays exactly as painted, minus
    the measured line offset: flat-filling those rows with each side
    extrapolated was what cut the 2026-12-15 fingertips off flat.
    """
    p = placement
    available = {"left": p.x, "right": frame.width - p.right,
                 "top": p.y, "bottom": frame.height - p.bottom}[edge]
    vertical = edge in ("left", "right")
    span = p.width if vertical else p.height
    length = p.height if vertical else p.width
    if available <= 0 or repair_px <= 0 or span <= 2:
        return 0
    out_w = min(repair_px, available)
    in_w = min(repair_px, span - 1)
    pixels = frame.load()

    def coord(i, d):
        """d<0 inside the photo rectangle, d>=0 generated outside."""
        if edge == "right":
            return p.right + d, p.y + i
        if edge == "left":
            return p.x - 1 - d, p.y + i
        if edge == "bottom":
            return p.x + i, p.bottom + d
        return p.x + i, p.y - 1 - d

    strip = list(range(-in_w, out_w))
    rows = []
    for i in range(length):
        inside = pixels[coord(i, -in_w - 1)]
        outside = (pixels[coord(i, out_w)] if available > out_w
                   else pixels[coord(i, available - 1)])
        worst = max(abs(inside[c] - outside[c]) for c in range(3))
        rows.append((_seam_repair_weight(worst),
                     {d: pixels[coord(i, d)] for d in strip},
                     {d: tuple(inside[c] + (outside[c] - inside[c])
                               * (d + in_w + 1) / (in_w + out_w + 1)
                               for c in range(3)) for d in strip}))
    _apply_boundary_repair(pixels, coord, rows, strip)
    return max(in_w, out_w)


def _texture_energy(image):
    """Mean fine-detail energy: luminance minus its 1px blur.  Grain
    and fine stripes register; broad tone and soft shapes mostly do
    not."""
    grey = image.convert("L")
    detail = ImageChops.difference(grey, grey.filter(
        ImageFilter.GaussianBlur(1.0)))
    hist = detail.histogram()
    return sum(v * n for v, n in enumerate(hist)) / max(1, sum(hist))


def _match_generated_texture(frame, photo, placement, scale):
    """Bring a soft, sized-up generated layer up toward the photo.

    Measured, not assumed: only when the redraw's fine detail really
    is well under the photo's does it get an unsharp pass (stripe and
    fold contrast back) plus fine monochrome grain at the missing
    energy.  A generated layer already as sharp as the photo is left
    exactly alone.  This is what stops the feather band reading as a
    smooth strip beside a grainy photo.
    """
    redraw = frame.crop((placement.x, placement.y,
                         placement.right, placement.bottom))
    photo_hf = _texture_energy(photo)
    redraw_hf = _texture_energy(redraw)
    deficit = photo_hf - redraw_hf
    info = {"photo_detail": round(photo_hf, 2),
            "redraw_detail": round(redraw_hf, 2),
            "unsharp_percent": 0, "grain_sigma": 0.0}
    if deficit <= 0.8:
        return frame, info
    percent = int(min(95, 35 + deficit * 15))
    frame = frame.filter(ImageFilter.UnsharpMask(
        radius=max(1.2, 2.2 * scale), percent=percent, threshold=3))
    sigma = min(5.0, deficit * 1.05)
    grain = Image.effect_noise(frame.size, sigma)
    frame = ImageChops.add(frame, grain.convert("RGB"), 1.0, -128)
    info.update(unsharp_percent=percent, grain_sigma=round(sigma, 2))
    return frame, info


def _match_boundary_texture(frame, photo, placement, edges, scale,
                            feather, symmetric=False):
    """Bring the generated band beside each seam up to the photo.

    The v3/v4 texture match measures the model's redraw of the photo
    (inside the rectangle) against the photo, and treats the whole
    frame at once.  But the step the eye catches at a composite
    boundary is between the photo's own grain just inside the edge
    and the GENERATED band just outside it -- a band that interior
    measurement never looks at, and that a sized-up generation
    leaves smoother than the photo even when the redraw inside
    measured fine (the ultrawide wall slice of 2026-12-18: fine real
    grain one side, smooth generated surface the other, one hard
    line between).  So, per generated edge: measure fine-detail
    energy in the photo band inside the edge and the generated band
    outside it, and only when the outside really is softer, unsharp
    it and add fine grain there -- full strength at the edge, fading
    to nothing about a feather beyond it, so texture ramps across
    the boundary instead of stepping at it.  The photo rectangle
    itself is never touched; the interior stays the photo's own
    pixels, and the paste that follows is unchanged.
    """
    info = {}
    # A stage join (symmetric) gets twice the depth: the band the eye
    # reads on fine grain is wider than a feather, and the fade must
    # be gradual enough not to move the step outward.
    depth_max = max(int(feather), round(140 * scale))
    if symmetric:
        depth_max *= 2
    for edge in edges:
        p = placement
        if edge == "left":
            out_box = (max(0, p.x - depth_max), p.y, p.x, p.bottom)
            in_box = (0, 0, min(depth_max, p.width), p.height)
        elif edge == "right":
            out_box = (p.right, p.y,
                       min(frame.width, p.right + depth_max), p.bottom)
            in_box = (max(0, p.width - depth_max), 0, p.width, p.height)
        elif edge == "top":
            out_box = (p.x, max(0, p.y - depth_max), p.right, p.y)
            in_box = (0, 0, p.width, min(depth_max, p.height))
        else:
            out_box = (p.x, p.bottom, p.right,
                       min(frame.height, p.bottom + depth_max))
            in_box = (0, max(0, p.height - depth_max), p.width, p.height)
        if out_box[2] <= out_box[0] or out_box[3] <= out_box[1]:
            continue
        band_out = frame.crop(out_box)
        band_in = photo.crop(in_box)
        vertical = edge in ("left", "right")
        depth = band_out.width if vertical else band_out.height
        e_in = _texture_energy(band_in)
        e_out = _texture_energy(band_out)
        deficit = e_in - e_out
        entry = {"photo_detail": round(e_in, 2),
                 "generated_detail": round(e_out, 2),
                 "unsharp_percent": 0, "grain_sigma": 0.0,
                 "soften_share": 0.0,
                 "depth_px": depth}
        info[edge] = entry
        if symmetric and -deficit > 0.8:
            # Stage-join excess (2.1.1): the previous stage was
            # generated at the same megapixels on a smaller rectangle
            # and resized down into this frame, so its grain lands
            # finer and weaker than the new stage's native grain
            # outside the join.  On fine uniform texture (sand) that
            # step is the visible vertical band -- measured on the
            # 2026-12-19 beach ultrawides at about 4.6 energy inside
            # the known region against 6.0 outside, and the old code
            # only ever ADDED texture, so excess was never treated.
            # Soften the generated band's fine detail toward the
            # known side: blend with a lightly blurred copy,
            # calibrated on the band itself so it lands on the
            # inside energy, not under it, then the same fade.
            blurred = band_out.filter(ImageFilter.GaussianBlur(
                max(0.8, 1.1 * scale)))
            e_blurred = _texture_energy(blurred)
            if e_blurred < e_out:
                share = max(0.0, min(1.0,
                    (e_out - e_in) / (e_out - e_blurred)))
                treated = Image.blend(band_out, blurred, share)
                half = max(1, depth // 2)
                ramp = [255 if d < half else round(
                    255 * 0.5 * (1 + math.cos(
                        math.pi * (d - half) / half)))
                    for d in range(depth)]
                if edge in ("left", "top"):
                    ramp = ramp[::-1]
                if vertical:
                    strip = Image.new("L", (depth, 1))
                    strip.putdata(ramp)
                    fade = strip.resize(band_out.size)
                else:
                    strip = Image.new("L", (1, depth))
                    strip.putdata(ramp)
                    fade = strip.resize(band_out.size)
                frame.paste(treated, (out_box[0], out_box[1]), fade)
                entry["soften_share"] = round(share, 3)
            continue
        if deficit <= 0.8:
            continue
        percent = int(min(95, 35 + deficit * 15))
        sigma = min(5.0, deficit * 1.05)
        treated = band_out.filter(ImageFilter.UnsharpMask(
            radius=max(1.2, 2.2 * scale), percent=percent, threshold=3))
        if sigma > 0:
            grain = Image.effect_noise(band_out.size, sigma)
            treated = ImageChops.add(treated, grain.convert("RGB"),
                                     1.0, -128)
        # Calibrate against the band itself: the unsharp/grain
        # recipe comes from the whole-frame match, and applied to
        # one band at full strength it can overshoot -- a band more
        # textured than the photo is the same visible step with the
        # sign flipped.  Blend the treatment back toward the
        # untreated band by the measured overshoot, so the band
        # lands on the photo's energy, not past it.
        e_treated = _texture_energy(treated)
        if e_treated > e_in and e_treated > e_out:
            share = (e_in - e_out) / (e_treated - e_out)
            treated = Image.blend(band_out, treated,
                                  max(0.0, min(1.0, share)))
        # Fade: full strength for the first half of the band (the
        # part beside the seam, where the step would show), then a
        # cosine falloff to nothing at the band's far edge, so the
        # treatment itself has no edge to see.
        half = max(1, depth // 2)
        ramp = [255 if d < half else round(
            255 * 0.5 * (1 + math.cos(math.pi * (d - half) / half)))
            for d in range(depth)]
        if edge in ("left", "top"):
            ramp = ramp[::-1]
        if vertical:
            strip = Image.new("L", (depth, 1))
            strip.putdata(ramp)
            fade = strip.resize(band_out.size)
        else:
            strip = Image.new("L", (1, depth))
            strip.putdata(ramp)
            fade = strip.resize(band_out.size)
        frame.paste(treated, (out_box[0], out_box[1]), fade)
        entry.update(unsharp_percent=percent,
                     grain_sigma=round(sigma, 2))
    return frame, info


FIELD_GRAIN_FLOOR = 1.1      # photo residual sigma: below, "smooth"
FIELD_GRAIN_TOL = 0.35       # per-channel sigma slack before treating
FIELD_GRAIN_MAX_ADD = 12.0   # synthesized residual sigma cap
FIELD_GRAIN_SOFTEN_MAX = 0.85
FIELD_GRAIN_STRUCTURE_MAX = 1.6  # field coarse/fine balance: above,
                                 # the field MIGHT be scene structure
FIELD_GRAIN_STRUCTURE_COARSE_REL = 0.40  # ...but only if its coarse
                                 # energy rivals the photo's own


def _hist_sigma(hist):
    """Gaussian sigma from a |residual| histogram's median (robust:
    half the pixels sit below it, so edges and subject detail cannot
    inflate it the way a mean would)."""
    total = sum(hist)
    if not total:
        return 0.0
    cum = 0
    for value, count in enumerate(hist):
        cum += count
        if cum * 2 >= total:
            return value * 1.4826
    return 0.0


def _residual_hist(channel, radius):
    return ImageChops.difference(
        channel, channel.filter(ImageFilter.GaussianBlur(radius))
    ).histogram()


def _grain_signature(image):
    """Per-channel (fine, coarse) grain sigmas: the residual against
    a 1px blur catches the grain itself; against a 3px blur, how
    much of it lives at a coarser scale.  The pair is the grain's
    signature -- energy AND scale."""
    return [(_hist_sigma(_residual_hist(ch, 1.0)),
             _hist_sigma(_residual_hist(ch, 3.0)))
            for ch in image.convert("RGB").split()]


def _field_signature(frame, placement):
    """The grain signature of the generated field only: residual
    histograms pooled over the rectangles outside the placement, so
    the photo rectangle never contaminates the field's own measure."""
    p = placement
    rects = []
    if p.x > 0:
        rects.append((0, 0, p.x, frame.height))
    if p.right < frame.width:
        rects.append((p.right, 0, frame.width, frame.height))
    if p.y > 0:
        rects.append((p.x, 0, p.right, p.y))
    if p.bottom < frame.height:
        rects.append((p.x, p.bottom, p.right, frame.height))
    signature = []
    for ch in frame.convert("RGB").split():
        row = []
        for radius in (1.0, 3.0):
            hist = [0] * 256
            for rect in rects:
                crop = ch.crop(rect)
                pooled = _residual_hist(crop, radius)
                hist = [a + b for a, b in zip(hist, pooled)]
            row.append(_hist_sigma(hist))
        signature.append(tuple(row))
    return signature


def _field_mask(size, placement, depth, inner=0):
    """0 over the photo rectangle, ramping to full over ``depth`` px
    into the generated field, full beyond -- so the field treatment
    has no edge of its own where it meets the boundary band.
    ``inner`` holds the mask at 0 for that many extra pixels out:
    the soften direction uses it to stay out of the boundary band,
    whose own match is calibrated on the band itself."""
    mask = Image.new("L", size, 255)
    mask.paste(0, (max(0, placement.x - inner),
                   max(0, placement.y - inner),
                   min(size[0], placement.right + inner),
                   min(size[1], placement.bottom + inner)))
    mask = mask.filter(ImageFilter.GaussianBlur(max(4.0, depth / 2.0)))
    mask.paste(0, (max(0, placement.x - inner),
                   max(0, placement.y - inner),
                   min(size[0], placement.right + inner),
                   min(size[1], placement.bottom + inner)))
    return mask


def _match_field_grain(frame, photo, placement, edges, scale,
                       band_depth=0):
    """Match the WHOLE generated field's grain to the photo's.

    The boundary texture match treats a band beside each seam, but
    on a wide frame most of the generated field sits far beyond that
    band with the model's own smoother (or coarser) grain, and the
    eye reads the photo rectangle against the whole field at once:
    the rectangle shows through even with a perfect seam (the
    2026-12-19 beach ultrawide -- the MOSS run was "VERY close",
    its only flaw the grain step between speckled photo sand and
    smooth generated sand).  So measure the photo's grain signature
    (residual energy and scale, per channel, robust medians) and
    the field's own, then bring the field to the photo: synthesize
    grain at the photo's scale for the missing energy, or soften
    the field toward it when the field is the grainier side.
    Applied through a mask that is zero over the photo rectangle
    and ramps up into the field, so only generated pixels ever
    change and the photo composited afterwards stays byte-exact.
    A smooth photo has no grain to match and the field is left
    exactly alone, and so is a field whose texture is scene
    structure (stripes, folds, architecture the model redrew):
    structure is not grain, and noise injected over it would be
    pure error -- the gate below reads the field's own coarse/fine
    balance and only treats a field that is empty or noise-like.
    The same step is what heals the dotted stage joins: the seam
    repair's rebuilt rows are flat ramps, and on speckled texture
    its per-scanline weights flip row to row, so the strip read as
    a dashed zipper of flat and textured rows; with the photo's
    grain imposed across the strip and the field alike, the
    rebuilt rows carry grain like everything around them.
    """
    info = {"applied": False,
            "photo_sigma": None, "field_sigma": None,
            "added_sigma": [0.0, 0.0, 0.0],
            "soften_share": [0.0, 0.0, 0.0],
            "skipped": None}
    if not edges:
        info["skipped"] = "no generated field"
        return frame, info
    photo_sig = _grain_signature(photo)
    field_sig = _field_signature(frame, placement)
    info["photo_sigma"] = [round(s[0], 2) for s in photo_sig]
    info["field_sigma"] = [round(s[0], 2) for s in field_sig]
    photo_mean = sum(s[0] for s in photo_sig) / 3.0
    if photo_mean < FIELD_GRAIN_FLOOR:
        info["skipped"] = "photo region is smooth; no grain to match"
        return frame, info
    # Structure gate: a field whose texture lives at the coarse
    # scale while its fine scale is empty (or far weaker) is a
    # redrawn scene -- stripes, folds, walls -- not a grain field.
    # Noise, empty or not, keeps a coarse/fine balance near the
    # measured noise range (~1.1-1.35); a blurred scene's balance
    # runs far higher.  Only empty or noise-like fields are treated.
    #
    # 2.2.3: the balance alone is not enough evidence.  Blur eats
    # the fine scale first, so a merely SOFT field -- an upscaled
    # or defocused generation, MOSS's beach field the measured
    # case (fine 1.48, coarse 2.97, balance 2.0) -- reads exactly
    # like structure by ratio while carrying a fraction of the
    # photo's energy.  What separates it from a drawn pattern is
    # the coarse scale: a pattern is strong where the scene is
    # strong, so the skip now also requires the field's coarse
    # energy to rival the photo's own (MOSS's field: 0.21x the
    # photo's coarse sigma; a faithful redraw of striped bedding:
    # 0.67x, and it stays skipped).  A fine-scale share clause
    # was tried and measured out: a structured redraw keeps half
    # the photo's fine energy too (0.50 share on the bedding
    # fixture), so fine share cannot tell the two apart and only
    # the coarse share is used.  A soft field fails the coarse
    # test and is treated: under-textured is what grain matching
    # is for.
    field_fine = sum(s[0] for s in field_sig) / 3.0
    field_coarse = sum(s[1] for s in field_sig) / 3.0
    photo_coarse = sum(s[1] for s in photo_sig) / 3.0
    if field_fine <= 0.05:
        # No fine scale at all: an empty field is grain waiting
        # to happen, but real coarse energy with no fine scale
        # is a drawn pattern (the striped-bedding shape).
        noise_like = field_coarse < 0.5
    else:
        noise_like = (
            field_coarse / field_fine <= FIELD_GRAIN_STRUCTURE_MAX
            or field_coarse < (FIELD_GRAIN_STRUCTURE_COARSE_REL
                               * photo_coarse))
    if not noise_like:
        info["skipped"] = ("generated field carries scene structure, "
                           "not grain; left alone")
        return frame, info
    # The photo grain's scale, from its coarse/fine ratio, picks the
    # blur the synthesized grain is shaped with.
    fine = sum(s[0] for s in photo_sig)
    coarse = sum(s[1] for s in photo_sig)
    ratio = coarse / fine if fine else 1.0
    synth_radius = max(0.0, min(2.5, (ratio - 1.12) * 2.2))
    depth = max(24, round(120 * scale))
    mask = _field_mask(frame.size, placement, depth)
    # The soften direction gets a second mask that stays out of
    # the boundary band on stage-join composites (the only ones
    # whose band match softens): that match softens its band with
    # a share calibrated on the band itself, and a second, cruder
    # whole-field soften over the same pixels measurably undid it
    # (the 2.1.1 join step went back up).  Beyond the band the
    # field soften is the only treatment, so it owns everything
    # from there out.  On ordinary composites the band match never
    # softens, so the field soften uses the plain mask throughout.
    soften_mask = (_field_mask(frame.size, placement, depth,
                               inner=band_depth)
                   if band_depth else mask)
    noise = None
    noise_sigma = 0.0
    blurred_channels = None
    blurred_sig = None
    channels = list(frame.convert("RGB").split())
    treated = []
    changed = False
    for idx in range(3):
        sp = photo_sig[idx][0]
        sf = field_sig[idx][0]
        ch = channels[idx]
        if abs(sp - sf) <= max(FIELD_GRAIN_TOL, 0.12 * sp):
            treated.append(ch)
            continue
        if sp > sf:
            if noise is None:
                noise = Image.effect_noise(frame.size, 32.0)
                if synth_radius > 0.05:
                    noise = noise.filter(
                        ImageFilter.GaussianBlur(synth_radius))
                noise_sigma = _hist_sigma(_residual_hist(noise, 1.0))
            if noise_sigma <= 0:
                treated.append(ch)
                continue
            add = min(FIELD_GRAIN_MAX_ADD,
                      math.sqrt(sp * sp - sf * sf))
            gain = add / noise_sigma
            lut = [max(0, min(255, round(128 + (v - 128) * gain)))
                   for v in range(256)]
            grain = noise.point(lut)
            # add(ch, grain, 1.0, -128) is ch + (grain - 128): the
            # photo's missing grain energy, this channel's share.
            new_ch = ImageChops.add(ch, grain, 1.0, -128)
            treated.append(Image.composite(new_ch, ch, mask))
            info["added_sigma"][idx] = round(add, 2)
            changed = True
        else:
            if blurred_channels is None:
                blurred_frame = frame.filter(ImageFilter.GaussianBlur(
                    max(1.0, synth_radius + 0.6)))
                blurred_channels = list(blurred_frame.split())
                blurred_sig = _field_signature(blurred_frame, placement)
            sb = blurred_sig[idx][0]
            if sb >= sf:
                treated.append(ch)
                continue
            share = max(0.0, min(FIELD_GRAIN_SOFTEN_MAX,
                                 (sf - sp) / (sf - sb)))
            soft = Image.blend(ch, blurred_channels[idx], share)
            treated.append(Image.composite(soft, ch, soften_mask))
            info["soften_share"][idx] = round(share, 3)
            changed = True
    if not changed:
        info["skipped"] = "field grain already matches the photo"
        return frame, info
    info["applied"] = True
    return Image.merge("RGB", treated), info


def _edge_distance_mask(photo, placement, edges, depth):
    """0 at each generated edge, smoothstep to 255 ``depth`` pixels in,
    min across edges so corners agree."""
    p = placement
    mask = Image.new("L", photo.size, 255)
    for edge in edges:
        span = p.width if edge in ("left", "right") else p.height
        width = min(depth, span)
        ramp = []
        for d in range(width):
            t = min(1.0, (d + 1) / depth)
            ramp.append(round(255 * t * t * (3 - 2 * t)))
        edge_mask = Image.new("L", photo.size, 255)
        if edge in ("left", "right"):
            strip = Image.new("L", (width, 1))
            strip.putdata(ramp if edge == "left" else ramp[::-1])
            edge_mask.paste(strip.resize((width, p.height)),
                            (0 if edge == "left" else p.width - width, 0))
        else:
            strip = Image.new("L", (1, width))
            strip.putdata(ramp if edge == "top" else ramp[::-1])
            edge_mask.paste(strip.resize((p.width, width)),
                            (0, 0 if edge == "top" else p.height - width))
        mask = ImageChops.darker(mask, edge_mask)
    return mask


def _seam_mask(frame, photo, placement, edges, feather, scale):
    """(wide smooth feather with the real subject protected, transition).

    Alpha rises on a smoothstep from each generated edge.  A
    real-vs-redraw mismatch map then raises it: bedding, wall and sky
    correspond and feather fully; anything the model redrew differently
    stays opaque, so there is no ghost or double subject.  The map is
    dilated and blurred, so protection has soft borders of its own
    and cannot wobble pixel to pixel along the seam.

    V5 (2.0.4): the mismatch is measured on LOW-FREQUENCY content --
    both sides blurred before the difference, not the difference
    blurred after.  Blurring |photo - redraw| keeps every misregistered
    edge at full strength, so a periodic pattern the model redrew a
    few pixels out of register (beadboard grooves, dotted paper, any
    regular texture) read as "a different thing" along the whole
    edge, protection pinned the photo opaque, and the feather
    collapsed to the narrow edge transition -- a hard seam with a
    thin line, on exactly the plain/patterned surfaces that show
    seams worst.  A pattern shifted a few pixels has the same
    blurred tone as itself, so it now feathers like the plain
    background it is; a genuine subject difference is a large-area
    tone difference and survives the blur at full strength.

    Protection itself is capped by a narrow transition at the edge:
    opaque right to the rectangle was a razor cut against the softer
    generated layer whenever the crop had cut something off, whatever
    it was.  Across the last few pixels the real subject hands over
    to the generated layer -- its continuation, tone- and
    texture-matched -- and is whole again inside the transition, so a
    subject near the edge, or one the model failed to continue, is
    softened at the very edge only, never dissolved.
    """
    p = placement
    mask = _edge_distance_mask(photo, p, edges, feather)
    redraw = frame.crop((p.x, p.y, p.right, p.bottom))
    blur = ImageFilter.GaussianBlur(max(2.0, 4 * scale))
    diff = ImageChops.difference(photo.filter(blur), redraw.filter(blur))
    red, green, blue = diff.split()
    mismatch = ImageChops.lighter(ImageChops.lighter(red, green), blue)
    mismatch = mismatch.filter(ImageFilter.GaussianBlur(
        max(1.5, 2 * scale)))
    lut = []
    for v in range(256):
        if v <= SEAM_PROTECT_LO:
            lut.append(0)
        elif v >= SEAM_PROTECT_HI:
            lut.append(255)
        else:
            t = (v - SEAM_PROTECT_LO) / (SEAM_PROTECT_HI - SEAM_PROTECT_LO)
            lut.append(round(255 * t * t * (3 - 2 * t)))
    protect = mismatch.point(lut)
    protect = protect.filter(ImageFilter.MaxFilter(9)).filter(
        ImageFilter.GaussianBlur(max(1.5, 3 * scale)))
    transition = min(feather, max(
        4, round(SEAM_SUBJECT_TRANSITION_PX * scale)))
    protect = ImageChops.darker(
        protect, _edge_distance_mask(photo, p, edges, transition))
    return ImageChops.lighter(mask, protect), transition


def composite_photo_back(frame, photo, placement, interior_redrawn=False,
                         repair_px=None, seam_scale=None,
                         redraw_allowed=True, cancel_event=None,
                         join_texture=False):
    """Generated frame plus the whole real photo, with no rectangle.

    Returns (image, treatment) for the sidecar, so a result says what
    was measured and moved.  ``interior_redrawn`` is Qwen: the frame
    holds the model's copy of the photo, so the v3 seam runs -- global
    tone fit, local blurred gain map, boundary correction on both
    sides of each edge, boundary line repaired across it, generated
    texture matched to the photo, then the whole uncropped photo
    through a wide subject-protected feather (pixel-exact beyond it).
    If the redraw does not correspond to the photo, that is refused
    and the hard composite kept.  FLUX's frame holds the original
    pixels inside the rectangle -- there is no second layer to feather
    against -- so it keeps the generated-side correction and repair.
    """
    frame = flatten_on_white(frame)[0].copy()
    photo = flatten_on_white(photo)[0]
    edges = _generated_edges(frame.size, placement)
    # Generation keeps the capped historical scale byte-for-byte; a
    # state upscale passes min(target)/1080 uncapped explicitly.
    scale = _seam_scale(frame.size) if seam_scale is None else float(seam_scale)
    _check_cancelled(cancel_event)
    if repair_px is None:
        repair_px = max(3, round(5 * scale))
    treatment = {
        "method": "generated side only: low-frequency boundary "
                  "correction fading out through the generated "
                  "background, then a narrow boundary-line repair; "
                  "original photo pasted whole and pixel-exact at the "
                  "generation rectangle",
        "generated_edges": list(edges),
        "interior_feather_px": 0,
        "correction_depth_px": (max(8, round(SEAM_CORRECTION_PX * scale))
                                if edges else 0),
        "boundary_repair_px": repair_px if edges else 0,
        "tone_match": None,
        "local_gain": None,
        "texture_match": None,
        "boundary_texture": None,
        "field_grain": None,
    }
    coefficients = None
    if edges and interior_redrawn and not redraw_allowed:
        treatment["tone_match"] = {
            "applied": False,
            "refused": "the generation-time redraw did not correspond "
                       "to the photo; that refusal is sticky, so local "
                       "gain, texture match and feather stay refused"}
    elif edges and interior_redrawn:
        coefficients, measured = _seam_tone(frame, photo, placement,
                                            edges, scale)
        treatment["tone_match"] = dict(
            measured, applied=coefficients is not None,
            refused=None if coefficients else
            "redraw did not correspond to the photo in the edge bands; "
            "local gain, texture match and feather refused too")
        if coefficients:
            lut = []
            for gain, offset in coefficients:
                for value in range(256):
                    move = max(-SEAM_TONE_MAX_MOVE,
                               min(SEAM_TONE_MAX_MOVE,
                                   gain * value + offset - value))
                    lut.append(max(0, min(255, round(value + move))))
            frame = frame.point(lut)
    if edges and interior_redrawn and coefficients:
        # V3/V4, feather widened for wide frames in V5.  Feather never
        # eats more than a third of the photo on an axis that has
        # generated edges, however small the source.
        feather = _feather_px(frame.size, scale)
        spans = [placement.width if e in ("left", "right")
                 else placement.height for e in edges]
        feather = min(feather, max(8, min(spans) // 3))
        frame, treatment["local_gain"] = _local_gain_map(
            frame, photo, placement, scale)
        for edge in edges:
            _check_cancelled(cancel_event)
            _harmonise_edge(frame, photo, placement, edge, scale,
                            repair_px,
                            inside_depth=feather + round(60 * scale),
                            decay_px=SEAM_QWEN_CORRECTION_PX)
        for edge in edges:
            _check_cancelled(cancel_event)
            _repair_boundary_across(frame, placement, edge, repair_px)
        _check_cancelled(cancel_event)
        # Mask before texture work, so added grain cannot register as
        # subject mismatch; texture after, so the layer the feather
        # reveals already carries the photo's grain and contrast.
        mask, transition = _seam_mask(frame, photo, placement, edges,
                                      feather, scale)
        frame, treatment["texture_match"] = _match_generated_texture(
            frame, photo, placement, scale)
        frame, treatment["boundary_texture"] = _match_boundary_texture(
            frame, photo, placement, edges, scale, feather,
            symmetric=join_texture)
        frame, treatment["field_grain"] = _match_field_grain(
            frame, photo, placement, edges, scale,
            band_depth=(max(int(feather), round(140 * scale)) * 2
                        if join_texture else 0))
        frame.paste(photo, (placement.x, placement.y), mask)
        treatment.update(
            method="v5: global edge-band tone fit, local blurred gain "
                   "map, boundary correction on both sides of each "
                   "edge, boundary line repaired across it without "
                   "erasing anything cut off at the crop, generated "
                   "texture matched to the photo and, per edge, the "
                   "generated band outside the seam matched to the "
                   "photo band inside it, and the whole generated "
                   "field's grain matched to the photo's grain "
                   "signature, whole uncropped photo "
                   "through a wide subject-protected feather "
                   "(protection measured on low-frequency content, so "
                   "a misregistered pattern feathers instead of "
                   "pinning the photo hard at the edge) with a narrow "
                   "subject transition at the edge, pixel-exact "
                   "beyond the feather",
            interior_feather_px=feather,
            correction_depth_px=max(
                8, round(SEAM_QWEN_CORRECTION_PX * scale)),
            subject_protection={"mismatch_lo": SEAM_PROTECT_LO,
                                "mismatch_hi": SEAM_PROTECT_HI,
                                "edge_transition_px": transition})
        return frame, treatment
    for edge in edges:
        _check_cancelled(cancel_event)
        _harmonise_edge(frame, photo, placement, edge, scale, repair_px)
    for edge in edges:
        _check_cancelled(cancel_event)
        _repair_boundary_line(frame, photo, placement, edge, repair_px)
    if edges:
        # The generated strips can be smoother than the photo too;
        # the same per-edge band match as the redrawn-interior
        # path, then the whole-field grain match.
        feather = _feather_px(frame.size, scale)
        frame, treatment["boundary_texture"] = _match_boundary_texture(
            frame, photo, placement, edges, scale,
            feather, symmetric=join_texture)
        frame, treatment["field_grain"] = _match_field_grain(
            frame, photo, placement, edges, scale,
            band_depth=(max(int(feather), round(140 * scale)) * 2
                        if join_texture else 0))
    frame.paste(photo, (placement.x, placement.y))
    return frame, treatment


def finish_result(generated, source, preset_key, mode_key, ultrawide_7680=False, profile=None, model=None, interior_redrawn=False):
    """Size a generated frame and composite the source photo back exactly.

    Returns (image, info).  For the optional 7680x2160 ultrawide file the
    generated 3754x1056 frame is Lanczos-resized (explicitly NOT native
    7680 generation and not an AI upscale), then the source photo is
    composited at the corresponding 7680-frame rectangle so the subject is
    still the real photo rather than a redraw.
    """
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    final_size = preset["final"]
    source = flatten_on_white(source)[0]
    if generated.size != mode["generation"]:
        generated = generated.resize(mode["generation"], Image.LANCZOS)
    if mode["kind"] == "padded-full":
        # Trim only generated multiple-of-16 padding at right/bottom.
        frame = generated.crop((0, 0, final_size[0], final_size[1]))
    else:
        frame = generated.resize(final_size, Image.LANCZOS)

    output_size = final_size
    if preset_key == "ultrawide" and ultrawide_7680:
        output_size = (7680, 2160)
        frame = frame.resize(output_size, Image.LANCZOS)

    # The rectangle the strips were actually generated around, scaled
    # edge-for-edge to the output -- never a fresh final-size fit, whose
    # independent rounding can expose a sliver of generated boundary.
    # Padded-full generation is the final frame at 1:1 (plus trimmed
    # padding); scaled generation maps straight from its own canvas,
    # including the 7680 file sized on from the final frame.
    final_placement = fit_whole_photo(source.size, final_size, preset["anchor"])
    gen_placement = generation_placement(
        final_placement, final_size, mode["generation"], mode["kind"])
    rect_size = final_size if mode["kind"] == "padded-full" else mode["generation"]
    placement = aligned_placement(gen_placement, rect_size, output_size)
    real_photo = source.resize((placement.width, placement.height), Image.LANCZOS)
    # The strip route generated only outside the rectangle, so there
    # is no redrawn interior to tone-match from; the boundary
    # correction and line repair still work on the generated side.
    # The single-pass Fill route (2.1.0) DID redraw the interior --
    # it passes interior_redrawn=True and gets the full tone/texture
    # treatment, exactly like a Qwen frame.
    frame, seam = composite_photo_back(
        frame, real_photo, placement, interior_redrawn=interior_redrawn,
        repair_px=_boundary_repair_px(rect_size, output_size))
    info = {
        "preset": preset_key,
        "mode": mode_key,
        "native_generation_resolution": list(mode["generation"]),
        "final_file_resolution": list(output_size),
        "source_placement": asdict(placement),
        "native_source_placement": asdict(gen_placement),
        "seam_treatment": seam,
        "native_7680_generation": False,
        "hardware_profile": profile,
        "model_file": (model or {}).get("file", PROFILES[profile]["unet"]),
        "model": (model or {}).get("label", "FLUX.1 Fill"),
        "model_label": (model or {}).get("label", "FLUX.1 Fill"),
        "model_key": (model or {}).get("key"),
        "model_files": ((model or {}).get("files") or
                        ([spec["name"] for spec in
                          _wallpaper_required_specs(model["key"])]
                         if (model or {}).get("key") in WALLPAPER_MODEL_DEFS
                         else [(model or {}).get(
                             "file", PROFILES[profile]["unet"])])),
        "prompt_route": "flux",
        "qwen_variant": None,
    }
    return frame, info


def build_workflow(image_name, padding, prompt, seed, steps=28, guidance=30.0, profile=None, feathering=FEATHERING, model=None):
    """ComfyUI API workflow for FLUX.1 Fill GGUF outpainting."""
    profile = profile or ACTIVE_PROFILE
    cfg = PROFILES[profile]
    workflow = {
        "1": {
            "class_type": "UnetLoaderGGUF",
            "inputs": {"unet_name": (model or {}).get("file", cfg["unet"])},
        },
        "2": {
            "class_type": "DualCLIPLoader",
            "inputs": {
                # Order from ComfyUI's official FLUX Fill template/source:
                # flux = clip-l, t5.
                "clip_name1": MODEL_FILES["clip_l"],
                "clip_name2": MODEL_FILES["t5"],
                "type": "flux",
                "device": cfg["clip_device"],
            },
        },
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": MODEL_FILES["vae"]}},
        "4": {"class_type": "LoadImage", "inputs": {"image": image_name}},
        "5": {
            # ComfyUI core node, as in the official FLUX Fill outpaint
            # template: outputs the padded image and a feathered mask of
            # exactly the new area.
            "class_type": "ImagePadForOutpaint",
            "inputs": {"image": ["4", 0],
                       "left": int(padding["left"]), "top": int(padding["top"]),
                       "right": int(padding["right"]), "bottom": int(padding["bottom"]),
                       "feathering": int(feathering)},
        },
        "6": {
            "class_type": "CLIPTextEncode",
            "inputs": {"text": prompt, "clip": ["2", 0]},
        },
        "7": {
            "class_type": "FluxGuidance",
            "inputs": {"conditioning": ["6", 0], "guidance": float(guidance)},
        },
        "8": {
            "class_type": "ConditioningZeroOut",
            "inputs": {"conditioning": ["7", 0]},
        },
        "13": {
            "class_type": "DifferentialDiffusion",
            "inputs": {"model": ["1", 0], "strength": 1.0},
        },
        "9": {
            "class_type": "InpaintModelConditioning",
            "inputs": {
                "positive": ["7", 0],
                "negative": ["8", 0],
                "vae": ["3", 0],
                "pixels": ["5", 0],
                "mask": ["5", 1],
                "noise_mask": False  # official ComfyUI FLUX Fill outpaint template,
            },
        },
        "10": {
            "class_type": "KSampler",
            "inputs": {
                "model": ["13", 0],
                "seed": int(seed),
                "steps": int(steps),
                "cfg": 1.0,
                "sampler_name": "euler",
                "scheduler": "normal",
                "positive": ["9", 0],
                "negative": ["9", 1],
                "latent_image": ["9", 2],
                "denoise": 1.0,
            },
        },
        "11": {
            "class_type": "VAEDecode",
            "inputs": {"samples": ["10", 0], "vae": ["3", 0]},
        },
        "12": {
            "class_type": "SaveImage",
            "inputs": {"images": ["11", 0], "filename_prefix": "wallpaper_fill"},
        },
    }
    if cfg["tiled_vae"]:
        workflow["11"] = {"class_type": "VAEDecodeTiled", "inputs": {
            "samples": ["10", 0], "vae": ["3", 0], "tile_size": 512,
            "overlap": 64, "temporal_size": 64, "temporal_overlap": 8}}
    return workflow


class ComfyError(RuntimeError):
    pass


def _plain_comfy_detail(detail):
    """ComfyUI's JSON validation error as one readable sentence."""
    try:
        data = json.loads(detail)
    except Exception:
        text = re.sub(r"\s+", " ", str(detail or "")).strip()
        return text[:600]
    parts = []
    error = data.get("error") if isinstance(data, dict) else None
    if isinstance(error, dict):
        parts += [str(error.get(k)).strip() for k in ("message", "details")
                  if error.get(k)]
    elif error:
        parts.append(str(error))
    node_errors = data.get("node_errors") if isinstance(data, dict) else None
    if isinstance(node_errors, dict):
        for node, info in node_errors.items():
            if not isinstance(info, dict):
                continue
            label = info.get("class_type") or f"node {node}"
            for item in info.get("errors") or []:
                if isinstance(item, dict):
                    text = " ".join(str(item.get(k)).strip()
                                    for k in ("message", "details")
                                    if item.get(k))
                    if text:
                        parts.append(f"{label}: {text}")
    return re.sub(r"\s+", " ", "; ".join(parts)).strip()[:1200]


def _comfy_status_error(status):
    """The execution error inside a history status, without raw JSON."""
    messages = status.get("messages") if isinstance(status, dict) else None
    for message in messages or []:
        kind, data = None, None
        if isinstance(message, (list, tuple)) and len(message) >= 2:
            kind, data = message[0], message[1]
        elif isinstance(message, dict):
            kind, data = message.get("type"), message.get("data") or message
        if kind != "execution_error" or not isinstance(data, dict):
            continue
        detail = (data.get("exception_message") or data.get("message")
                  or data.get("exception_type") or "unknown error")
        node = data.get("node_type") or data.get("node_id")
        text = re.sub(r"\s+", " ", str(detail)).strip()[:1200]
        return (f"ComfyUI generation failed in {node}: {text}" if node
                else f"ComfyUI generation failed: {text}")
    return ("ComfyUI generation failed, but it did not say why. Check "
            "the minimised ComfyUI window for the last error.")


def _request_json(url, payload=None, timeout=30):
    data = None
    headers = {}
    if payload is not None:
        data = json.dumps(payload).encode("utf-8")
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as response:
            raw = response.read()
            return json.loads(raw.decode("utf-8")) if raw.strip() else {}
    except urllib.error.HTTPError as exc:
        detail = _plain_comfy_detail(exc.read().decode("utf-8", "replace"))
        raise ComfyError(
            f"ComfyUI refused the job (HTTP {exc.code})"
            + (f": {detail}" if detail else ". Check the minimised "
               "ComfyUI window for the last error.")) from exc
    except (ValueError, UnicodeDecodeError) as exc:
        raise ComfyError("ComfyUI answered with something PanGen could "
                         "not read. Close and reopen PanGen, then try "
                         "again.") from exc
    except OSError as exc:
        raise ComfyError(
            "Could not reach ComfyUI at " + COMFY_URL +
            ". Start PanGen again and wait for ComfyUI to finish loading."
        ) from exc

def upload_image(image: Image.Image, filename: str) -> str:
    buffer = io.BytesIO()
    image.save(buffer, format="PNG")
    boundary = "----wallpaper" + uuid.uuid4().hex
    body = b"".join([
        f"--{boundary}\r\n".encode(),
        f'Content-Disposition: form-data; name="image"; filename="{filename}"\r\n'.encode(),
        b"Content-Type: image/png\r\n\r\n",
        buffer.getvalue(),
        f"\r\n--{boundary}\r\n".encode(),
        b'Content-Disposition: form-data; name="overwrite"\r\n\r\ntrue',
        f"\r\n--{boundary}--\r\n".encode(),
    ])
    req = urllib.request.Request(
        COMFY_URL + "/upload/image", data=body,
        headers={"Content-Type": f"multipart/form-data; boundary={boundary}"},
    )
    try:
        with urllib.request.urlopen(req, timeout=60) as response:
            result = json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as exc:
        detail = _plain_comfy_detail(exc.read().decode("utf-8", "replace"))
        raise ComfyError("ComfyUI would not accept the image"
                         + (f": {detail}" if detail else ".")) from exc
    except (OSError, ValueError) as exc:
        raise ComfyError(
            "Could not send the image to ComfyUI at " + COMFY_URL +
            ". Start PanGen again and wait for ComfyUI to finish loading."
        ) from exc
    name = result.get("name", filename)
    subfolder = result.get("subfolder", "")
    return f"{subfolder}/{name}" if subfolder else name


class GenerationCancelled(RuntimeError):
    pass


def comfy_progress_from_message(message, prompt_id=None, sampler_nodes=None):
    """(step, steps) from a ComfyUI websocket message, or None.

    Supports the classic ``progress`` message and the newer
    ``progress_state`` message (per-node states).  Messages for a
    different prompt are ignored once we know our prompt id, and when
    the workflow's sampler nodes are known another node's counter
    (an upscale tile count, a loader) can never pose as sampler steps.
    A classic message with no node id is still accepted, for older
    ComfyUI builds.
    """
    if not isinstance(message, dict):
        return None
    kind = message.get("type")
    data = message.get("data") or {}
    if prompt_id and data.get("prompt_id") and data["prompt_id"] != prompt_id:
        return None
    samplers = ({str(node) for node in sampler_nodes}
                if sampler_nodes else None)
    if kind == "progress":
        node = data.get("node")
        if samplers and node is not None and str(node) not in samplers:
            return None
        try:
            value, maximum = int(data["value"]), int(data["max"])
        except (KeyError, TypeError, ValueError):
            return None
        return (value, maximum) if maximum > 1 else None
    if kind == "progress_state":
        nodes = data.get("nodes") or {}
        running = []
        for node_id, node in nodes.items():
            if not isinstance(node, dict):
                continue
            if samplers and str(node_id) not in samplers:
                continue
            if prompt_id and node.get("prompt_id") and node["prompt_id"] != prompt_id:
                continue
            try:
                value, maximum = int(node.get("value", 0)), int(node.get("max", 0))
            except (TypeError, ValueError):
                continue
            if maximum > 1 and node.get("state") == "running":
                running.append((value, maximum))
        return max(running, key=lambda x: x[1]) if running else None
    return None


def _sampler_nodes(workflow):
    return {str(node) for node, info in (workflow or {}).items()
            if isinstance(info, dict) and info.get("class_type") in
            ("KSampler", "KSamplerAdvanced", "SamplerCustomAdvanced",
             "SamplerCustom")}

def _read_exact(stream, count):
    data = b""
    while len(data) < count:
        chunk = stream.read(count - len(data))
        if not chunk:
            raise ConnectionError("websocket closed")
        data += chunk
    return data


def _ws_read_frame(stream):
    """One websocket frame: (fin, opcode, payload). Server frames are
    unmasked; a mask is handled anyway so the parser is testable."""
    first, second = _read_exact(stream, 2)
    fin, opcode = bool(first & 0x80), first & 0x0F
    masked, length = bool(second & 0x80), second & 0x7F
    if length == 126:
        length = int.from_bytes(_read_exact(stream, 2), "big")
    elif length == 127:
        length = int.from_bytes(_read_exact(stream, 8), "big")
    mask = _read_exact(stream, 4) if masked else None
    payload = _read_exact(stream, length) if length else b""
    if mask:
        payload = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
    return fin, opcode, payload


def _ws_send_frame(sock, opcode, payload=b""):
    mask = os.urandom(4)
    header = bytes([0x80 | opcode])
    if len(payload) < 126:
        header += bytes([0x80 | len(payload)])
    elif len(payload) < 65536:
        header += bytes([0x80 | 126]) + len(payload).to_bytes(2, "big")
    else:
        header += bytes([0x80 | 127]) + len(payload).to_bytes(8, "big")
    masked = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
    sock.sendall(header + mask + masked)


class ComfyProgressListener:
    """Best-effort stdlib websocket client for ComfyUI step progress.

    ComfyUI pushes sampler progress over /ws?clientId=...; there is no
    HTTP endpoint for it.  If anything about the socket fails, generation
    carries on with honest pass-level progress instead -- the listener
    must never be able to break a run.
    """

    def __init__(self, client_id, on_step, connect_timeout=5, on_feed=None,
                 sampler_nodes=None):
        self.client_id = client_id; self.on_step = on_step; self.on_feed = on_feed
        self.connect_timeout = connect_timeout; self.prompt_id = None
        self.sampler_nodes = sampler_nodes
        self.sock = None; self.closed = False; self.error = None
        self.messages_seen = 0; self.steps_seen = 0; self.activity_seen = 0
    def _feed(self, status):
        if self.on_feed is not None:
            try: self.on_feed(status, self.error)
            except Exception: pass

    def start(self):
        try:
            parsed = urllib.parse.urlparse(COMFY_URL)
            host = parsed.hostname or "127.0.0.1"
            port = parsed.port or (443 if parsed.scheme == "https" else 80)
            path = (parsed.path.rstrip("/") + "/ws?clientId=" +
                    urllib.parse.quote(self.client_id))
            sock = socket.create_connection((host, port), timeout=self.connect_timeout)
            if parsed.scheme == "https":
                sock = ssl.create_default_context().wrap_socket(sock, server_hostname=host)
            key = base64.b64encode(os.urandom(16)).decode()
            request = (
                f"GET {path} HTTP/1.1\r\nHost: {host}:{port}\r\n"
                "Upgrade: websocket\r\nConnection: Upgrade\r\n"
                f"Sec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n")
            sock.sendall(request.encode())
            stream = sock.makefile("rb")
            status = stream.readline(4096).decode("latin-1", "replace")
            if " 101" not in status:
                self.error = "websocket upgrade refused: " + status.strip()[:160]
                sock.close(); self._feed("unavailable"); return False
            while True:  # headers
                line = stream.readline(4096)
                if line in (b"\r\n", b"\n", b""):
                    break
            # ROOT CAUSE of the 2026-12-14 "0% then 100%" Qwen run: the
            # 5-second CONNECT timeout stayed on the socket all generation.
            # Model loading takes longer, so the first buffered makefile()
            # read timed out -- and a buffered reader that has timed out
            # never delivers later frames, even though the loop caught the
            # timeout and continued. Reproduced locally: a step message at
            # 0.2s arrived, the same message at 6s never did. Handshake
            # keeps its timeout; generation itself blocks.
            sock.settimeout(None)
            self.sock = sock
            threading.Thread(target=self._run, args=(stream,), daemon=True).start()
            self._feed("live"); return True
        except Exception as exc:
            self.error = f"{type(exc).__name__}: {exc}"; self._feed("unavailable"); return False

    def _run(self, stream):
        fragments, fragment_opcode = [], None
        try:
            while not self.closed:
                try:
                    fin, opcode, payload = _ws_read_frame(stream)
                except (socket.timeout, TimeoutError):
                    continue
                if opcode == 0x8:      # close
                    break
                if opcode == 0x9:      # ping -> pong
                    _ws_send_frame(self.sock, 0xA, payload)
                    continue
                if opcode == 0xA:      # pong
                    continue
                if opcode != 0x0:
                    fragments, fragment_opcode = [payload], opcode
                else:
                    fragments.append(payload)
                if not fin:
                    continue
                data, kind = b"".join(fragments), fragment_opcode
                fragments, fragment_opcode = [], None
                if kind != 0x1:        # binary preview frames etc.
                    continue
                try:
                    message = json.loads(data.decode("utf-8"))
                except Exception:
                    continue
                self.messages_seen += 1
                data = message.get("data") or {}
                if (message.get("type") in
                        ("progress", "progress_state", "executing",
                         "execution_start", "executed",
                         "execution_success", "execution_error")
                        and not (self.prompt_id and data.get("prompt_id")
                                 and data["prompt_id"] != self.prompt_id)):
                    self.activity_seen += 1
                step = comfy_progress_from_message(
                    message, self.prompt_id, self.sampler_nodes)
                if step:
                    self.steps_seen += 1; self.on_step(step[0], step[1])
        except Exception as exc:
            if not self.closed:
                self.error = f"{type(exc).__name__}: {exc}"; self._feed("unavailable")

    def close(self):
        self.closed = True
        if self.sock is not None:
            try:
                self.sock.shutdown(socket.SHUT_RDWR)
            except Exception:
                pass
            try:
                self.sock.close()
            except Exception:
                pass


def interrupt_comfy():
    """Ask ComfyUI to stop the prompt it is running."""
    req = urllib.request.Request(COMFY_URL + "/interrupt", data=b"", method="POST")
    try:
        with urllib.request.urlopen(req, timeout=10) as response:
            response.read()
        return True
    except Exception:
        return False


def _comfy_queue_state(prompt_id):
    """'running', 'pending', 'missing', or None when ComfyUI won't say."""
    try:
        queue = _request_json(COMFY_URL + "/queue", timeout=10)
    except Exception:
        return None
    if not isinstance(queue, dict):
        return None
    for field, label in (("queue_running", "running"),
                         ("queue_pending", "pending")):
        for item in queue.get(field) or []:
            found = (item[1] if isinstance(item, (list, tuple))
                     and len(item) > 1 else
                     item.get("prompt_id") if isinstance(item, dict) else None)
            if found == prompt_id:
                return label
    return "missing"


def _delete_queued_comfy(prompt_id):
    """Remove one pending prompt; ComfyUI answers this with no JSON."""
    req = urllib.request.Request(
        COMFY_URL + "/queue",
        data=json.dumps({"delete": [prompt_id]}).encode("utf-8"),
        headers={"Content-Type": "application/json"}, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=10) as response:
            response.read()
        return True
    except Exception:
        return False


def _stop_comfy_prompt(prompt_id, known_state=None):
    """Delete a pending prompt and interrupt only a running one.

    Interrupting blindly could stop somebody else's ComfyUI job while
    PanGen's was merely queued.  When the queue cannot be read, the
    old local-single-user behaviour (delete, then interrupt) is the
    safest way to make Cancel actually stop the GPU.
    """
    state = known_state or _comfy_queue_state(prompt_id)
    deleted = _delete_queued_comfy(prompt_id)
    interrupted = interrupt_comfy() if state in ("running", None) else False
    return {"state": state, "deleted": deleted, "interrupted": interrupted}


def feed_callback(state):
    def _on_feed(status, error=None):
        state["progress_feed"] = status; state["progress_error"] = error
    return _on_feed


# One pass, not one batch.  Two hours overall and 45 minutes with no
# sampler/node/queue activity are deliberately generous: a spilling
# FLUX Q8 pass is slow, but it still reports steps, while a wedged
# ComfyUI should not hold an overnight queue forever.  A pending
# prompt is not "inactive" -- something ahead of it may be legit.
COMFY_TIMEOUT_SECONDS = 2 * 60 * 60
COMFY_INACTIVITY_SECONDS = 45 * 60


def run_comfy(workflow, progress, timeout_seconds=COMFY_TIMEOUT_SECONDS,
              on_step=None, cancel_event=None, on_feed=None,
              inactivity_seconds=COMFY_INACTIVITY_SECONDS,
              poll_seconds=1) -> Image.Image:
    if cancel_event is not None and cancel_event.is_set():
        raise GenerationCancelled("Cancelled.")
    client_id = str(uuid.uuid4())
    # 1.6.1: always listen, even with no sampler steps to report
    # (AI upscale).  Otherwise a constantly running upscale showed
    # no websocket activity and could look inactive and be interrupted.
    listener = ComfyProgressListener(
        client_id, on_step or (lambda value, maximum: None),
        on_feed=on_feed, sampler_nodes=_sampler_nodes(workflow))
    listener.start()  # best-effort; False just means pass-level progress
    prompt_id = None
    try:
        queued = _request_json(
            COMFY_URL + "/prompt", {"prompt": workflow, "client_id": client_id}
        )
        prompt_id = queued.get("prompt_id")
        if not prompt_id:
            detail = _plain_comfy_detail(json.dumps(queued))
            raise ComfyError("ComfyUI did not queue the job"
                             + (f": {detail}" if detail else "."))
        if listener is not None:
            listener.prompt_id = prompt_id
        started = last_activity = time.monotonic()
        last_queue_check = None
        queue_state = None
        signature = None
        while True:
            now = time.monotonic()
            if cancel_event is not None and cancel_event.is_set():
                _stop_comfy_prompt(prompt_id)  # fresh queue state
                raise GenerationCancelled("Cancelled.")
            if now - started >= timeout_seconds:
                _stop_comfy_prompt(prompt_id)  # fresh queue state
                raise ComfyError(
                    "ComfyUI did not finish this pass within "
                    f"{timeout_seconds / 60:g} minutes, so PanGen removed "
                    "or interrupted it instead of leaving the queue "
                    "stuck. Check the minimised ComfyUI window, then try "
                    "Safe or a smaller model.")
            history = _request_json(
                COMFY_URL + "/history/" + urllib.parse.quote(prompt_id))
            entry = history.get(prompt_id)
            if entry:
                status = entry.get("status", {})
                if status.get("status_str") == "error":
                    if cancel_event is not None and cancel_event.is_set():
                        _stop_comfy_prompt(prompt_id)  # fresh queue state
                        raise GenerationCancelled("Cancelled.")
                    raise ComfyError(_comfy_status_error(status))
                outputs = entry.get("outputs", {})
                images = [image for node_output in outputs.values()
                          if isinstance(node_output, dict)
                          for image in node_output.get("images", [])]
                for image_info in images:
                    query = urllib.parse.urlencode({
                        "filename": image_info["filename"],
                        "subfolder": image_info.get("subfolder", ""),
                        "type": image_info.get("type", "output"),
                    })
                    try:
                        with urllib.request.urlopen(
                                COMFY_URL + "/view?" + query, timeout=60) as r:
                            raw = r.read()
                    except OSError as exc:
                        raise ComfyError(
                            "ComfyUI finished, but PanGen could not "
                            "download the image it made. Close and reopen "
                            "PanGen, then try again.") from exc
                    try:
                        # Every graph here saves 3-channel, but an
                        # unexpected alpha is composited, not dropped.
                        return flatten_on_white(
                            _decode_image_bytes(raw, "ComfyUI result"))[0]
                    except ValueError as exc:
                        raise ComfyError(str(exc)) from exc
                if status.get("completed") or status.get("status_str") in (
                        "success", "completed"):
                    raise ComfyError(
                        "ComfyUI finished this job but did not return an "
                        "image. Nothing was saved. Check the minimised "
                        "ComfyUI window for a node error, then try again.")
            if last_queue_check is None or now - last_queue_check >= 10:
                queue_state = _comfy_queue_state(prompt_id)
                last_queue_check = now
            current = (listener.activity_seen if listener else 0,
                       listener.steps_seen if listener else 0,
                       queue_state,
                       json.dumps(entry, sort_keys=True, default=str)
                       if entry else None)
            if signature is None or current != signature:
                signature = current
                last_activity = now
            elif queue_state == "pending":
                last_activity = now
            elif now - last_activity >= inactivity_seconds:
                _stop_comfy_prompt(prompt_id)  # fresh queue state
                raise ComfyError(
                    "ComfyUI showed no sampler, node or queue activity "
                    f"for {inactivity_seconds / 60:g} minutes, so PanGen "
                    "removed or interrupted this pass instead of leaving "
                    "the queue stuck. Check the minimised ComfyUI "
                    "window, then try Safe.")
            progress(f"Generating on your GPU... {int(now - started)}s on this pass. "
                     "The first pass also has to load the model.")
            time.sleep(max(0.001, poll_seconds))
    finally:
        if listener is not None:
            listener.close()

def is_oom(error: Exception) -> bool:
    """Real memory failures only -- never room, zoom or bloom."""
    text = str(error).lower()
    return bool(re.search(
        r"\bout[ -]?of[ -]?memory\b|\boutofmemory(?:error)?\b|\boom\b|"
        r"\bcuda\b[^\n]{0,80}\bmemory\b|\bmemory\b[^\n]{0,40}"
        r"\b(?:allocation|allocat\w*|exhaust\w*)\b|"
        r"\b(?:cannot|failed to) allocate\b[^\n]{0,40}\bmemory\b|"
        r"\bbad_alloc\b|\balloc_failed\b|\bmemoryerror\b|"
        r"\binsufficient memory\b|\bfailed to allocate\b|"
        r"\ballocation failed\b", text))

def generate_one(source, preset_key, mode_key, prompt, seed, steps, guidance,
                 ultrawide_7680, progress, profile=None, model=None,
                 cancel_event=None, state_out=None, placement_spec=None):
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    source = flatten_on_white(source)[0]   # the worker already does; never alpha-drop
    placed_final, visible_final, placement_info = resolve_placement(
        source.size, preset["final"], preset["anchor"], placement_spec)
    large = (placement_info["mode"] == PLACEMENT_LARGE
             and not placement_info["fell_back"])
    if large:
        # The strip pipeline grows outward from an in-frame
        # rectangle, so it works on the visible rectangle at
        # generation scale; the finish composites the visible crop
        # at final scale, whose own fit is exactly that rectangle.
        gen_placement = generation_placement(
            visible_final, preset["final"], mode["generation"],
            mode["kind"])
        gen_placed = (placed_final if mode["kind"] == "padded-full"
                      else scaled_placement(placed_final, preset["final"],
                                            mode["generation"]))
        work_source = visible_crop(source, gen_placed, gen_placement)
        finish_source = visible_crop(source, placed_final, visible_final)
        placement_state = {"mode": placement_info["mode"],
                           "offset": placement_info["offset"],
                           "fell_back": False,
                           "placed": asdict(gen_placed),
                           "visible": asdict(gen_placement)}
    else:
        gen_placement = generation_placement(
            visible_final, preset["final"], mode["generation"],
            mode["kind"])
        work_source = finish_source = source
        placement_state = None
    passes = expansion_plan(gen_placement, mode["generation"])
    total = sum(len(p.segments) for p in passes)
    progress(f"Planned {total} outpaint pass(es), {steps} steps each.",
             {"passes_total": total, "pass_current": 0, "step": 0,
              "steps": steps, "phase": "planned"})
    if placement_info["mode"] == PLACEMENT_LARGE:
        progress(
            "Large subject cannot cover this frame's width at the "
            "large size (or the photo is already that big placed "
            "whole), so the whole photo was placed as usual."
            if placement_info["fell_back"] else
            "Large subject: the photo is placed bigger, the frame "
            "keeps the chosen window of it, and only the remaining "
            "gap is generated.",
            {"passes_total": total, "pass_current": 0, "step": 0,
             "steps": steps, "phase": "planned"})
    current = work_source.resize((gen_placement.width, gen_placement.height), Image.LANCZOS)
    rect = gen_placement
    done = 0
    for index, step in enumerate(passes):
        grown = Image.new("RGB", (step.after.width, step.after.height), (127, 127, 127))
        grown.paste(current, (rect.x - step.after.x, rect.y - step.after.y))
        for segment in step.segments:
            if cancel_event is not None and cancel_event.is_set():
                raise GenerationCancelled("Cancelled.")
            done += 1
            c = segment.context
            window = current.crop((c.x-rect.x, c.y-rect.y, c.right-rect.x, c.bottom-rect.y))
            pads, union = pass_padding(segment)
            label = (f"Outpaint pass {done} of {total} ({step.side} strip "
                     f"{segment.strip.width if step.side in ('left','right') else segment.strip.height}px, "
                     f"quality mode, this is slow on purpose). ")
            state = {"pass_current": done, "passes_total": total,
                     "step": 0, "steps": steps, "phase": "generating",
                     "step_progress": False}
            progress(label + "Starting...", dict(state))
            token = uuid.uuid4().hex[:12]
            name = upload_image(window, f"wallpaper_context_{token}.png")
            workflow = build_workflow(name, pads, prompt, _seed_offset(seed, done * 1009),
                                      steps, guidance, profile, model=model)
            def _on_step(value, maximum, state=state, label=label):
                state.update(step=value, steps=maximum, step_progress=True)
                progress(label + f"Step {value} of {maximum}.", dict(state))
            generated = run_comfy(
                workflow,
                lambda m, label=label, state=state: progress(label + m, dict(state)),
                on_step=_on_step, cancel_event=cancel_event, on_feed=feed_callback(state))
            progress(label + "Pass finished.",
                     dict(state, step=state["steps"], pass_completed=done))
            expected = (c.width + pads["left"] + pads["right"],
                        c.height + pads["top"] + pads["bottom"])
            if generated.size != expected:
                generated = generated.resize(expected, Image.LANCZOS)
            e = segment.strip
            strip = generated.crop((e.x-union.x, e.y-union.y,
                                    e.right-union.x, e.bottom-union.y))
            grown.paste(strip, (e.x - step.after.x, e.y - step.after.y))
        current, rect = grown, step.after
    if not passes:
        current = current.resize(mode["generation"], Image.LANCZOS)
    pre_finish = current.copy()
    image, info = finish_result(current, finish_source, preset_key, mode_key,
                                ultrawide_7680, profile, model=model)
    info["placement"] = (placement_state if large else
                         {"mode": placement_info["mode"],
                          "offset": placement_info["offset"],
                          "fell_back": placement_info["fell_back"],
                          "placed": placement_info["placed"],
                          "visible": placement_info["visible"]})
    info.update({"outpaint_method": "one side at a time, limited context, "
                 "ImagePadForOutpaint feathering 24, original composited back",
                 "outpaint_passes": total, "passes": total,
                 "prompt_sent": prompt,
                 "max_expansion_per_pass_px": MAX_EXPANSION_PER_PASS,
                 "context_depth_px": CONTEXT_DEPTH})
    if state_out is not None:
        padded = mode["kind"] == "padded-full"
        state_out.clear(); state_out.update({
            "engine": "flux", "frame_image": pre_finish,
            "known_image": None, "known_rect": None,
            "coordinate_size": tuple(preset["final"] if padded
                                     else mode["generation"]),
            "frame_crop": ([0, 0, preset["final"][0], preset["final"][1]]
                           if padded else None),
            "comfyui_returned_size": list(pre_finish.size),
            "frame_interior": "original pixels at generation size inside "
                              "the rectangle; generated strips outside",
            "native_original": gen_placement,
            "generation_final_original": Placement(
                **info["source_placement"]),
            "placement": placement_state,
            "qwen_stages": None,
            "flux": {"mode_kind": mode["kind"],
                     "generation_size": list(mode["generation"]),
                     "crop": ([0, 0, preset["final"][0], preset["final"][1]]
                              if padded else None),
                     "passes": total,
                     "context_depth_px": CONTEXT_DEPTH,
                     "max_expansion_per_pass_px": MAX_EXPANSION_PER_PASS},
            "seam_known": None, "seam_original": info.get("seam_treatment"),
            "route_extra": {"guidance": guidance, "seed": seed,
                            "steps": steps}})
    return image, info

def _fill_canvas(image, rect, size):
    """The photo at ``rect`` on a canvas of ``size``, the gaps
    filled with a stretched copy of the photo itself: colour
    context for the inpaint conditioning.  The mask, not this fill,
    decides what is regenerated, and the exact photo is pasted
    over the fill at the rect."""
    canvas = image.resize(size, Image.LANCZOS)
    canvas.paste(image, (rect.x, rect.y))
    return canvas


def _fill_mask(size, rect, edges, margin):
    """White = regenerate: everything outside the photo, plus a
    margin strip inside its generated edges -- the strip the
    composite blends across, redrawn by the model here instead of
    only blended over.  Black = keep, over the photo's interior."""
    mask = Image.new("L", size, 255)
    keep = [rect.x, rect.y, rect.right, rect.bottom]
    if "left" in edges:
        keep[0] += margin
    if "top" in edges:
        keep[1] += margin
    if "right" in edges:
        keep[2] -= margin
    if "bottom" in edges:
        keep[3] -= margin
    if keep[2] > keep[0] and keep[3] > keep[1]:
        mask.paste(0, tuple(keep))
    return mask.filter(ImageFilter.GaussianBlur(3))


def generate_fill_one(source, preset_key, mode_key, prompt, seed, steps,
                      guidance, ultrawide_7680, progress, profile=None,
                      model=None, cancel_event=None, state_out=None,
                      placement_spec=None):
    """FLUX.1 Fill as a Wallpaper engine (2.1.0): ONE inpaint pass
    over the whole canvas -- the Paint an area graph
    (build_mask_workflow) with the mask drawn from the placement:
    everything outside the photo, plus the seam-margin strip inside
    its edges.  No staged passes, no strips, no segmentation.  The
    finish is finish_result with interior_redrawn=True, so the
    original is composited back with the same margin/feather/tone
    treatment as a Qwen frame, and the stored state has the same
    shape as the strip route's, so upscales and recomposites of a
    Fill result work exactly like any other result's.  The prompt
    is the user's text as-is: no Qwen prompt route touches it."""
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    source = flatten_on_white(source)[0]
    placed_final, visible_final, placement_info = resolve_placement(
        source.size, preset["final"], preset["anchor"], placement_spec)
    large = (placement_info["mode"] == PLACEMENT_LARGE
             and not placement_info["fell_back"])
    gen_placement = generation_placement(
        visible_final, preset["final"], mode["generation"],
        mode["kind"])
    if large:
        gen_placed = (placed_final if mode["kind"] == "padded-full"
                      else scaled_placement(placed_final, preset["final"],
                                            mode["generation"]))
        work_source = visible_crop(source, gen_placed, gen_placement)
        finish_source = visible_crop(source, placed_final, visible_final)
        placement_state = {"mode": placement_info["mode"],
                           "offset": placement_info["offset"],
                           "fell_back": False,
                           "placed": asdict(gen_placed),
                           "visible": asdict(gen_placement)}
    else:
        work_source = finish_source = source
        placement_state = None
    progress("Planned 1 outpaint pass (FLUX.1 Fill, single-pass), "
             f"{steps} steps.",
             {"passes_total": 1, "pass_current": 0, "step": 0,
              "steps": steps, "phase": "planned"})
    if placement_info["mode"] == PLACEMENT_LARGE:
        progress(
            "Large subject cannot cover this frame's width at the "
            "large size (or the photo is already that big placed "
            "whole), so the whole photo was placed as usual."
            if placement_info["fell_back"] else
            "Large subject: the photo is placed bigger, the frame "
            "keeps the chosen window of it, and only the remaining "
            "gap is generated.",
            {"passes_total": 1, "pass_current": 0, "step": 0,
             "steps": steps, "phase": "planned"})
    placed_image = work_source.resize(
        (gen_placement.width, gen_placement.height), Image.LANCZOS)
    canvas = _fill_canvas(placed_image, gen_placement, mode["generation"])
    edges = _generated_edges(mode["generation"], gen_placement)
    margin = _feather_px(mode["generation"],
                         _seam_scale(mode["generation"]))
    mask = _fill_mask(mode["generation"], gen_placement, edges, margin)
    token = uuid.uuid4().hex[:12]
    image_name = upload_image(canvas, f"wallpaper_fill_{token}.png")
    mask_name = upload_image(mask, f"wallpaper_fill_mask_{token}.png")
    workflow = build_mask_workflow(image_name, mask_name, prompt, seed,
                                   steps, guidance, profile, model=model)
    state = {"pass_current": 1, "passes_total": 1, "step": 0,
             "steps": steps, "phase": "generating", "step_progress": False}
    label = "FLUX.1 Fill pass 1 of 1 (single-pass, whole canvas). "

    def _on_step(value, maximum, state=state, label=label):
        state.update(step=value, steps=maximum, step_progress=True)
        progress(label + f"Step {value} of {maximum}.", dict(state))

    progress(label + "Starting...", dict(state))
    generated = run_comfy(
        workflow,
        lambda m: progress(label + m, dict(state)),
        on_step=_on_step, cancel_event=cancel_event,
        on_feed=feed_callback(state))
    if generated.size != mode["generation"]:
        generated = generated.resize(mode["generation"], Image.LANCZOS)
    progress(label + "Pass finished.",
             dict(state, step=state["steps"], pass_completed=1))
    pre_finish = generated.copy()
    image, info = finish_result(generated, finish_source, preset_key,
                                mode_key, ultrawide_7680, profile,
                                model=model, interior_redrawn=True)
    info["placement"] = (placement_state if large else
                         {"mode": placement_info["mode"],
                          "offset": placement_info["offset"],
                          "fell_back": placement_info["fell_back"],
                          "placed": placement_info["placed"],
                          "visible": placement_info["visible"]})
    info.update({
        "engine": "flux_fill",
        "outpaint_method": "single-pass FLUX.1 Fill inpainting over "
                           "the whole canvas (mask = outside the photo "
                           "plus the seam-margin strip), original "
                           "composited back",
        "outpaint_passes": 1, "passes": 1,
        "prompt_sent": prompt,
        "fill_margin_px": margin})
    if state_out is not None:
        padded = mode["kind"] == "padded-full"
        state_out.clear(); state_out.update({
            "engine": "flux", "frame_image": pre_finish,
            "known_image": None, "known_rect": None,
            "coordinate_size": tuple(preset["final"] if padded
                                     else mode["generation"]),
            "frame_crop": ([0, 0, preset["final"][0], preset["final"][1]]
                           if padded else None),
            "comfyui_returned_size": list(pre_finish.size),
            "frame_interior": "original pixels at generation size "
                              "inside the rectangle; single-pass Fill "
                              "outside it and in the margin strip",
            "native_original": gen_placement,
            "generation_final_original": Placement(
                **info["source_placement"]),
            "placement": placement_state,
            "qwen_stages": None,
            "flux": {"mode_kind": mode["kind"],
                     "generation_size": list(mode["generation"]),
                     "crop": ([0, 0, preset["final"][0],
                               preset["final"][1]] if padded else None),
                     "passes": 1, "single_pass": True,
                     "margin_px": margin},
            "seam_known": None, "seam_original": info.get("seam_treatment"),
            "route_extra": {"guidance": guidance, "seed": seed,
                            "steps": steps}})
    return image, info


def build_klein9b_workflow(canvas_name, prompt, seed, steps=4,
                           size=(1024, 1024), profile=None,
                           prefix="wallpaper_klein9b"):
    """ComfyUI's official FLUX.2 Klein 9B outpainting template
    ("Image Outpainting: FLUX.2 Klein 9B"), API form.

    The template's shape, with PanGen's canvas arriving pre-built:
    the placed photo canvas is VAE-encoded and attached to both
    conditionings with ReferenceLatent, the negative is the zeroed
    positive, and a distilled pass (Flux2Scheduler, CFG 1, euler)
    regenerates the whole canvas at the canvas's own size -- the
    template reads that size from the image with GetImageSize;
    PanGen built the canvas, so it passes the size literally.  No
    mask and no ImagePadForOutpaint: Klein is a reference editor,
    not an inpainter, which is exactly why the finish composites
    the original back afterwards.
    """
    profile = profile or ACTIVE_PROFILE
    width, height = int(size[0]), int(size[1])
    return {
     "1": {"class_type": "UNETLoader", "inputs": {
         "unet_name": KLEIN9B_FILES["unet"], "weight_dtype": "default"}},
     "2": {"class_type": "CLIPLoader", "inputs": {
         "clip_name": KLEIN9B_FILES["clip"], "type": "flux2",
         "device": "cpu" if profile in ("8gb", "12gb") else "default"}},
     "3": {"class_type": "VAELoader", "inputs": {
         "vae_name": KLEIN9B_FILES["vae"]}},
     "4": {"class_type": "LoadImage", "inputs": {"image": canvas_name}},
     "5": {"class_type": "CLIPTextEncode", "inputs": {
         "text": prompt, "clip": ["2", 0]}},
     "6": {"class_type": "ConditioningZeroOut", "inputs": {
         "conditioning": ["5", 0]}},
     "7": {"class_type": "VAEEncode", "inputs": {
         "pixels": ["4", 0], "vae": ["3", 0]}},
     "8": {"class_type": "ReferenceLatent", "inputs": {
         "conditioning": ["5", 0], "latent": ["7", 0]}},
     "9": {"class_type": "ReferenceLatent", "inputs": {
         "conditioning": ["6", 0], "latent": ["7", 0]}},
     "10": {"class_type": "CFGGuider", "inputs": {
         "model": ["1", 0], "positive": ["8", 0], "negative": ["9", 0],
         "cfg": 1.0}},
     "11": {"class_type": "Flux2Scheduler", "inputs": {
         "steps": int(steps), "width": width, "height": height}},
     "12": {"class_type": "EmptyFlux2LatentImage", "inputs": {
         "width": width, "height": height, "batch_size": 1}},
     "13": {"class_type": "RandomNoise", "inputs": {
         "noise_seed": int(seed)}},
     "14": {"class_type": "KSamplerSelect", "inputs": {
         "sampler_name": "euler"}},
     "15": {"class_type": "SamplerCustomAdvanced", "inputs": {
         "noise": ["13", 0], "guider": ["10", 0], "sampler": ["14", 0],
         "sigmas": ["11", 0], "latent_image": ["12", 0]}},
     "16": {"class_type": "VAEDecode", "inputs": {
         "samples": ["15", 0], "vae": ["3", 0]}},
     "17": {"class_type": "SaveImage", "inputs": {
         "images": ["16", 0], "filename_prefix": prefix}}}


def generate_klein9b_one(source, preset_key, mode_key, prompt, seed, steps,
                         guidance, ultrawide_7680, progress, profile=None,
                         model=None, cancel_event=None, state_out=None,
                         placement_spec=None):
    """FLUX.2 Klein 9B as a Wallpaper engine (2.1.0): ONE distilled
    pass over the whole canvas on the official outpainting template
    -- the placed canvas goes in as the reference and Klein
    regenerates the entire frame from it.  No staged passes, no
    strips, no mask.  The finish is finish_result with
    interior_redrawn=True (Klein redrew the interior; only the
    composite makes the photo exact again), so the stored state
    has the same shape as the Fill route's and upscales and
    recomposites work identically.  The prompt is the user's text
    as-is: no Qwen prompt route touches it.  ``guidance`` is the
    shared wallpaper-job argument; the distilled template fixes
    CFG 1, so it is recorded, not applied.
    """
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    source = flatten_on_white(source)[0]
    placed_final, visible_final, placement_info = resolve_placement(
        source.size, preset["final"], preset["anchor"], placement_spec)
    large = (placement_info["mode"] == PLACEMENT_LARGE
             and not placement_info["fell_back"])
    gen_placement = generation_placement(
        visible_final, preset["final"], mode["generation"],
        mode["kind"])
    if large:
        gen_placed = (placed_final if mode["kind"] == "padded-full"
                      else scaled_placement(placed_final, preset["final"],
                                            mode["generation"]))
        work_source = visible_crop(source, gen_placed, gen_placement)
        finish_source = visible_crop(source, placed_final, visible_final)
        placement_state = {"mode": placement_info["mode"],
                           "offset": placement_info["offset"],
                           "fell_back": False,
                           "placed": asdict(gen_placed),
                           "visible": asdict(gen_placement)}
    else:
        work_source = finish_source = source
        placement_state = None
    progress("Planned 1 outpaint pass (FLUX.2 Klein 9B, single-pass), "
             f"{steps} steps.",
             {"passes_total": 1, "pass_current": 0, "step": 0,
              "steps": steps, "phase": "planned"})
    if placement_info["mode"] == PLACEMENT_LARGE:
        progress(
            "Large subject cannot cover this frame's width at the "
            "large size (or the photo is already that big placed "
            "whole), so the whole photo was placed as usual."
            if placement_info["fell_back"] else
            "Large subject: the photo is placed bigger, the frame "
            "keeps the chosen window of it, and only the remaining "
            "gap is generated.",
            {"passes_total": 1, "pass_current": 0, "step": 0,
             "steps": steps, "phase": "planned"})
    placed_image = work_source.resize(
        (gen_placement.width, gen_placement.height), Image.LANCZOS)
    canvas = _fill_canvas(placed_image, gen_placement, mode["generation"])
    token = uuid.uuid4().hex[:12]
    image_name = upload_image(canvas, f"wallpaper_klein9b_{token}.png")
    workflow = build_klein9b_workflow(image_name, prompt, seed, steps,
                                      mode["generation"], profile)
    state = {"pass_current": 1, "passes_total": 1, "step": 0,
             "steps": steps, "phase": "generating", "step_progress": False}
    label = "FLUX.2 Klein 9B pass 1 of 1 (single-pass, whole canvas). "

    def _on_step(value, maximum, state=state, label=label):
        state.update(step=value, steps=maximum, step_progress=True)
        progress(label + f"Step {value} of {maximum}.", dict(state))

    progress(label + "Starting...", dict(state))
    generated = run_comfy(
        workflow,
        lambda m: progress(label + m, dict(state)),
        on_step=_on_step, cancel_event=cancel_event,
        on_feed=feed_callback(state))
    if generated.size != mode["generation"]:
        generated = generated.resize(mode["generation"], Image.LANCZOS)
    progress(label + "Pass finished.",
             dict(state, step=state["steps"], pass_completed=1))
    pre_finish = generated.copy()
    image, info = finish_result(generated, finish_source, preset_key,
                                mode_key, ultrawide_7680, profile,
                                model=model, interior_redrawn=True)
    info["placement"] = (placement_state if large else
                         {"mode": placement_info["mode"],
                          "offset": placement_info["offset"],
                          "fell_back": placement_info["fell_back"],
                          "placed": placement_info["placed"],
                          "visible": placement_info["visible"]})
    margin = _feather_px(mode["generation"],
                         _seam_scale(mode["generation"]))
    info.update({
        "engine": "klein9b",
        "prompt_route": "klein9b",
        "outpaint_method": "single-pass FLUX.2 Klein 9B extension "
                           "(official outpainting template: placed "
                           "canvas as ReferenceLatent, whole frame "
                           "regenerated), original composited back",
        "outpaint_passes": 1, "passes": 1,
        "prompt_sent": prompt})
    if state_out is not None:
        padded = mode["kind"] == "padded-full"
        state_out.clear(); state_out.update({
            "engine": "flux", "frame_image": pre_finish,
            "known_image": None, "known_rect": None,
            "coordinate_size": tuple(preset["final"] if padded
                                     else mode["generation"]),
            "frame_crop": ([0, 0, preset["final"][0], preset["final"][1]]
                           if padded else None),
            "comfyui_returned_size": list(pre_finish.size),
            "frame_interior": "original pixels at generation size "
                              "inside the rectangle; single-pass "
                              "Klein 9B outside it",
            "native_original": gen_placement,
            "generation_final_original": Placement(
                **info["source_placement"]),
            "placement": placement_state,
            "qwen_stages": None,
            "flux": {"mode_kind": mode["kind"],
                     "generation_size": list(mode["generation"]),
                     "crop": ([0, 0, preset["final"][0],
                               preset["final"][1]] if padded else None),
                     "passes": 1, "single_pass": True,
                     "route": "klein9b", "margin_px": margin},
            "seam_known": None, "seam_original": info.get("seam_treatment"),
            "route_extra": {"seed": seed, "steps": steps}})
    return image, info


def _snap16(value):
    """The Rebels Canvas node's own canvas rounding: nearest
    multiple of 16, at least 16."""
    return max(16, int(round(int(value) / 16.0)) * 16)


def _krea2_direction(rect, size):
    """The Rebels direction whose build_bbox placement is the
    placement PanGen already chose, plus whether the degenerate
    exact-fit case needs the source shaved.

    The node's boxes always span the full complementary dimension
    and anchor like PanGen's placements: a photo spanning the
    frame's width and sitting on its bottom edge extends up, one
    spanning the height and centred extends both ways, and so on.
    build_bbox refuses a box that would fill the canvas (nothing
    left to extend); when the photo already fills the frame
    exactly there is no gap at all, so the caller passes the
    source a 16px-shaved height and extends up -- the composite
    restores the true original over the whole frame anyway, so
    only the model's reference is a hair shorter.
    """
    width, height = int(size[0]), int(size[1])
    # PanGen's generation placements are computed on the final
    # frame and mapped onto a generation canvas a few px larger
    # (1320x2860 final on a 1328x2864 canvas), so "spans" and the
    # anchors are judged with a small proportional tolerance, not
    # exact equality.
    tol_w = max(2, round(width * 0.015))
    tol_h = max(2, round(height * 0.015))
    spans_w = rect.width >= width - tol_w
    spans_h = rect.height >= height - tol_h
    if spans_w and spans_h:
        return "extend_up", True
    if spans_w:
        if rect.y <= tol_h:
            return "extend_down", False
        if rect.bottom >= height - tol_h:
            return "extend_up", False
        return "extend_height_both", False
    if spans_h:
        if rect.x <= tol_w:
            return "extend_right", False
        if rect.right >= width - tol_w:
            return "extend_left", False
        return "extend_width_both", False
    # PanGen's fits always span one axis; this is only a guard.
    return ("extend_width_both"
            if width * rect.height >= height * rect.width
            else "extend_height_both"), False


def build_krea2_workflow(source_name, prompt, seed, steps=8,
                         size=(1024, 1024), direction="extend_up",
                         prefix="wallpaper_krea2"):
    """The registered-outpaint graph for Krea 2 Turbo (2.1.0),
    following RealRebelAI's reference wiring: UNETLoader -> the
    outpaint LoRA -> the model patch (fed the Canvas node's
    placement string); the Canvas node registers the placed photo
    into the target canvas; the Encode node attaches the prompt
    plus the coarse registered reference; a plain KSampler (8
    steps, CFG 1, euler, denoise 1) generates the whole canvas
    latent, whose size is wired from the Canvas node's own
    snapped canvas outputs so the two can never disagree.  The
    node's own Composite is deliberately not used: finish_result
    restores the original with PanGen's margin/feather/tone
    treatment, the same finish as every other engine."""
    width, height = _snap16(size[0]), _snap16(size[1])
    return {
     "1": {"class_type": "UNETLoader", "inputs": {
         "unet_name": KREA2_FILES["unet"], "weight_dtype": "default"}},
     "2": {"class_type": "LoraLoaderModelOnly", "inputs": {
         "model": ["1", 0], "lora_name": KREA2_FILES["lora"],
         "strength_model": 1.0}},
     "3": {"class_type": "CLIPLoader", "inputs": {
         "clip_name": KREA2_FILES["clip"], "type": "krea2",
         "device": "default"}},
     "4": {"class_type": "VAELoader", "inputs": {
         "vae_name": KREA2_FILES["vae"]}},
     "5": {"class_type": "LoadImage", "inputs": {"image": source_name}},
     "6": {"class_type": "RebelsKrea2OutpaintCanvas", "inputs": {
         "source": ["5", 0], "direction": direction,
         "target_width": width, "target_height": height,
         "source_max_edge": 384, "seam_px": 32}},
     "7": {"class_type": "RebelsKrea2OutpaintModelPatch", "inputs": {
         "model": ["2", 0], "placement": ["6", 2], "kv_cache": True}},
     "8": {"class_type": "RebelsKrea2OutpaintEncode", "inputs": {
         "clip": ["3", 0], "prompt": prompt, "vae": ["4", 0],
         "condition": ["6", 0], "vlm_reference": False}},
     "9": {"class_type": "CLIPTextEncode", "inputs": {
         "text": "", "clip": ["3", 0]}},
     "10": {"class_type": "EmptyLatentImage", "inputs": {
         "width": ["6", 3], "height": ["6", 4], "batch_size": 1}},
     "11": {"class_type": "KSampler", "inputs": {
         "model": ["7", 0], "seed": int(seed), "steps": int(steps),
         "cfg": 1.0, "sampler_name": "euler", "scheduler": "normal",
         "positive": ["8", 0], "negative": ["9", 0],
         "latent_image": ["10", 0], "denoise": 1.0}},
     "12": {"class_type": "VAEDecode", "inputs": {
         "samples": ["11", 0], "vae": ["4", 0]}},
     "13": {"class_type": "SaveImage", "inputs": {
         "images": ["12", 0], "filename_prefix": prefix}}}


def generate_krea2_one(source, preset_key, mode_key, prompt, seed, steps,
                       guidance, ultrawide_7680, progress, profile=None,
                       model=None, cancel_event=None, state_out=None,
                       placement_spec=None):
    """Krea 2 Turbo as a Wallpaper engine (2.1.0): ONE pass on the
    community krea2-outpaint LoRA's registered-outpaint mechanism.
    The placed photo (at the placement rect's size) goes to the
    Rebels Canvas node, which registers it into the target canvas;
    the model generates everything else in a single 8-step pass.
    The finish is finish_result with interior_redrawn=True, so the
    stored state has the Fill route's shape and upscales and
    recomposites work identically.  The prompt is the user's text
    as-is -- this route reads it as a description of the whole
    finished picture, and no other engine's prompt route touches
    it.  ``guidance`` is the shared wallpaper-job argument; the
    route fixes CFG 1, so it is recorded, not applied.  The
    engine rests on a young community adapter: the graph follows
    the reference implementation exactly, and its quality proof
    is a real GPU run, not these tests.
    """
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    source = flatten_on_white(source)[0]
    placed_final, visible_final, placement_info = resolve_placement(
        source.size, preset["final"], preset["anchor"], placement_spec)
    large = (placement_info["mode"] == PLACEMENT_LARGE
             and not placement_info["fell_back"])
    gen_placement = generation_placement(
        visible_final, preset["final"], mode["generation"],
        mode["kind"])
    if large:
        gen_placed = (placed_final if mode["kind"] == "padded-full"
                      else scaled_placement(placed_final, preset["final"],
                                            mode["generation"]))
        work_source = visible_crop(source, gen_placed, gen_placement)
        finish_source = visible_crop(source, placed_final, visible_final)
        placement_state = {"mode": placement_info["mode"],
                           "offset": placement_info["offset"],
                           "fell_back": False,
                           "placed": asdict(gen_placed),
                           "visible": asdict(gen_placement)}
    else:
        work_source = finish_source = source
        placement_state = None
    progress("Planned 1 outpaint pass (Krea 2, single-pass), "
             f"{steps} steps.",
             {"passes_total": 1, "pass_current": 0, "step": 0,
              "steps": steps, "phase": "planned"})
    if placement_info["mode"] == PLACEMENT_LARGE:
        progress(
            "Large subject cannot cover this frame's width at the "
            "large size (or the photo is already that big placed "
            "whole), so the whole photo was placed as usual."
            if placement_info["fell_back"] else
            "Large subject: the photo is placed bigger, the frame "
            "keeps the chosen window of it, and only the remaining "
            "gap is generated.",
            {"passes_total": 1, "pass_current": 0, "step": 0,
             "steps": steps, "phase": "planned"})
    require_rebels_krea_nodes()
    placed_image = work_source.resize(
        (gen_placement.width, gen_placement.height), Image.LANCZOS)
    direction, shave = _krea2_direction(gen_placement,
                                         mode["generation"])
    if shave:
        placed_image = placed_image.resize(
            (placed_image.width, max(16, placed_image.height - 16)),
            Image.LANCZOS)
    token = uuid.uuid4().hex[:12]
    image_name = upload_image(placed_image,
                              f"wallpaper_krea2_{token}.png")
    workflow = build_krea2_workflow(image_name, prompt, seed, steps,
                                    mode["generation"],
                                    direction=direction)
    state = {"pass_current": 1, "passes_total": 1, "step": 0,
             "steps": steps, "phase": "generating", "step_progress": False}
    label = "Krea 2 pass 1 of 1 (single-pass, whole canvas). "

    def _on_step(value, maximum, state=state, label=label):
        state.update(step=value, steps=maximum, step_progress=True)
        progress(label + f"Step {value} of {maximum}.", dict(state))

    progress(label + "Starting...", dict(state))
    generated = run_comfy(
        workflow,
        lambda m: progress(label + m, dict(state)),
        on_step=_on_step, cancel_event=cancel_event,
        on_feed=feed_callback(state))
    if generated.size != mode["generation"]:
        generated = generated.resize(mode["generation"], Image.LANCZOS)
    progress(label + "Pass finished.",
             dict(state, step=state["steps"], pass_completed=1))
    pre_finish = generated.copy()
    image, info = finish_result(generated, finish_source, preset_key,
                                mode_key, ultrawide_7680, profile,
                                model=model, interior_redrawn=True)
    info["placement"] = (placement_state if large else
                         {"mode": placement_info["mode"],
                          "offset": placement_info["offset"],
                          "fell_back": placement_info["fell_back"],
                          "placed": placement_info["placed"],
                          "visible": placement_info["visible"]})
    margin = _feather_px(mode["generation"],
                         _seam_scale(mode["generation"]))
    info.update({
        "engine": "krea2",
        "prompt_route": "krea2",
        "outpaint_method": "single-pass Krea 2 registered outpaint "
                           "(community krea2-outpaint LoRA on Krea 2 "
                           "Turbo: source registered into the canvas "
                           "at the placement box, whole frame "
                           "generated), original composited back",
        "outpaint_passes": 1, "passes": 1,
        "prompt_sent": prompt})
    if state_out is not None:
        padded = mode["kind"] == "padded-full"
        state_out.clear(); state_out.update({
            "engine": "flux", "frame_image": pre_finish,
            "known_image": None, "known_rect": None,
            "coordinate_size": tuple(preset["final"] if padded
                                     else mode["generation"]),
            "frame_crop": ([0, 0, preset["final"][0], preset["final"][1]]
                           if padded else None),
            "comfyui_returned_size": list(pre_finish.size),
            "frame_interior": "original pixels at generation size "
                              "inside the rectangle; single-pass "
                              "Krea 2 outside it",
            "native_original": gen_placement,
            "generation_final_original": Placement(
                **info["source_placement"]),
            "placement": placement_state,
            "qwen_stages": None,
            "flux": {"mode_kind": mode["kind"],
                     "generation_size": list(mode["generation"]),
                     "crop": ([0, 0, preset["final"][0],
                               preset["final"][1]] if padded else None),
                     "passes": 1, "single_pass": True,
                     "route": "krea2", "margin_px": margin},
            "seam_known": None, "seam_original": info.get("seam_treatment"),
            "route_extra": {"seed": seed, "steps": steps}})
    return image, info



# ----------------------------------------------------------------------
# Auto-describe (2.2.0).  An empty Wallpaper prompt box used to send
# the engines a blank or background-only prompt, and every bad
# extension traced back to that: the engines cannot see the photo,
# so they invent the scene.  With auto-describe on (the default),
# PanGen captions the source photo first -- locally, with the
# Qwen3-VL vision model already on disk for the Qwen and Ideogram
# packs, through ComfyUI's own core Generate Text + Save Text nodes
# -- and uses the caption as the job's prompt for whichever engine
# runs, the default Qwen staged route included: its prompt builder
# takes the caption as the Scene description, exactly like a typed
# whole-picture description.  A typed prompt is never touched.
# Captioning problems never fail the job: the old blank behaviour
# runs and a plain note lands on the result instead.
# ----------------------------------------------------------------------

AUTO_DESCRIBE_FILENAME = "auto-describe.json"
CAPTION_MODEL_FILE = IDEOGRAM_FILES["clip"]
CAPTION_TIMEOUT_SECONDS = 600
CAPTION_INSTRUCTION = (
    "Describe this photo in one detailed paragraph, written as a "
    "prompt for an image generator that must recreate and extend "
    "this exact scene. Cover the main subject in detail -- who or "
    "what it is, appearance, clothing, pose and expression -- then "
    "the setting and background, the real objects visible at the "
    "left and right edges of the frame, and the lighting, colours "
    "and photographic style. Be specific and factual: describe only "
    "what is actually visible. Write only the description, as one "
    "paragraph, with no introduction and no bullet points, and end "
    "with the word photorealistic.")

_caption_node_cache = "unset"
_caption_cache = {}


def _auto_describe_enabled(data_dir=None):
    """The Settings toggle, as an app-data file the window writes.

    Absent or unreadable means ON: the toggle defaults on, and a
    damaged settings file must not silently turn the feature off.
    """
    path = Path(data_dir or APP_DATA_DIR) / AUTO_DESCRIBE_FILENAME
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except Exception:
        return True
    if isinstance(data, dict) and isinstance(data.get("auto_describe"), bool):
        return data["auto_describe"]
    return True


def _caption_file_spec():
    """The Qwen3-VL encoder's own file spec, from whichever pack
    lists it (the Qwen packs and the Ideogram pack all carry it)."""
    for pack in MODEL_PACKS.values():
        for spec in pack["files"]:
            if spec["name"] == CAPTION_MODEL_FILE:
                return spec
    return None


def _caption_model_installed():
    spec = _caption_file_spec()
    comfy = _comfy_dir()
    if spec is None or comfy is None:
        return False
    return bool(_file_status(comfy, spec)["installed"])


def _caption_node_class():
    """Which core text-generation node this ComfyUI offers:
    TextGenerateV2, its older TextGenerate form, or None.  Probed
    once per backend run, the same /object_info way the other node
    checks work; a probe error reads as unavailable, never fatal."""
    global _caption_node_cache
    if _caption_node_cache != "unset":
        return _caption_node_cache
    found = None
    try:
        save = _request_json(
            COMFY_URL + "/object_info/SaveText", timeout=10)
        if isinstance(save, dict) and save:
            for candidate in ("TextGenerateV2", "TextGenerate"):
                info = _request_json(
                    COMFY_URL + "/object_info/" + candidate, timeout=10)
                if isinstance(info, dict) and info:
                    found = candidate
                    break
    except Exception:
        found = None
    _caption_node_cache = found
    return found


def build_caption_workflow(image_name, node_class):
    """The caption graph: the on-disk Qwen3-VL (no LoRA, so the
    base instruct model answers in plain prose) reads the photo
    and Save Text hands the paragraph back through /history.

    TextGenerateV2 declares its images as a V3 autogrow input, so
    the photo travels as the flat dotted key "images.image1" --
    the same contract the Ideogram 4.6 graph fix (2.1.2) follows.
    The older TextGenerate takes a plain "image" link instead.
    sampling_mode "off" is greedy decoding: the same photo earns
    the same description every time."""
    generate = {"clip": ["1", 0], "prompt": CAPTION_INSTRUCTION,
                "max_length": 512, "sampling_mode": "off"}
    if node_class == "TextGenerateV2":
        generate["images.image1"] = ["2", 0]
    else:
        generate["image"] = ["2", 0]
    return {
        "1": {"class_type": "CLIPLoader",
              "inputs": {"clip_name": CAPTION_MODEL_FILE,
                         "type": "ideogram4"}},
        "2": {"class_type": "LoadImage", "inputs": {"image": image_name}},
        "3": {"class_type": node_class, "inputs": generate},
        "4": {"class_type": "SaveText",
              "inputs": {"text": ["3", 0],
                         "filename_prefix": "pangen_autodescribe",
                         "format": "txt"}},
    }


def _clean_caption(text):
    """One flowing paragraph, or "" when nothing usable came back."""
    text = (text or "").strip()
    text = re.sub(r"^```[a-zA-Z]*\s*", "", text)
    text = re.sub(r"\s*```$", "", text)
    text = " ".join(text.split())
    if len(text) >= 2 and text[0] == text[-1] and text[0] in "\"'":
        text = text[1:-1].strip()
    if len(text) > 1600:
        cut = text[:1600]
        end = max(cut.rfind(". "), cut.rfind("! "), cut.rfind("? "))
        text = cut[:end + 1] if end > 400 else cut.rstrip() + "…"
    return text if len(text) >= 10 else ""


def run_comfy_text(workflow, cancel_event=None,
                   timeout_seconds=CAPTION_TIMEOUT_SECONDS):
    """run_comfy's sibling for text: queue the workflow and return
    the Save Text node's paragraph from /history instead of an
    image.  Same cancel and error behaviour as an image job."""
    if cancel_event is not None and cancel_event.is_set():
        raise GenerationCancelled("Cancelled.")
    client_id = str(uuid.uuid4())
    queued = _request_json(COMFY_URL + "/prompt",
                           {"prompt": workflow, "client_id": client_id})
    prompt_id = queued.get("prompt_id")
    if not prompt_id:
        raise ComfyError("ComfyUI accepted the description job but "
                         "returned no job id.")
    started = time.monotonic()
    while True:
        if cancel_event is not None and cancel_event.is_set():
            _stop_comfy_prompt(prompt_id)
            raise GenerationCancelled("Cancelled.")
        if time.monotonic() - started >= timeout_seconds:
            _stop_comfy_prompt(prompt_id)
            raise ComfyError(
                "Describing the photo took too long, so the job went "
                "ahead without a description.")
        history = _request_json(COMFY_URL + "/history/"
                                + urllib.parse.quote(prompt_id, safe=""))
        entry = history.get(prompt_id) if isinstance(history, dict) else None
        if entry:
            status = entry.get("status") or {}
            if status.get("status_str") == "error":
                raise ComfyError(_comfy_status_error(status))
            for node_output in (entry.get("outputs") or {}).values():
                texts = (node_output.get("text")
                         if isinstance(node_output, dict) else None)
                if texts:
                    return str(texts[0])
            if status.get("completed") or status.get("status_str") in (
                    "success", "completed"):
                raise ComfyError("ComfyUI finished the description job "
                                 "but returned no text.")
        time.sleep(1)


def auto_describe(source, progress, cancel_event=None):
    """Caption one source photo for a blank-prompt Wallpaper job.

    Returns (caption, None) on success or (None, note) when the
    caption could not be produced; the note is written for the
    result card, in plain words.  Only a cancel raises.  Captions
    are cached by the photo's own pixels for the backend's run, so
    a trio of sizes or a batch of the same photo describes once.
    """
    if not _caption_model_installed():
        return None, ("Auto-describe did not run: it uses the Qwen3-VL "
                      "model from the Qwen or Ideogram pack, which is "
                      "not installed on this PC, so this job ran with "
                      "an empty prompt.")
    node_class = _caption_node_class()
    if node_class is None:
        return None, ("Auto-describe did not run: this ComfyUI has no "
                      "Generate Text node, so this job ran with an "
                      "empty prompt.")
    # The caption only ever sees the 1024px copy, so that copy is
    # also the cache key: two sizes of one photo describe once.
    thumb = source.copy()
    thumb.thumbnail((1024, 1024), Image.LANCZOS)
    cache_key = hashlib.sha256(
        str(thumb.size).encode() + thumb.convert("RGB").tobytes()
    ).hexdigest()
    if cache_key in _caption_cache:
        return _caption_cache[cache_key], None
    try:
        progress("Describing the photo for the prompt (auto-describe)…",
                 {"phase": "describing", "label": "Describing photo"})
        image_name = upload_image(
            thumb, f"pangen_autodescribe_{cache_key[:12]}.png")
        text = run_comfy_text(build_caption_workflow(image_name, node_class),
                              cancel_event=cancel_event)
        caption = _clean_caption(text)
        if not caption:
            return None, ("Auto-describe ran but produced no usable "
                          "description, so this job ran with an empty "
                          "prompt.")
    except GenerationCancelled:
        raise
    except Exception as exc:
        detail = str(exc).strip()
        if len(detail) > 160:
            detail = detail[:157].rstrip() + "…"
        return None, ("Auto-describe could not describe this photo"
                      + (f" ({detail})" if detail else "")
                      + ", so this job ran with an empty prompt.")
    _caption_cache[cache_key] = caption
    if len(_caption_cache) > 8:
        _caption_cache.pop(next(iter(_caption_cache)))
    return caption, None


def build_ideogram_workflow(canvas_name, prompt, seed, steps=12,
                            size=(1024, 1024), prefix="wallpaper_ideogram",
                            gguf_unet=None):
    """ComfyUI's official Ideogram 4.6 image-edit template, API form.

    The placed canvas is the reference image: Magic Prompt (the
    Qwen3-VL encoder with Ideogram's LoRA, strength 1 on the clip
    side only) expands the instruction into the structured caption
    the model was trained on, ReferenceMultiLatent encodes the
    canvas into the conditioning (VAE wired, or the reference is
    silently ignored), and one 12-step euler pass with the 4.6
    scheduler profile (mu 1.25, std 2.25, alpha 0.25) and no CFG
    regenerates the frame at the canvas size.  The template's
    Snapback node is deliberately omitted: its reference would be
    the padded canvas, so it would restore pad pixels; PanGen's
    composite of the original is the guarantee instead.  The text
    encoder loads on CPU: the int8 pair (9.59 + 9.35 GB) is a
    24GB-card set, and on 16GB the encoder must offload or the
    backbone has nowhere to live.

    The GGUF variant (2.2.2, ``gguf_unet`` set) changes exactly
    two nodes: the backbone loads through molbal's
    UnetLoaderGGUFDynamicVRAM instead of UNETLoader, and the
    encoder loads on the default device instead of CPU -- the
    route exists so ComfyUI's model management moves the encoder
    in and out of VRAM around the smaller GGUF backbone.  Magic
    Prompt only ever consumes the CLIP, and ReferenceMultiLatent
    only the conditioning, so the rest of the graph is
    byte-identical by design.

    Wiring contract that 2.1.0 got wrong (fixed in 2.1.2): both
    nodes' `images` inputs are ComfyUI V3 Autogrow inputs, which
    the API prompt carries as FLAT DOTTED KEYS -- Magic Prompt's
    slots are named image1..image50 (TemplateNames), Reference
    Multi Latent's are image0..image99 (TemplatePrefix) -- and
    the executor nests them into the dict the node's code reads
    (`(images or {}).values()`).  A plain `"images": [node, slot]`
    link instead hands the node the raw image tensor, whose
    truthiness check raises "Boolean value of Tensor with more
    than one value is ambiguous" and the job dies in 3 seconds.
    ReferenceMultiLatent's `resolution` is a DynamicCombo: the
    API value is the plain option string ("keep resolution");
    the executor wraps it into the dict the node indexes.
    """
    width, height = int(size[0]), int(size[1])
    if gguf_unet:
        unet_node = {"class_type": "UnetLoaderGGUFDynamicVRAM",
                     "inputs": {"unet_name": gguf_unet}}
        clip_device = "default"
    else:
        unet_node = {"class_type": "UNETLoader", "inputs": {
            "unet_name": IDEOGRAM_FILES["unet"],
            "weight_dtype": "default"}}
        clip_device = "cpu"
    return {
     "1": unet_node,
     "2": {"class_type": "CLIPLoader", "inputs": {
         "clip_name": IDEOGRAM_FILES["clip"], "type": "ideogram4",
         "device": clip_device}},
     "3": {"class_type": "VAELoader", "inputs": {
         "vae_name": IDEOGRAM_FILES["vae"]}},
     "4": {"class_type": "LoraLoader", "inputs": {
         "model": ["1", 0], "clip": ["2", 0],
         "lora_name": IDEOGRAM_FILES["lora"],
         "strength_model": 0.0, "strength_clip": 1.0}},
     "5": {"class_type": "LoadImage", "inputs": {"image": canvas_name}},
     "6": {"class_type": "Ideogram46MagicPrompt", "inputs": {
         "clip": ["4", 1], "prompt": prompt, "seed": int(seed),
         "width": width, "height": height, "max_length": 8192,
         "temperature": 0.7, "top_k": 20, "top_p": 0.8,
         "images.image1": ["5", 0]}},
     "7": {"class_type": "CLIPTextEncode", "inputs": {
         "text": ["6", 0], "clip": ["2", 0]}},
     "8": {"class_type": "ReferenceMultiLatent", "inputs": {
         "positive": ["7", 0], "vae": ["3", 0],
         "resolution": "keep resolution",
         "images.image0": ["5", 0]}},
     "9": {"class_type": "BasicGuider", "inputs": {
         "model": ["1", 0], "conditioning": ["8", 0]}},
     "10": {"class_type": "Ideogram4Scheduler", "inputs": {
         "steps": int(steps), "width": width, "height": height,
         "mu": 1.25, "std": 2.25, "alpha": 0.25}},
     "11": {"class_type": "KSamplerSelect", "inputs": {
         "sampler_name": "euler"}},
     "12": {"class_type": "RandomNoise", "inputs": {
         "noise_seed": int(seed)}},
     "13": {"class_type": "SamplerCustomAdvanced", "inputs": {
         "noise": ["12", 0], "guider": ["9", 0], "sampler": ["11", 0],
         "sigmas": ["10", 0], "latent_image": ["8", 2]}},
     "14": {"class_type": "VAEDecode", "inputs": {
         "samples": ["13", 0], "vae": ["3", 0]}},
     "15": {"class_type": "SaveImage", "inputs": {
         "images": ["14", 0], "filename_prefix": prefix}}}


def generate_ideogram_one(source, preset_key, mode_key, prompt, seed,
                          steps, guidance, ultrawide_7680, progress,
                          profile=None, model=None, cancel_event=None,
                          state_out=None, placement_spec=None):
    """Ideogram 4.6 dev as a Wallpaper engine (2.1.0): ONE
    precise-edit pass over the placed canvas on ComfyUI's official
    edit template, then finish_result composites the original back
    (interior_redrawn=True), so the stored state has the Fill
    route's shape.  The prompt is the user's instruction as-is
    (blank gets IDEOGRAM_DEFAULT_PROMPT in the worker); Magic
    Prompt expands it in the graph.  ``guidance`` is recorded, not
    applied: the 4.6 profile has no CFG.  A model def carrying an
    ``ideogram_route`` runs the GGUF variant (2.2.2) -- its own
    backbone file, the fork loader, and a plain refusal when
    ComfyUI has not loaded that loader; the INT8 route is never
    substituted for it, nor it for the INT8 route.
    """
    gguf_unet = ideogram_gguf_unet(model)
    if gguf_unet:
        require_ideogram_gguf_node()
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    source = flatten_on_white(source)[0]
    placed_final, visible_final, placement_info = resolve_placement(
        source.size, preset["final"], preset["anchor"], placement_spec)
    large = (placement_info["mode"] == PLACEMENT_LARGE
             and not placement_info["fell_back"])
    gen_placement = generation_placement(
        visible_final, preset["final"], mode["generation"],
        mode["kind"])
    if large:
        gen_placed = (placed_final if mode["kind"] == "padded-full"
                      else scaled_placement(placed_final, preset["final"],
                                            mode["generation"]))
        work_source = visible_crop(source, gen_placed, gen_placement)
        finish_source = visible_crop(source, placed_final, visible_final)
        placement_state = {"mode": placement_info["mode"],
                           "offset": placement_info["offset"],
                           "fell_back": False,
                           "placed": asdict(gen_placed),
                           "visible": asdict(gen_placement)}
    else:
        work_source = finish_source = source
        placement_state = None
    progress("Planned 1 edit pass (Ideogram 4.6 dev, single-pass), "
             f"{steps} steps.",
             {"passes_total": 1, "pass_current": 0, "step": 0,
              "steps": steps, "phase": "planned"})
    if placement_info["mode"] == PLACEMENT_LARGE:
        progress(
            "Large subject cannot cover this frame's width at the "
            "large size (or the photo is already that big placed "
            "whole), so the whole photo was placed as usual."
            if placement_info["fell_back"] else
            "Large subject: the photo is placed bigger, the frame "
            "keeps the chosen window of it, and only the remaining "
            "gap is generated.",
            {"passes_total": 1, "pass_current": 0, "step": 0,
             "steps": steps, "phase": "planned"})
    placed_image = work_source.resize(
        (gen_placement.width, gen_placement.height), Image.LANCZOS)
    canvas = _fill_canvas(placed_image, gen_placement, mode["generation"])
    token = hashlib.sha1(
        f"{seed}-{preset_key}-{mode_key}-ideogram".encode()).hexdigest()[:12]
    image_name = upload_image(canvas, f"wallpaper_ideogram_{token}.png")
    workflow = build_ideogram_workflow(image_name, prompt, seed, steps,
                                       mode["generation"],
                                       gguf_unet=gguf_unet)
    state = {"pass_current": 1, "passes_total": 1, "step": 0,
             "steps": steps, "phase": "generating", "step_progress": False}
    label = "Ideogram 4.6 pass 1 of 1 (single-pass, whole canvas). "

    def _on_step(value, maximum, state=state, label=label):
        state.update(step=value, steps=maximum, step_progress=True)
        progress(label + f"Step {value} of {maximum}.", dict(state))

    progress(label + "Starting...", dict(state))
    generated = run_comfy(
        workflow,
        lambda m: progress(label + m, dict(state)),
        on_step=_on_step, cancel_event=cancel_event,
        on_feed=feed_callback(state))
    if generated.size != mode["generation"]:
        generated = generated.resize(mode["generation"], Image.LANCZOS)
    progress(label + "Pass finished.",
             dict(state, step=state["steps"], pass_completed=1))
    pre_finish = generated.copy()
    image, info = finish_result(generated, finish_source, preset_key,
                                mode_key, ultrawide_7680, profile,
                                model=model, interior_redrawn=True)
    info["placement"] = (placement_state if large else
                         {"mode": placement_info["mode"],
                          "offset": placement_info["offset"],
                          "fell_back": placement_info["fell_back"],
                          "placed": placement_info["placed"],
                          "visible": placement_info["visible"]})
    margin = _feather_px(mode["generation"],
                         _seam_scale(mode["generation"]))
    if gguf_unet:
        quant = (gguf_unet.removeprefix("ideogram_4.6_dev-")
                 .removesuffix(".gguf"))
        method = ("single-pass Ideogram 4.6 dev precise "
                  f"edit (GGUF {quant} backbone, molbal "
                  "ComfyUI-GGUF Dynamic VRAM loader; official "
                  "ComfyUI edit template: placed canvas as "
                  "reference, Magic Prompt caption, 12 steps "
                  "no CFG), original composited back by PanGen")
    else:
        method = ("single-pass Ideogram 4.6 dev precise "
                  "edit (official ComfyUI edit template: "
                  "placed canvas as reference, Magic Prompt "
                  "caption, 12 steps no CFG), original "
                  "composited back by PanGen")
    info.update({
        "engine": "ideogram",
        "prompt_route": "ideogram",
        "outpaint_method": method,
        "outpaint_passes": 1, "passes": 1,
        "prompt_sent": prompt})
    if state_out is not None:
        padded = mode["kind"] == "padded-full"
        state_out.clear(); state_out.update({
            "engine": "flux", "frame_image": pre_finish,
            "known_image": None, "known_rect": None,
            "coordinate_size": tuple(preset["final"] if padded
                                     else mode["generation"]),
            "frame_crop": ([0, 0, preset["final"][0], preset["final"][1]]
                           if padded else None),
            "comfyui_returned_size": list(pre_finish.size),
            "frame_interior": "original pixels at generation size "
                              "inside the rectangle; single-pass "
                              "Ideogram 4.6 outside it",
            "native_original": gen_placement,
            "generation_final_original": Placement(
                **info["source_placement"]),
            "placement": placement_state,
            "qwen_stages": None,
            "flux": {"mode_kind": mode["kind"],
                     "generation_size": list(mode["generation"]),
                     "crop": ([0, 0, preset["final"][0],
                               preset["final"][1]] if padded else None),
                     "passes": 1, "single_pass": True,
                     "route": "ideogram", "margin_px": margin},
            "seam_known": None, "seam_original": info.get("seam_treatment"),
            "route_extra": {"seed": seed, "steps": steps}})
    return image, info


def build_moss_workflow(source_name, prompt, seed, steps=8,
                        padding=(0, 0, 0, 0), prefix="wallpaper_moss"):
    """The official MOSS AnyPaint API graph (alexw5702-afk nodes).

    The source is the placed photo alone; Prepare pads it by the
    placement margins and builds the semantic reference (source
    read at a 384 px maximum edge), known image and keep mask with
    its 32 px boundary redraw band; Encode conditions on all three;
    one 8-step euler/simple pass at CFG 1.0 with the AnyPaint and
    DMD2 LoRAs at 1.0 and the KV-cache model patch holds known
    pixels during sampling.  The decoded output can still shift
    pixels, so PanGen's composite of the original is the
    pixel-real guarantee, exactly as labelled.
    """
    left, top, right, bottom = (int(v) for v in padding)
    return {
     "1": {"class_type": "UNETLoader", "inputs": {
         "unet_name": MOSS_FILES["unet"], "weight_dtype": "default"}},
     "2": {"class_type": "LoraLoaderModelOnly", "inputs": {
         "model": ["1", 0], "lora_name": MOSS_FILES["anypaint"],
         "strength_model": 1.0}},
     "3": {"class_type": "LoraLoaderModelOnly", "inputs": {
         "model": ["2", 0], "lora_name": MOSS_FILES["dmd2"],
         "strength_model": 1.0}},
     "4": {"class_type": "MOSSAnyPaintModelPatch", "inputs": {
         "model": ["3", 0], "kv_cache": True}},
     "5": {"class_type": "CLIPLoader", "inputs": {
         "clip_name": MOSS_FILES["clip"], "type": "moss_image"}},
     "6": {"class_type": "VAELoader", "inputs": {
         "vae_name": MOSS_FILES["vae"]}},
     "7": {"class_type": "LoadImage", "inputs": {"image": source_name}},
     "8": {"class_type": "MOSSAnyPaintPrepare", "inputs": {
         "source": ["7", 0], "generated_mask": ["7", 1],
         "left": left, "top": top, "right": right, "bottom": bottom,
         "reference_max_edge": 384, "boundary_redraw_px": 32}},
     "9": {"class_type": "MOSSAnyPaintEncode", "inputs": {
         "clip": ["5", 0], "vae": ["6", 0],
         "semantic_reference": ["8", 0], "known_image": ["8", 1],
         "keep_mask": ["8", 3], "prompt": prompt}},
     "10": {"class_type": "CLIPTextEncode", "inputs": {
         "text": "", "clip": ["5", 0]}},
     "11": {"class_type": "KSampler", "inputs": {
         "model": ["4", 0], "positive": ["9", 0],
         "negative": ["10", 0], "latent_image": ["9", 1],
         "seed": int(seed), "steps": int(steps), "cfg": 1.0,
         "sampler_name": "euler", "scheduler": "simple",
         "denoise": 1.0}},
     "12": {"class_type": "VAEDecode", "inputs": {
         "samples": ["11", 0], "vae": ["6", 0]}},
     "13": {"class_type": "SaveImage", "inputs": {
         "images": ["12", 0], "filename_prefix": prefix}}}


def generate_moss_one(source, preset_key, mode_key, prompt, seed,
                      steps, guidance, ultrawide_7680, progress,
                      profile=None, model=None, cancel_event=None,
                      state_out=None, placement_spec=None):
    """MOSS AnyPaint as a Wallpaper engine (2.1.0): ONE outpaint
    pass where Prepare pads the placed photo by the placement
    margins, then finish_result composites the original back
    (interior_redrawn=True).  MOSS-Image-Base is a ~1-2 MP class
    model, so generation is capped near 2.1 MP preserving aspect
    and resized back to the mode's generation size before the
    composite; the working size is recorded in info.  ``guidance``
    is recorded, not applied: the profile is CFG 1.0.
    """
    require_moss_nodes()
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    source = flatten_on_white(source)[0]
    placed_final, visible_final, placement_info = resolve_placement(
        source.size, preset["final"], preset["anchor"], placement_spec)
    large = (placement_info["mode"] == PLACEMENT_LARGE
             and not placement_info["fell_back"])
    gen_placement = generation_placement(
        visible_final, preset["final"], mode["generation"],
        mode["kind"])
    if large:
        gen_placed = (placed_final if mode["kind"] == "padded-full"
                      else scaled_placement(placed_final, preset["final"],
                                            mode["generation"]))
        work_source = visible_crop(source, gen_placed, gen_placement)
        finish_source = visible_crop(source, placed_final, visible_final)
        placement_state = {"mode": placement_info["mode"],
                           "offset": placement_info["offset"],
                           "fell_back": False,
                           "placed": asdict(gen_placed),
                           "visible": asdict(gen_placement)}
    else:
        work_source = finish_source = source
        placement_state = None
    progress("Planned 1 outpaint pass (MOSS AnyPaint, single-pass), "
             f"{steps} steps.",
             {"passes_total": 1, "pass_current": 0, "step": 0,
              "steps": steps, "phase": "planned"})
    if placement_info["mode"] == PLACEMENT_LARGE:
        progress(
            "Large subject cannot cover this frame's width at the "
            "large size (or the photo is already that big placed "
            "whole), so the whole photo was placed as usual."
            if placement_info["fell_back"] else
            "Large subject: the photo is placed bigger, the frame "
            "keeps the chosen window of it, and only the remaining "
            "gap is generated.",
            {"passes_total": 1, "pass_current": 0, "step": 0,
             "steps": steps, "phase": "planned"})
    gen_w, gen_h = mode["generation"]
    scale = min(1.0, (MOSS_MAX_PIXELS / float(gen_w * gen_h)) ** 0.5)
    work_w = max(64, int(round(gen_w * scale / 16.0)) * 16)
    work_h = max(64, int(round(gen_h * scale / 16.0)) * 16)
    ratio_x, ratio_y = work_w / gen_w, work_h / gen_h
    placed_w = max(16, int(round(gen_placement.width * ratio_x)))
    placed_h = max(16, int(round(gen_placement.height * ratio_y)))
    left = max(0, int(round(gen_placement.x * ratio_x)))
    top = max(0, int(round(gen_placement.y * ratio_y)))
    right = max(0, work_w - left - placed_w)
    bottom = max(0, work_h - top - placed_h)
    placed_image = work_source.resize((placed_w, placed_h), Image.LANCZOS)
    token = hashlib.sha256(
        f"{seed}-{preset_key}-{mode_key}-moss".encode()).hexdigest()[:12]
    image_name = upload_image(placed_image, f"wallpaper_moss_{token}.png")
    workflow = build_moss_workflow(image_name, prompt, seed, steps,
                                   (left, top, right, bottom))
    state = {"pass_current": 1, "passes_total": 1, "step": 0,
             "steps": steps, "phase": "generating", "step_progress": False}
    label = "MOSS AnyPaint pass 1 of 1 (single-pass, known pixels held). "

    def _on_step(value, maximum, state=state, label=label):
        state.update(step=value, steps=maximum, step_progress=True)
        progress(label + f"Step {value} of {maximum}.", dict(state))

    progress(label + "Starting...", dict(state))
    generated = run_comfy(
        workflow,
        lambda m: progress(label + m, dict(state)),
        on_step=_on_step, cancel_event=cancel_event,
        on_feed=feed_callback(state))
    if generated.size != mode["generation"]:
        generated = generated.resize(mode["generation"], Image.LANCZOS)
    progress(label + "Pass finished.",
             dict(state, step=state["steps"], pass_completed=1))
    pre_finish = generated.copy()
    image, info = finish_result(generated, finish_source, preset_key,
                                mode_key, ultrawide_7680, profile,
                                model=model, interior_redrawn=True)
    info["placement"] = (placement_state if large else
                         {"mode": placement_info["mode"],
                          "offset": placement_info["offset"],
                          "fell_back": placement_info["fell_back"],
                          "placed": placement_info["placed"],
                          "visible": placement_info["visible"]})
    margin = _feather_px(mode["generation"],
                         _seam_scale(mode["generation"]))
    info.update({
        "engine": "moss",
        "prompt_route": "moss",
        "outpaint_method": "single-pass MOSS AnyPaint outpaint "
                           "(community adapter on MOSS-Image-Base; "
                           "known pixels held during sampling, "
                           "32 px redraw band, 384 px semantic "
                           "reference), original composited back "
                           "by PanGen",
        "outpaint_passes": 1, "passes": 1,
        "working_size": [work_w, work_h],
        "prompt_sent": prompt})
    if state_out is not None:
        padded = mode["kind"] == "padded-full"
        state_out.clear(); state_out.update({
            "engine": "flux", "frame_image": pre_finish,
            "known_image": None, "known_rect": None,
            "coordinate_size": tuple(preset["final"] if padded
                                     else mode["generation"]),
            "frame_crop": ([0, 0, preset["final"][0], preset["final"][1]]
                           if padded else None),
            "comfyui_returned_size": list(pre_finish.size),
            "frame_interior": "original pixels at generation size "
                              "inside the rectangle; single-pass "
                              "MOSS AnyPaint outside it",
            "native_original": gen_placement,
            "generation_final_original": Placement(
                **info["source_placement"]),
            "placement": placement_state,
            "qwen_stages": None,
            "flux": {"mode_kind": mode["kind"],
                     "generation_size": list(mode["generation"]),
                     "crop": ([0, 0, preset["final"][0],
                               preset["final"][1]] if padded else None),
                     "passes": 1, "single_pass": True,
                     "route": "moss", "margin_px": margin},
            "seam_known": None, "seam_original": info.get("seam_treatment"),
            "route_extra": {"seed": seed, "steps": steps}})
    return image, info


def generate_fullframe_one(source, preset_key, mode_key, prompt, seed,
                           steps, guidance, ultrawide_7680, progress,
                           profile=None, model=None, cancel_event=None,
                           state_out=None, placement_spec=None):
    """Full-frame (2.1.0): the Gemini-style engine.  The photo is
    placed on the target canvas with the current Placement setting
    and Qwen-Image-Edit 2.1 regenerates the ENTIRE frame in one
    pass from the prompt as scene instruction -- the person is
    repainted, not preserved, and NO composite of the original
    happens afterwards.  That is the whole point of the engine,
    and everything downstream is told so: the info carries no
    source placement, and state_out is deliberately left empty,
    so the result stores no generation state and a later upscale
    is a plain AI upscale of the generated frame (the app's
    finished-pixels fallback), never a recomposite.

    Generation runs at the Edit route's own size for the target
    aspect on the active profile (the QWEN_EDIT_BUDGETS budgets);
    delivery is at the exact target size through the existing
    Remacri upscale path when the target is bigger than the
    native frame, Lanczos when smaller, and the 7680 ultrawide
    file is sized on from the final frame exactly like
    finish_result does it (Lanczos, never claimed as native).
    ``guidance`` is the shared wallpaper-job argument; the Edit
    graph fixes CFG 1, so it is recorded, not applied.  ``prompt``
    arrives ready from the worker: the user's words as written,
    or FULL_FRAME_DEFAULT_PROMPT when blank.
    """
    profile = profile or ACTIVE_PROFILE
    preset = get_presets(profile)[preset_key]
    mode = preset["modes"][mode_key]
    source = flatten_on_white(source)[0]
    placed_final, visible_final, placement_info = resolve_placement(
        source.size, preset["final"], preset["anchor"], placement_spec)
    large = (placement_info["mode"] == PLACEMENT_LARGE
             and not placement_info["fell_back"])
    gen_placement = generation_placement(
        visible_final, preset["final"], mode["generation"],
        mode["kind"])
    if large:
        gen_placed = (placed_final if mode["kind"] == "padded-full"
                      else scaled_placement(placed_final, preset["final"],
                                            mode["generation"]))
        work_source = visible_crop(source, gen_placed, gen_placement)
        placement_state = {"mode": placement_info["mode"],
                           "offset": placement_info["offset"],
                           "fell_back": False,
                           "placed": asdict(gen_placed),
                           "visible": asdict(gen_placement)}
    else:
        work_source = source
        placement_state = None
    budget_key = "safe" if mode_key == "safe" else "standard"
    resolution, native = _qwen_edit_native(
        mode["generation"], QWEN_EDIT_BUDGETS[profile][budget_key])
    progress("Planned 1 full-frame pass (Qwen Edit regenerates the "
             f"whole picture), {steps} steps.",
             {"passes_total": 1, "pass_current": 0, "step": 0,
              "steps": steps, "phase": "planned"})
    if placement_info["mode"] == PLACEMENT_LARGE:
        progress(
            "Large subject cannot cover this frame's width at the "
            "large size (or the photo is already that big placed "
            "whole), so the whole photo was placed as usual."
            if placement_info["fell_back"] else
            "Large subject: the photo is placed bigger, the frame "
            "keeps the chosen window of it, and the whole frame is "
            "regenerated from that placement.",
            {"passes_total": 1, "pass_current": 0, "step": 0,
             "steps": steps, "phase": "planned"})
    require_qwen_edit_nodes()
    placed_image = work_source.resize(
        (gen_placement.width, gen_placement.height), Image.LANCZOS)
    canvas = _fill_canvas(placed_image, gen_placement,
                          mode["generation"])
    token = uuid.uuid4().hex[:12]
    image_name = upload_image(canvas,
                              f"wallpaper_fullframe_{token}.png")
    workflow = build_qwen_edit_workflow(
        image_name, prompt, seed, resolution, steps=steps,
        prefix="wallpaper_fullframe")
    state = {"pass_current": 1, "passes_total": 1, "step": 0,
             "steps": steps, "phase": "generating", "step_progress": False}
    label = "Full-frame pass 1 of 1 (whole picture regenerated). "

    def _on_step(value, maximum, state=state, label=label):
        state.update(step=value, steps=maximum, step_progress=True)
        progress(label + f"Step {value} of {maximum}.", dict(state))

    progress(label + "Starting...", dict(state))
    generated = run_comfy(
        workflow,
        lambda m: progress(label + m, dict(state)),
        on_step=_on_step, cancel_event=cancel_event,
        on_feed=feed_callback(state))
    progress(label + "Pass finished. Sizing to the target frame...",
             dict(state, step=state["steps"], pass_completed=1))
    final_size = tuple(preset["final"])
    output_size = ((7680, 2160)
                   if preset_key == "ultrawide" and ultrawide_7680
                   else final_size)
    image = generated
    layer = None
    if image.size != final_size:
        image, layer = render_upscale_layer(
            image, final_size, upscale_model_def("remacri"),
            lambda m: progress(m, dict(state, phase="upscaling")),
            cancel_event, "generated frame")
    if output_size != final_size:
        image = image.resize(output_size, Image.LANCZOS)
    info = {
        "preset": preset_key,
        "mode": mode_key,
        "native_generation_resolution": list(native),
        "final_file_resolution": list(output_size),
        # No composite of the original exists for this engine, so
        # there is no source placement to record -- claiming one
        # would be a lie in the result's own data.
        "source_placement": None,
        "native_source_placement": None,
        "seam_treatment": None,
        "native_7680_generation": False,
        "hardware_profile": profile,
        "model_file": QWEN_FILES["unet"],
        "model": (model or {}).get("label"),
        "model_label": (model or {}).get("label"),
        "model_key": (model or {}).get("key"),
        "model_files": [spec["name"] for spec in
                        _wallpaper_required_specs("qwen_full_frame")],
        "prompt_route": "full_frame",
        "qwen_variant": None,
        "engine": "full_frame",
        "prompt_sent": prompt,
        "outpaint_method": "full-frame regeneration (Qwen-Image-"
                           "Edit 2.1): the placed photo and the "
                           "prompt go in, the model repaints the "
                           "ENTIRE frame in one pass -- person, "
                           "outfit and setting included -- and no "
                           "original pixels are composited back",
        "outpaint_passes": 1, "passes": 1,
        "placement": (placement_state if large else
                      {"mode": placement_info["mode"],
                       "offset": placement_info["offset"],
                       "fell_back": placement_info["fell_back"],
                       "placed": placement_info["placed"],
                       "visible": placement_info["visible"]}),
        "full_frame": {"native_size": list(native),
                       "resolution_budget": resolution,
                       "delivery_layer": layer},
    }
    # state_out stays empty on purpose: no generation state, so
    # _store_wallpaper_state declines and any later upscale uses
    # the finished pixels only.
    return image, info


def build_qwen_workflow(image_name, prompt, seed, steps=25, variant="current"):
    """Core-node Qwen 2.1 outpaint graph.  The Autogrow reference slot is
    the flat dotted API key ``images.image_1`` -- the nested/flat forms are
    silently dropped by ComfyUI.  No Set Latent Noise Mask (the LoRA card
    warns it draws a visible rectangle at the seam).  Qwen v2 · Original and
    Qwen v2 return the identical graph for the same prompt;
    v1 changes the LoRA filename and nothing else."""
    files = qwen_files_for(variant=variant)
    return {
        "1": {"class_type": "UNETLoader", "inputs": {
            "unet_name": files["unet"], "weight_dtype": "default"}},
        "2": {"class_type": "LoraLoaderModelOnly", "inputs": {
            "model": ["1", 0], "lora_name": files["lora"],
            "strength_model": 1.0}},
        "3": {"class_type": "CLIPLoader", "inputs": {
            "clip_name": files["clip"], "type": "qwen_image",
            "device": "default"}},
        "4": {"class_type": "VAELoader", "inputs": {"vae_name": files["vae"]}},
        "5": {"class_type": "LoadImage", "inputs": {"image": image_name}},
        "6": {"class_type": "TextEncodeQwenImage21", "inputs": {
            "clip": ["3", 0], "prompt": prompt, "negative_prompt": "",
            "vae": ["4", 0], "resolution": 0, "images.image_1": ["5", 0]}},
        "7": {"class_type": "KSampler", "inputs": {
            "model": ["2", 0], "seed": int(seed), "steps": int(steps),
            "cfg": 1.0, "sampler_name": "euler", "scheduler": "simple",
            "positive": ["6", 0], "negative": ["6", 1],
            "latent_image": ["6", 2], "denoise": 1.0}},
        "8": {"class_type": "VAEDecode", "inputs": {
            "samples": ["7", 0], "vae": ["4", 0]}},
        "9": {"class_type": "SplitImageWithAlpha", "inputs": {"image": ["8", 0]}},
        "10": {"class_type": "SaveImage", "inputs": {
            "images": ["9", 0], "filename_prefix": "wallpaper_qwen"}},
    }


def qwen_canvas(source, preset_key, mode_key, variant="current"):
    """Whole photo, uncropped, on flat #808080 at the Qwen native size."""
    preset = PRESETS_16GB[preset_key]
    if _qwen_variant(variant=variant) == "v1":
        mode_key = "safe"       # v1 trained at <= about 1 MP
    size = QWEN_SIZES[preset_key][mode_key]
    placement = fit_whole_photo(source.size, size, preset["anchor"])
    canvas = Image.new("RGB", size, (128, 128, 128))
    canvas.paste(source.resize((placement.width, placement.height), Image.LANCZOS),
                 (placement.x, placement.y))
    return canvas, placement


def _qwen_side_extensions(known, target):
    """New final-native pixels on each side of one stage."""
    return {"left": known.x - target.x,
            "right": target.right - known.right,
            "top": known.y - target.y,
            "bottom": target.bottom - known.bottom}


def _qwen_stage_rects(placement, frame_size, count):
    """Nested stage rectangles in final-native coordinates.

    ``[photo, stage 1, ..., whole frame]``.  Each axis grows
    geometrically, so every stage keeps the same fraction of its
    frame instead of a first easy stage leaving an impossible last
    one, and the extra on an axis is split in proportion to the
    final margins: a bottom-anchored photo stays on the bottom, a
    centred one stays centred, and an axis the photo already touches
    never moves at all.  The last rectangle is the frame exactly,
    never a rounded neighbour of it.
    """
    if count < 1:
        raise ValueError("Qwen stage count must be at least 1")
    frame_w, frame_h = (int(frame_size[0]), int(frame_size[1]))
    left, right = placement.x, frame_w - placement.right
    top, bottom = placement.y, frame_h - placement.bottom
    rects = [placement]
    for index in range(1, count):
        fraction = index / count
        dims = []
        for known, full in ((placement.width, frame_w),
                            (placement.height, frame_h)):
            dims.append(full if known >= full else max(
                known, min(full, round(known * (full / known) ** fraction))))
        width, height = dims
        x = (placement.x if left + right <= 0 else round(
            placement.x - (width - placement.width) * left / (left + right)))
        y = (placement.y if top + bottom <= 0 else round(
            placement.y - (height - placement.height) * top / (top + bottom)))
        # Integer rounding may never shrink a stage inside the photo
        # or push it out of the frame.
        x = max(0, min(x, placement.x, frame_w - width))
        y = max(0, min(y, placement.y, frame_h - height))
        if x + width < placement.right:
            x = placement.right - width
        if y + height < placement.bottom:
            y = placement.bottom - height
        rects.append(Placement(x, y, width, height))
    rects.append(Placement(0, 0, frame_w, frame_h))
    return rects


def _qwen_stage_count(placement, frame_size):
    """Fewest stages that obey both of ausboss's v2 rules.

    A stage must keep at least the 45% training floor AND invent no
    more than the known picture's own dimension on any one side.
    The second rule is the stricter one for a single-sided extension
    (a square photo bottom-anchored on iPhone keeps 45.9%, but the
    top alone is 1.18x its height), so area alone cannot decide it.
    Fewest, not most: every extra stage is another seam and another
    chance for the subject to ratchet, so 22.6% ultrawide is two
    stages of about 47.5%, not three comfortable-looking ones.
    """
    kept = (placement.width * placement.height
            / (frame_size[0] * frame_size[1]))
    if kept >= 1.0:
        return 1
    for count in range(1, 65):
        if kept ** (1.0 / count) < QWEN_MIN_KEPT_FRACTION - 1e-12:
            continue
        rects = _qwen_stage_rects(placement, frame_size, count)
        sides_fit = True
        for known, target in zip(rects, rects[1:]):
            extensions = _qwen_side_extensions(known, target)
            if (max(extensions["left"], extensions["right"])
                    > known.width * QWEN_MAX_SIDE_EXTENSION
                    or max(extensions["top"], extensions["bottom"])
                    > known.height * QWEN_MAX_SIDE_EXTENSION):
                sides_fit = False
                break
        if sides_fit:
            return count
    raise ValueError("No Qwen stage plan fits this photo and frame")


def _qwen_intermediate_size(rect, target_pixels):
    """32px-grid canvas for an intermediate rectangle.

    The rectangle's own aspect at the final stage's megapixels, so
    an intermediate stage is generated at full Qwen quality rather
    than as a small draft the final stage has to invent detail for
    (which is also why staging costs about a pass a stage).  A small
    search around the ideal size, aspect weighted well above exact
    megapixels but never more than 6% of pixels away: a few percent
    is invisible, a stretched known picture is not, and an
    intermediate stage must not outgrow the final canvas's VRAM.
    """
    aspect = rect.width / rect.height
    ideal_w = math.sqrt(target_pixels * aspect)
    ideal_h = target_pixels / ideal_w
    best = fallback = None
    for width in range(max(32, (round(ideal_w / 32) - 8) * 32),
                       (round(ideal_w / 32) + 8) * 32 + 1, 32):
        for height in range(max(32, (round(ideal_h / 32) - 8) * 32),
                            (round(ideal_h / 32) + 8) * 32 + 1, 32):
            score = (abs(math.log((width / height) / aspect))
                     + 0.2 * abs(math.log(width * height / target_pixels)),
                     abs(width * height - target_pixels), width, height)
            if fallback is None or score < fallback[0]:
                fallback = (score, (width, height))
            if (abs(width * height / target_pixels - 1.0) <= 0.06
                    and (best is None or score < best[0])):
                best = (score, (width, height))
    return (best or fallback)[1]


def _qwen_rect_placement(rect, outer, size):
    """A final-native rectangle inside one stage's canvas.

    Edge-for-edge through aligned_placement, so touching and anchored
    edges stay exact and rounding can never expose a sliver of grey
    or of a redraw beside the content that belongs there.
    """
    relative = Placement(rect.x - outer.x, rect.y - outer.y,
                         rect.width, rect.height)
    return aligned_placement(relative, (outer.width, outer.height), size)


def qwen_outpaint_plan(source_size, preset_key, mode_key, stages=None,
                       variant="current", placement_spec=None):
    """The whole staged plan, decided from geometry alone.

    No setting and no UI control: the photo's kept fraction and its
    per-side extensions are the decision.  ``stages`` is a
    function-level override for tests only (the one-pass seam
    fixtures pin it to 1); nothing a payload sends reaches it.  A
    one-stage plan is the old pass exactly -- the QWEN_SIZES canvas,
    the fitted placement, no intermediate size anywhere.  Training is
    deliberately the Original-prompt plan object for object.  V1 is the one
    exception: one pass on the Safe canvas for Standard and Safe
    alike, because its training targets were no more than about 1 MP.

    ``placement_spec`` (2.0.4) is the one payload-driven input: the
    composer's Placement choice.  The plan is built on the VISIBLE
    rectangle (see resolve_placement), so stage geometry, kept
    fractions and side extensions are all computed on the in-frame
    rectangle the final image will actually show; the full placed
    rectangle rides along as ``placed_placement`` for the composite
    and the stored state.  With no spec (or a spec that falls back)
    the plan is the whole-photo plan it always was.
    """
    variant = _qwen_variant(variant=variant)
    if mode_key not in QWEN_SIZES[preset_key]:
        mode_key = "safe"
    canvas_mode = "safe" if variant == "v1" else mode_key
    frame_size = QWEN_SIZES[preset_key][canvas_mode]
    placed, placement, placement_info = resolve_placement(
        source_size, frame_size, PRESETS_16GB[preset_key]["anchor"],
        placement_spec)
    kept = (placement.width * placement.height
            / (frame_size[0] * frame_size[1]))
    count = (1 if variant == "v1" else
             _qwen_stage_count(placement, frame_size) if stages is None
             else int(stages))
    if count < 1:
        raise ValueError("Qwen stage count must be at least 1")
    rects = _qwen_stage_rects(placement, frame_size, count)
    planned = []
    for index, (known, rect) in enumerate(zip(rects, rects[1:])):
        canvas = (frame_size if index == count - 1 else
                  _qwen_intermediate_size(rect, frame_size[0] * frame_size[1]))
        known_placement = _qwen_rect_placement(known, rect, canvas)
        planned.append({
            "index": index,
            "known_rect": known,
            "rect": rect,
            "canvas_size": canvas,
            "known_placement": known_placement,
            "original_placement": _qwen_rect_placement(placement, rect, canvas),
            # What the model actually sees on this canvas, grey and
            # all, beside the geometric fraction that planned it.
            "kept_fraction": (known_placement.width * known_placement.height
                              / (canvas[0] * canvas[1])),
            "rect_kept_fraction": (known.width * known.height
                                   / (rect.width * rect.height)),
            "side_extensions": _qwen_side_extensions(known, rect),
        })
    return {"preset": preset_key, "mode": mode_key,
            "canvas_mode": canvas_mode, "qwen_variant": variant,
            "frame_size": frame_size, "placement": placement,
            "placed_placement": placed,
            "placement_info": placement_info,
            "kept_fraction": kept, "stage_count": count,
            "rects": rects, "stages": planned}


def plan_source(plan, source):
    """The image a plan's geometry calls "the photo".

    Whole-photo plans: the source itself, untouched, so every
    existing caller keeps its byte-for-byte path.  A Large-subject
    plan that did not fall back: the visible crop of the photo at the
    placed scale, whose size is exactly the plan's (visible)
    placement -- from there on the pipeline cannot tell it apart
    from a photo that was always that shape.
    """
    info = plan.get("placement_info") or {}
    if info.get("mode") == PLACEMENT_LARGE and not info.get("fell_back"):
        return visible_crop(source, plan["placed_placement"],
                            plan["placement"])
    return source


def _qwen_composite_stage(frame, known_image, known_placement, source,
                          original_placement, repair_px):
    """Known content and then the real photo, back over a redraw.

    Qwen redraws the whole canvas every stage, so without this the
    final stage could simply re-stretch the completion the stage
    before it got right.  The previous stage therefore goes back
    first, through the same v4 seam (its interior was redrawn too),
    and the original high-resolution photo over that.  Doing the v4
    twice is safe because everything in it is measured: the second
    tone fit reads edge bands the first composite already restored,
    texture is only added for a measured deficit, and in an
    automatic plan the two feather bands sit on different edges far
    enough apart not to meet.  A redraw that does not correspond is
    refused by composite_photo_back itself and hard-pasted over, so
    known content is protected either way.  Every later stage gets
    this, not just the final one -- in a three-stage frame the
    middle stage must not lose the first stage's work either.
    ``known_placement`` is None when the known content IS the
    original, which keeps a one-stage finish byte-for-byte the old
    single composite.
    """
    seams = {"known": None, "original": None}
    if known_placement is not None:
        frame, seams["known"] = composite_photo_back(
            frame,
            known_image.resize((known_placement.width,
                                known_placement.height), Image.LANCZOS),
            known_placement, interior_redrawn=True, repair_px=repair_px,
            join_texture=True)
    frame, seams["original"] = composite_photo_back(
        frame,
        source.resize((original_placement.width,
                       original_placement.height), Image.LANCZOS),
        original_placement, interior_redrawn=True, repair_px=repair_px)
    return frame, seams


# Plain-background repetition check (2026-12-16).  A real square
# studio photo bottom-anchored on iPhone came back with the one soft
# light band in the photo repeated into several soft horizontal
# stripes and fake pane shadows above the head.  The plan was not an
# arithmetic bug: two stages keeping about 68% each, well inside
# ausboss's v2 training range (45-93% kept, median about 74%), and
# the bands sat far beyond every seam correction.  Stage 1 invented
# the first panes and stage 2, handed that picture as known content,
# continued them at the same spacing -- model behaviour compounding
# across stages, on a trigger-only prompt with no scene description.
#
# There is no honest deterministic repair for that in pixels: the
# standing method is generative outpaint only, never a blur, colour
# or gradient fill.  So a finished v2 frame is measured, and only a
# narrow, triple-gated failure earns another generative attempt:
#
#   1. the photo beside that side is near-plain (most cells carry no
#      strong edge, low fine texture, and its own colour profile has
#      no repeated bands), so windows, siding, doorways, hallways
#      and carpet in the photo switch the check off for that side;
#   2. the generated side is soft by the same measures, so sharp
#      architecture the model drew is never second-guessed; and
#   3. its median colour profile still reverses into at least two
#      prominent bands of the same kind.  A median across the side
#      means a band must span about half the frame to register at
#      all: a continued subject, a shadow or a lamp does not, and a
#      clean gradient -- however steep or S-shaped -- has no
#      interior peak to count.
#
# One soft band is deliberately not enough, and a flagged frame is
# never rejected outright: at most two extra whole-candidate
# attempts run (whole, not per stage, because the first stage's
# panes are composited known content by the time the last stage
# finishes), and the least-banded attempt is kept.  The first
# attempt is the old path exactly -- same geometry, seeds, prompt
# and composite -- so a frame that does not trip the check is
# byte-for-byte what it always was.
REPETITION_QC_MAX_RETRIES = 2
REPETITION_QC_PROMINENCE = 10.0     # median-profile units, per band
# 1.6.3: the 1.6.3 rule (two bands of one kind) missed a real retest
# whose profile was pink plateau at the frame edge, one deep
# lavender trough (prominence 60) and one pink peak (35): two pink
# bands, but only one qualifying band of either kind, so it scored
# higher than the flagged original and still did not flag.  Bands
# are now also counted across kinds when both swings are strong,
# an edge-truncated plateau counts beside a matching interior
# band, and a perpendicular pane shadow corroborates one strong
# band.  Thresholds sit between that measured failure (60/35,
# edge swing 60, pane shadow about 50 in the far half) and the
# controls that must not flag: one soft band (peak 41, gradient
# trough 24, sloping edges), the photo strip itself (trough 14,
# edge swings under 20) and clean sky (about 0).
REPETITION_QC_STRONG_PROMINENCE = 30.0   # one band a pane shadow may back
REPETITION_QC_OSCILLATION = 40.0         # both swings, cross-kind alone
REPETITION_QC_EDGE_SWING = 28.0          # edge plateau to opposite band
REPETITION_QC_EDGE_PLATEAU_RANGE = 3.0   # flat, not a sloping gradient
REPETITION_QC_PANE_PROMINENCE = 30.0     # perpendicular shadow, both halves
REPETITION_QC_PLAIN_CELLS = 0.55    # cells with no strong edge
REPETITION_QC_SOURCE_TEXTURE = 3.0
REPETITION_QC_GENERATED_TEXTURE = 3.0
REPETITION_QC_MIN_DEPTH_PX = 180
REPETITION_QC_MIN_DEPTH_FRACTION = 0.28   # of the photo's own dimension
REPETITION_QC_SEED_STEP = 104729    # clear of candidate (+1) and stage (+1009) seeds
# Words for a trigger-only training prompt when the background beside
# every large extension has been measured plain.  ausboss's training
# captions carried a ``Scene:`` description of the whole (target)
# picture on 75% of pairs, so this describes the finished frame --
# the part PanGen can state truthfully without a captioner -- rather
# than captioning the source, which could name a light band as an
# object worth repeating.  Positive words only: naming windows or
# stripes to forbid them can prime them at CFG 1, where there is no
# negative pass.  Never added to the user's own words.
# 1.6.4: this goes on the FIRST attempt when the measurement says
# plain, not only on a retry after banding.  Two detector-only
# releases (1.6.2, 1.6.3) still kept a banded frame on the real
# retest -- the last one scored 5.6, under every threshold -- so
# the method changes instead of the thresholds: describe the plain
# target up front, and (below) do not stage a plain frame that is
# already inside the training kept-fraction range, because stage 2
# treats stage 1's invented band as real content to repeat.
REPETITION_QC_SCENE = (
    "Scene: the subject against a plain, empty, unbroken background "
    "that fills the whole picture, with soft light and colour "
    "changing only gradually from edge to edge.")
# One-stage plain exception bounds (1.6.4): kept fraction inside
# ausboss v2's 45-93% training range, and no side more than this
# multiple of the known dimension.  A square photo bottom-anchored
# on iPhone is 45.9% kept with a 1.18x top -- just past the
# author's "about the picture's own size" per-run guidance, which
# is a soft limit, and staging it compounds the band.  Structured
# scenes keep both staging rules exactly; this exception is only
# for a background measured plain on every large side.
PLAIN_ONE_STAGE_MIN_KEPT = 0.45
PLAIN_ONE_STAGE_MAX_SIDE = 1.25
PLAIN_PROFILE_RANGE_MAX = 36.0
PLAIN_CROSS_BANDS_MAX = 6
PLAIN_SPAN_STEP_MAX = 6.0


def _qc_oriented(region, side):
    """A side with depth as height and the frame's span as width."""
    if side in ("left", "right"):
        return region.transpose(Image.ROTATE_90)
    if side == "bottom":
        return region.transpose(Image.FLIP_TOP_BOTTOM)
    return region


def _qc_plain_cell_fraction(region):
    """Share of a 12x8 grid carrying no strong edge.

    Cells, not a whole-region average: hair or a subject silhouette
    makes a few cells busy while a plain backdrop stays plain, where
    window frames, siding or door frames put a strong edge through
    nearly every cell.  Measured at one fixed size so the edge
    threshold means the same thing on an iPhone top and an
    ultrawide side.
    """
    small = region.convert("RGB").resize((192, 128), Image.BOX)
    pixels = _rgb_pixels(small)
    plain = 0
    for cell_y in range(8):
        for cell_x in range(12):
            strong = total = 0
            for y in range(cell_y * 16, (cell_y + 1) * 16):
                for x in range(cell_x * 16, (cell_x + 1) * 16):
                    for dx, dy in ((1, 0), (0, 1)):
                        if x + dx < 192 and y + dy < 128:
                            here = pixels[y * 192 + x]
                            there = pixels[(y + dy) * 192 + x + dx]
                            total += 1
                            strong += max(abs(here[c] - there[c])
                                          for c in range(3)) >= 18
            plain += total and strong / total < 0.01
    return plain / 96.0


def _qc_extrema(values, separation):
    """Alternating peaks and troughs, each the extreme of its window."""
    points = []
    for i, value in enumerate(values):
        window = values[max(0, i - separation):i + separation + 1]
        if value == max(window):
            kind = "peak"
        elif value == min(window):
            kind = "trough"
        else:
            continue
        if points and points[-1][1] == kind:
            if (kind == "peak" and value > values[points[-1][0]]
                    or kind == "trough" and value < values[points[-1][0]]):
                points[-1] = (i, kind)
            continue
        points.append((i, kind))
    if points and points[0][0] > 0:
        points.insert(0, (0, "trough" if points[0][1] == "peak" else "peak"))
    if points and points[-1][0] < len(values) - 1:
        points.append((len(values) - 1,
                       "trough" if points[-1][1] == "peak" else "peak"))
    return points


def _qc_smoothed(raw):
    count = len(raw)
    radius = max(2, round(count / 48))
    prefix = [0.0]
    for value in raw:
        prefix.append(prefix[-1] + value)
    return [(prefix[min(count, i + radius + 1)]
             - prefix[max(0, i - radius)])
            / (min(count, i + radius + 1) - max(0, i - radius))
            for i in range(count)]


def _qc_profile_bands(values, far_at_start=True):
    """Interior bands of both kinds, plus edge-truncated plateaus.

    Prominence is the smaller swing to the neighbouring opposite
    extrema, so a band riding a steep gradient is not inflated.
    An edge band needs a genuinely flat plateau at the frame edge
    (a sloping gradient endpoint is not a band) swinging hard to
    the first opposite interior extremum.
    """
    count = len(values)
    points = _qc_extrema(values, max(4, round(count * 0.07)))
    bands = []
    for j, (i, kind) in enumerate(points):
        if not 0 < j < len(points) - 1:
            continue
        left, right = values[points[j - 1][0]], values[points[j + 1][0]]
        prominence = (min(values[i] - left, values[i] - right)
                      if kind == "peak"
                      else min(left - values[i], right - values[i]))
        if prominence > 0:
            bands.append({"kind": kind,
                          "at_fraction": round(i / max(1, count - 1), 3),
                          "prominence": round(prominence, 1)})
    edge_bands = []
    interior = [(i, kind) for j, (i, kind) in enumerate(points)
                if 0 < j < len(points) - 1]
    window = max(3, round(count * 0.12))
    # Only the far edge: a plateau at the seam is the photo's own
    # background continuing, not a truncated band.
    for at_start in (far_at_start,):
        edge = values[:window] if at_start else values[-window:]
        if max(edge) - min(edge) > REPETITION_QC_EDGE_PLATEAU_RANGE:
            continue
        endpoint = values[0] if at_start else values[-1]
        # The first interior extremum the profile swings to.
        # The first real swing, skipping negligible wiggles on the
        # plateau itself (prominence under the score floor).
        real = [(i, kind) for i, kind in interior
                if any(b["at_fraction"] == round(i / max(1, count - 1), 3)
                       and b["prominence"] >= 6.0 for b in bands)]
        if not real:
            continue
        target = real[0] if at_start else real[-1]
        if abs(values[target[0]] - endpoint) < REPETITION_QC_EDGE_SWING:
            continue
        swing = abs(values[target[0]] - endpoint)
        kind = "peak" if endpoint > values[target[0]] else "trough"
        edge_bands.append({"kind": kind,
                           "at_fraction": 0.0 if at_start else 1.0,
                           "prominence": round(swing, 1), "edge": True})
    return bands, edge_bands


def _qc_pane_prominence(small, pixels):
    # Returns {channel: prominence}; a pane shadow only ever
    # corroborates a band in its own channel, so a luminance
    # vignette cannot testify about a colour band.
    """Strongest perpendicular (pane-shadow) swing, both depth halves.

    The median colour of each column, read in the far and near
    halves of the side separately and taking the weaker: a fake
    pane shadow runs the whole depth, while a subject continuing
    from the seam occupies only the near half and must not testify.
    """
    half = max(1, small.height // 2)
    weakest = None
    for rows in (range(0, half), range(half, small.height)):
        rows = list(rows)
        if not rows:
            continue
        profile = [tuple(_median([pixels[y * small.width + x][c]
                                   for y in rows]) for c in range(3))
                   for x in range(small.width)]
        channels = {"luminance": [sum(p) / 3.0 for p in profile],
                    "red-blue": [p[0] - p[2] for p in profile],
                    "red-green": [p[0] - p[1] for p in profile],
                    "green-blue": [p[1] - p[2] for p in profile]}
        best = {}
        for name, raw in channels.items():
            bands, _ = _qc_profile_bands(_qc_smoothed(raw))
            best[name] = max([b["prominence"] for b in bands],
                             default=0.0)
        weakest = (best if weakest is None else
                   {name: min(weakest[name], best[name])
                    for name in best})
    return {name: round(value, 1)
            for name, value in (weakest or {}).items()}


def _qc_bands(region, far_at_start=True, corroborate=True):
    """The strongest repeated-band reading of one oriented side.

    The profile is the median colour of each row across the side,
    smoothed hard, read as luminance and as the three colour
    differences: the real failure was mostly a red-minus-blue
    oscillation (pink bands in lavender) that luminance alone
    understated.  ``repeated`` is any of: two bands of one kind at
    full prominence (the 1.6.3 rule); two strong swings of either
    kind, which is what a pink-lavender-pink profile actually is;
    an edge-truncated plateau beside a matching interior band; or
    one strong band corroborated by a perpendicular pane shadow.
    One soft band alone, however strong, is still not repetition.
    """
    small = region.convert("RGB").resize(
        (min(region.width, 160), min(region.height, 384)), Image.BOX)
    pixels = _rgb_pixels(small)
    profile = [tuple(_median([pixels[y * small.width + x][c]
                               for x in range(small.width)])
                      for c in range(3))
               for y in range(small.height)]
    channels = {
        "luminance": [sum(p) / 3.0 for p in profile],
        "red-blue": [p[0] - p[2] for p in profile],
        "red-green": [p[0] - p[1] for p in profile],
        "green-blue": [p[1] - p[2] for p in profile],
    }
    pane_by_channel = (_qc_pane_prominence(small, pixels)
                       if corroborate else {})
    best = None
    for name, raw in channels.items():
        bands, edge_bands = _qc_profile_bands(
            _qc_smoothed(raw), far_at_start=far_at_start)
        pane = pane_by_channel.get(name, 0.0)
        qualifying = [b for b in bands
                      if b["prominence"] >= REPETITION_QC_PROMINENCE]
        strong = [b for b in bands
                  if b["prominence"] >= REPETITION_QC_STRONG_PROMINENCE]
        oscillation = [b for b in bands
                       if b["prominence"] >= REPETITION_QC_OSCILLATION]
        same_kind = any(
            sum(1 for b in qualifying if b["kind"] == kind) >= 2
            for kind in ("peak", "trough"))
        edge_match = any(
            b["kind"] == edge["kind"]
            and b["prominence"] >= REPETITION_QC_STRONG_PROMINENCE
            for edge in edge_bands for b in bands)
        pane_match = bool(strong) and pane >= REPETITION_QC_PANE_PROMINENCE
        repeated = bool(same_kind or len(oscillation) >= 2 or edge_match
                        or pane_match)
        reason = ("same-kind bands" if same_kind else
                  "strong oscillation" if len(oscillation) >= 2 else
                  "edge band repeated" if edge_match else
                  "band with pane shadow" if pane_match else None)
        strongest = max(bands, key=lambda b: b["prominence"], default=None)
        reading = {
            "channel": name,
            "kind": strongest["kind"] if strongest else "peak",
            "bands": bands, "edge_bands": edge_bands,
            "pane_prominence": pane,
            "qualifying": len(qualifying),
            "repeated": repeated, "reason": reason,
            # Continuous, for choosing the least-banded attempt:
            # every interior swing counts, whichever kind, so a
            # pink-lavender-pink frame cannot outscore the frame
            # it repeats and still be kept as "least banded".
            "score": round(sum(max(0.0, b["prominence"] - 6.0)
                               for b in bands), 1),
        }
        rank = (reading["repeated"], reading["score"])
        if best is None or rank > best[0]:
            best = (rank, reading)
    return best[1]

def _qwen_repetition_assessment(frame, source, placement):
    """Measure every generated side of a finished v2 frame.

    Returns a JSON-ready reading, flagged or not, so the sidecar
    says what was checked and why a retry did or did not run.  The
    photo strip is the original at the placement's size, never the
    composited frame: the feather beside the seam is part redraw
    and must not testify about the photo.
    """
    frame = flatten_on_white(frame)[0]
    photo = flatten_on_white(source)[0].resize(
        (placement.width, placement.height), Image.LANCZOS)
    p = placement
    sides = {}
    for side in ("top", "bottom", "left", "right"):
        if side == "top":
            region, depth, dimension = (frame.crop((p.x, 0, p.right, p.y)),
                                        p.y, p.height)
            strip = photo.crop((0, 0, p.width,
                                max(1, round(p.height * 0.20))))
        elif side == "bottom":
            region = frame.crop((p.x, p.bottom, p.right, frame.height))
            depth, dimension = frame.height - p.bottom, p.height
            strip = photo.crop((0, p.height - max(1, round(p.height * 0.20)),
                                p.width, p.height))
        elif side == "left":
            region, depth, dimension = (frame.crop((0, p.y, p.x, p.bottom)),
                                        p.x, p.width)
            strip = photo.crop((0, 0, max(1, round(p.width * 0.20)), p.height))
        else:
            region = frame.crop((p.right, p.y, frame.width, p.bottom))
            depth, dimension = frame.width - p.right, p.width
            strip = photo.crop((p.width - max(1, round(p.width * 0.20)), 0,
                                p.width, p.height))
        if depth <= 0:
            continue
        eligible = (depth >= REPETITION_QC_MIN_DEPTH_PX
                    and depth >= REPETITION_QC_MIN_DEPTH_FRACTION * dimension
                    and (region.width if side in ("top", "bottom")
                         else region.height) >= 200)
        reading = {"depth_px": int(depth), "eligible": bool(eligible),
                   "flagged": False, "score": 0.0}
        if eligible:
            oriented = _qc_oriented(region, side)
            photo_side = _qc_oriented(strip, side)
            # _qc_oriented puts the far edge first except on the
            # left, where rotation lands it last.  The photo strip
            # is measured without pane corroboration: the subject's
            # own head is a perpendicular shadow there, and it must
            # never switch the check off.
            far_at_start = side != "left"
            photo_bands = _qc_bands(photo_side,
                                    far_at_start=far_at_start,
                                    corroborate=False)
            bands = _qc_bands(oriented, far_at_start=far_at_start)
            reading.update({
                "photo_plain_cells": round(
                    _qc_plain_cell_fraction(photo_side), 3),
                "photo_texture": round(_texture_energy(photo_side), 2),
                "photo_repeated_bands": photo_bands["repeated"],
                "generated_plain_cells": round(
                    _qc_plain_cell_fraction(oriented), 3),
                "generated_texture": round(_texture_energy(oriented), 2),
                "bands": bands, "score": bands["score"],
            })
            reading["photo_plain"] = (
                reading["photo_plain_cells"] >= REPETITION_QC_PLAIN_CELLS
                and reading["photo_texture"] <= REPETITION_QC_SOURCE_TEXTURE
                and not reading["photo_repeated_bands"])
            reading["generated_soft"] = (
                reading["generated_plain_cells"] >= REPETITION_QC_PLAIN_CELLS
                and reading["generated_texture"]
                <= REPETITION_QC_GENERATED_TEXTURE)
            reading["flagged"] = bool(reading["photo_plain"]
                                      and reading["generated_soft"]
                                      and bands["repeated"])
            if not (reading["photo_plain"] and reading["generated_soft"]):
                # A busy photo's bands are the scene's business, and a
                # sharp generated side was never second-guessed; neither
                # may steer which attempt is kept when another side
                # flags (review, 2026-12-16: crisp windows on one side
                # outscored the soft bands on the other).
                reading["score"] = 0.0
        sides[side] = reading
    return {"flagged": any(s["flagged"] for s in sides.values()),
            "score": round(sum(s["score"] for s in sides.values()), 1),
            "sides": sides}


def _qc_profile_ranges(oriented):
    """Colour swing along the strip's depth and across its span.

    Median profiles per channel (plus luminance): how far the
    strip's colour travels from one end to the other.  A plain
    wall with one soft band travels a little; sunset strata, a
    horizon in a side strip, or curtain folds travel far -- and
    those are scenes the plain sentence would misdescribe, even
    though their cells read plain and their bands never repeat
    inside the strip (review probes, 2026-12-16).
    """
    small = oriented.resize((min(oriented.width, 160),
                             min(oriented.height, 384)), Image.BOX)
    px = _rgb_pixels(small)
    w, h = small.width, small.height
    def swing(profiles):
        worst = 0.0
        for c in range(4):
            vals = [q[c] for q in profiles]
            worst = max(worst, max(vals) - min(vals))
        return round(worst, 1)
    def quad(pixels):
        r = _median([q[0] for q in pixels])
        g = _median([q[1] for q in pixels])
        b = _median([q[2] for q in pixels])
        return (r, g, b, (r + g + b) / 3.0, r - b, r - g, g - b)
    depth = [quad(px[y * w:(y + 1) * w]) for y in range(h)]
    span = [quad([px[y * w + x] for y in range(h)]) for x in range(w)]
    # A horizon is a step across the span, not a swing: a plain
    # wall shading from lavender to cream swings just as far,
    # gradually.  Only the sharpest smoothed jump counts.
    step = 0.0
    for c in range(7):
        vals = _qc_smoothed([q[c] for q in span])
        step = max(step, max((abs(b - a) for a, b in zip(vals, vals[1:])),
                             default=0.0))
    return swing(depth), swing(span), round(step, 2)


def _qwen_plain_background(source, preset_key, mode_key, variant,
                           placement_spec=None):
    """Is every large extension beside a measured-plain background?

    The same strip measurement the repetition check uses on a
    finished frame, run on the source before generating: each side
    deep enough to matter must sit beside a near-plain strip of the
    photo (plain cells, low texture, no repeated bands of its own).
    All large sides, not any: the Scene sentence describes the
    whole picture, so one plain side beside a doorway must not
    claim the frame is plain.  Returns a JSON-ready reading; a
    measurement failure reads as not plain, never as an error --
    the old path is always available.
    """
    reading = {"plain": False, "sides": {}}
    try:
        plan = qwen_outpaint_plan(source.size, preset_key, mode_key,
                                  variant=variant,
                                  placement_spec=placement_spec)
        p, (frame_w, frame_h) = plan["placement"], plan["frame_size"]
        photo = flatten_on_white(plan_source(plan, source))[0].resize(
            (p.width, p.height), Image.LANCZOS)
        strips = {
            "top": (p.y, p.height, photo.crop(
                (0, 0, p.width, max(1, round(p.height * 0.20))))),
            "bottom": (frame_h - p.bottom, p.height, photo.crop(
                (0, p.height - max(1, round(p.height * 0.20)),
                 p.width, p.height))),
            "left": (p.x, p.width, photo.crop(
                (0, 0, max(1, round(p.width * 0.20)), p.height))),
            "right": (frame_w - p.right, p.width, photo.crop(
                (p.width - max(1, round(p.width * 0.20)), 0,
                 p.width, p.height))),
        }
        large = {}
        for side, (depth, dimension, strip) in strips.items():
            if depth <= 0:
                continue
            span = p.width if side in ("top", "bottom") else p.height
            if not (depth >= REPETITION_QC_MIN_DEPTH_PX
                    and depth >= REPETITION_QC_MIN_DEPTH_FRACTION * dimension
                    and span >= 200):
                continue
            oriented = _qc_oriented(strip, side)
            bands = _qc_bands(oriented, far_at_start=side != "left",
                              corroborate=False)
            plain_cells = _qc_plain_cell_fraction(oriented)
            texture = _texture_energy(oriented)
            # Stronger guards than the detector gate, because this
            # reading now steers the first attempt (Scene sentence,
            # one stage) and a flattened extension leaves the
            # detector nothing to flag: colour swing along the
            # strip (strata, folds seen edge-on), colour swing
            # across a side strip (a horizon the extension must
            # continue), and repeated bands across the strip
            # (curtain folds).  A subject's head in a top strip
            # stays plain -- few cross bands, small depth swing.
            depth_range, span_range, span_step = _qc_profile_ranges(oriented)
            cross = _qc_bands(oriented.transpose(Image.ROTATE_90),
                              corroborate=False)
            cross_bands = sum(1 for b in cross["bands"]
                              if b["prominence"] >= 10)
            large[side] = {
                "depth_px": int(depth),
                "side_ratio": round(depth / dimension, 3),
                "photo_plain_cells": round(plain_cells, 3),
                "photo_texture": round(texture, 2),
                "photo_repeated_bands": bands["repeated"],
                "photo_depth_range": depth_range,
                "photo_span_range": span_range,
                "photo_span_step": span_step,
                "photo_cross_bands": cross_bands,
                "plain": bool(
                    plain_cells >= REPETITION_QC_PLAIN_CELLS
                    and texture <= REPETITION_QC_SOURCE_TEXTURE
                    and not bands["repeated"]
                    and depth_range <= PLAIN_PROFILE_RANGE_MAX
                    and (side in ("top", "bottom")
                         or span_step <= PLAIN_SPAN_STEP_MAX)
                    and cross_bands < PLAIN_CROSS_BANDS_MAX),
            }
        reading.update({
            "kept_fraction": round(plan["kept_fraction"], 6),
            "planned_stages": plan["stage_count"],
            "sides": large,
            "plain": bool(large) and all(
                s["plain"] for s in large.values()),
        })
        # The one-stage exception, decided here so the sidecar can
        # say why a frame inside the kept range was not staged.
        reading["one_stage_exception"] = bool(
            reading["plain"]
            and plan["stage_count"] > 1
            and plan["kept_fraction"] >= PLAIN_ONE_STAGE_MIN_KEPT
            and all(s["side_ratio"] <= PLAIN_ONE_STAGE_MAX_SIDE
                    for s in large.values()))
    except Exception as exc:
        reading["error"] = f"{type(exc).__name__}: {exc}"
    return reading


def _generate_qwen_once(source, preset_key, mode_key, prompt, seed, steps,
                        ultrawide_7680, progress, model=None,
                        cancel_event=None, stages=None, state_out=None,
                        announce_plan=True, placement_spec=None):
    if mode_key not in QWEN_SIZES[preset_key]:
        mode_key = "safe"
    source = flatten_on_white(source)[0]   # the worker already does; never alpha-drop
    variant = _qwen_variant(model)
    model_key = QWEN_VARIANT_KEYS[variant]
    route = WALLPAPER_MODEL_DEFS[model_key]
    route_label = (model or {}).get("label") or route["label"]
    files = qwen_files_for(variant=variant)
    plan = qwen_outpaint_plan(source.size, preset_key, mode_key, stages=stages,
                              variant=variant, placement_spec=placement_spec)
    count = plan["stage_count"]
    native_placement = plan["placement"]
    frame_size = plan["frame_size"]
    placement_info = plan["placement_info"]
    # The photo this plan's geometry means: the source itself, or the
    # Large-subject visible crop at the placed scale.
    effective = plan_source(plan, source)

    def _check_cancel():
        if cancel_event is not None and cancel_event.is_set():
            raise GenerationCancelled("Cancelled.")

    # Said before the first pass, in the open: staging is automatic,
    # so the only warning that an extreme frame costs several passes
    # is this line and a progress bar that already knows the total.
    covers = f"The photo covers {plan['kept_fraction'] * 100:.1f}% of this frame"
    if variant == "v1":
        planned = (f"{covers}. One v1 pass on the Safe "
                   f"{frame_size[0]}x{frame_size[1]} canvas (about 1 MP, "
                   "softer than v2), even on Standard.")
    elif count == 1:
        planned = f"{covers}, so Qwen can extend it in one stage."
    else:
        planned = (f"{covers}, too extreme for one Qwen pass, so it is being "
                   f"extended in {count} stages inside the model's training "
                   f"range. That takes longer, about {count}x a single pass.")
    if announce_plan:
        progress(
            f"{route_label}: {planned}",
            {"passes_total": count, "pass_current": 0,
             "stage_current": 0, "stage_total": count, "step": 0,
             "steps": steps, "phase": "planned", "step_progress": False,
             "model_key": model_key, "qwen_variant": variant})
        if placement_info["mode"] == PLACEMENT_LARGE:
            if placement_info["fell_back"]:
                progress(
                    "Large subject cannot cover this frame's width at "
                    "the large size (or the photo is already that big "
                    "placed whole), so the whole photo was placed as "
                    "usual.", dict(
                        {"passes_total": count, "pass_current": 0,
                         "stage_current": 0, "stage_total": count,
                         "step": 0, "steps": steps, "phase": "planned",
                         "step_progress": False, "model_key": model_key,
                         "qwen_variant": variant}))
            else:
                progress(
                    "Large subject: the photo is placed bigger, the "
                    "frame keeps the chosen window of it, and only the "
                    "remaining gap is generated.", dict(
                        {"passes_total": count, "pass_current": 0,
                         "stage_current": 0, "stage_total": count,
                         "step": 0, "steps": steps, "phase": "planned",
                         "step_progress": False, "model_key": model_key,
                         "qwen_variant": variant}))
    known_image = effective
    captured = {}
    stage_info = []
    frame = seam = placement = output_size = None
    for stage in plan["stages"]:
        index = stage["index"]
        _check_cancel()
        canvas_size = stage["canvas_size"]
        canvas = Image.new("RGB", canvas_size, (128, 128, 128))
        known_at = stage["known_placement"]
        canvas.paste(known_image.resize((known_at.width, known_at.height),
                                        Image.LANCZOS),
                     (known_at.x, known_at.y))
        # A fresh dict and label a stage, bound into the closures
        # below: a late websocket step from one stage can never write
        # into the next stage's progress.
        state = {"passes_total": count, "pass_current": index + 1,
                 "stage_current": index + 1, "stage_total": count,
                 "step": 0, "steps": steps, "phase": "generating",
                 "step_progress": False, "model_key": model_key,
                 "qwen_variant": variant}
        label = (f"{route_label}: Qwen 2.1 whole-scene pass, native "
                 f"{canvas.width}x{canvas.height} "
                 f"({canvas.width*canvas.height/1e6:.2f} MP), {steps} steps. "
                 if count == 1 else
                 f"{route_label}: Qwen 2.1 extension stage {index + 1} of {count}, "
                 f"native {canvas.width}x{canvas.height} "
                 f"({canvas.width*canvas.height/1e6:.2f} MP), {steps} steps. ")
        progress(label + "Starting...", dict(state))
        name = upload_image(canvas, f"wallpaper_qwen_{uuid.uuid4().hex[:12]}.png")
        # Same prompt and sampler every stage -- the geometry was the
        # problem, not the words.  Stage 1 keeps the base seed, so a
        # one-stage rerun is the run it always was.
        stage_seed = _seed_offset(seed, index * 1009)

        def _on_step(value, maximum, state=state, label=label):
            state.update(step=value, steps=maximum, step_progress=True)
            progress(label + f"Step {value} of {maximum}.", dict(state))

        generated = run_comfy(
            build_qwen_workflow(name, prompt, stage_seed, steps, variant=variant),
            lambda m, label=label, state=state: progress(label + m, dict(state)),
            on_step=_on_step, cancel_event=cancel_event,
            on_feed=feed_callback(state))
        returned_size = generated.size
        if generated.size != canvas_size:
            generated = generated.resize(canvas_size, Image.LANCZOS)
        if index < count - 1:
            # Intermediate: composited at its own canvas size, real
            # photo restored, then that whole picture is the next
            # stage's known content.
            frame, seams = _qwen_composite_stage(
                generated, known_image,
                known_at if index else None, effective,
                stage["original_placement"],
                _boundary_repair_px(canvas_size, canvas_size))
            known_image = frame
        else:
            preset = PRESETS_16GB[preset_key]
            output_size = ((7680, 2160) if preset_key == "ultrawide"
                           and ultrawide_7680 else preset["final"])
            captured = {"frame_image": generated.copy(),
                        "known_image": (known_image.copy() if index else None),
                        "known_rect": (stage["known_rect"] if index else None),
                        "comfyui_returned_size": list(returned_size)}
            frame = generated.resize(output_size, Image.LANCZOS)
            # The native canvas rectangle scaled edge-for-edge, NOT a
            # fresh final-size fit: independent rounding left about
            # two final pixels of Qwen's redrawn photo exposed on the
            # 2026-12-14 ultrawide retest, a thin dark line no tone
            # work could remove.  Staged or not, the real photo lands
            # on exactly this rectangle.
            placement = aligned_placement(native_placement, frame_size,
                                          output_size)
            # Qwen redrew the interior too, so its tone shift is
            # measurable from the bands just inside the seam; v3
            # local gain, texture match and subject-protected feather
            # do the rest (composite_photo_back).
            frame, seams = _qwen_composite_stage(
                frame, known_image,
                (aligned_placement(stage["known_rect"], frame_size,
                                   output_size) if index else None),
                effective, placement,
                _boundary_repair_px(frame_size, output_size))
            seam = seams["original"]
            captured["seams"] = seams
        # Compositing is real work a cancel can land in the middle
        # of, and a pass is only completed once its picture is
        # actually assembled -- never when the sampler merely stops.
        _check_cancel()
        progress(label + "Finished.",
                 dict(state, step=state["steps"], pass_completed=index + 1))
        stage_info.append({
            "stage": index + 1,
            "canvas_resolution": list(canvas_size),
            "rect_in_final_native": asdict(stage["rect"]),
            "known_rect_in_final_native": asdict(stage["known_rect"]),
            "known_placement_in_canvas": asdict(stage["known_placement"]),
            "original_placement_in_canvas": asdict(stage["original_placement"]),
            "kept_fraction": round(stage["kept_fraction"], 6),
            "rect_kept_fraction": round(stage["rect_kept_fraction"], 6),
            "side_extensions_in_final_native": stage["side_extensions"],
            "seed": stage_seed, "steps": steps,
            "seam_treatment": seams,
        })
    info = {
        "preset": preset_key, "mode": mode_key,
        # The final stage's canvas, as before: history and the result
        # card keep naming the native frame the file was sized from,
        # and qwen_stages carries every stage behind it.
        "native_generation_resolution": list(frame_size),
        "final_file_resolution": list(output_size),
        "source_placement": asdict(placement),
        "placement": placement_info,
        "seam_treatment": seam,
        "native_source_placement": asdict(native_placement),
        "native_7680_generation": False,
        "hardware_profile": "16gb",
        "model_file": files["unet"],
        "model": route_label,
        "model_label": route_label,
        "model_key": model_key,
        "model_files": dict(files),
        "qwen_variant": variant,
        "size_table": route["size_table"],
        "canvas_mode": plan["canvas_mode"],
        "prompt_route": route["prompt_route"],
        "prompt_sent": prompt,
        "passes": count,
        "native_resolution_note": (
            "V1 generated one pass at about 1 MP on the Safe canvas, "
            "even on Standard, so the generated area is softer and "
            "lower native resolution than v2; the final file is "
            "sized up and the original photo composited back."
            if variant == "v1" else
            "The generated area was made at the native stage size "
            "shown, then sized to the final file with the original "
            "photo composited back."),
        "licence": "Qwen Research License - non-commercial use only",
        "outpaint_method": (
            "flat #808080 pad, one whole-scene Qwen 2.1 + ausboss "
            "Outpaint LoRA v1 pass at about 1 MP, ausboss prompt "
            "format, no latent noise mask, original composited back "
            "with the v4 seam (local gain, texture match, protected "
            "feather); explicit test route, not the default"
            if variant == "v1" else
            "flat #808080 pad, one whole-scene Qwen 2.1 + "
            "ausboss Outpaint LoRA v2 pass, no latent noise "
            "mask, original composited back with the v4 seam "
            "(local gain, texture match, protected feather)"
            + ("; ausboss prompt format, v2 geometry unchanged"
               if variant == "training" else "")
            if count == 1 else
            f"flat #808080 pad, {count} nested whole-scene Qwen 2.1 + "
            "ausboss Outpaint LoRA v2 stages, each planned to keep at "
            "least 45% of its frame and extending no side by more than the "
            "known picture, no latent noise mask, known content and "
            "then the original composited back with the v4 seam "
            "(local gain, texture match, protected feather) "
            "after every stage"
            + ("; ausboss prompt format, v2 geometry unchanged"
               if variant == "training" else "")),
        "outpaint_passes": count,
        "qwen_kept_fraction": round(plan["kept_fraction"], 6),
        "qwen_stages": stage_info,
    }
    if state_out is not None and captured:
        state_out.clear(); state_out.update({
            "engine": "qwen", "frame_image": captured["frame_image"],
            "known_image": captured["known_image"],
            "known_rect": captured["known_rect"],
            "coordinate_size": tuple(frame_size), "frame_crop": None,
            "comfyui_returned_size": captured["comfyui_returned_size"],
            "frame_interior": "model redraw of the whole canvas",
            "native_original": native_placement,
            "generation_final_original": placement,
            "placement": (
                {"mode": placement_info["mode"],
                 "offset": placement_info["offset"],
                 "fell_back": placement_info["fell_back"],
                 "placed": asdict(plan["placed_placement"]),
                 "visible": asdict(native_placement)}
                if placement_info["mode"] == PLACEMENT_LARGE else None),
            "qwen_stages": stage_info, "flux": None,
            "seam_known": (captured.get("seams") or {}).get("known"),
            "seam_original": seam,
            "route_extra": {"seed": seed, "steps": steps,
                            "guidance": None,
                            "canvas_mode": plan["canvas_mode"]}})
    return frame, info

def generate_qwen_single_one(source, preset_key, mode_key, prompt, seed,
                             steps, ultrawide_7680, progress, model=None,
                             cancel_event=None, state_out=None,
                             placement_spec=None):
    """One Qwen candidate the single-pass way (2.2.15, trial).

    ausboss's published recipe for the v2 LoRA is one pass at about
    1-2 MP with the whole target frame in view; the default route
    instead stages its passes inside the LoRA's training rules, each
    pass seeing a strip of the frame plus the picture so far.  This
    route runs the recipe literally: the photo on the grey canvas
    at the full target aspect (the one-stage plan geometry,
    computed by the staged route's own planner), ONE pass, then the
    finished frame is AI-upscaled to the requested size through
    the Remacri upscale path and the original is composited back
    through the same v4 seam finish a one-stage staged run uses.
    Nothing here calls the staging loop, and the staged route never
    calls this: the def's "qwen_route" field is the only dispatch
    difference, pinned both ways in the tests.

    The prompt path is the default route's: the worker has already
    applied the training prompt format (typed words win; an empty
    box arrives as the trigger plus auto-describe's Scene caption),
    and the plain-background Scene sentence is added under the
    identical condition generate_qwen_one uses.  The finished frame
    is measured once with the same repetition assessment; the
    trial never re-rolls -- one pass is the thing being tested, so
    a flagged frame is reported, not retried.
    """
    if mode_key not in QWEN_SIZES[preset_key]:
        mode_key = "safe"
    source = flatten_on_white(source)[0]   # the worker already does; never alpha-drop
    variant = "training"
    model_key = "qwen_v2_single_pass"
    route = WALLPAPER_MODEL_DEFS[model_key]
    route_label = (model or {}).get("label") or route["label"]
    files = qwen_files_for(variant=variant)
    plan = qwen_outpaint_plan(source.size, preset_key, mode_key, stages=1,
                              variant=variant, placement_spec=placement_spec)
    frame_size = plan["frame_size"]
    native_placement = plan["placement"]
    placement_info = plan["placement_info"]
    # The photo this plan's geometry means: the source itself, or the
    # Large-subject visible crop at the placed scale.
    effective = plan_source(plan, source)
    stage = plan["stages"][0]

    def _check_cancel():
        if cancel_event is not None and cancel_event.is_set():
            raise GenerationCancelled("Cancelled.")

    # The plain-background prompt behaviour, under the identical
    # condition the staged route applies it: the photo measures
    # plain beside the extension, and the prompt is the trigger
    # alone (no words of the user's, no auto-describe caption).
    plain = _qwen_plain_background(source, preset_key, mode_key, variant,
                                   placement_spec=placement_spec)
    scene_added = bool(plain["plain"] and prompt == QWEN_TRIGGER)
    if scene_added:
        prompt = prompt + " " + REPETITION_QC_SCENE

    progress(
        f"{route_label}: the photo covers "
        f"{plan['kept_fraction'] * 100:.1f}% of this frame, extended "
        f"in ONE pass over the whole frame at {frame_size[0]}x"
        f"{frame_size[1]} ({frame_size[0] * frame_size[1] / 1e6:.2f} "
        "MP), then AI-upscaled to the requested size.",
        {"passes_total": 1, "pass_current": 0, "stage_current": 0,
         "stage_total": 1, "step": 0, "steps": steps, "phase": "planned",
         "step_progress": False, "model_key": model_key,
         "qwen_variant": variant})
    if placement_info["mode"] == PLACEMENT_LARGE:
        if placement_info["fell_back"]:
            progress(
                "Large subject cannot cover this frame's width at "
                "the large size (or the photo is already that big "
                "placed whole), so the whole photo was placed as "
                "usual.", {"passes_total": 1, "pass_current": 0,
                           "stage_current": 0, "stage_total": 1,
                           "step": 0, "steps": steps, "phase": "planned",
                           "step_progress": False, "model_key": model_key,
                           "qwen_variant": variant})
        else:
            progress(
                "Large subject: the photo is placed bigger, the "
                "frame keeps the chosen window of it, and only the "
                "remaining gap is generated.",
                {"passes_total": 1, "pass_current": 0,
                 "stage_current": 0, "stage_total": 1, "step": 0,
                 "steps": steps, "phase": "planned",
                 "step_progress": False, "model_key": model_key,
                 "qwen_variant": variant})

    canvas_size = stage["canvas_size"]
    canvas = Image.new("RGB", canvas_size, (128, 128, 128))
    known_at = stage["known_placement"]
    canvas.paste(effective.resize((known_at.width, known_at.height),
                                  Image.LANCZOS),
                 (known_at.x, known_at.y))
    state = {"passes_total": 1, "pass_current": 1, "stage_current": 1,
             "stage_total": 1, "step": 0, "steps": steps,
             "phase": "generating", "step_progress": False,
             "model_key": model_key, "qwen_variant": variant}
    label = (f"{route_label}: Qwen 2.1 whole-frame pass, native "
             f"{canvas.width}x{canvas.height} "
             f"({canvas.width * canvas.height / 1e6:.2f} MP), "
             f"{steps} steps. ")
    progress(label + "Starting...", dict(state))
    name = upload_image(canvas, f"wallpaper_qwen_{uuid.uuid4().hex[:12]}.png")

    def _on_step(value, maximum, state=state, label=label):
        state.update(step=value, steps=maximum, step_progress=True)
        progress(label + f"Step {value} of {maximum}.", dict(state))

    generated = run_comfy(
        build_qwen_workflow(name, prompt, seed, steps, variant=variant),
        lambda m, label=label, state=state: progress(label + m, dict(state)),
        on_step=_on_step, cancel_event=cancel_event,
        on_feed=feed_callback(state))
    returned_size = generated.size
    if generated.size != canvas_size:
        generated = generated.resize(canvas_size, Image.LANCZOS)
    _check_cancel()
    preset = PRESETS_16GB[preset_key]
    output_size = ((7680, 2160) if preset_key == "ultrawide"
                   and ultrawide_7680 else preset["final"])
    # The delivery upscale is this route's one real difference from
    # a one-stage staged finish (which resizes the frame plainly):
    # the whole finished frame goes through the Remacri AI upscale
    # path, then the original lands on the edge-for-edge mapped
    # rectangle, exactly as staged.
    frame, upscale_info = render_upscale_layer(
        generated, output_size, upscale_model_def("remacri"), progress,
        cancel_event, "finished frame")
    placement = aligned_placement(native_placement, frame_size, output_size)
    frame, seams = _qwen_composite_stage(
        frame, effective, None, effective, placement,
        _boundary_repair_px(frame_size, output_size))
    seam = seams["original"]
    _check_cancel()
    progress(label + "Finished.",
             dict(state, step=state["steps"], pass_completed=1))
    stage_info = [{
        "stage": 1,
        "canvas_resolution": list(canvas_size),
        "rect_in_final_native": asdict(stage["rect"]),
        "known_rect_in_final_native": asdict(stage["known_rect"]),
        "known_placement_in_canvas": asdict(stage["known_placement"]),
        "original_placement_in_canvas": asdict(stage["original_placement"]),
        "kept_fraction": round(stage["kept_fraction"], 6),
        "rect_kept_fraction": round(stage["rect_kept_fraction"], 6),
        "side_extensions_in_final_native": stage["side_extensions"],
        "seed": seed, "steps": steps,
        "seam_treatment": seams,
    }]
    # Measured once, never re-rolled (see the docstring): the same
    # assessment the staged route runs on its finished frames, with
    # the same Large-subject source the frame actually holds.
    try:
        assess_source = source
        if (placement_info.get("mode") == PLACEMENT_LARGE
                and not placement_info.get("fell_back")):
            placed_out = scaled_placement(
                Placement(**placement_info["placed"]), frame_size,
                output_size)
            assess_source = visible_crop(source, placed_out, placement)
        assessment = _qwen_repetition_assessment(frame, assess_source,
                                                 placement)
    except GenerationCancelled:
        raise
    except Exception as exc:
        # The check is bookkeeping on a finished generation: a
        # measurement failure keeps the frame unchecked and says
        # so, never fails the job the GPU already paid for.
        assessment = {"flagged": False, "score": 0.0, "sides": {},
                      "error": f"{type(exc).__name__}: {exc}"}
    info = {
        "preset": preset_key, "mode": mode_key,
        "native_generation_resolution": list(frame_size),
        "final_file_resolution": list(output_size),
        "source_placement": asdict(placement),
        "placement": placement_info,
        "seam_treatment": seam,
        "native_source_placement": asdict(native_placement),
        "native_7680_generation": False,
        "hardware_profile": "16gb",
        "model_file": files["unet"],
        "model": route_label,
        "model_label": route_label,
        "model_key": model_key,
        "model_files": dict(files),
        "qwen_variant": variant,
        "qwen_route": "single_pass",
        "size_table": route["size_table"],
        "canvas_mode": plan["canvas_mode"],
        "prompt_route": route["prompt_route"],
        "prompt_sent": prompt,
        "passes": 1,
        "outpaint_passes": 1,
        "qwen_kept_fraction": round(plan["kept_fraction"], 6),
        "qwen_stages": stage_info,
        "delivery_upscale": upscale_info,
        "licence": "Qwen Research License - non-commercial use only",
        "native_resolution_note": (
            "Single-pass trial: the whole frame was generated in "
            "one pass at the working size shown (about 1-2 MP), "
            "then the finished frame was AI-upscaled to the final "
            "file with the original photo composited back.  The "
            "generated area is softer than the staged route's "
            "native-resolution stages; that is the trial's known "
            "trade."),
        "outpaint_method": (
            "flat #808080 pad at the full target aspect, ONE "
            "whole-frame Qwen 2.1 + ausboss Outpaint LoRA v2 pass "
            "(the LoRA maker's published recipe), no latent noise "
            "mask, finished frame AI-upscaled (Remacri) to the "
            "requested size, original composited back with the v4 "
            "seam (local gain, texture match, protected feather); "
            "ausboss prompt format; trial route, not the default"),
        "repetition_qc": {
            "checked": not assessment.get("error"),
            "method": ("single-pass trial: the finished frame is "
                       "measured once with the same repetition "
                       "assessment the staged route uses, and the "
                       "plain-background Scene sentence is added "
                       "under the same condition; the trial never "
                       "re-rolls -- one pass is what is being "
                       "tested, so a flagged frame is reported, "
                       "not retried"),
            "plain_background": plain,
            "stage_count": 1,
            "attempts_run": 1,
            "retries_used": 0,
            "chosen_attempt": 1,
            "base_seed": seed,
            "chosen_seed": seed,
            "still_flagged": bool(assessment["flagged"]),
            "attempts": [{
                "attempt": 1, "seed": seed,
                "plain_background_scene_added": scene_added,
                "flagged": assessment["flagged"],
                "score": assessment["score"],
                "sides": assessment["sides"],
                **({"check_error": assessment["error"]}
                   if assessment.get("error") else {})}],
        },
    }
    if state_out is not None:
        state_out.clear(); state_out.update({
            "engine": "qwen", "frame_image": generated.copy(),
            "known_image": None, "known_rect": None,
            "coordinate_size": tuple(frame_size), "frame_crop": None,
            "comfyui_returned_size": list(returned_size),
            "frame_interior": "model redraw of the whole canvas",
            "native_original": native_placement,
            "generation_final_original": placement,
            "placement": (
                {"mode": placement_info["mode"],
                 "offset": placement_info["offset"],
                 "fell_back": placement_info["fell_back"],
                 "placed": asdict(plan["placed_placement"]),
                 "visible": asdict(native_placement)}
                if placement_info["mode"] == PLACEMENT_LARGE else None),
            "qwen_stages": stage_info, "flux": None,
            "seam_known": None, "seam_original": seam,
            "route_extra": {"seed": seed, "steps": steps,
                            "guidance": None,
                            "canvas_mode": plan["canvas_mode"],
                            "qwen_route": "single_pass"}})
    return frame, info


def generate_qwen_one(source, preset_key, mode_key, prompt, seed, steps,
                      ultrawide_7680, progress, model=None, cancel_event=None,
                      stages=None, state_out=None, placement_spec=None):
    """One Qwen candidate, with the plain-background repetition check.

    The explicit v1 test route is left exactly as it was: a test
    whose results were quietly re-rolled would prove nothing.  On
    the v2 routes, a background measured plain beside every large
    extension gets the plain Scene sentence from the first attempt
    (training route, trigger-only prompt), and a plain frame
    already inside the training kept-fraction range is generated
    in one stage instead of compounding an invented band across
    stages (1.6.4; see _qwen_plain_background).  Everything else
    is the old path, and only a flagged frame (see
    _qwen_repetition_assessment) earns up to two extra
    whole-candidate attempts at deterministic derived seeds,
    keeping the least-banded -- a backstop, not the fix.  A user
    seed is the base seed
    it already was -- candidates and stages derived from it before
    this check existed -- so the same seed still reruns the same
    attempts and keeps the same frame; the actual attempt and stage
    seeds are in the sidecar.  Each candidate of a batch or a
    multi-attempt job is checked on its own, a cancel between or
    during attempts stops the job as a cancel always has, and the
    captured full-resolution state is the kept attempt's, never a
    discarded one's.
    """
    variant = _qwen_variant(model)
    if variant == "v1":
        return _generate_qwen_once(
            source, preset_key, mode_key, prompt, seed, steps,
            ultrawide_7680, progress, model=model,
            cancel_event=cancel_event, stages=stages, state_out=state_out,
            placement_spec=placement_spec)
    # Measured before generating, on the source alone.  Only the
    # training route with no user words gets the Scene sentence;
    # the Original route already describes plain continuation at
    # length and a custom Scene is the user's.  An explicit stage
    # override (tests) is never second-guessed.
    plain = _qwen_plain_background(source, preset_key, mode_key, variant,
                                   placement_spec=placement_spec)
    scene_first = bool(plain["plain"] and variant == "training"
                       and prompt == QWEN_TRIGGER)
    if plain.get("one_stage_exception") and stages is None:
        stages = 1
    plain["scene_first_attempt"] = scene_first
    attempts, best = [], None
    attempt_seed = seed
    attempt_prompt = (prompt + " " + REPETITION_QC_SCENE
                      if scene_first else prompt)
    for attempt in range(REPETITION_QC_MAX_RETRIES + 1):
        captured = {} if state_out is not None else None
        frame, info = _generate_qwen_once(
            source, preset_key, mode_key, attempt_prompt, attempt_seed,
            steps, ultrawide_7680, progress, model=model,
            cancel_event=cancel_event, stages=stages, state_out=captured,
            announce_plan=attempt == 0, placement_spec=placement_spec)
        try:
            # The check measures the photo the frame actually holds:
            # for a Large-subject frame that is the visible crop at
            # the placed scale, not the whole source squeezed into
            # the visible rectangle.
            assess_source = source
            placed_info = info.get("placement") or {}
            if (placed_info.get("mode") == PLACEMENT_LARGE
                    and not placed_info.get("fell_back")):
                placed_out = scaled_placement(
                    Placement(**placed_info["placed"]),
                    tuple(info["native_generation_resolution"]),
                    tuple(info["final_file_resolution"]))
                assess_source = visible_crop(
                    source, placed_out, Placement(**info["source_placement"]))
            assessment = _qwen_repetition_assessment(
                frame, assess_source, Placement(**info["source_placement"]))
        except GenerationCancelled:
            raise
        except Exception as exc:
            # The check is bookkeeping on a finished generation: a
            # measurement failure keeps the frame unchecked and says
            # so, never fails the job the GPU already paid for.
            assessment = {"flagged": False, "score": 0.0, "sides": {},
                          "error": f"{type(exc).__name__}: {exc}"}
        attempts.append({
            "attempt": attempt + 1, "seed": attempt_seed,
            "plain_background_scene_added": attempt_prompt != prompt,
            "flagged": assessment["flagged"], "score": assessment["score"],
            "sides": assessment["sides"],
            **({"check_error": assessment["error"]}
               if assessment.get("error") else {})})
        rank = (assessment["flagged"], assessment["score"])
        if best is None or rank < best[0]:
            best = (rank, attempt, frame, info, captured)
        if not assessment["flagged"] or attempt == REPETITION_QC_MAX_RETRIES:
            break
        _check_cancelled(cancel_event)
        retry = attempt + 1
        attempt_seed = _seed_offset(seed, retry * REPETITION_QC_SEED_STEP)
        # The measured-plain scene words only where the whole frame
        # measured plain (one busy large side must not be flattened
        # by a whole-picture sentence) and no words of the user's
        # are in the prompt: the Original route already says
        # plain continuation at length, and a custom Scene is theirs.
        attempt_prompt = (prompt + " " + REPETITION_QC_SCENE
                          if plain["plain"] and variant == "training"
                          and prompt == QWEN_TRIGGER else prompt)
        count = len(info.get("qwen_stages") or ()) or info.get("passes") or 1
        progress(
            "Qwen repeated soft bands in the generated plain background, "
            f"so PanGen is trying again with a different seed"
            + (" and a plain-background scene description"
               if attempt_prompt != prompt and not scene_first else "")
            + f" (retry {retry} of {REPETITION_QC_MAX_RETRIES}). That is "
            "another full generation, so this photo takes longer.",
            {"passes_total": count, "pass_current": 0,
             "stage_current": 0, "stage_total": count, "step": 0,
             "steps": steps, "phase": "planned", "step_progress": False,
             "candidate_restart": True,
             "model_key": info.get("model_key"), "qwen_variant": variant})
    _, chosen, frame, info, captured = best
    info = dict(info)
    stage_count = len(info.get("qwen_stages") or ()) or info.get("passes") or 1
    if len(attempts) > 1:
        # Passes are sampler passes actually run; qwen_stages stays
        # the kept attempt's plan, and the check below carries both.
        info["passes"] = info["outpaint_passes"] = stage_count * len(attempts)
    info["repetition_qc"] = {
        "checked": not any(a.get("check_error") for a in attempts),
        "method": ("plain background measured beside every large "
                   "extension gets a plain Scene description from "
                   "the first attempt and, inside the training "
                   "kept-fraction range, one stage instead of "
                   "compounding stages; a finished frame beside a "
                   "near-plain photo with repeated bands in its "
                   "median colour profile (same-kind, strong "
                   "oscillation, edge-truncated, or band plus pane "
                   "shadow) earns at most two extra whole-candidate "
                   "attempts, least-banded kept"),
        "plain_background": plain,
        "stage_count": stage_count,
        "attempts_run": len(attempts),
        "retries_used": len(attempts) - 1,
        "chosen_attempt": chosen + 1,
        "base_seed": seed,
        "chosen_seed": attempts[chosen]["seed"],
        "still_flagged": attempts[chosen]["flagged"],
        "attempts": attempts,
    }
    if state_out is not None:
        state_out.clear()
        state_out.update(captured or {})
    return frame, info


JOBS = {}
JOBS_LOCK = threading.Lock()
CANCEL_EVENTS = {}


TERMINAL_JOB_STATUSES = ("done", "cancelled", "error")


def _set_job(job_id, **values):
    with JOBS_LOCK:
        job = JOBS[job_id]
        # Terminal is terminal (1.4): a late progress or cancel
        # message can never resurrect a finished job, and the
        # snapshot a terminal job keeps is frozen -- no
        # indeterminate stripe, no ETA, elapsed at the moment it
        # ended rather than at its last sampler step.
        if job.get("status") in TERMINAL_JOB_STATUSES:
            return
        job.update(values)
        if job.get("status") in TERMINAL_JOB_STATUSES and job.get("progress"):
            progress = dict(job["progress"])
            progress["indeterminate"] = False
            if job["status"] != "done":
                progress["eta_seconds"] = None
            if progress.get("started_at"):
                progress["elapsed_seconds"] = round(
                    time.time() - progress["started_at"])
            job["progress"] = progress


def _prune_jobs(limit=1000):
    """Bound finished job records on an overnight queue.

    The window sends one job a photo and keeps the durable queue and
    history itself; retaining every result dict and cancel event for
    thousands of photos is only a leak.  Running jobs are never touched
    and the newest thousand records stay pollable.
    """
    with JOBS_LOCK:
        excess = len(JOBS) - limit
        if excess <= 0:
            return 0
        removed = 0
        for job_id, job in list(JOBS.items()):
            if removed >= excess:
                break
            if job.get("status") != "running":
                JOBS.pop(job_id, None)
                CANCEL_EVENTS.pop(job_id, None)
                removed += 1
        return removed


class ProgressTracker:
    """Real overall progress: candidates x passes x sampler steps.

    Steps come from ComfyUI's websocket when it cooperates; without it the
    bar still moves honestly pass by pass.  ETA comes from the measured
    interval between real sampler steps once two step intervals have been
    seen (so one-pass Qwen gets an ETA during the pass), falling back to
    average finished-pass time. Model loading before step 1 never enters
    the rate. Nothing animates on a timer or invents a percentage.
    """

    def __init__(self, job_id, candidates=1):
        self.job_id = job_id
        self.candidates = max(1, int(candidates))
        self.candidate = 1
        self.started_at = time.time()
        self.passes_total = None
        self.pass_current = 0
        self.stage_current = None
        self.stage_total = None
        self.model_key = None
        self.qwen_variant = None
        self.step = 0
        self.steps = None
        self.step_progress = False
        self.phase = "starting"
        self.completed_before = 0
        self.completed_in_candidate = 0
        self.pass_durations = []
        self._pass_started = None
        self._pass_key = None
        self._completed_keys = set()
        self.progress_feed = None; self.progress_error = None
        self.indeterminate = False  # no sampler steps exist to count
        self._step_samples = []; self._now = time.time

    def set_candidate(self, candidate):
        if candidate != self.candidate:
            self.completed_before += self.completed_in_candidate
            self.completed_in_candidate = 0
            self.pass_current = 0
            self.stage_current = 0 if self.stage_total else None
            self.step = 0
            self._pass_started = None
            self._pass_key = None; self._step_samples = []
        self.candidate = candidate

    def restart_candidate(self):
        """OOM fallback re-runs this candidate at a smaller size."""
        self._completed_keys = {k for k in self._completed_keys
                                if k[0] != self.candidate}
        self.completed_in_candidate = 0
        self.passes_total = None
        self.pass_current = 0
        self.stage_current = None
        self.stage_total = None
        self.step = 0
        self._pass_started = None
        self._pass_key = None; self._step_samples = []

    def _seconds_per_step(self):
        if len(self._step_samples) < 2: return None
        (t0,s0),(t1,s1) = self._step_samples[0], self._step_samples[-1]
        return (t1-t0)/(s1-s0) if s1-s0 >= 2 and t1 > t0 else None

    def snapshot(self):
        percent = eta = None
        total_passes = None
        if self.passes_total and not self.indeterminate:
            total_passes = (self.completed_before + self.passes_total +
                            self.passes_total * (self.candidates - self.candidate))
            fraction = 0.0
            if (self.pass_current > self.completed_in_candidate
                    and self.steps and self.step_progress):
                fraction = min(1.0, max(0.0, self.step / self.steps))
            done_units = (self.completed_before + self.completed_in_candidate
                          + fraction)
            percent = round(100.0 * done_units / total_passes, 1) if total_passes else 100.0
            rate = self._seconds_per_step()
            if self.pass_durations and total_passes:
                average = sum(self.pass_durations) / len(self.pass_durations)
                eta = max(0, round(average * (total_passes - done_units)))
            elif rate and self.steps and total_passes:
                eta = max(0, round(rate * self.steps * (total_passes - done_units)))
        return {
            "percent": percent,
            "candidate": self.candidate,
            "candidates": self.candidates,
            "pass_current": self.pass_current,
            "passes_total": self.passes_total,
            "stage_current": self.stage_current,
            "stage_total": self.stage_total,
            "model_key": self.model_key,
            "qwen_variant": self.qwen_variant,
            "passes_completed": self.completed_before + self.completed_in_candidate,
            "passes_overall": total_passes,
            "step": self.step if self.step_progress else None,
            "steps": self.steps,
            "step_progress": self.step_progress,
            "phase": self.phase,
            "started_at": self.started_at,
            "elapsed_seconds": round(time.time() - self.started_at),
            "eta_seconds": eta, "progress_feed": self.progress_feed,
            "progress_error": self.progress_error,
            # Upscale / background removal have no sampler steps: percent
            # and ETA stay None, and the UI shows phase + elapsed instead
            # of inventing a number.  Batch overall is still real, from
            # finished photos.
            "indeterminate": self.indeterminate,
        }

    def update(self, message, event=None):
        event = event or {}
        if "candidate" in event:
            self.set_candidate(int(event["candidate"]))
        if event.get("candidate_restart"):
            # A measured repetition retry re-runs this candidate, like
            # the OOM fallback: the bar goes back to this candidate's
            # start instead of sitting finished through a whole new
            # generation.  Finished candidates before it stay done.
            self.restart_candidate()
        if event.get("passes_total") is not None:
            self.passes_total = int(event["passes_total"])
        if event.get("stage_current") is not None:
            self.stage_current = int(event["stage_current"])
        if event.get("stage_total") is not None:
            self.stage_total = int(event["stage_total"])
        if event.get("model_key"):
            self.model_key = str(event["model_key"])
        if event.get("qwen_variant"):
            self.qwen_variant = str(event["qwen_variant"])
        if event.get("steps"):
            self.steps = int(event["steps"])
        if "step" in event:
            self.step = int(event["step"])
        if "step_progress" in event:
            self.step_progress = bool(event["step_progress"])
        if event.get("progress_feed"):
            self.progress_feed = event["progress_feed"]
            self.progress_error = event.get("progress_error")
        if event.get("phase"):
            self.phase = event["phase"]
        if "indeterminate" in event:
            self.indeterminate = bool(event["indeterminate"])
        if event.get("pass_current") is not None:
            self.pass_current = int(event["pass_current"])
            key = (self.candidate, self.pass_current)
            if (self.pass_current > self.completed_in_candidate
                    and key != self._pass_key and key not in self._completed_keys):
                self._pass_key = key; self._pass_started = time.time()
                self._step_samples = []
        if self.step_progress and "step" in event:
            if not self._step_samples or int(event["step"]) > self._step_samples[-1][1]:
                self._step_samples.append((self._now(), int(event["step"])))
        completed = event.get("pass_completed")
        if completed:
            key = (self.candidate, int(completed))
            if key not in self._completed_keys:
                self._completed_keys.add(key)
                if self._pass_started is not None:
                    self.pass_durations.append(time.time() - self._pass_started)
                self.completed_in_candidate = max(self.completed_in_candidate,
                                                  int(completed))
                self._pass_started = None
                self._pass_key = None
        _set_job(self.job_id, message=message, progress=self.snapshot())

    def finish(self, message):
        snap = self.snapshot()
        snap.update(percent=100.0, eta_seconds=0, phase="done",
                    indeterminate=False)
        _set_job(self.job_id, message=message, progress=snap)


def sanitize_source_stem(source_name=""):
    """Safe, short stem from a client-supplied filename, or ''.

    Only the basename is ever looked at, and everything outside
    letters/digits collapses to one hyphen, so a source name can never
    become a path.
    """
    name = Path(str(source_name or "").replace("\\", "/")).name
    stem = name.rsplit(".", 1)[0] if "." in name else name
    stem = re.sub(r"[^A-Za-z0-9]+", "-", stem).strip("-")[:48].strip("-")
    return stem


_OUTPUT_NAME_LOCK = threading.Lock()
_RESERVED_OUTPUT_NAMES = set()


def unique_output_name(name, output_dir=None, avoid_names=(), also_folders=()):
    """Never overwrite an existing PNG or its sidecar: -2, -3, ...

    Names are also reserved in this process, so two workers that finish
    in the same second cannot both be handed the same unused name
    before either has written its file.  PanGen 1.2 also avoids every
    name History already knows (and the legacy folder), so a result
    basename still identifies one result even after the output folder
    changes -- cards, thumbnails, ZIP and Delete can never pick a
    same-named file from the wrong folder.
    """
    folder = Path(output_dir) if output_dir is not None else OUTPUT_DIR
    folders = [folder] + [Path(f) for f in also_folders]
    avoid = {str(x) for x in avoid_names if x}

    def family(candidate):
        # A result and both companions it can ever have: the advanced
        # transparent copy and Cut out a logo's opaque Klein
        # intermediate.  None of the three may already be known,
        # reserved or on disk, and all three are reserved together, so
        # an intermediate can never collide with -- or be reused as --
        # another result.
        return (candidate, candidate[:-4] + "-transparent.png",
                candidate[:-4] + "-intermediate.png")

    with _OUTPUT_NAME_LOCK:
        candidate, counter = name, 2
        while (any(x in avoid for x in family(candidate))
               or any((os.path.normcase(str(f)), x) in _RESERVED_OUTPUT_NAMES
                      or (f / x).exists()
                      for f in folders for x in family(candidate))
               or any((f / (candidate + ".json")).exists()
                      for f in folders)):
            candidate = f"{name[:-4]}-{counter}.png"
            counter += 1
        for x in family(candidate):
            _RESERVED_OUTPUT_NAMES.add((os.path.normcase(str(folder)), x))
        return candidate

def make_output_name(parts, seed, source_name="", stamp=None, output_dir=None,
                     data_dir=None):
    """profile-[source-]kind-...-timestamp[-seed].png, guaranteed unused.
    Deterministic tools (upscale, background removal) pass seed=None and
    get no invented seed in the name.  Workers pass data_dir so History
    names in every folder are avoided too."""
    stamp = stamp or datetime.now().strftime("%Y%m%d-%H%M%S")
    stem = sanitize_source_stem(source_name)
    bits = [ACTIVE_PROFILE] + ([stem] if stem else []) + list(parts)
    avoid, also = (), ()
    if data_dir is not None:
        avoid = tuple(x for e in _read_json_list(_data_path("history.json", data_dir))
                      for x in (e.get("file"), e.get("transparent_file"),
                                e.get("intermediate_file")) if x)
        also = (OUTPUT_DIR,)
    return unique_output_name(
        "-".join(bits) + f"-{stamp}"
        + (f"-seed{seed}" if seed is not None else "") + ".png", output_dir,
        avoid_names=avoid, also_folders=also)


def _safe_output_name(name):
    """One strict output PNG basename, or None.

    Shared by the file routes and Delete, which must also validate a
    name whose file is already gone: no folders, no dotfiles, nothing
    outside letters/digits/._- and a lowercase .png, exactly the names
    this app writes.
    """
    if (not isinstance(name, str) or name != Path(name).name
            or name.startswith(".")
            or not re.fullmatch(r"[A-Za-z0-9_.-]+\.png", name)):
        return None
    return name


OUTPUT_FOLDER_SETTING = "output-folder.json"


def _same_folder(a, b):
    return os.path.normcase(str(Path(a))) == os.path.normcase(str(Path(b)))


def _read_output_setting(data_dir=None):
    """(custom Path or None, plain error or None).  A corrupt setting
    is backed up and reported, never silently treated as default."""
    path = _data_path(OUTPUT_FOLDER_SETTING, data_dir)
    try:
        raw = path.read_bytes()
    except FileNotFoundError:
        return None, None
    except OSError as exc:
        return None, f"The saved output folder setting could not be read ({exc})."
    try:
        data = json.loads(raw.decode("utf-8"))
    except Exception:
        _backup_corrupt_json(path, raw)
        return None, ("The saved output folder setting is damaged. "
                      "Choose an output folder again, or reset to the default.")
    value = data.get("path") if isinstance(data, dict) else None
    if value in (None, ""):
        return None, None
    if not isinstance(value, str) or "\x00" in value or not Path(value).is_absolute():
        return None, ("The saved output folder setting is not a full folder "
                      "path. Choose an output folder again, or reset to the default.")
    return Path(value), None


def validate_output_folder(raw, create=True):
    """One usable output folder, or a plain ValueError naming it.

    Absolute only; created when asked (choosing a folder), never
    recreated behind the user's back when a saved custom folder has
    gone missing (a disconnected drive must not become a fresh empty
    folder).  Writability is proven with a real temporary file.
    """
    if isinstance(raw, Path):
        raw = str(raw)
    if not isinstance(raw, str) or not raw.strip() or "\x00" in raw:
        raise ValueError("Choose an output folder first.")
    folder = Path(raw.strip()).expanduser()
    if not folder.is_absolute():
        raise ValueError("The output folder must be a full path, like "
                         "D:\\PanGen output.")
    if folder.exists() and not folder.is_dir():
        raise ValueError(f"{folder} is a file, not a folder. "
                         "Choose a different output folder.")
    if not folder.exists():
        if not create:
            raise ValueError(f"The output folder {folder} is missing or its "
                             "drive is disconnected. Nothing was written "
                             "anywhere else.")
        try:
            folder.mkdir(parents=True, exist_ok=True)
        except OSError as exc:
            raise ValueError(f"PanGen could not create the output folder "
                             f"{folder} ({exc}). The drive may be "
                             "disconnected, or Windows may not allow it.")
    folder = folder.resolve()
    if _same_folder(folder, APP_DATA_DIR) or APP_DATA_DIR.resolve() in folder.parents:
        raise ValueError("PanGen's own app-data folder cannot be the output "
                         "folder. Choose a different folder.")
    try:
        handle, probe = tempfile.mkstemp(dir=folder, prefix=".pangen-write-test-")
        os.close(handle); Path(probe).unlink()
    except OSError as exc:
        raise ValueError(f"PanGen cannot write to the output folder {folder} "
                         f"({exc}). Check the drive and its permissions, "
                         "or choose a different folder.")
    return folder


def output_folder_state(data_dir=None, default_dir=None):
    default = Path(default_dir) if default_dir is not None else OUTPUT_DIR
    custom, error = _read_output_setting(data_dir)
    if error:
        return {"path": str(default), "default_path": str(default),
                "is_default": False, "available": False, "error": error}
    chosen = custom or default
    is_default = custom is None or _same_folder(chosen, default)
    try:
        folder = validate_output_folder(chosen, create=is_default)
        return {"path": str(folder), "default_path": str(default),
                "is_default": is_default, "available": True, "error": None}
    except ValueError as exc:
        return {"path": str(chosen), "default_path": str(default),
                "is_default": is_default, "available": False, "error": str(exc)}


def require_output_folder(data_dir=None, default_dir=None):
    state = output_folder_state(data_dir, default_dir)
    if not state["available"]:
        raise ValueError(state["error"] + " Choose another output folder, "
                         "or reset to the default, then try again.")
    return Path(state["path"])


def set_output_folder(raw=None, reset=False, data_dir=None, default_dir=None):
    """Persist the per-install choice in app-data.  Old outputs are
    never moved, copied or deleted; only new generations change."""
    default = Path(default_dir) if default_dir is not None else OUTPUT_DIR
    with DATA_LOCK:
        setting = _data_path(OUTPUT_FOLDER_SETTING, data_dir)
        if reset:
            validate_output_folder(default, create=True)
            setting.unlink(missing_ok=True)
        else:
            folder = validate_output_folder(raw, create=True)
            if _same_folder(folder, default):
                setting.unlink(missing_ok=True)
            else:
                _write_json_atomic(setting, {"path": str(folder)})
    try:
        # A newly chosen recorded folder gets its one-time sidecar
        # migration too; failures are logged there, never fatal here.
        chosen = Path(output_folder_state(data_dir, default_dir)["path"])
        migrate_sidecars(data_dir=data_dir, folders=[chosen],
                         default_dir=default_dir)
    except Exception:
        pass
    return output_folder_state(data_dir, default_dir)


def _entry_output_dir(entry, default_dir=None):
    raw = (entry or {}).get("output_dir")
    if isinstance(raw, str) and Path(raw).is_absolute():
        return Path(raw)
    return Path(default_dir) if default_dir is not None else OUTPUT_DIR


def _safe_file_in(folder, name):
    folder = Path(folder).resolve()
    if (folder / name).is_symlink():
        return None
    path = (folder / name).resolve()
    return path if path.parent == folder and path.is_file() else None


def _resolve_output_file(name, output_dir=None, data_dir=None, default_dir=None):
    """History is the location authority: a recorded result is only
    ever looked for in its recorded folder (legacy output/ for rows
    from before 1.2), never a same-named file elsewhere.  Unrecorded
    names fall back to the current folder, then the legacy one."""
    name = _safe_output_name(name)
    if not name:
        return None
    if output_dir is not None:
        return _safe_file_in(output_dir, name)
    default = Path(default_dir) if default_dir is not None else OUTPUT_DIR
    for entry in _read_json_list(_data_path("history.json", data_dir)):
        if name in (entry.get("file"), entry.get("transparent_file"),
                    entry.get("intermediate_file")):
            return _safe_file_in(_entry_output_dir(entry, default), name)
    custom, _error = _read_output_setting(data_dir)
    for folder in ([custom] if custom else []) + [default]:
        found = _safe_file_in(folder, name)
        if found:
            return found
    return None


def safe_output_files(names, output_dir=None, data_dir=None, default_dir=None):
    """Existing output PNGs named by the client, and nothing else.

    Basenames only, a strict character set, no dotfiles, and the resolved
    path must sit directly in its recorded folder -- a zip request can
    never reach the originals or anything outside an output folder.
    """
    found, seen = [], set()
    for raw in names or []:
        name = str(raw)
        if name in seen:
            continue
        seen.add(name)
        path = _resolve_output_file(name, output_dir, data_dir, default_dir)
        if path:
            found.append(path)
    return found


def write_batch_zip(names, destination, output_dir=None, data_dir=None,
                    default_dir=None):
    """Zip the listed batch PNGs plus their JSON sidecars, wherever
    History recorded each one.  A Cut out a logo result brings its
    recorded opaque Klein intermediate too -- recorded names only, a
    strict basename sitting directly in the final's own folder, never
    a same-named file elsewhere.  Written to a temp file on disk, so
    50 large PNGs never sit in server memory."""
    intermediates = {}
    for entry in _read_json_list(_data_path("history.json", data_dir)):
        other = _safe_output_name(entry.get("intermediate_file"))
        if entry.get("file") and other:
            intermediates.setdefault(entry["file"], other)
    included = []
    with zipfile.ZipFile(destination, "w", zipfile.ZIP_STORED) as archive:
        for path in safe_output_files(names, output_dir, data_dir, default_dir):
            if path.name in included:
                continue
            archive.write(path, path.name); included.append(path.name)
            other = intermediates.get(path.name)
            if other and other != path.name and other not in included:
                found = _safe_file_in(path.parent, other)
                if found:
                    archive.write(found, found.name)
                    included.append(found.name)
            # 1.6.1: the sidecar lives in app-data; it is included
            # inside the exported ZIP as <png-name>.json, never loose
            # in the output folder.
            sidecar = _sidecar_for_output(path, data_dir)
            if sidecar is not None:
                archive.write(sidecar, path.name + ".json")
                included.append(path.name + ".json")
    return included


def output_folder():
    """The current output folder.  Opening it is the native window's
    job, never this backend's: this process is invisible and in the
    background, so Windows gave the Explorer window it asked for no
    foreground rights and it opened behind everything else.  The
    window that was just clicked can bring Explorer to the front."""
    return require_output_folder()


# ---------------------------------------------------------------------------
# Persistent history and saved prompts (app-data/, never output/)
#
# Plain JSON lists, written atomically (temp file + os.replace).  A
# missing file reads as empty; a corrupt one is backed up by content
# hash before anything can overwrite it, then reads as empty.  Removing
# history removes the record only; the one place an output PNG is ever
# deleted is the explicit /delete-result the Delete button calls.
# History entries are generic -- "route" is just a string -- so a future
# upscale / background-removal / mask-edit worker records results by
# calling record_history() with its own kind, no schema change needed.
# ---------------------------------------------------------------------------

HISTORY_LIMIT = 5000
PRESET_LIMIT = 200
DATA_LOCK = threading.RLock()
SETTINGS_KEYS = ("action", "output", "resolution", "model", "attempts",
                 "seed", "steps", "guidance", "transparent",
                 "ultrawide_7680", "auto_fallback", "alsomake",
                 "mask_feather", "upscale_scale", "upscale_width",
                 "upscale_model", "background_method", "trim_logo",
                 "edit_model", "logo_model", "create_model",
                 "placement", "placement_offset", "engine")


def _clean_settings(settings):
    """Whitelisted UI settings only -- never image data or paths."""
    clean = {}
    if not isinstance(settings, dict):
        return clean
    for key in SETTINGS_KEYS:
        if key not in settings:
            continue
        value = settings[key]
        if key == "alsomake":
            clean[key] = ([x for x in value if x in FIXED_OUTPUTS]
                          if isinstance(value, list) else [])
        elif key == "trim_logo":
            if isinstance(value, bool):
                clean[key] = value
        elif key in ("edit_model", "logo_model", "create_model"):
            # Null is a real value here: nobody picked explicitly, so
            # the backend's dynamic default decides at run time.
            if value is None or value in EDIT_MODEL_KEYS:
                clean[key] = value
        elif isinstance(value, (bool, int, float)) or value is None:
            clean[key] = value
        elif isinstance(value, str):
            clean[key] = value[:200]
    return clean


def _data_path(name, data_dir=None):
    return (Path(data_dir) if data_dir is not None else APP_DATA_DIR) / name


def _backup_corrupt_json(path, raw):
    """Preserve one corrupt JSON file exactly once per content."""
    path = Path(path)
    digest = hashlib.sha256(raw).hexdigest()[:12]
    backup = path.with_name(f"{path.name}.corrupt-{digest}.bak")
    try:
        if not backup.exists():
            handle, temp = tempfile.mkstemp(
                dir=path.parent, prefix=backup.name + ".", suffix=".tmp")
            try:
                with os.fdopen(handle, "wb") as stream:
                    stream.write(raw)
                    stream.flush(); os.fsync(stream.fileno())
                os.replace(temp, backup)
            except BaseException:
                Path(temp).unlink(missing_ok=True)
                raise
    except OSError:
        pass            # reading history must not lock the app out
    return backup


def _read_json_list(path):
    path = Path(path)
    try:
        raw = path.read_bytes()
    except FileNotFoundError:
        return []
    except OSError:
        return []
    try:
        data = json.loads(raw.decode("utf-8"))
    except Exception:
        _backup_corrupt_json(path, raw)
        return []
    if not isinstance(data, list) or any(not isinstance(x, dict) for x in data):
        _backup_corrupt_json(path, raw)
    return [x for x in data if isinstance(x, dict)] if isinstance(data, list) else []

def _write_json_atomic(path, data):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    handle, temp = tempfile.mkstemp(dir=path.parent, prefix=path.name + ".",
                                    suffix=".tmp")
    try:
        with os.fdopen(handle, "w", encoding="utf-8") as stream:
            json.dump(data, stream, indent=2)
            stream.write("\n")
            stream.flush(); os.fsync(stream.fileno())
        os.replace(temp, path)
    except Exception:
        Path(temp).unlink(missing_ok=True)
        raise


# ---------------------------------------------------------------------------
# 1.6.1 result data: sidecars out of the output folder, and the
# full-resolution wallpaper state an honest upscale needs.
#
# app-data/result-data/{index.json, sidecars/<result-id>.json,
#   generations/<generation-id>/{manifest.json,frame.png,known.png},
#   originals/<sha256>.bin, migration.json}
#
# The output folder holds PNGs only.  A wallpaper generation also keeps,
# locally in app-data and never leaving this PC: the raw final-stage
# native frame before any Lanczos sizing, the immediate previous-stage
# assembled "known" image at its own canvas size when staged, the exact
# original file bytes (deduplicated by SHA-256), and native-coordinate
# placements.  That is what lets a later upscale render each layer from
# its real source instead of stretching the shrunken copy that was
# composited into the finished file.  Disk, honestly: several MB per
# Qwen wallpaper, FLUX can be more, and 2,000 wallpapers can be many GB,
# potentially tens.  Models has the total and a clear-out.

_RESULT_ID_RE = re.compile(r"[0-9a-f]{32}\Z")
_RESULT_KINDS = ("extend", "edit", "create", "logo", "general",
                 "mask_edit", "upscale", "background")


def _valid_result_id(value):
    return value if isinstance(value, str) and _RESULT_ID_RE.fullmatch(value) else None


def _new_result_id():
    return uuid.uuid4().hex


def _pixel_sha256(image):
    """SHA-256 of opaque RGB pixels with the size in the header."""
    rgb = _zero_transparent_rgb(_scale_16bit_grayscale(image)).convert("RGB")
    digest = hashlib.sha256()
    digest.update(f"RGB\n{rgb.width}x{rgb.height}\n".encode())
    digest.update(rgb.tobytes())
    return digest.hexdigest()


def _result_data_dir(data_dir=None):
    return _data_path("result-data", data_dir)


def _sidecar_file(result_id, data_dir=None):
    result_id = _valid_result_id(result_id)
    return (_result_data_dir(data_dir) / "sidecars" / f"{result_id}.json"
            if result_id else None)


def _generation_dir(generation_id, data_dir=None):
    generation_id = _valid_result_id(generation_id)
    return (_result_data_dir(data_dir) / "generations" / generation_id
            if generation_id else None)


def _write_bytes_atomic(path, raw):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    handle, temp = tempfile.mkstemp(dir=path.parent, prefix=path.name + ".",
                                    suffix=".tmp")
    try:
        with os.fdopen(handle, "wb") as stream:
            stream.write(raw); stream.flush(); os.fsync(stream.fileno())
        os.replace(temp, path)
    except BaseException:
        Path(temp).unlink(missing_ok=True)
        raise


def _read_json_dict(path):
    try:
        data = json.loads(Path(path).read_bytes().decode("utf-8"))
    except Exception:
        return None
    return data if isinstance(data, dict) else None


def _index_row(info):
    size = info.get("final_file_resolution")
    return {"file": info.get("file"), "output_dir": info.get("output_dir"),
            "kind": info.get("kind"),
            "size": list(size) if isinstance(size, (list, tuple)) else None,
            "output_pixel_sha256": info.get("output_pixel_sha256"),
            "generation_id": info.get("generation_id"),
            "parent_result_id": info.get("parent_result_id"),
            "sidecar": f"{info.get('result_id')}.json"}


def _load_result_index(data_dir=None):
    """The derived index; corrupt or missing is backed up and rebuilt
    from the sidecars on disk, never treated as "no results"."""
    root = _result_data_dir(data_dir)
    path = root / "index.json"
    try:
        raw = path.read_bytes()
    except OSError:
        raw = None
    results, valid = {}, False
    if raw is not None:
        try:
            data = json.loads(raw.decode("utf-8"))
            if isinstance(data, dict) and isinstance(data.get("results"), dict):
                results = {k: v for k, v in data["results"].items()
                           if _valid_result_id(k) and isinstance(v, dict)}
                valid = True
        except Exception:
            pass
        if not valid:
            _backup_corrupt_json(path, raw)
    # Sidecars are the authority: also merge any a crash left written
    # before its index row, so a merely stale valid index cannot make
    # stored wallpaper data unfindable.  Only missing IDs are read.
    changed = not valid
    sidecars = root / "sidecars"
    if sidecars.is_dir():
        for item in sidecars.glob("*.json"):
            result_id = _valid_result_id(item.stem)
            if not result_id or result_id in results:
                continue
            info = _read_json_dict(item)
            if info is not None:
                info.setdefault("result_id", result_id)
                results[result_id] = _index_row(info); changed = True
    index = {"schema": 1, "results": results}
    if changed and (raw is not None or results):
        try:
            _write_json_atomic(path, index)
        except OSError:
            pass
    return index


def _save_result_index(index, data_dir=None):
    _write_json_atomic(_result_data_dir(data_dir) / "index.json", index)


def _placement_from(data):
    return Placement(int(data["x"]), int(data["y"]),
                     int(data["width"]), int(data["height"]))


def _redraw_allowed(treatment):
    if not isinstance(treatment, dict) or not treatment.get("generated_edges"):
        return True
    tone = treatment.get("tone_match")
    return bool(isinstance(tone, dict) and tone.get("applied"))


def _store_wallpaper_state(state, info, original_bytes, result_id,
                           data_dir=None, source_name=None, flattened=False):
    """Write one immutable generation, verified, or raise with nothing
    partial left behind.  Returns the manifest."""
    if not state or not original_bytes:
        raise ValueError("no wallpaper state was captured")
    generation_id = result_id
    root = _result_data_dir(data_dir)
    final_dir = _generation_dir(generation_id, data_dir)
    if final_dir.exists():
        raise ValueError("that generation already exists")
    original_sha = hashlib.sha256(original_bytes).hexdigest()
    blob = root / "originals" / f"{original_sha}.bin"
    oriented = _decode_image_bytes(original_bytes, "original")
    staging = root / "generations" / f".staging-{generation_id}-{uuid.uuid4().hex[:8]}"
    staging.mkdir(parents=True)
    try:
        def store_png(name, image):
            image = flatten_on_white(image)[0]
            path = staging / name
            save_output_png(image, path)
            raw = path.read_bytes()
            check = _decode_image_bytes(raw, name)
            if check.size != image.size:
                raise ValueError(f"stored {name} did not verify")
            return {"file": name, "size": list(image.size),
                    "sha256": hashlib.sha256(raw).hexdigest(),
                    "bytes": len(raw)}
        frame = store_png("frame.png", state["frame_image"])
        frame.update(crop=state.get("frame_crop"),
                     comfyui_returned_size=state.get("comfyui_returned_size"),
                     interior=state.get("frame_interior"))
        known = None
        if state.get("known_image") is not None and state.get("known_rect") is not None:
            known = store_png("known.png", state["known_image"])
            known = {"file": known["file"], "canvas_size": known["size"],
                     "rect_in_coordinate": asdict(state["known_rect"]),
                     "sha256": known["sha256"], "bytes": known["bytes"]}
        route = {k: info.get(k) for k in
                 ("preset", "mode", "canvas_mode", "model_key", "model_label",
                  "model_files", "qwen_variant", "prompt_route", "seed",
                  "steps", "guidance", "hardware_profile",
                  "oom_fallback_from")}
        route.update({k: v for k, v in (state.get("route_extra") or {}).items()
                      if route.get(k) is None})
        manifest = {
            "schema": 1, "generation_id": generation_id,
            "created_by": VERSION, "engine": state["engine"],
            "route": route,
            "coordinate_size": list(state["coordinate_size"]),
            "generation_final_size": info.get("final_file_resolution"),
            "frame": frame, "known": known,
            "original": {"sha256": original_sha, "bytes": len(original_bytes),
                         "source_name": source_name,
                         "oriented_size": list(oriented.size),
                         "flattened_on_white": bool(flattened)},
            "placements": {
                "native_original": asdict(state["native_original"]),
                "generation_final_original":
                    asdict(state["generation_final_original"]),
                # 2.0.4: the Large-subject record (placed rectangle in
                # coordinate space, possibly extending past the frame)
                # when the run used it; absent for whole-photo runs,
                # whose manifests are exactly what they always were.
                **({"placement": state["placement"]}
                   if state.get("placement") else {})},
            "qwen_stages": state.get("qwen_stages"),
            "flux": state.get("flux"),
            "seam": {"algorithm": "v5 measured seam (composite_photo_back)",
                     "generation_known": state.get("seam_known"),
                     "generation_original": state.get("seam_original"),
                     "known_redraw_allowed": _redraw_allowed(state.get("seam_known")),
                     "original_redraw_allowed":
                         _redraw_allowed(state.get("seam_original"))},
        }
        _write_json_atomic(staging / "manifest.json", manifest)
        if not blob.exists():
            _write_bytes_atomic(blob, original_bytes)
        if hashlib.sha256(blob.read_bytes()).hexdigest() != original_sha:
            raise ValueError("the copied original did not verify")
        os.replace(staging, final_dir)
        return manifest
    except BaseException:
        shutil.rmtree(staging, ignore_errors=True)
        raise


def _valid_placement(data, bounds=None):
    if not isinstance(data, dict):
        return None
    values = [data.get(k) for k in ("x", "y", "width", "height")]
    if not all(isinstance(v, int) and not isinstance(v, bool) for v in values):
        return None
    at = Placement(*values)
    if at.x < 0 or at.y < 0 or at.width <= 0 or at.height <= 0:
        return None
    if bounds and (at.right > bounds[0] or at.bottom > bounds[1]):
        return None
    return at


def _valid_placement_record(data, bounds=None):
    """A stored 2.0.4 placement block, or None when malformed.

    The placed rectangle may extend past the frame (negative x is
    the whole point of Large subject), so it is checked loosely --
    integer fields, positive size -- while the visible rectangle
    must satisfy the strict in-frame rule.  A record that is present
    but malformed invalidates the manifest: an upscale that guessed
    at the framing would crop the photo differently from the file
    that was approved, which is worse than no upscale data at all.
    """
    if not isinstance(data, dict):
        return None
    if data.get("mode") not in (PLACEMENT_WHOLE, PLACEMENT_LARGE):
        return None
    offset = data.get("offset")
    if (not isinstance(offset, (int, float)) or isinstance(offset, bool)
            or not 0.0 <= float(offset) <= 1.0):
        return None
    if not isinstance(data.get("fell_back"), bool):
        return None
    placed = data.get("placed")
    if not isinstance(placed, dict):
        return None
    values = [placed.get(k) for k in ("x", "y", "width", "height")]
    if not all(isinstance(v, int) and not isinstance(v, bool) for v in values):
        return None
    if values[2] <= 0 or values[3] <= 0:
        return None
    if _valid_placement(data.get("visible"), bounds) is None:
        return None
    return data


def _load_generation(generation_id, data_dir=None):
    """(manifest, None) verified, or (None, plain reason code).

    Hashes alone are not enough: a damaged manifest missing geometry,
    naming another generation, or carrying a non-hash original name
    must fall back to plain, never crash identification or read a
    path outside result-data.
    """
    folder = _generation_dir(generation_id, data_dir)
    if folder is None or not folder.is_dir():
        return None, "cleared_or_missing"
    manifest = _read_json_dict(folder / "manifest.json")
    if not manifest or manifest.get("schema") != 1:
        return None, "corrupt"
    try:
        coordinate = manifest.get("coordinate_size")
        frame, known = manifest.get("frame"), manifest.get("known")
        original, placements = manifest.get("original"), manifest.get("placements")
        seam = manifest.get("seam")
        if (manifest.get("generation_id") != generation_id
                or manifest.get("engine") not in ("qwen", "flux")
                or not _positive_pair(coordinate)
                or not isinstance(frame, dict) or frame.get("file") != "frame.png"
                or not _positive_pair(frame.get("size"))
                or not isinstance(original, dict)
                or not re.fullmatch(r"[0-9a-f]{64}", str(original.get("sha256")))
                or not _positive_pair(original.get("oriented_size"))
                or not isinstance(placements, dict)
                or _valid_placement(placements.get("native_original"),
                                    coordinate) is None
                or _valid_placement(
                    placements.get("generation_final_original")) is None
                or ("placement" in placements
                    and _valid_placement_record(
                        placements.get("placement"), coordinate) is None)
                or not isinstance(seam, dict)
                or not all(isinstance(seam.get(k, True), bool) for k in
                           ("known_redraw_allowed", "original_redraw_allowed"))):
            return None, "corrupt"
        crop = frame.get("crop")
        if crop is None:
            if list(frame["size"]) != list(coordinate):
                return None, "corrupt"
        elif (not isinstance(crop, (list, tuple)) or len(crop) != 4
                or not all(isinstance(v, int) and not isinstance(v, bool)
                           for v in crop)
                or not (0 <= crop[0] < crop[2] <= frame["size"][0])
                or not (0 <= crop[1] < crop[3] <= frame["size"][1])
                or [crop[2] - crop[0], crop[3] - crop[1]] != list(coordinate)):
            return None, "corrupt"
        if known is not None and (
                not isinstance(known, dict) or known.get("file") != "known.png"
                or not _positive_pair(known.get("canvas_size"))
                or _valid_placement(known.get("rect_in_coordinate"),
                                    coordinate) is None):
            return None, "corrupt"
        parts = [(frame, frame["size"])] + (
            [(known, known["canvas_size"])] if known else [])
        for part, size in parts:
            if not re.fullmatch(r"[0-9a-f]{64}", str(part.get("sha256"))):
                return None, "corrupt"
            raw = (folder / part["file"]).read_bytes()
            if hashlib.sha256(raw).hexdigest() != part["sha256"]:
                return None, "corrupt"
            with Image.open(io.BytesIO(raw)) as opened:
                if list(opened.size) != list(size):
                    return None, "corrupt"
        blob = (_result_data_dir(data_dir) / "originals" /
                f"{original['sha256']}.bin")
        if hashlib.sha256(blob.read_bytes()).hexdigest() != original["sha256"]:
            return None, "corrupt"
    except Exception:
        return None, "corrupt"
    return manifest, None

_IDENTIFY_REASONS = {
    "no_data": ("No full-resolution wallpaper data matches this exact file, "
                "so Upscale will use the finished pixels only. Wallpapers "
                "made before 1.6.1, and pictures from elsewhere, have no "
                "such data."),
    "edited": ("This file carries a PanGen result ID but its pixels no "
               "longer match that result, so it was edited, resized or "
               "re-saved lossily. Upscale will use the finished pixels only."),
    "cleared_or_missing": ("The full-resolution wallpaper data for this "
                           "result was cleared or is missing, so Upscale "
                           "will use the finished pixels only."),
    "corrupt": ("The full-resolution wallpaper data for this result is "
                "damaged, so Upscale will use the finished pixels only."),
    "ambiguous": ("More than one different wallpaper has these exact "
                  "pixels and this copy has no result ID, so PanGen will "
                  "not guess. Upscale will use the finished pixels only."),
    "transparent": ("This picture has transparency, so it is not an opaque "
                    "PanGen wallpaper. Upscale will use the finished "
                    "pixels only."),
}


def _embedded_result_id(raw):
    try:
        with Image.open(io.BytesIO(raw)) as opened:
            return _valid_result_id((opened.info or {}).get("PanGen-Result-ID"))
    except Exception:
        return None


def identify_upscale_input(raw, image=None, explicit_id=None, data_dir=None):
    """State or plain, by known ID + size + exact pixel hash.  An ID --
    embedded or sent by the window -- is never proof on its own."""
    image = image if image is not None else _decode_image_bytes(raw, "Upscale")
    def plain(code):
        return {"method": "plain", "reason": code,
                "note": _IDENTIFY_REASONS[code], "result_id": None,
                "generation_id": None, "manifest": None}
    if _transparent_rgba(image) is not None:
        return plain("transparent")
    digest = _pixel_sha256(image)
    with DATA_LOCK:
        rows = _load_result_index(data_dir)["results"]
    wanted = _valid_result_id(explicit_id) or _embedded_result_id(raw or b"")
    candidates = []
    if wanted and wanted in rows:
        row = rows[wanted]
        if row.get("size") != list(image.size) or \
                row.get("output_pixel_sha256") != digest:
            return plain("edited")
        if not row.get("generation_id"):
            return plain("no_data")
        candidates = [(wanted, row)]
    else:
        if wanted and explicit_id:
            pass            # unknown client ID authorizes nothing
        candidates = [(k, v) for k, v in rows.items()
                      if v.get("generation_id")
                      and v.get("size") == list(image.size)
                      and v.get("output_pixel_sha256") == digest]
        if wanted and not candidates:
            return plain("no_data")
        generations = {v["generation_id"] for _k, v in candidates}
        if len(generations) > 1:
            return plain("ambiguous")
    if not candidates:
        return plain("no_data")
    result_id, row = sorted(candidates)[0]
    manifest, problem = _load_generation(row["generation_id"], data_dir)
    if manifest is None:
        return plain(problem)
    coord = manifest["coordinate_size"]
    original = manifest["original"]["oriented_size"]
    return {"method": "wallpaper_state", "reason": None,
            "result_id": result_id,
            "generation_id": row["generation_id"], "manifest": manifest,
            "note": (f"Full-resolution wallpaper data found: native frame "
                     f"{coord[0]}x{coord[1]} and your original "
                     f"{original[0]}x{original[1]} photo. Each layer is "
                     f"rendered from its real source, so the subject is "
                     f"never stretched from the shrunken copy in the "
                     f"finished file.")}


def _sidecar_for_output(path, data_dir=None):
    path = Path(path)
    with DATA_LOCK:
        rows = _load_result_index(data_dir)["results"]
    for result_id, row in rows.items():
        if row.get("file") == path.name and row.get("output_dir") and \
                _same_folder(row["output_dir"], path.parent):
            found = _sidecar_file(result_id, data_dir)
            return found if found and found.is_file() else None
    return None


def result_data_storage(data_dir=None):
    root = _result_data_dir(data_dir)
    def measure(folder, pattern="*"):
        files = [p for p in Path(folder).rglob(pattern) if p.is_file()] \
            if Path(folder).is_dir() else []
        return len(files), sum(p.stat().st_size for p in files)
    generations = [p for p in (root / "generations").iterdir()
                   if p.is_dir() and _valid_result_id(p.name)] \
        if (root / "generations").is_dir() else []
    _n, frame_bytes = measure(root / "generations")
    original_count, original_bytes = measure(root / "originals")
    sidecar_count, sidecar_bytes = measure(root / "sidecars")
    other = sum((root / n).stat().st_size for n in ("index.json", "migration.json")
                if (root / n).is_file())
    total = frame_bytes + original_bytes + sidecar_bytes + other
    return {"generations": len(generations), "frame_bytes": frame_bytes,
            "originals": original_count, "original_bytes": original_bytes,
            "sidecars": sidecar_count, "sidecar_bytes": sidecar_bytes + other,
            "total_bytes": total,
            "note": ("Wallpaper upscale data stays on this PC: native "
                     "frames plus a copy of each wallpaper original. "
                     "Several MB per Qwen wallpaper, FLUX can be more; "
                     "2,000 wallpapers can be many GB, potentially tens.")}


def clear_wallpaper_state(confirm=False, data_dir=None):
    if confirm is not True:
        raise ValueError("Clearing wallpaper upscale data needs confirmation.")
    if _active_jobs():
        raise ValueError("Work is running, so wallpaper upscale data was "
                         "not cleared. Let it finish or cancel it first.")
    root = _result_data_dir(data_dir)
    before = result_data_storage(data_dir)
    with DATA_LOCK:
        for name in ("generations", "originals"):
            shutil.rmtree(root / name, ignore_errors=True)
    return {"ok": True, "cleared": before,
            "message": ("Wallpaper upscale data cleared. Your PNGs, "
                        "History and sidecars stay; future upscales use "
                        "the finished pixels only. This cannot be undone.")}


def _remove_result_data(result_ids, data_dir=None):
    """Sidecars/index rows for these results; a generation and its
    original only when no surviving indexed result still needs them."""
    removed_sidecar = False
    with DATA_LOCK:
        index = _load_result_index(data_dir)
        rows = index["results"]
        generations = {rows[r].get("generation_id") for r in result_ids
                       if r in rows and rows[r].get("generation_id")}
        for result_id in result_ids:
            rows.pop(result_id, None)
            found = _sidecar_file(result_id, data_dir)
            if found and found.is_file():
                found.unlink(); removed_sidecar = True
        _save_result_index(index, data_dir)
        for generation_id in generations:
            if any(v.get("generation_id") == generation_id
                   for v in rows.values()):
                continue
            folder = _generation_dir(generation_id, data_dir)
            manifest = _read_json_dict(folder / "manifest.json") if folder else None
            sha = ((manifest or {}).get("original") or {}).get("sha256")
            if folder:
                shutil.rmtree(folder, ignore_errors=True)
            if sha and re.fullmatch(r"[0-9a-f]{64}", str(sha)):
                still = False
                gens = _result_data_dir(data_dir) / "generations"
                if gens.is_dir():
                    for other in gens.iterdir():
                        data = _read_json_dict(other / "manifest.json")
                        if ((data or {}).get("original") or {}).get("sha256") == sha:
                            still = True; break
                if not still:
                    (_result_data_dir(data_dir) / "originals" /
                     f"{sha}.bin").unlink(missing_ok=True)
    return removed_sidecar


def _positive_pair(value):
    return (isinstance(value, (list, tuple)) and len(value) == 2
            and all(isinstance(v, int) and not isinstance(v, bool) and v > 0
                    for v in value))


def migrate_sidecars(data_dir=None, folders=None, default_dir=None):
    """One-time verified move of PanGen's own pre-1.6.1 *.png.json
    sidecars out of recorded output folders.  Foreign or uncertain JSON
    is never touched; a source is unlinked only after an exact-byte
    copy verifies; conflicts leave both."""
    default = Path(default_dir) if default_dir is not None else OUTPUT_DIR
    entries = _read_json_list(_data_path("history.json", data_dir))
    if folders is None:
        folders = [default]
        custom, _e = _read_output_setting(data_dir)
        if custom:
            folders.append(custom)
        folders += [_entry_output_dir(e, default) for e in entries]
    unique, seen = [], set()
    for folder in folders:
        key = os.path.normcase(str(Path(folder)))
        if key not in seen:
            seen.add(key); unique.append(Path(folder))
    root = _result_data_dir(data_dir)
    counts = {"migrated": 0, "foreign_or_uncertain": 0, "conflicts": 0,
              "pending_folders": 0, "folders": 0, "paths": []}
    with DATA_LOCK:
        marker = _read_json_dict(root / "migration.json") or {"schema": 1, "folders": {}}
        marker.setdefault("folders", {})
        index = _load_result_index(data_dir)
        for folder in unique:
            folder_key = hashlib.sha256(
                os.path.normcase(str(folder)).encode()).hexdigest()
            if marker["folders"].get(folder_key, {}).get("completed"):
                continue
            if not folder.is_dir():
                counts["pending_folders"] += 1
                continue
            counts["folders"] += 1
            for source in sorted(folder.iterdir()):
                if source.is_symlink() or not source.is_file() or \
                        not source.name.endswith(".png.json"):
                    continue
                png_name = source.name[:-5]
                if not _safe_output_name(png_name):
                    counts["foreign_or_uncertain"] += 1; continue
                try:
                    raw = source.read_bytes()
                    info = json.loads(raw.decode("utf-8"))
                except Exception:
                    counts["foreign_or_uncertain"] += 1; continue
                if not isinstance(info, dict):
                    counts["foreign_or_uncertain"] += 1; continue
                png = folder / png_name
                png_size = None
                if png.is_file() and not png.is_symlink():
                    try:
                        with Image.open(png) as opened:
                            png_size = list(opened.size)
                    except Exception:
                        png_size = None
                matched = [e for e in entries if e.get("file") == png_name
                           and _same_folder(_entry_output_dir(e, default), folder)]
                entry = matched[0] if matched else None   # newest owner
                final = info.get("final_file_resolution")
                ok = False
                if entry is not None:
                    kind = info.get("kind"); route = entry.get("route")
                    # A History row proves the PNG, not a loose JSON
                    # beside it: PanGen's own core fields are still
                    # required, or a foreign {} would be moved away.
                    ok = (info.get("file") == png_name
                          and kind in _RESULT_KINDS
                          and (not route or kind == route)
                          and bool(info.get("app_version") or info.get("version"))
                          and bool(info.get("mode"))
                          and bool(info.get("model") or info.get("model_label"))
                          and _positive_pair(info.get("native_generation_resolution"))
                          and _positive_pair(final)
                          and (not _positive_pair(entry.get("final_file_resolution"))
                               or list(final) == list(entry["final_file_resolution"]))
                          and (png_size is None or list(final) == png_size))
                else:
                    ok = (info.get("file") == png_name
                          and info.get("kind") in _RESULT_KINDS
                          and bool(info.get("app_version") or info.get("version"))
                          and bool(info.get("mode"))
                          and bool(info.get("model") or info.get("model_label"))
                          and _positive_pair(info.get("native_generation_resolution"))
                          and _positive_pair(final)
                          and png_size is not None and list(final) == png_size
                          and (not info.get("output_dir")
                               or _same_folder(info["output_dir"], folder)))
                if not ok:
                    counts["foreign_or_uncertain"] += 1; continue
                result_id = _valid_result_id((entry or {}).get("id"))
                if result_id and sum(1 for e in entries
                                     if e.get("id") == result_id) > 1 and \
                        result_id in index["results"] and \
                        index["results"][result_id].get("file") != png_name:
                    result_id = None
                if not result_id:
                    result_id = hashlib.sha256(
                        (os.path.normcase(str(folder)) + "\n" + png_name)
                        .encode()).hexdigest()[:32]
                destination = _sidecar_file(result_id, data_dir)
                digest = hashlib.sha256(raw).hexdigest()
                if destination.is_file():
                    if hashlib.sha256(destination.read_bytes()).hexdigest() != digest:
                        counts["conflicts"] += 1
                        counts["paths"].append(f"conflict, both kept: {source}")
                        continue
                else:
                    _write_bytes_atomic(destination, raw)
                    if hashlib.sha256(destination.read_bytes()).hexdigest() != digest:
                        counts["paths"].append(f"copy did not verify, source kept: {source}")
                        continue
                row_info = dict(info, result_id=result_id, file=png_name,
                                output_dir=str(folder))
                index["results"][result_id] = _index_row(row_info)
                _save_result_index(index, data_dir)
                source.unlink()
                counts["migrated"] += 1
                counts["paths"].append(f"migrated: {source} -> {destination}")
                if len(matched) > 1:
                    counts["paths"].append(
                        f"duplicate History rows for {png_name}; newest owner used")
            marker["folders"][folder_key] = {"folder": str(folder),
                                             "completed": True}
        root.mkdir(parents=True, exist_ok=True)
        _write_json_atomic(root / "migration.json", marker)
        log = _data_path("logs", data_dir) / "sidecar-migration.log"
        log.parent.mkdir(parents=True, exist_ok=True)
        with open(log, "a", encoding="utf-8") as stream:
            stream.write(f"{datetime.now().astimezone().isoformat(timespec='seconds')} "
                         f"migrated={counts['migrated']} "
                         f"foreign_or_uncertain={counts['foreign_or_uncertain']} "
                         f"conflicts={counts['conflicts']} "
                         f"pending_folders={counts['pending_folders']}\n")
            for line in counts["paths"]:
                stream.write("  " + line + "\n")
    return counts


def _write_sidecar(path, info, data_dir=None):
    """Atomic result sidecar in app-data/result-data/sidecars (1.6.1).

    ``path`` is the historical output-sidecar path the workers used to
    pass; only its folder is read now.  The output folder holds PNGs
    only -- JSON appears loose there never again (a batch ZIP still
    includes the sidecar inside the exported ZIP).
    """
    info["app_version"] = VERSION
    info["version"] = VERSION
    info["output_dir"] = str(Path(path).parent)
    info.setdefault("prompt_sent", info.get("prompt"))
    info.setdefault("model_label", info.get("model"))
    if "passes" not in info and info.get("outpaint_passes") is not None:
        info["passes"] = info["outpaint_passes"]
    if not _valid_result_id(info.get("result_id")) or \
            not info.get("output_pixel_sha256"):
        png = Path(path).parent / str(info.get("file") or "")
        if info.get("file") and png.is_file():
            try:
                raw = png.read_bytes()
                if not _valid_result_id(info.get("result_id")):
                    info["result_id"] = _embedded_result_id(raw)
                if not info.get("output_pixel_sha256"):
                    info["output_pixel_sha256"] = _pixel_sha256(
                        _decode_image_bytes(raw, "result"))
            except Exception:
                pass
    if not _valid_result_id(info.get("result_id")):
        info["result_id"] = _new_result_id()
    info["history_id"] = info["result_id"]
    info.setdefault("generation_id", None)
    info.setdefault("parent_result_id", None)
    # Serialize first: a bad value must fail before anything is written.
    json.dumps(info)
    with DATA_LOCK:
        _write_json_atomic(_sidecar_file(info["result_id"], data_dir), info)
        index = _load_result_index(data_dir)
        index["results"][info["result_id"]] = _index_row(info)
        _save_result_index(index, data_dir)
    return info

def stored_original_payload(result_id, data_dir=None):
    """The stored wallpaper original for one result, or None.

    1.6.2 adds the exact rectangle the original sat in and the
    generation's final frame size, both from the verified manifest,
    so a card restored from History can compare before / after at
    the real seam.  The size rides along because an upscale result
    names its parent's generation: the window only uses the
    rectangle when that frame is the file's own size.
    """
    row = _load_result_index(data_dir)["results"].get(result_id) or {}
    manifest, _problem = _load_generation(row.get("generation_id"), data_dir)
    if manifest is None:
        return None
    blob = (_result_data_dir(data_dir) / "originals" /
            f"{manifest['original']['sha256']}.bin")
    return {"ok": True,
            "source_name": manifest["original"].get("source_name"),
            "image_base64": base64.b64encode(blob.read_bytes()).decode(),
            "source_placement":
                manifest["placements"]["generation_final_original"],
            "generation_final_size": manifest.get("generation_final_size")}

def load_history(data_dir=None, output_dir=None):
    entries = _read_json_list(_data_path("history.json", data_dir))
    default = Path(output_dir) if output_dir is not None else OUTPUT_DIR
    scans = {}
    for entry in entries:
        folder = _entry_output_dir(entry, default)
        # Derived for the window only; old rows on disk are not rewritten.
        entry["output_dir"] = str(folder)
        key = os.path.normcase(str(folder))
        if key not in scans:
            try:
                # One scan per distinct folder, not 5,000 resolves/stats.
                scans[key] = {item.name for item in folder.iterdir()
                              if item.is_file() and not item.is_symlink()}
            except OSError:
                scans[key] = set()
        name = entry.get("file")
        entry["exists"] = bool(_safe_output_name(name) and name in scans[key])
        generation = _generation_dir(entry.get("generation_id"), data_dir)
        entry["wallpaper_state_available"] = bool(
            generation and (generation / "manifest.json").is_file()
            and (generation / "frame.png").is_file())
    return entries

def record_history(info, payload=None, data_dir=None):
    """Record one finished result, newest first, capped at HISTORY_LIMIT.

    Called by the workers themselves when a file lands, so a closed
    window or a crashed batch still leaves an accurate history.  The
    user's own prompt is kept for rerun/tweak; the exact prompt sent to
    the model is kept beside it.  Since 1.6.1 a wallpaper original IS
    copied into local app-data result data (never leaving this PC) so
    its upscale can use the real photo; other tools copy no original.
    """
    payload = payload or {}
    settings = _clean_settings(payload.get("settings") or payload)
    if info.get("output") in OUTPUT_LABELS:
        # A tool's "upscale"/"background" token is a route, not a size
        # the composer can send back; the payload's own output stands.
        settings["output"] = info["output"]
    if info.get("model_key"):
        settings["model"] = info["model_key"]
    if info.get("kind") == "edit" and info.get("edit_model_key"):
        # The model that actually ran, in its own setting -- never
        # the wallpaper model/model_key, which would rerun nonsense.
        settings["edit_model"] = info["edit_model_key"]
    if info.get("output") == "logo" and info.get("logo_model_key"):
        settings["logo_model"] = info["logo_model_key"]
    if info.get("kind") == "create" and info.get("create_model_key"):
        settings["create_model"] = info["create_model_key"]
    if info.get("output") == "logo":
        # Cut out a logo, not the legacy text-to-image logo (whose
        # output is a shape): Rerun restores the explicit action and
        # the trim choice that actually ran, whatever the composer
        # happened to send beside them.
        settings["action"] = "logo"
        if isinstance(info.get("trim_logo"), bool):
            settings["trim_logo"] = info["trim_logo"]
    settings["seed"] = info.get("seed")
    if payload.get("prompt") is not None:
        prompt = payload["prompt"]
    elif payload.get("text"):
        prompt = payload["text"]
    else:
        prompt = info.get("prompt", "")
    entry = {
        "id": _valid_result_id(info.get("result_id")) or uuid.uuid4().hex,
        "result_id": info.get("result_id"),
        "generation_id": info.get("generation_id"),
        "parent_result_id": info.get("parent_result_id"),
        "upscale_method": info.get("upscale_method"),
        "wallpaper_state": info.get("wallpaper_state"),
        "file": info.get("file"),
        "prompt": str(prompt or ""),  # full: rerun must not silently lose the tail
        "prompt_auto_described": bool(info.get("prompt_auto_described")),
        "auto_describe_note": info.get("auto_describe_note"),
        "prompt_sent": info.get("prompt_sent", info.get("prompt")),
        "prompt_route": info.get("prompt_route"),
        "route": info.get("kind"),
        "output": info.get("output"),
        "model": info.get("model"),
        "model_label": info.get("model_label", info.get("model")),
        "model_key": info.get("model_key"),
        "edit_model_key": info.get("edit_model_key"),
        "edit_model_label": info.get("edit_model_label"),
        "logo_model_key": info.get("logo_model_key"),
        "create_model_key": info.get("create_model_key"),
        "create_model_label": info.get("create_model_label"),
        "create_plan": info.get("create_plan"),
        "edit_plan": info.get("edit_plan"),
        "intermediate_label": info.get("intermediate_label"),
        "model_files": info.get("model_files"),
        "qwen_variant": info.get("qwen_variant"),
        "passes": info.get("passes", info.get("outpaint_passes")),
        "outpaint_passes": info.get("outpaint_passes", info.get("passes")),
        "app_version": info.get("app_version", VERSION),
        "version": info.get("version", VERSION),
        "seed": info.get("seed"),
        "mode": info.get("mode"),
        "timestamp": datetime.now().astimezone().isoformat(timespec="seconds"),
        "source_name": info.get("source_name") or payload.get("source_name"),
        "settings": settings,
        "native_generation_resolution": info.get("native_generation_resolution"),
        "final_file_resolution": info.get("final_file_resolution"),
        "transparent_file": info.get("transparent_file"),
        "intermediate_file": info.get("intermediate_file"),
        "output_dir": (str(info["output_dir"])
                       if isinstance(info.get("output_dir"), (str, Path))
                       and Path(str(info["output_dir"])).is_absolute() else None),
    }
    if info.get("repetition_qc") is not None:
        # Only when the check ran, so older and non-Qwen entries keep
        # their exact schema.  History says a photo was re-rolled,
        # how many times, and which seed was kept.
        entry["repetition_qc"] = info["repetition_qc"]
    if info.get("output") == "logo":
        # The two stages, exactly as the sidecar has them, so a History
        # card never has to guess which cutout really ran.
        for key in ("trim_logo", "trimmed", "trim_padding_px",
                    "pre_trim_size", "original_size", "stage1_model",
                    "stage1_model_file", "stage1_prompt_sent",
                    "stage1_key_colour", "stage1_key_colour_hex",
                    "stage1_key_colour_rgb",
                    "stage1_key_colour_saturated_fractions",
                    "stage1_native_resolution", "stage1_megapixels",
                    "stage1_oom_fallback", "stage1_model_key",
                    "stage1_model_label", "stage1_plan", "stage1_steps",
                    "stage1_model_requested", "stage1_blank_retries",
                    "colour_source", "colour_shift_px",
                    "colour_align_mae", "colour_align_mae_zero",
                    "colour_recovered_px", "colour_defringed_px",
                    "colour_solidified_px",
                    "locate_status", "locate_box_px",
                    "locate_crop_px", "locate_input_scale",
                    "locate_raw", "locate_crop_error",
                    "stage1_resolution", "stage1_budget_resolution",
                    "stage1_grid", "stage2_method",
                    "stage2_model", "stage2_model_file", "stage2_detail",
                    "stage2_native_resolution", "stage2_key_screen",
                    "stage2_birefnet_installed",
                    "stage2_birefnet_error", "caveat"):
            if key in info:
                entry[key] = info[key]
    with DATA_LOCK:
        path = _data_path("history.json", data_dir)
        entries = [e for e in _read_json_list(path)
                   if not (e.get("file") == entry["file"]
                           and _same_folder(_entry_output_dir(e),
                                            _entry_output_dir(entry)))]
        entries.insert(0, entry)
        _write_json_atomic(path, entries[:HISTORY_LIMIT])
    return entry


def _record_history_quietly(info, payload=None):
    """History must never fail a finished generation."""
    try:
        record_history(info, payload)
    except Exception:
        pass


def delete_history(entry_id=None, data_dir=None):
    """Drop one record (or all), records only.  Deleting the actual
    output file is delete_result(), behind the explicit Delete button."""
    with DATA_LOCK:
        path = _data_path("history.json", data_dir)
        entries = _read_json_list(path)
        kept = [] if entry_id is None else [e for e in entries
                                            if e.get("id") != entry_id]
        _write_json_atomic(path, kept)
        return len(entries) - len(kept)


def _delete_one_file(path):
    """Unlink one file if it is there; a locked file is a plain error.

    A symlink here is unlinked as a link, never followed to its target
    (the output PNG itself is refused outright if it is a link, before
    this is called).
    """
    path = Path(path)
    if not path.is_symlink() and not path.exists():
        return False
    try:
        path.unlink()
    except OSError as exc:
        raise OSError(
            f"Windows would not delete {path.name} — it may be open in "
            "another program. Close it and try Delete again; nothing "
            "was removed from history.") from exc
    return True


# 900px, not the old 360: a result card's picture area is 258 logical px
# tall and as wide as the right pane (about 1100 physical px on a 2560
# screen, so an ultrawide is width-bound), and History shows 240 logical
# px -- 360 was visibly soft in both, while 900 still decodes instantly
# and a 5,000-row cache stays manageable.  The .v2 name is the invalidation: a
# pre-fix thumbs/<stem>.jpg (360px, alpha dropped, glitch bars and all)
# is never read again, and is cleaned up when the new one is made.
THUMBNAIL_MAX = 900
THUMBNAIL_SIZES = (160, 900)


def _thumbnail_caches(thumbs, stem, size=THUMBNAIL_MAX):
    """(current .jpg, current .png, every cache name this output has had)."""
    suffix = ".v2" if size == THUMBNAIL_MAX else f".v2.{size}"
    jpg, png = thumbs / (stem + suffix + ".jpg"), thumbs / (stem + suffix + ".png")
    every = []
    for known in THUMBNAIL_SIZES:
        known_suffix = ".v2" if known == THUMBNAIL_MAX else f".v2.{known}"
        every += [thumbs / (stem + known_suffix + ".jpg"),
                  thumbs / (stem + known_suffix + ".png")]
    every += [thumbs / (stem + ".jpg"), thumbs / (stem + ".png")]
    return jpg, png, tuple(every)

def delete_result(name, entry_id=None, output_dir=None, data_dir=None):
    """Delete one output PNG and its history, the Delete button's route.

    The name must be one strict output PNG basename sitting directly in
    the output folder -- never a source photo, a model, a dotfile, a
    path, or a symlink out of output/.  Its app-data sidecar and cached
    thumbnail go with it, and so do a transparent companion and a
    Cut out a logo Klein intermediate recorded on the same history
    entry (leaving either would strand a file no history row points
    at), unless another entry owns that file as its own result.  A
    file already gone still loses its history row.

    Files first, history last, all under DATA_LOCK: if Windows refuses a
    locked file the history row stays, so the button can simply be
    pressed again and no half-deleted result is ever claimed as done.
    ValueError is a refused name or mismatched history id; OSError is a
    file that would not delete.
    """
    name = _safe_output_name(name)
    if not name:
        raise ValueError("That is not an output PNG this app can delete.")
    if entry_id is not None and not isinstance(entry_id, str):
        raise ValueError("That history entry is not one this app knows.")
    entry_id = (entry_id or "").strip() or None
    thumbs = _data_path("thumbs", data_dir)
    with DATA_LOCK:
        history_path = _data_path("history.json", data_dir)
        entries = _read_json_list(history_path)
        if entry_id:
            named = next((e for e in entries if e.get("id") == entry_id),
                         None)
            if named is not None and named.get("file") != name:
                raise ValueError("That history entry is for a different "
                                 "file, so nothing was deleted.")
        named = next((e for e in entries if entry_id
                      and e.get("id") == entry_id), None)
        candidates = [e for e in entries if e.get("file") == name]
        if entry_id and named is None and candidates:
            # A stale card (its record removed, or History cleared)
            # must never fall back to a same-named result in another
            # folder and delete that one instead (review, 2026-12-16).
            # No candidates at all keeps the unrecorded path below, so
            # a result whose history write failed can still be deleted.
            raise ValueError(
                "That history record is gone, and a same-named result "
                "is recorded elsewhere, so nothing was deleted. "
                "Delete it from History if that is the one you mean.")
        # One folder only: a same-named result in another recorded
        # folder keeps its History, sidecar and wallpaper data.
        owner = named or (candidates[0] if candidates else None)
        matched = ([e for e in candidates
                    if _same_folder(_entry_output_dir(e, output_dir),
                                    Path(output_dir) if output_dir is not None
                                    else _entry_output_dir(owner))]
                   if owner else [])
        # The recorded folder alone decides where Delete may act; a
        # client never supplies a path.  Unrecorded names resolve to
        # the current/legacy folder that actually holds them.
        if output_dir is not None:
            folder = Path(output_dir).resolve()
        elif matched:
            folder = _entry_output_dir(matched[0]).resolve()
        else:
            found = _resolve_output_file(name, data_dir=data_dir)
            folder = (found.parent if found else
                      Path(output_folder_state(data_dir)["path"]).resolve())

        def output_path(candidate):
            path = folder / candidate
            if path.is_symlink() or path.resolve().parent != folder:
                return None
            return path

        path = output_path(name)
        if path is None:
            raise ValueError("That is not an output PNG this app can delete.")
        owned_elsewhere = {e.get("file") for e in entries
                           if e not in matched}
        def recorded(field):
            # Recorded only, a strict basename directly in the
            # recorded folder, never another entry's own result: the
            # transparent companion and the Klein intermediate get
            # exactly the same safety.
            found = []
            for entry in matched:
                other = _safe_output_name(entry.get(field))
                if (other and other != name
                        and other not in owned_elsewhere
                        and other not in found
                        and output_path(other) is not None):
                    found.append(other)
            return found

        companions = recorded("transparent_file")
        intermediates = [x for x in recorded("intermediate_file")
                         if x not in companions]
        deleted_file = _delete_one_file(path)
        # 1.6.1: never delete JSON in the output folder -- PanGen's
        # sidecar is in app-data, and anything loose there is not ours
        # to remove.  Generation/original go only when no surviving
        # indexed result (a derivative, say) still needs them.
        result_ids = [r for r in
                      ([e.get("result_id") or e.get("id") for e in matched])
                      if _valid_result_id(r)]
        if not result_ids:
            rows = _load_result_index(data_dir)["results"]
            result_ids = [k for k, v in rows.items()
                          if v.get("file") == name and v.get("output_dir")
                          and _same_folder(v["output_dir"], folder)]
        deleted_sidecar = _remove_result_data(result_ids, data_dir)
        # Both formats and the pre-.v2 names: a transparent result's
        # preview is a PNG, and an old install may still hold its JPEG.
        deleted_thumbnail = any(
            [_delete_one_file(p)
             for p in _thumbnail_caches(thumbs, name[:-4])[2]])
        def delete_recorded(names):
            deleted = []
            for other in names:
                if _delete_one_file(folder / other):
                    deleted.append(other)
                for cache in _thumbnail_caches(thumbs, other[:-4])[2]:
                    _delete_one_file(cache)
            return deleted

        deleted_companions = delete_recorded(companions)
        deleted_intermediates = delete_recorded(intermediates)
        kept = [e for e in entries if e not in matched]
        if len(kept) != len(entries):
            _write_json_atomic(history_path, kept)
        result = {"ok": True, "file": name, "deleted_file": deleted_file,
                  "removed_history": len(entries) - len(kept),
                  "deleted_sidecar": deleted_sidecar,
                  "deleted_thumbnail": deleted_thumbnail,
                  "transparent_file": companions[0] if companions else None,
                  "transparent_files": companions,
                  "deleted_transparent_file": bool(deleted_companions)}
        if intermediates:
            result.update(
                intermediate_file=intermediates[0],
                intermediate_files=intermediates,
                deleted_intermediate_file=bool(deleted_intermediates))
        return result


def _delete_all_targets(folder, data_dir=None):
    """The Delete all scope, as (name, history id) pairs.

    Every strict output PNG sitting in `folder`, plus the history
    rows recorded in this folder whose file is already gone -- Results
    restores its cards from those rows, so clearing Results means
    they go too.  Rows recorded in another folder are never in scope,
    and a same-named file elsewhere is a different result.  An entry
    with no recorded folder counts as this folder's, exactly the
    default delete_result() applies when it is aimed at one folder.
    """
    entries = _read_json_list(_data_path("history.json", data_dir))
    by_file = {}
    rows = 0
    for entry in entries:
        name = _safe_output_name(entry.get("file"))
        if name and _same_folder(_entry_output_dir(entry, folder), folder):
            rows += 1
            entry_id = entry.get("id")
            by_file.setdefault(
                name, entry_id if isinstance(entry_id, str) and entry_id
                else None)
    names = set(by_file)
    try:
        children = list(folder.iterdir())
    except OSError:
        children = []
    for child in children:
        name = _safe_output_name(child.name)
        if name and child.is_file() and not child.is_symlink():
            names.add(name)
    return ([(name, by_file.get(name)) for name in sorted(names)], rows)


def delete_all_results(output_dir=None, data_dir=None, preview=False):
    """Delete every PanGen result in the current output folder.

    The Delete all button's route (2.0.3): each file goes through
    delete_result() itself, so companions, intermediates, sidecars,
    thumbnails and stored originals follow the single-delete rules
    exactly -- including the shared-owner case, where a file another
    surviving entry owns as its own result is kept.  A file Windows
    refuses (locked, in use) keeps its history row and is reported
    in `failed`, never swallowed; everything else still deletes.
    preview=True only counts the scope, for the confirmation.
    """
    if output_dir is not None:
        folder = Path(output_dir).resolve()
    else:
        folder = require_output_folder(data_dir)
    targets, rows = _delete_all_targets(folder, data_dir)
    on_disk = [name for name, _ in targets if (folder / name).is_file()]
    if preview:
        return {"ok": True, "folder": str(folder), "count": len(on_disk),
                "history_rows": rows, "files": on_disk}
    scope_ids = {e.get("id") for e in
                 _read_json_list(_data_path("history.json", data_dir))
                 if _safe_output_name(e.get("file"))
                 and _same_folder(_entry_output_dir(e, folder), folder)
                 and isinstance(e.get("id"), str) and e.get("id")}
    deleted, failed = [], []
    removed_history = 0
    for name, entry_id in targets:
        existed = (folder / name).is_file()
        try:
            answer = delete_result(name, entry_id, output_dir=folder,
                                   data_dir=data_dir)
        except (ValueError, OSError) as exc:
            failed.append({"file": name, "error": str(exc)})
            continue
        removed_history += answer.get("removed_history", 0)
        if existed and answer.get("deleted_file"):
            deleted.append(name)
        for key, flag in (("transparent_files", "deleted_transparent_file"),
                          ("intermediate_files",
                           "deleted_intermediate_file")):
            if answer.get(flag):
                for other in answer.get(key) or []:
                    if other not in deleted:
                        deleted.append(other)
    remaining = {e.get("id") for e in
                 _read_json_list(_data_path("history.json", data_dir))}
    return {"ok": True, "folder": str(folder), "deleted_files": deleted,
            "deleted_count": len(deleted),
            "removed_history": removed_history,
            "removed_ids": sorted(scope_ids - remaining),
            "failed": failed}


def load_presets(data_dir=None):
    return _read_json_list(_data_path("presets.json", data_dir))


def save_preset(name, prompt="", settings=None, data_dir=None):
    name = str(name or "").strip()[:80]
    if not name:
        raise ValueError("Give the saved prompt a name first.")
    with DATA_LOCK:
        path = _data_path("presets.json", data_dir)
        presets = load_presets(data_dir)
        existing = next((p for p in presets
                         if str(p.get("name", "")).lower() == name.lower()), None)
        preset = {
            "id": (existing or {}).get("id") or uuid.uuid4().hex,
            "name": name,
            "prompt": str(prompt or ""),  # full: rerun must not silently lose the tail
            "settings": _clean_settings(settings),
            "timestamp": datetime.now().astimezone().isoformat(timespec="seconds"),
        }
        presets = [p for p in presets if p.get("id") != preset["id"]]
        presets.insert(0, preset)
        _write_json_atomic(path, presets[:PRESET_LIMIT])
    return preset


def delete_preset(preset_id, data_dir=None):
    with DATA_LOCK:
        path = _data_path("presets.json", data_dir)
        presets = load_presets(data_dir)
        kept = [p for p in presets if p.get("id") != preset_id]
        _write_json_atomic(path, kept)
        return len(presets) - len(kept)


def output_thumbnail(name, output_dir=None, data_dir=None, size=THUMBNAIL_MAX):
    """Cached 900px preview for result cards and History, or None.

    A transparent output previews transparent, as a PNG shrunk in
    premultiplied space; an opaque one stays a small JPEG.  5,000 history
    rows must never mean 5,000 full-size PNG decodes, so one fresh cache
    file is trusted on mtime alone and the source is only opened to
    (re)make it -- which is also what decides the format, so a file
    replaced by hand (transparent for opaque or back) gets the right
    preview and the stale format is removed.  Both formats fresh at
    once can only be a hand-copied cache, so that is remade too rather
    than guessed at.  Pre-.v2 caches are never read (see THUMBNAIL_MAX).
    """
    if size not in THUMBNAIL_SIZES:
        raise ValueError("Thumbnail size must be 160 or 900.")
    files = safe_output_files([name], output_dir, data_dir=data_dir)
    if not files:
        return None
    source = files[0]
    jpg, png, every = _thumbnail_caches(_data_path("thumbs", data_dir),
                                        source.name[:-4], size)
    with DATA_LOCK:
        fresh = [p for p in (jpg, png) if p.is_file()
                 and p.stat().st_mtime_ns >= source.stat().st_mtime_ns]
        if len(fresh) == 1:
            return fresh[0]
        jpg.parent.mkdir(parents=True, exist_ok=True)
        with Image.open(source) as image:
            oriented = ImageOps.exif_transpose(image)
            rgba = _transparent_rgba(oriented)
            if rgba is not None:
                cache = png
                thumb = _zero_transparent_rgb(_premultiplied_thumbnail(
                    rgba, (size, size)))
                saving = {"format": "PNG"}
            else:
                cache = jpg
                thumb = oriented.convert("RGB")
                thumb.thumbnail((size, size), Image.LANCZOS)
                saving = {"format": "JPEG", "quality": 82}
            handle, temp = tempfile.mkstemp(dir=cache.parent,
                                            suffix=cache.suffix)
            os.close(handle)
            try:
                thumb.save(temp, **saving)
                os.replace(temp, cache)
            except Exception:
                Path(temp).unlink(missing_ok=True)
                raise
        # Only this size's other format and the pre-.v2 names: a fresh
        # 160px queue thumb must not delete the 900px card preview.
        for stale in (jpg, png, every[-2], every[-1]):
            if stale != cache:
                stale.unlink(missing_ok=True)
    return cache


WEBP_DISPLAY_MAX_BYTES = 256 * 1024 * 1024
WEBP_DISPLAY_MAX_PIXELS = 100_000_000


def decode_webp_for_display(payload):
    """PNG bytes so the native window can show a WebP source.

    GDI+ has no WebP codec, but Pillow here already decodes the same file
    for generation.  This is display only and caches nothing: generation
    still receives the original WebP at full resolution, and decoding to
    PNG preserves its pixels without adding resolution or detail.
    Without max_width/max_height the PNG is the exact oriented size (the
    mask editor and before/after depend on that alignment); with them it
    is a thumbnail, while width/height still report the original size.
    An animated WebP shows its first frame, which is also the frame the
    generation pipelines read.  Alpha is kept.
    """
    encoded = payload.get("image_base64")
    if not encoded or not isinstance(encoded, str):
        raise ValueError("No WebP image was sent to decode.")
    try:
        raw = base64.b64decode(encoded, validate=True)
    except Exception:
        raise ValueError("That WebP could not be decoded (invalid data).")
    if len(raw) > WEBP_DISPLAY_MAX_BYTES:
        raise ValueError("That WebP is too large to preview "
                         f"({len(raw) // (1024 * 1024)} MB); the preview "
                         "limit is 256 MB.")
    bounds = []
    for key in ("max_width", "max_height"):
        value = payload.get(key)
        if value is not None and (isinstance(value, bool)
                                  or not isinstance(value, int)
                                  or not 1 <= value <= 4096):
            raise ValueError(f"{key} must be a whole number from 1 to 4096.")
        bounds.append(value)
    if (bounds[0] is None) != (bounds[1] is None):
        raise ValueError("max_width and max_height go together.")
    try:
        with Image.open(io.BytesIO(raw)) as image:
            if image.format != "WEBP":
                raise ValueError("That file is not a WebP image.")
            if image.width * image.height > WEBP_DISPLAY_MAX_PIXELS:
                raise ValueError(
                    f"That WebP is {image.width}x{image.height}, too large "
                    "to preview safely (limit 100 megapixels).")
            frames = int(getattr(image, "n_frames", 1) or 1)
            image.seek(0)
            image.load()
            # Same orientation step as _payload_image, so the picture,
            # its reported size, a painted mask, and the job all agree.
            oriented = ImageOps.exif_transpose(image)
            has_alpha = ("A" in oriented.getbands()
                         or "transparency" in oriented.info)
            display = oriented.convert("RGBA" if has_alpha else "RGB")
            icc = oriented.info.get("icc_profile")
    except ValueError:
        raise
    except Image.DecompressionBombError:
        raise ValueError("That WebP is too large to preview safely "
                         "(limit 100 megapixels).")
    except Exception:
        raise ValueError("That WebP could not be decoded — it may be "
                         "corrupt or incomplete.")
    width, height = display.size
    if bounds[0] is not None:
        # Premultiplied, so hidden RGB under transparent pixels cannot
        # bleed into the edges; an exact-size decode above is untouched.
        if display.mode == "RGBA":
            display = _premultiplied_thumbnail(display, tuple(bounds))
        else:
            display.thumbnail(tuple(bounds), Image.LANCZOS)
    buffer = io.BytesIO()
    # Level 1: this PNG crosses loopback once and is never saved, so
    # speed matters more than squeezing it.
    display.save(buffer, format="PNG", compress_level=1,
                 **({"icc_profile": icc} if icc else {}))
    return {"ok": True, "png_base64": base64.b64encode(buffer.getvalue()).decode(),
            "width": width, "height": height,
            "display_width": display.width, "display_height": display.height,
            "frames": frames, "animated": frames > 1}


# PanGen's own dark background (Theme.Bg in the native window): a desktop
# has no transparency, so a cut-out set as wallpaper sits on this rather
# than on white, and never on whatever RGB hid under its alpha.
WALLPAPER_BACKGROUND = (19, 21, 29)


def set_windows_wallpaper(path, platform=None, data_dir=None):
    """Set an output as the Windows desktop wallpaper.  Returns
    (ok, message); guarded so non-Windows is a clear no, not a crash.

    SystemParametersInfoW is unreliable with PNG, so a high-quality JPEG
    copy goes in app-data/ (Windows transcodes wallpapers itself anyway)
    and the original PNG is untouched.  Transparency is composited onto
    WALLPAPER_BACKGROUND and EXIF orientation applied, like every other
    route.  The current Windows fit setting (fill/fit/span) and
    per-monitor setup are left exactly as they are.
    """
    if (platform or os.name) != "nt":
        return False, ("Set as wallpaper is Windows-only; this app is "
                       "running somewhere else. The PNG is in the output "
                       "folder.")
    path = Path(path)
    copy = _data_path("current-wallpaper.jpg", data_dir)
    copy.parent.mkdir(parents=True, exist_ok=True)
    with Image.open(path) as image:
        flat, _ = _flatten_on_colour(ImageOps.exif_transpose(image),
                                     WALLPAPER_BACKGROUND)
        flat.save(copy, format="JPEG", quality=96)
    # SPI_SETDESKWALLPAPER=20, SPIF_UPDATEINIFILE|SPIF_SENDCHANGE=3
    ok = ctypes.windll.user32.SystemParametersInfoW(20, 0, str(copy), 3)
    if not ok:
        return False, ("Windows refused the wallpaper change "
                       "(SystemParametersInfoW returned 0). The PNG is "
                       "still in the output folder.")
    return True, (f"{path.name} is now the desktop wallpaper, using your "
                  "current Windows fit setting. For an ultrawide across "
                  "stacked monitors, check Settings > Personalization > "
                  "Background if the crop looks wrong.")


# ---------------------------------------------------------------------------
# Model manager
#
# MODEL_PACKS is the whole catalog: the panel, the downloader, and the
# remover are all generic over it, so a pack (including AI Upscale and AI
# Background Removal) is one entry here -- label, description, licence,
# optional custom-node requirement, optional profile gate, optional
# pip_packages for this app's Python, and its files.  A file is:
#   name / folder (under ComfyUI models/) / alt_folders (other places an
#   existing copy may already live) / url / approx_bytes (display only) /
#   minimum_bytes (below this a present file is "partial", never
#   "installed") / shared (True when other packs use the same file, so
#   removal keeps it while another pack still needs it) /
#   hardlink_folders (extra names for the same bytes, no extra space).
# URLs and destinations are exactly install.ps1's (plus Update-Best-
# Model.ps1 for Q8_0), so partial installer downloads resume here.
# ---------------------------------------------------------------------------

_QWEN_LICENCE = {
    "name": "Qwen Research License",
    "text": "Non-commercial use only.",
    "url": "https://huggingface.co/Comfy-Org/Qwen-Image-2.1",
    "requires_acceptance": True}
_FLUX_FILL_LICENCE = {
    "name": "FLUX.1-dev Non-Commercial License",
    "text": ("The official Hugging Face repo is gated and the GGUF "
             "conversion does not remove those terms. Accept them on the "
             "official page first."),
    "url": "https://huggingface.co/black-forest-labs/FLUX.1-Fill-dev",
    "requires_acceptance": True}
_FLUX_FILL_SHARED = [
    {"name": "t5xxl_fp8_e4m3fn_scaled.safetensors", "folder": "text_encoders",
     "alt_folders": ["clip"], "shared": True,
     "url": "https://huggingface.co/comfyanonymous/flux_text_encoders/resolve/main/t5xxl_fp8_e4m3fn_scaled.safetensors",
     "approx_bytes": 4_900_000_000, "minimum_bytes": 4_500_000_000},
    {"name": "clip_l.safetensors", "folder": "text_encoders",
     "alt_folders": ["clip"], "shared": True,
     "url": "https://huggingface.co/comfyanonymous/flux_text_encoders/resolve/main/clip_l.safetensors",
     "approx_bytes": 250_000_000, "minimum_bytes": 200_000_000},
    {"name": "ae.safetensors", "folder": "vae", "alt_folders": [],
     "shared": True,
     "url": "https://huggingface.co/Comfy-Org/Lumina_Image_2.0_Repackaged/resolve/main/split_files/vae/ae.safetensors",
     "approx_bytes": 340_000_000, "minimum_bytes": 300_000_000},
]


def _fill_pack(key, file_name, approx, minimum, description):
    return {
        "label": WALLPAPER_MODEL_DEFS[key]["installer_toggle"],
        "description": description,
        "licence": _FLUX_FILL_LICENCE,
        "requires_node": "comfyui-gguf",
        "profiles": None,
        "files": [
            {"name": file_name, "folder": "unet",
             "alt_folders": ["diffusion_models"],
             "hardlink_folders": ["diffusion_models"], "shared": False,
             "url": "https://huggingface.co/YarvixPA/FLUX.1-Fill-dev-GGUF/resolve/main/" + file_name,
             "approx_bytes": approx, "minimum_bytes": minimum},
        ] + [dict(f) for f in _FLUX_FILL_SHARED],
    }


def _ideogram_gguf_pack(key, file_name, approx, minimum, description):
    """One Ideogram 4.6 GGUF pack (2.2.2): molbal's backbone plus
    the three files every Ideogram route shares.  The shared
    files are marked shared here (they are the INT8 pack's files
    too), so this pack reads [partial] only from its own backbone
    or a partial of any of its files, and Remove never takes a
    shared file another pack still uses.  The backbone is
    ungated -- no Hugging Face token is needed for it; the
    encoder and LoRA keep their gated URLs, unchanged."""
    return {
        "label": WALLPAPER_MODEL_DEFS[key]["installer_toggle"],
        "description": description,
        "licence": _IDEOGRAM_LICENCE,
        "requires_node": "comfyui-gguf",
        "requires_gguf_fork": True,
        "profiles": ["16gb"],
        "files": [
            {"name": file_name, "folder": "unet",
             "alt_folders": ["diffusion_models"],
             "hardlink_folders": ["diffusion_models"], "shared": False,
             "url": "https://huggingface.co/molbal/Ideogram-4.6-gguf/resolve/main/" + file_name,
             "approx_bytes": approx, "minimum_bytes": minimum},
            {"name": "qwen3vl_8b_int8_convrot.safetensors",
             "folder": "text_encoders", "alt_folders": ["clip"],
             "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen3-VL/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors",
             "approx_bytes": 9_350_798_360, "minimum_bytes": 8_800_000_000},
            {"name": "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
             "folder": "loras", "alt_folders": [], "shared": True,
             "url": "https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy/resolve/main/loras/qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
             "approx_bytes": 840_052_936, "minimum_bytes": 800_000_000},
            {"name": "flux2-vae.safetensors", "folder": "vae",
             "alt_folders": [], "shared": True,
             "url": "https://huggingface.co/Comfy-Org/flux2-dev/resolve/main/split_files/vae/flux2-vae.safetensors",
             "approx_bytes": 336_211_292, "minimum_bytes": 300_000_000},
        ],
    }


_KLEIN9B_LICENCE = {
    "name": "FLUX Non-Commercial License",
    "text": ("FLUX.2 Klein 9B is a Black Forest Labs model under the "
             "FLUX Non-Commercial License: non-commercial use only. "
             "The official Hugging Face repo is gated; accept the "
             "licence on the official page first."),
    "url": "https://huggingface.co/black-forest-labs/FLUX.2-klein-9B",
    "requires_acceptance": True}


_KREA2_LICENCE = {
    "name": "Krea Community License",
    "text": ("Krea 2 is a Krea AI model under the Krea Community "
             "License; the Turbo weights carry those terms. The "
             "outpaint LoRA and pipeline code are Apache-2.0 and the "
             "ComfyUI nodes MIT, but the model itself is Krea's -- "
             "read its licence before use."),
    "url": "https://huggingface.co/krea/Krea-2-Turbo",
    "requires_acceptance": True}


_IDEOGRAM_LICENCE = {
    "name": "Ideogram 4.6 Non-Commercial License",
    "text": ("Ideogram 4.6 dev is an Ideogram model under the "
             "Ideogram 4.6 Non-Commercial License (commercial use "
             "only under US$1M annual revenue; hosting it as an API "
             "is not covered). The Hugging Face repo is gated; "
             "accept the terms on the official page first."),
    "url": "https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy",
    "requires_acceptance": True}


_MOSS_LICENCE = {
    "name": "Apache License 2.0",
    "text": ("MOSS-Image-Base and the MOSS AnyPaint adapter are "
             "Apache 2.0; the ComfyUI nodes are MIT. No licence "
             "gate: the pack downloads like any other."),
    "url": "https://huggingface.co/yijunwang2/moss-anypaint",
    "requires_acceptance": False}


MODEL_PACKS = {
    "qwen_outpaint": {
        "label": "Qwen 2.1 Outpaint",
        "description": ("Recommended 16GB Qwen pack, about 17.6 GB: "
                        "Edit and Cut out a logo from the base model, plus "
                        "Extend with Qwen v2 staged ausboss Outpaint LoRA "
                        "v2 by default, the Qwen v2 · Original fallback, "
                        "and the older v1 big zoom-out (test). Core "
                        "ComfyUI nodes only; weights download separately "
                        "and are never bundled."),
        "licence": _QWEN_LICENCE,
        "requires_node": None,
        "profiles": ["16gb"],
        "files": [
            {"name": "qwen3vl_8b_int8_convrot.safetensors",
             "folder": "text_encoders", "alt_folders": ["clip"],
             "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors",
             "approx_bytes": 9_350_000_000, "minimum_bytes": 8_800_000_000},
            {"name": "qwen_image_2.1_int8_convrot.safetensors",
             "folder": "diffusion_models", "alt_folders": ["unet"],
             "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/diffusion_models/qwen_image_2.1_int8_convrot.safetensors",
             "approx_bytes": 7_260_000_000, "minimum_bytes": 6_800_000_000},
            {"name": "qwen_image_2.1_vae_bf16.safetensors", "folder": "vae",
             "alt_folders": [], "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/vae/qwen_image_2.1_vae_bf16.safetensors",
             "approx_bytes": 680_000_000, "minimum_bytes": 600_000_000},
            {"name": "qwen-image-2.1-outpaint-v2.safetensors",
             "folder": "loras", "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint-v2.safetensors",
             "approx_bytes": 160_000_000, "minimum_bytes": 140_000_000},
            {"name": "qwen-image-2.1-outpaint.safetensors",
             "folder": "loras", "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint.safetensors",
             "approx_bytes": 159_000_000, "minimum_bytes": 140_000_000},
        ],
    },
    "qwen_edit": {
        "label": "Qwen 2.1 Edit (12GB)",
        "description": ("Optional smarter Edit, Cut out a logo and Create on 12GB, "
                        "17.29 GB: the base Qwen trio only, no outpaint "
                        "LoRA and no wallpaper. About 1 MP, slow, measured "
                        "on real RTX 3060 12GB cards in ComfyUI with 32 GB "
                        "system RAM (16 GB RAM untested) but not yet run in "
                        "PanGen on a real GPU. Core ComfyUI nodes only; "
                        "weights are never bundled."),
        "licence": _QWEN_LICENCE,
        "requires_node": None,
        "profiles": ["12gb"],
        "files": [
            {"name": "qwen3vl_8b_int8_convrot.safetensors",
             "folder": "text_encoders", "alt_folders": ["clip"],
             "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors",
             "approx_bytes": 9_350_000_000, "minimum_bytes": 8_800_000_000},
            {"name": "qwen_image_2.1_int8_convrot.safetensors",
             "folder": "diffusion_models", "alt_folders": ["unet"],
             "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/diffusion_models/qwen_image_2.1_int8_convrot.safetensors",
             "approx_bytes": 7_260_000_000, "minimum_bytes": 6_800_000_000},
            {"name": "qwen_image_2.1_vae_bf16.safetensors", "folder": "vae",
             "alt_folders": [], "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/vae/qwen_image_2.1_vae_bf16.safetensors",
             "approx_bytes": 680_000_000, "minimum_bytes": 600_000_000},
        ],
    },
    "flux_fill_q6_k": _fill_pack(
        "q6_k", "flux1-fill-dev-Q6_K.gguf", 9_860_000_000, 9_000_000_000,
        "Strip-by-strip Extend fallback, 9.86 GB model plus the shared "
        "FLUX text encoders and VAE. Needs the ComfyUI-GGUF node."),
    "flux_fill_q8_0": _fill_pack(
        "q8_0", "flux1-fill-dev-Q8_0.gguf", 12_700_000_000, 12_000_000_000,
        "Highest-quality FLUX Fill quant, 12.7 GB model plus shared files, "
        "but on 16GB it can spill and crawl. Needs the ComfyUI-GGUF node."),
    "flux_fill_q3_k_s": _fill_pack(
        "q3_k_s", "flux1-fill-dev-Q3_K_S.gguf", 5_240_000_000, 4_800_000_000,
        "The 8GB/12GB Extend model, 5.24 GB model plus shared files. Needs "
        "the ComfyUI-GGUF node."),
    "flux2_klein_4b": {
        "label": KLEIN_INSTALLER_TOGGLE,
        "description": ("Fast Edit, Cut out a logo and Create (Paint an area needs FLUX.1 Fill), about 12.5 GB. Core ComfyUI "
                        "nodes only."),
        "licence": {"name": "Apache 2.0", "text": "Open licence.",
                    "url": "https://huggingface.co/black-forest-labs/FLUX.2-klein-4B",
                    "requires_acceptance": False},
        "requires_node": None,
        "profiles": None,
        "files": [
            {"name": "qwen_3_4b.safetensors", "folder": "text_encoders",
             "alt_folders": ["clip"], "shared": False,
             "url": "https://huggingface.co/Comfy-Org/vae-text-encorder-for-flux-klein-4b/resolve/main/split_files/text_encoders/qwen_3_4b.safetensors",
             "approx_bytes": 8_000_000_000, "minimum_bytes": 7_500_000_000},
            {"name": "flux-2-klein-4b-fp8.safetensors",
             "folder": "diffusion_models", "alt_folders": ["unet"],
             "shared": False,
             "url": "https://huggingface.co/black-forest-labs/FLUX.2-klein-4b-fp8/resolve/main/flux-2-klein-4b-fp8.safetensors",
             "approx_bytes": 4_100_000_000, "minimum_bytes": 3_800_000_000},
            {"name": "flux2-vae.safetensors", "folder": "vae",
             "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/Comfy-Org/vae-text-encorder-for-flux-klein-4b/resolve/main/split_files/vae/flux2-vae.safetensors",
             "approx_bytes": 400_000_000, "minimum_bytes": 300_000_000},
        ],
    },
    "flux2_klein_9b": {
        "label": KLEIN9B_INSTALLER_TOGGLE,
        "description": ("FLUX.2 Klein 9B as a Wallpaper engine (2.1.0), about 18.4 GB: "
                        "the distilled 9B fp8 model, its Qwen3 8B text encoder, and the "
                        "FLUX.2 VAE (the same file the Klein 4B pack installs, counted "
                        "once). One pass over the whole canvas on ComfyUI's official "
                        "outpainting template, original photo composited back. 16GB "
                        "profile only: the fp8 model (9.43 GB) plus the 8B encoder "
                        "(8.66 GB) leaves too little of a 12GB card for the canvas "
                        "activations -- the same call that keeps FLUX Fill Q6_K off "
                        "12GB. Core ComfyUI nodes only; weights download separately "
                        "and are never bundled."),
        "licence": _KLEIN9B_LICENCE,
        "requires_node": None,
        "profiles": ["16gb"],
        "files": [
            {"name": "flux-2-klein-9b-fp8.safetensors",
             "folder": "diffusion_models", "alt_folders": ["unet"],
             "shared": False,
             "url": "https://huggingface.co/black-forest-labs/FLUX.2-klein-9b-fp8/resolve/main/flux-2-klein-9b-fp8.safetensors",
             "approx_bytes": 9_433_061_528, "minimum_bytes": 9_000_000_000},
            {"name": "qwen_3_8b_fp8mixed.safetensors",
             "folder": "text_encoders", "alt_folders": ["clip"],
             "shared": False,
             "url": "https://huggingface.co/Comfy-Org/Flux-2-Klein-9B/resolve/main/split_files/text_encoders/qwen_3_8b_fp8mixed.safetensors",
             "approx_bytes": 8_664_848_742, "minimum_bytes": 8_200_000_000},
            {"name": "flux2-vae.safetensors", "folder": "vae",
             "alt_folders": [], "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Flux-2-Klein-9B/resolve/main/split_files/vae/flux2-vae.safetensors",
             "approx_bytes": 336_211_292, "minimum_bytes": 300_000_000},
        ],
    },
    "krea2": {
        "label": KREA2_INSTALLER_TOGGLE,
        "description": ("Krea 2 as a Wallpaper engine (2.1.0), about 19.2 GB: "
                        "Krea 2 Turbo (int8 convrot build, Comfy-Org repack), its "
                        "Qwen3-VL text encoder, the Qwen Image VAE (this pack's own "
                        "file -- not byte-identical to the Qwen pack's VAE, so it "
                        "is not shared), and the community krea2-outpaint rank-32 "
                        "LoRA. Krea 2 is natively text-to-image only; the LoRA's "
                        "registered-outpaint mechanism (RealRebelAI's ComfyUI "
                        "nodes, installed with the pack) registers the photo into "
                        "the canvas and PanGen composites the original back. A "
                        "young, single-author community adapter. 16GB profile "
                        "only: the int8 Turbo file alone is 13.49 GB, more than "
                        "a whole 12GB card. Weights download separately and are "
                        "never bundled."),
        "licence": _KREA2_LICENCE,
        "requires_node": "rebels-krea2-outpaint",
        "profiles": ["16gb"],
        "files": [
            {"name": "krea2_turbo_int8_convrot.safetensors",
             "folder": "diffusion_models", "alt_folders": ["unet"],
             "shared": False,
             "url": "https://huggingface.co/Comfy-Org/Krea-2/resolve/main/diffusion_models/krea2_turbo_int8_convrot.safetensors",
             "approx_bytes": 13_492_686_496, "minimum_bytes": 13_000_000_000},
            {"name": "qwen3vl_4b_fp8_scaled.safetensors",
             "folder": "text_encoders", "alt_folders": ["clip"],
             "shared": False,
             "url": "https://huggingface.co/Comfy-Org/Krea-2/resolve/main/text_encoders/qwen3vl_4b_fp8_scaled.safetensors",
             "approx_bytes": 5_242_467_968, "minimum_bytes": 5_000_000_000},
            {"name": "qwen_image_vae.safetensors", "folder": "vae",
             "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/Comfy-Org/Krea-2/resolve/main/vae/qwen_image_vae.safetensors",
             "approx_bytes": 253_806_246, "minimum_bytes": 240_000_000},
            {"name": "krea2_outpaint_rank32.safetensors",
             "folder": "loras", "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/yijunwang2/krea2-outpaint/resolve/main/krea2_outpaint_rank32.safetensors",
             "approx_bytes": 228_587_736, "minimum_bytes": 200_000_000},
        ],
    },
    "ideogram_46": {
        "label": IDEOGRAM_INSTALLER_TOGGLE,
        "description": ("Ideogram 4.6 dev as a Wallpaper engine (2.1.0), about "
                        "19.1 GB: the int8 diffusion backbone and Magic Prompt "
                        "LoRA from Ideogram's gated Comfy repo, the Qwen3-VL 8B "
                        "int8 text encoder (the same file the Qwen pack "
                        "installs, counted once), and the FLUX.2 VAE (shared "
                        "with the Klein packs). One 12-step precise-edit pass "
                        "over the placed canvas, original photo composited "
                        "back. 16GB profile only; the encoder runs on CPU "
                        "there because the int8 pair is a 24GB-card set. "
                        "Weights download separately and are never bundled."),
        "licence": _IDEOGRAM_LICENCE,
        "requires_node": None,
        "profiles": ["16gb"],
        "files": [
            {"name": "ideogram_4.6_int8_convrot.safetensors",
             "folder": "diffusion_models", "alt_folders": ["unet"],
             "shared": False,
             "url": "https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy/resolve/main/diffusion_models/ideogram_4.6_int8_convrot.safetensors",
             "approx_bytes": 9_588_217_306, "minimum_bytes": 9_100_000_000},
            {"name": "qwen3vl_8b_int8_convrot.safetensors",
             "folder": "text_encoders", "alt_folders": ["clip"],
             "shared": True,
             "url": "https://huggingface.co/Comfy-Org/Qwen3-VL/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors",
             "approx_bytes": 9_350_798_360, "minimum_bytes": 8_800_000_000},
            {"name": "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
             "folder": "loras", "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy/resolve/main/loras/qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
             "approx_bytes": 840_052_936, "minimum_bytes": 800_000_000},
            {"name": "flux2-vae.safetensors", "folder": "vae",
             "alt_folders": [], "shared": True,
             "url": "https://huggingface.co/Comfy-Org/flux2-dev/resolve/main/split_files/vae/flux2-vae.safetensors",
             "approx_bytes": 336_211_292, "minimum_bytes": 300_000_000},
        ],
    },
    "ideogram_46_gguf_q6_k": _ideogram_gguf_pack(
        "ideogram_46_gguf_q6_k", "ideogram_4.6_dev-Q6_K.gguf",
        8_346_030_400, 8_000_000_000,
        "Ideogram 4.6 dev as a Wallpaper engine on 16GB (2.2.2), about "
        "18.9 GB: molbal's Q6_K GGUF build of the backbone (ungated), "
        "plus the Qwen3-VL 8B int8 text encoder, Magic Prompt LoRA and "
        "FLUX.2 VAE it shares with the Ideogram INT8 pack (counted "
        "once). The GGUF backbone loads through molbal's ComfyUI-GGUF "
        "fork (Dynamic VRAM loader), which this download installs -- "
        "or upgrades the older city96 node build to, keeping the old "
        "folder as a backup -- so the backbone and encoder take turns "
        "in VRAM instead of the encoder running on CPU. The encoder "
        "stays the int8 safetensors file on purpose: a GGUF Qwen3-VL "
        "encoder is silently wrong without a third-party patch. One "
        "12-step precise-edit pass over the placed canvas, original "
        "photo composited back. 16GB profile only. Weights download "
        "separately and are never bundled."),
    "ideogram_46_gguf_q4_k_m": _ideogram_gguf_pack(
        "ideogram_46_gguf_q4_k_m", "ideogram_4.6_dev-Q4_K_M.gguf",
        6_879_580_480, 6_600_000_000,
        "Ideogram 4.6 dev as a Wallpaper engine on 16GB (2.2.2), about "
        "17.4 GB: molbal's Q4_K_M GGUF build of the backbone (ungated, "
        "6.88 GB), plus the same shared Qwen3-VL int8 encoder, Magic "
        "Prompt LoRA and FLUX.2 VAE as the other Ideogram packs. The "
        "lighter GGUF route: same fork loader, same 12-step "
        "precise-edit pass, original composited back; fine detail "
        "and lettering are where the smaller quant gives ground "
        "first. 16GB profile only. Weights download separately and "
        "are never bundled."),
    "moss_anypaint": {
        "label": MOSS_INSTALLER_TOGGLE,
        "description": ("MOSS AnyPaint as a Wallpaper engine (2.1.0), about "
                        "16.7 GB: MOSS-Image-Base int8, its Qwen3.5 9B int8 "
                        "encoder and small FLUX.2 VAE from Comfy-Org's "
                        "repack, the community AnyPaint rank-32 adapter and "
                        "the 8-step DMD2 LoRA. One outpaint pass with known "
                        "pixels held during sampling (32 px redraw band), "
                        "original photo composited back. Unofficial "
                        "community adapter reading the source through a "
                        "384 px semantic reference. 16GB profile only. "
                        "Weights download separately and are never bundled."),
        "licence": _MOSS_LICENCE,
        "requires_node": "moss-anypaint",
        "profiles": ["16gb"],
        "files": [
            {"name": "moss_image_base_int8_convrot.safetensors",
             "folder": "diffusion_models", "alt_folders": ["unet"],
             "shared": False,
             "url": "https://huggingface.co/Comfy-Org/MOSS-Image/resolve/main/diffusion_models/moss_image_base_int8_convrot.safetensors",
             "approx_bytes": 5_413_698_958, "minimum_bytes": 5_100_000_000},
            {"name": "qwen3.5_9b_int8_convrot.safetensors",
             "folder": "text_encoders", "alt_folders": ["clip"],
             "shared": False,
             "url": "https://huggingface.co/Comfy-Org/MOSS-Image/resolve/main/text_encoders/qwen3.5_9b_int8_convrot.safetensors",
             "approx_bytes": 9_748_121_532, "minimum_bytes": 9_200_000_000},
            {"name": "flux2-vae_small.safetensors", "folder": "vae",
             "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/Comfy-Org/MOSS-Image/resolve/main/vae/flux2-vae_small.safetensors",
             "approx_bytes": 249_521_340, "minimum_bytes": 230_000_000},
            {"name": "moss_anypaint_rank32.safetensors",
             "folder": "loras", "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/yijunwang2/moss-anypaint/resolve/main/moss_anypaint_rank32.safetensors",
             "approx_bytes": 148_693_368, "minimum_bytes": 140_000_000},
            {"name": "lora_dmd2.safetensors",
             "folder": "loras", "alt_folders": [], "shared": False,
             "url": "https://huggingface.co/lodestones/MOSS-Image-Base-8-steps-dmd/resolve/main/lora_dmd2.safetensors",
             "approx_bytes": 1_189_176_800, "minimum_bytes": 1_100_000_000},
        ],
    },
    "ai_upscale": {
        "label": UPSCALE_INSTALLER_TOGGLE,
        "description": ("Real AI upscale, about 134 MB total: RealESRGAN "
                        "x4plus (the default) plus 4x foolhardy Remacri. "
                        "ComfyUI core UpscaleModelLoader nodes, no custom "
                        "node. Remacri is non-commercial, which is why "
                        "this one pack has a licence box."),
        "licence": {
            "name": "RealESRGAN BSD-3-Clause + Remacri CC BY-NC-SA 4.0",
            "text": ("RealESRGAN x4plus is BSD-3-Clause. 4x foolhardy "
                     "Remacri is CC BY-NC-SA 4.0: non-commercial use "
                     "only, share-alike. The default model is "
                     "RealESRGAN; Remacri is an explicit choice."),
            "url": "https://huggingface.co/FacehugmanIII/4x_foolhardy_Remacri",
            "requires_acceptance": True},
        "requires_node": None,
        "profiles": None,
        "files": [
            {"name": spec["file"], "folder": "upscale_models",
             "alt_folders": [], "shared": False, "url": spec["url"],
             "approx_bytes": spec["approx_bytes"],
             "minimum_bytes": spec["minimum_bytes"]}
            for spec in UPSCALE_MODELS.values()],
    },
    "ai_background_removal": {
        "label": BACKGROUND_INSTALLER_TOGGLE,
        "description": ("BiRefNet-general-lite AI cutout, about 224 MB, "
                        "run on CPU in this app through ONNX Runtime (no "
                        "ComfyUI node, no VRAM). The file lives under "
                        "ComfyUI models/background_removal/ so the model "
                        "manager owns it like every other pack; Download "
                        "also pip-installs the CPU onnxruntime package "
                        "into the app's Python if it is missing."),
        "licence": {"name": "MIT", "text": "BiRefNet-general-lite, MIT.",
                    "url": "https://github.com/danielgatis/rembg",
                    "requires_acceptance": False},
        "requires_node": None,
        "profiles": None,
        "pip_packages": ["onnxruntime"],
        "files": [
            {"name": BACKGROUND_MODEL_FILE,
             "folder": BACKGROUND_MODEL_FOLDER, "alt_folders": [],
             "shared": False, "url": BACKGROUND_MODEL_URL,
             "approx_bytes": 224_000_000, "minimum_bytes": 200_000_000},
        ],
    },
}

# The ComfyUI-GGUF node is molbal's fork (2.2.2), pinned to the
# v26-12-09 tag: it is a superset of city96's build (same
# UnetLoaderGGUF for FLUX Fill) that adds the Ideogram 4.6
# architecture and the Dynamic VRAM loader the Ideogram GGUF
# routes need.  The fork archive has its own local name: a cached
# city96 "main" zip must never be resumed against the fork URL.
GGUF_NODE_URL = "https://github.com/molbal/ComfyUI-GGUF/archive/refs/tags/v26-12-09.zip"
GGUF_NODE_ARCHIVE = "ComfyUI-GGUF-molbal-v26-12-09.zip"
GGUF_NODE_BACKUP = "ComfyUI-GGUF-city96-backup"
REBELS_KREA_NODE_URL = "https://github.com/RealRebelAI/ComfyUI-Rebels-Krea2-Outpaint/archive/refs/heads/main.zip"
MOSS_NODE_URL = "https://github.com/alexw5702-afk/moss-anypaint/archive/refs/heads/main.zip"


class ModelDownloadCancelled(RuntimeError):
    pass


# Segmented downloads, shared on disk with Setup (the C# installer) so a
# partial from either tool resumes in the other.  The on-disk spec must
# match Setup exactly:
#
#   state file   <destination>.lgdownload.json, keys {"version": 1,
#                "url", "remote_bytes", "etag", "prefix_bytes",
#                "segment_bytes", "assembled_segments"}
#   parts dir    <destination>.lgparts holding "%06d.part" files
#   segments     64 MiB each, covering [prefix_bytes, remote_bytes);
#                segmented only when the remote size is known and the
#                remainder is at least 64 MiB (smaller or unknown stays
#                single-stream), but a valid state file always continues
#                segmented
#
# The destination only ever holds the contiguous prefix plus assembled
# segments -- never preallocated, sparse, or holed -- so at any crash it
# is also a valid single-stream partial.  A part's length is the
# contiguous segment bytes fetched so far; assembly appends exact parts
# in order, fsyncs, atomically rewrites the state, then deletes the part.
# The constants are module-level so tests can shrink them.
DOWNLOAD_SEGMENT_BYTES = 64 * 1024 * 1024
DOWNLOAD_SEGMENT_THRESHOLD_BYTES = 64 * 1024 * 1024
DOWNLOAD_CONNECTIONS = 12
DOWNLOAD_RETRY_DELAY_SECONDS = 5


class _RangeUnsupported(Exception):
    """The server answered a segment Range request with 200."""


class _SegmentStopped(Exception):
    """A sibling segment stopped this file's segmented download."""


_DOWNLOAD_SEMAPHORE = None
_DOWNLOAD_SEMAPHORE_SIZE = None
_DOWNLOAD_SEMAPHORE_LOCK = threading.Lock()


def _download_connection_semaphore():
    """One connection budget for the whole download job.

    The worker runs up to 4 files at once and each big file runs its own
    segment threads, so every segment and every single stream acquires
    this semaphore: at most DOWNLOAD_CONNECTIONS connections exist in
    total.  File threads never hold a slot while waiting for their
    segment threads, so this cannot deadlock.  Recreated if the constant
    changes (tests), which never happens mid-download in production.
    """
    global _DOWNLOAD_SEMAPHORE, _DOWNLOAD_SEMAPHORE_SIZE
    size = max(1, int(DOWNLOAD_CONNECTIONS))
    with _DOWNLOAD_SEMAPHORE_LOCK:
        if _DOWNLOAD_SEMAPHORE is None or _DOWNLOAD_SEMAPHORE_SIZE != size:
            _DOWNLOAD_SEMAPHORE = threading.Semaphore(size)
            _DOWNLOAD_SEMAPHORE_SIZE = size
        return _DOWNLOAD_SEMAPHORE


def _check_download_stop(cancel_event, stop_event=None):
    if cancel_event is not None and cancel_event.is_set():
        raise ModelDownloadCancelled("Download cancelled.")
    if stop_event is not None and stop_event.is_set():
        raise _SegmentStopped()


HF_TOKEN_FILENAME = "hf-token.json"


def _hf_token():
    """The Hugging Face token from Settings, or None.

    Stored only in app-data (hf-token.json, written by the app's
    Settings dialog); read fresh for each download so a token pasted
    while PanGen is open works without a restart.  Never logged, never
    copied into presets, History or result sidecars -- it only ever
    leaves this PC as the Authorization header on a huggingface.co
    request."""
    try:
        data = json.loads((APP_DATA_DIR / HF_TOKEN_FILENAME)
                          .read_text(encoding="utf-8"))
    except Exception:
        return None
    token = data.get("hf_token") if isinstance(data, dict) else None
    if isinstance(token, str) and token.strip():
        return token.strip()
    return None


def _is_hf_url(url):
    try:
        return (urllib.parse.urlparse(url).hostname or "").lower() in (
            "huggingface.co", "hf.co")
    except Exception:
        return False


def _download_headers(url, extra=None):
    """Request headers for a model download: the PanGen user agent,
    any caller headers, and -- only for huggingface.co and only when
    one has been saved -- the Hugging Face token.  Licence-gated
    repos refuse anonymous requests, so without this the gated packs
    (FLUX.2 Klein 9B, Ideogram 4.6) can never download in-app."""
    headers = {"User-Agent": "PanGen"}
    if extra:
        headers.update(extra)
    token = _hf_token()
    if token and _is_hf_url(url):
        headers["Authorization"] = f"Bearer {token}"
    return headers


class _GatedDownloadError(RuntimeError):
    """Hugging Face refused a licence-gated file (HTTP 401/403).
    Never retried: retrying cannot change the answer, only accepting
    the terms and adding a token (or placing the file by hand) can."""


def _gated_download_error(name, destination, code):
    return _GatedDownloadError(
        f"{name}: Hugging Face refused this file (HTTP {code}) "
        "because it is licence-gated, and PanGen is not signed in to "
        "Hugging Face. To download it here: open the pack's official "
        "page (shown in this window), sign in to Hugging Face and "
        "accept the terms; then create a Hugging Face read token, "
        "paste it into Settings under Hugging Face token, and press "
        "Resume download. Or download the file in your browser and "
        f"put it at {destination}.")


def _acquire_download_connection(cancel_event=None, stop_event=None):
    semaphore = _download_connection_semaphore()
    while True:
        _check_download_stop(cancel_event, stop_event)
        if semaphore.acquire(timeout=0.25):
            return semaphore


def _download_wait(delay, cancel_event, stop_event=None):
    """Backoff sleep that still notices cancellation promptly."""
    deadline = time.monotonic() + max(0, delay)
    while True:
        _check_download_stop(cancel_event, stop_event)
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return
        time.sleep(min(0.25, remaining))


def _download_state_path(destination):
    return Path(f"{destination}.lgdownload.json")


def _download_parts_dir(destination):
    return Path(f"{destination}.lgparts")


def _download_part_path(destination, index):
    return _download_parts_dir(destination) / f"{index:06d}.part"


def _download_segments(state):
    """(index, start, end) per segment, end exclusive."""
    segments, start = [], state["prefix_bytes"]
    while start < state["remote_bytes"]:
        end = min(start + state["segment_bytes"], state["remote_bytes"])
        segments.append((len(segments), start, end))
        start = end
    return segments


def _assembled_bytes(state):
    """Bytes the destination should hold: prefix plus assembled segments."""
    if not state["assembled_segments"]:
        return state["prefix_bytes"]
    return _download_segments(state)[state["assembled_segments"] - 1][2]


def _read_download_state(destination):
    """The state dict if the file is a valid version-1 state, else None
    (missing or corrupt; the caller tells those apart by the file)."""
    try:
        state = json.loads(_download_state_path(destination)
                           .read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    if not isinstance(state, dict):
        return None
    try:
        state = {key: state[key] for key in
                 ("version", "url", "remote_bytes", "etag", "prefix_bytes",
                  "segment_bytes", "assembled_segments")}
    except KeyError:
        return None
    for key in ("version", "remote_bytes", "prefix_bytes",
                "segment_bytes", "assembled_segments"):
        if isinstance(state[key], bool) or not isinstance(state[key], int):
            return None
    if (state["version"] != 1 or not isinstance(state["url"], str)
            or not state["url"]
            or not (state["etag"] is None
                    or isinstance(state["etag"], str))
            or state["remote_bytes"] <= 0
            or not 0 <= state["prefix_bytes"] <= state["remote_bytes"]
            or state["segment_bytes"] <= 0
            or not 0 <= state["assembled_segments"]
            <= len(_download_segments(state))):
        return None
    state["etag"] = state["etag"] or None
    return state


def _write_download_state(destination, state):
    """Atomic state rewrite: temp file beside it, fsync, os.replace."""
    path = _download_state_path(destination)
    path.parent.mkdir(parents=True, exist_ok=True)
    payload = json.dumps({key: state[key] for key in
                          ("version", "url", "remote_bytes", "etag",
                           "prefix_bytes", "segment_bytes",
                           "assembled_segments")})
    handle, temp = tempfile.mkstemp(prefix=path.name + ".", suffix=".tmp",
                                    dir=path.parent)
    try:
        with os.fdopen(handle, "w", encoding="utf-8") as stream:
            stream.write(payload)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temp, path)
    except BaseException:
        try:
            os.unlink(temp)
        except OSError:
            pass
        raise


def _delete_download_sidecars(destination):
    try:
        _download_state_path(destination).unlink()
    except OSError:
        pass
    parts = _download_parts_dir(destination)
    if parts.is_dir() and not parts.is_symlink():
        shutil.rmtree(parts, ignore_errors=True)
    elif parts.exists() or parts.is_symlink():
        try:
            parts.unlink()
        except OSError:
            pass


def _download_bytes_on_disk(destination):
    """Honest bytes present: the contiguous destination plus usable part
    bytes when a valid state file exists (an uncommitted mid-assembly
    append or an oversized part is never double-counted)."""
    destination = Path(destination)
    actual = destination.stat().st_size if destination.is_file() else 0
    if not _download_state_path(destination).is_file():
        return actual
    state = _read_download_state(destination)
    if state is None:
        return actual  # corrupt state: only the prefix is usable
    total = min(actual, _assembled_bytes(state))
    for index, start, end in _download_segments(state)[
            state["assembled_segments"]:]:
        part = _download_part_path(destination, index)
        if part.is_file() and part.stat().st_size <= end - start:
            total += part.stat().st_size
    return min(total, state["remote_bytes"])


def _comfy_dir(comfy_dir=None, cfg=None):
    if comfy_dir is not None:
        return Path(comfy_dir)
    comfy = (cfg if cfg is not None else install_config()).get("comfy_dir")
    return Path(comfy) if comfy else None


def _file_locations(comfy, spec):
    folders = [spec["folder"]] + list(spec.get("alt_folders") or [])
    return [Path(comfy) / "models" / folder / spec["name"]
            for folder in folders]


def _file_status(comfy, spec):
    info = {k: spec.get(k) for k in
            ("name", "folder", "url", "approx_bytes", "minimum_bytes",
             "shared")}
    if comfy is None:
        info.update(state="unknown", installed=False, size_bytes=0, path=None)
        return info
    # Judge each location on its own.  A segmented state file always
    # makes THAT copy partial, however many part bytes it has, but it
    # does not poison a complete copy in an alternate ComfyUI folder.
    # A state file counts as present even before the destination exists.
    candidates = []
    for path in _file_locations(comfy, spec):
        state_file = _download_state_path(path).is_file()
        if not path.is_file() and not state_file:
            continue
        size = _download_bytes_on_disk(path)
        state = ("partial" if state_file or not path.is_file() else
                 "installed" if size >= spec.get("minimum_bytes", 1)
                 else "partial")
        candidates.append((state == "installed", size, state, path))
    if not candidates:
        info.update(state="missing", installed=False, size_bytes=0, path=None)
        return info
    _, size, state, path = max(candidates, key=lambda item: (item[0], item[1]))
    info.update(state=state, installed=state == "installed",
                size_bytes=size, path=str(path))
    return info

def gguf_node_installed(comfy):
    return bool(comfy) and (Path(comfy) / "custom_nodes" / "ComfyUI-GGUF"
                            / "nodes.py").is_file()


def gguf_node_supports_ideogram(comfy):
    """True when the installed ComfyUI-GGUF pack is molbal's fork
    build that knows the Ideogram 4.6 architecture (2.2.2): its
    loader registers 'ideogram46' and its nodes carry the Dynamic
    VRAM loader.  city96's build has neither, so a present node
    folder alone is not enough for the Ideogram GGUF routes."""
    if not comfy:
        return False
    node_dir = Path(comfy) / "custom_nodes" / "ComfyUI-GGUF"
    try:
        nodes = (node_dir / "nodes.py").read_text(
            encoding="utf-8", errors="ignore")
        loader = (node_dir / "loader.py").read_text(
            encoding="utf-8", errors="ignore")
    except OSError:
        return False
    return ("UnetLoaderGGUFDynamicVRAM" in nodes
            and "ideogram46" in loader)


def _pack_node_installed(pack, comfy, available):
    """The node_installed value for one pack's status: a pack
    that needs molbal's fork reports fork capability, not mere
    node presence, so a city96 install reads as not-installed
    for the Ideogram GGUF packs while FLUX Fill's packs still
    read the plain presence check."""
    node = pack.get("requires_node")
    if not node:
        return True
    if not available:
        return None
    if node == "comfyui-gguf":
        if pack.get("requires_gguf_fork"):
            return gguf_node_supports_ideogram(comfy)
        return gguf_node_installed(comfy)
    if node == "rebels-krea2-outpaint":
        return rebels_krea_node_installed(comfy)
    if node == "moss-anypaint":
        return moss_node_installed(comfy)
    return None


def moss_node_installed(comfy):
    return bool(comfy) and (Path(comfy) / "custom_nodes"
                            / "moss-anypaint" / "nodes.py").is_file()


def rebels_krea_node_installed(comfy):
    return bool(comfy) and (Path(comfy) / "custom_nodes"
                            / "ComfyUI-Rebels-Krea2-Outpaint"
                            / "nodes.py").is_file()


def model_packs_status(comfy_dir=None, packs=None, profile=None):
    """The model panel's whole truth, from the files actually on disk."""
    packs = packs if packs is not None else MODEL_PACKS
    profile = profile or ACTIVE_PROFILE
    comfy = _comfy_dir(comfy_dir)
    available = bool(comfy) and comfy.is_dir()
    result = []
    for key, pack in packs.items():
        files = [_file_status(comfy if available else None, spec)
                 for spec in pack["files"]]
        node = pack.get("requires_node")
        result.append({
            "key": key, "label": pack["label"],
            "description": pack.get("description", ""),
            "licence": pack.get("licence") or {},
            "profiles": pack.get("profiles"),
            "profile_ok": not pack.get("profiles") or profile in pack["profiles"],
            "requires_node": node,
            "pip_packages": list(pack.get("pip_packages") or []),
            "node_installed": _pack_node_installed(pack, comfy,
                                                   available),
            "files": files,
            "installed": available and all(f["installed"] for f in files),
            # Present means something of THIS pack is on disk: a file
            # only it owns, a partial download of any of its files, or
            # the whole pack.  A shared file another pack installed
            # does not by itself make this pack "partial" -- before
            # 2.1.2 it did, so a pack whose own files had never
            # downloaded (the gated Ideogram pack) sat at [partial]
            # forever, even after Remove.
            "any_present": available and (
                any(f["state"] == "partial" for f in files)
                or _pack_in_use(comfy, pack, key, profile)),
            "present_bytes": sum(f["size_bytes"] or 0 for f in files),
            "approx_bytes": sum(f["approx_bytes"] or 0 for f in files),
            "download_bytes": sum(max(0, (f["approx_bytes"] or 0)
                                      - f["size_bytes"])
                                  for f in files if not f["installed"]),
        })
    try:
        usage = shutil.disk_usage(comfy) if available else None
    except OSError:
        usage = None
    # Shared FLUX files appear in several packs; the top-level present
    # total counts each catalog file once.
    present = {}
    for pack in result:
        for file in pack["files"]:
            key = (file.get("folder"), file.get("name"))
            present[key] = max(present.get(key, 0), file.get("size_bytes") or 0)
    return {
        "available": available,
        "comfy_dir": str(comfy) if comfy else None,
        "profile": profile,
        "version": VERSION,
        "disk_free": usage.free if usage else None,
        "disk_total": usage.total if usage else None,
        "disk_free_bytes": usage.free if usage else None,
        "disk_total_bytes": usage.total if usage else None,
        "present_bytes": sum(present.values()),
        "message": ("" if available else
                    "install.json does not point at a ComfyUI folder this "
                    "app can see, so model files cannot be listed or "
                    "downloaded here. Run PanGen-Setup-2.0.exe first."),
        "packs": result,
    }


def _pack_in_use(comfy, pack, key=None, profile=None):
    """A pack still needs its shared files when any file only it owns is
    on disk (even partial), or when the whole pack is present.

    Qwen is the deliberate exception: on 16GB the base trio alone is a
    working Edit/logo install (LoRAs are wallpaper-only), and on 12GB
    the trio is the whole Edit pack.  Any trio file present -- complete
    or a resumable partial -- therefore belongs to that profile's
    compatible Qwen pack, so removing the other profile's incompatible
    pack can never delete it.  Removing the compatible pack itself
    still removes it, because the incompatible pack protects nothing.
    """
    statuses = [(spec, _file_status(comfy, spec)) for spec in pack["files"]]
    if (key, profile) in (("qwen_outpaint", "16gb"), ("qwen_edit", "12gb")):
        trio = {QWEN_FILES[role] for role in ("unet", "clip", "vae")}
        if any(spec["name"] in trio and status["state"] != "missing"
               for spec, status in statuses):
            return True
    if any(not spec.get("shared") and status["state"] != "missing"
           for spec, status in statuses):
        return True
    return all(status["state"] != "missing" for _, status in statuses)


def remove_model_pack(key, confirm=False, comfy_dir=None, packs=None,
                      profile=None):
    """Delete one pack's model files.  Explicit confirm:true or nothing
    happens; shared files another pack still needs are kept and named;
    only catalog files under ComfyUI models/ can ever be unlinked, so
    output/ and app-data/ are untouchable here.

    Only a pack the active profile can actually run protects a shared
    file (1.6): the Qwen trio is shared between the 16GB Outpaint
    pack and the 12GB Edit pack, and without this a 16GB Outpaint
    removal would keep 17.29 GB for a pack that profile cannot use,
    while stray LoRAs on 12GB would block removing Qwen Edit.
    Removing a stray incompatible pack still works, and a compatible
    pack that needs the files still keeps them."""
    if confirm is not True:
        raise ValueError("Removal needs explicit confirmation "
                         "(confirm: true). Nothing was deleted.")
    packs = packs if packs is not None else MODEL_PACKS
    if key not in packs:
        raise ValueError(f"Unknown model pack: {key!r}")
    comfy = _comfy_dir(comfy_dir)
    if not comfy or not comfy.is_dir():
        raise ValueError("No ComfyUI folder is known, so nothing can be "
                         "removed here.")
    if _active_jobs():
        raise ValueError("A generation, batch photo or model download "
                         "is still running, so no model files were "
                         "removed. Wait for it to finish or cancel it, "
                         "then remove the pack.")
    models_root = (comfy / "models").resolve()
    profile = profile or ACTIVE_PROFILE
    protected = {}
    for other_key, other in packs.items():
        if (other_key != key
                and (not other.get("profiles")
                     or profile in other["profiles"])
                and _pack_in_use(comfy, other, other_key, profile)):
            for spec in other["files"]:
                protected.setdefault((spec["folder"], spec["name"]),
                                     []).append(other["label"])
    removed, kept = [], []
    own_removed = 0
    for spec in packs[key]["files"]:
        owners = protected.get((spec["folder"], spec["name"]))
        if spec.get("shared") and owners:
            if _file_status(comfy, spec)["state"] != "missing":
                kept.append({"name": spec["name"],
                             "reason": "still needed by " + ", ".join(owners)})
            continue
        own_on_disk = False
        for path in _file_locations(comfy, spec):
            if models_root in path.resolve().parents:
                if (path.is_file()
                        or _download_state_path(path).is_file()
                        or _download_parts_dir(path).is_dir()):
                    own_on_disk = True
                if path.is_file():
                    path.unlink()
                    removed.append(str(path))
                # The segmented-download state and parts go with the
                # file (and are cleaned up even if only they remain).
                _delete_download_sidecars(path)
        # The pack's own (not shared) files that were actually on
        # disk -- file, download state or parts -- and are now gone.
        # The Models dialog says so plainly when this is 0, instead of
        # a "removed 0 file(s)" that implies something was deleted.
        if own_on_disk and not spec.get("shared"):
            own_removed += 1
    return {"pack": key, "label": packs[key]["label"],
            "removed": removed, "kept": kept,
            "own_removed": own_removed}


def _remote_info(url, timeout=30):
    """(exact bytes, ETag) from a HEAD request; either is None if the
    server won't say.  The ETag is what lets a segmented resume notice
    that the remote file changed under the same size."""
    try:
        request = urllib.request.Request(
            url, method="HEAD", headers=_download_headers(url))
        with urllib.request.urlopen(request, timeout=timeout) as response:
            length = response.headers.get("Content-Length")
            return (int(length) if length else None,
                    response.headers.get("ETag") or None)
    except Exception:
        return None, None


def _remote_size(url, timeout=30):
    """Exact bytes from a HEAD request, or None if the server won't say."""
    return _remote_info(url, timeout=timeout)[0]


def _download_once(spec, destination, on_progress, cancel_event, remote):
    destination = Path(destination)
    destination.parent.mkdir(parents=True, exist_ok=True)
    local = destination.stat().st_size if destination.is_file() else 0
    if remote and local == remote and local >= spec.get("minimum_bytes", 1):
        if on_progress:
            on_progress(local, remote)
        return {"bytes": local, "remote_bytes": remote, "skipped": True}
    if remote and local > remote:
        raise ValueError(
            f"{destination.name} on disk is larger than the server copy, "
            "so it cannot be resumed safely. Remove that pack in the "
            "model manager, then download it again.")
    headers = _download_headers(
        spec["url"], {"Range": f"bytes={local}-"} if local else None)
    request = urllib.request.Request(spec["url"], headers=headers)
    # A single stream spends one slot of the job's connection budget,
    # exactly like a segment.
    semaphore = _acquire_download_connection(cancel_event)
    try:
        try:
            response = urllib.request.urlopen(request, timeout=60)
        except urllib.error.HTTPError as exc:
            if (exc.code == 416 and local >= spec.get("minimum_bytes", 1)
                    and (not remote or local == remote)):
                return {"bytes": local, "remote_bytes": remote or local,
                        "skipped": True}
            raise
        with response:
            append = local > 0 and getattr(response, "status", 200) == 206
            if not append:
                local = 0  # server ignored the Range; start this file over
            if remote is None:
                length = response.headers.get("Content-Length")
                remote = local + int(length) if length else None
            with open(destination, "ab" if append else "wb") as stream:
                while True:
                    if cancel_event is not None and cancel_event.is_set():
                        raise ModelDownloadCancelled("Download cancelled.")
                    chunk = response.read(1024 * 1024)
                    if not chunk:
                        break
                    stream.write(chunk)
                    local += len(chunk)
                    if on_progress:
                        on_progress(local, remote)
    finally:
        semaphore.release()
    if remote and local != remote:
        raise ConnectionError(f"{destination.name} stopped at {local} of "
                           f"{remote} bytes. Press Download again and it "
                           "resumes, not starts over.")
    if local < spec.get("minimum_bytes", 1):
        raise RuntimeError(f"{destination.name} is suspiciously small "
                           f"({local} bytes), so it may be an error page.")
    return {"bytes": local, "remote_bytes": remote, "skipped": False}


class _DownloadProgress:
    """Thread-safe done-bytes counter.  The callback runs under the lock
    so reports are monotonic; 1 MiB chunks keep that cheap enough that
    no throttling is needed, and the final report is exact."""

    def __init__(self, done, remote, on_progress):
        self.done, self.remote = done, remote
        self.on_progress = on_progress
        self.lock = threading.Lock()

    def report(self):
        with self.lock:
            if self.on_progress:
                self.on_progress(self.done, self.remote)

    def add(self, count):
        with self.lock:
            self.done += count
            if self.on_progress:
                self.on_progress(self.done, self.remote)

    def finish(self):
        with self.lock:
            self.done = self.remote
            if self.on_progress:
                self.on_progress(self.done, self.remote)


def _retry_after_seconds(headers):
    """Retry-After as seconds (or an HTTP date), capped at 120s."""
    value = headers.get("Retry-After") if headers is not None else None
    if not value:
        return None
    try:
        return min(120.0, max(0.0, float(value)))
    except ValueError:
        pass
    try:
        from email.utils import parsedate_to_datetime
        when = parsedate_to_datetime(value)
        return min(120.0, max(0.0, when.timestamp() - time.time()))
    except Exception:
        return None


def _truncate_download(destination, size):
    if not Path(destination).exists():
        Path(destination).touch()  # rolled back to nothing on disk
    with open(destination, "r+b") as stream:
        stream.truncate(size)
        stream.flush()
        os.fsync(stream.fileno())


def _load_download_state(spec, destination, remote, etag):
    """A reconciled state to continue, or None to decide afresh.

    Corrupt state: the sidecars go and the destination stays as a
    contiguous prefix (it never has holes, so that is always safe).
    The remote changed (URL mismatch, a known size that differs, or
    both ETags present and different): sidecars AND destination go, so
    bytes from two different files can never be stitched together.
    A destination longer than prefix-plus-assembled is an uncommitted
    mid-assembly append and is truncated back; a shorter one rolls
    assembled_segments back to the last boundary the destination
    actually supports and truncates to that boundary (the parts for the
    rolled-back segments are kept or refetched).  A destination shorter
    than the prefix itself has lost prefix bytes the segment map cannot
    describe, so the sidecars go and the contiguous remainder becomes
    the new prefix.
    """
    if not _download_state_path(destination).is_file():
        return None
    state = _read_download_state(destination)
    if state is None:
        _delete_download_sidecars(destination)
        return None
    if (state["url"] != spec["url"]
            or (remote and remote != state["remote_bytes"])
            or (etag and state["etag"] and etag != state["etag"])):
        _delete_download_sidecars(destination)
        try:
            Path(destination).unlink()
        except OSError:
            pass
        return None
    destination = Path(destination)
    actual = destination.stat().st_size if destination.is_file() else 0
    if actual < state["prefix_bytes"]:
        _delete_download_sidecars(destination)
        return None
    expected = _assembled_bytes(state)
    if actual > expected:
        _truncate_download(destination, expected)
    elif actual < expected:
        while (state["assembled_segments"]
               and _assembled_bytes(state) > actual):
            state["assembled_segments"] -= 1
        _truncate_download(destination, _assembled_bytes(state))
        _write_download_state(destination, state)
    return state


def _fetch_download_segment(spec, destination, state, segment, progress,
                            cancel_event, stop_event, retries):
    """One segment into its part file, resuming from the part's length.

    The response must be 206 with a Content-Range exactly as requested
    (the total may be *); a 200 means Range is unsupported and stops
    the whole file, a wrong Content-Range writes nothing and retries.
    Transient failures retry up to `retries` times with backoff,
    honouring 429/503 Retry-After; the connection slot is released
    before any sleep, and partial part bytes are always kept.
    """
    index, start, end = segment
    part = _download_part_path(destination, index)
    attempt = 0
    while True:
        _check_download_stop(cancel_event, stop_event)
        have = part.stat().st_size if part.is_file() else 0
        if have > end - start:
            part.unlink()  # longer than its segment: cannot be trusted
            have = 0
        if have == end - start:
            return
        request = urllib.request.Request(spec["url"], headers=_download_headers(
            spec["url"], {"Range": f"bytes={start + have}-{end - 1}"}))
        error, retry_after = None, None
        semaphore = _acquire_download_connection(cancel_event, stop_event)
        try:
            try:
                response = urllib.request.urlopen(request, timeout=60)
            except urllib.error.HTTPError as exc:
                if exc.code in (401, 403) and _is_hf_url(spec["url"]):
                    raise _gated_download_error(
                        Path(destination).name, destination, exc.code) from exc
                if exc.code in (429, 503):
                    retry_after = _retry_after_seconds(exc.headers)
                    error = exc
                elif exc.code < 500 and exc.code != 416:
                    raise RuntimeError(
                        f"{Path(destination).name}: server said HTTP "
                        f"{exc.code} for {spec['url']}") from exc
                else:
                    error = exc
                response = None
            if response is not None:
                with response:
                    status = getattr(response, "status", 200)
                    if status == 200:
                        raise _RangeUnsupported()
                    content_range = (response.headers.get("Content-Range")
                                     or "")
                    match = re.fullmatch(r"bytes (\d+)-(\d+)/(\d+|\*)",
                                         content_range.strip())
                    if status != 206:
                        error = ConnectionError(
                            f"server said HTTP {status} for a segment of "
                            f"{Path(destination).name}")
                    elif (not match or int(match.group(1)) != start + have
                          or int(match.group(2)) != end - 1
                          or (match.group(3) != "*"
                              and int(match.group(3))
                              != state["remote_bytes"])):
                        error = ConnectionError(
                            f"server sent Content-Range {content_range!r} "
                            f"for bytes {start + have}-{end - 1} of "
                            f"{Path(destination).name}")
                    else:
                        part.parent.mkdir(parents=True, exist_ok=True)
                        with open(part, "ab") as stream:
                            while have < end - start:
                                _check_download_stop(cancel_event,
                                                     stop_event)
                                chunk = response.read(min(
                                    1024 * 1024, end - start - have))
                                if not chunk:
                                    break
                                stream.write(chunk)
                                have += len(chunk)
                                progress.add(len(chunk))
                        if have != end - start:
                            error = ConnectionError(
                                f"a segment of {Path(destination).name} "
                                f"stopped at {have} of {end - start} bytes")
        except (ModelDownloadCancelled, _RangeUnsupported, _SegmentStopped,
                RuntimeError):
            raise
        except (urllib.error.URLError, ConnectionError, TimeoutError,
                http.client.HTTPException, OSError) as exc:
            error = exc
        finally:
            semaphore.release()
        if error is None:
            return
        attempt += 1
        if attempt > retries:
            raise RuntimeError(
                f"{Path(destination).name} download failed ({error}). "
                "Press Download again and it resumes from the bytes "
                "already on disk.") from error
        _download_wait(retry_after if retry_after is not None else
                       min(30, DOWNLOAD_RETRY_DELAY_SECONDS * attempt),
                       cancel_event, stop_event)


def _download_segmented(spec, destination, state, on_progress,
                        cancel_event, retries):
    """Fetch every unassembled segment at once, then assemble in order.

    Segment threads are bounded by the connection budget and every
    connection still acquires the job-wide semaphore, so 4 files at once
    share DOWNLOAD_CONNECTIONS connections in total.  Assembly happens
    only when all parts are exact: per segment, append the part, fsync
    the destination, atomically rewrite the state, delete the part --
    a crash anywhere in that sequence is reconciled on the next load.
    """
    destination = Path(destination)
    remote = state["remote_bytes"]
    _download_parts_dir(destination).mkdir(parents=True, exist_ok=True)
    if not destination.exists():
        destination.touch()
    segments = _download_segments(state)
    for index, start, end in segments:
        part = _download_part_path(destination, index)
        if part.is_file() and (index < state["assembled_segments"]
                               or part.stat().st_size > end - start):
            part.unlink()  # already assembled, or too long to trust
    progress = _DownloadProgress(_download_bytes_on_disk(destination),
                                 remote, on_progress)
    progress.report()
    pending = segments[state["assembled_segments"]:]
    if pending:
        stop_event = threading.Event()
        errors, unsupported, cancelled = [], False, False
        workers = min(max(1, int(DOWNLOAD_CONNECTIONS)), len(pending))
        with concurrent.futures.ThreadPoolExecutor(
                max_workers=workers) as pool:
            futures = [pool.submit(_fetch_download_segment, spec,
                                   destination, state, segment, progress,
                                   cancel_event, stop_event, retries)
                       for segment in pending]
            for future in concurrent.futures.as_completed(futures):
                try:
                    future.result()
                except _RangeUnsupported:
                    unsupported = True
                    stop_event.set()  # siblings stop; caller falls back
                except ModelDownloadCancelled:
                    cancelled = True
                    stop_event.set()
                except _SegmentStopped:
                    pass
                except Exception as exc:
                    # Siblings keep going: their bytes are resume progress
                    # even when one segment has exhausted its retries.
                    errors.append(exc)
        if cancelled or (cancel_event is not None and cancel_event.is_set()):
            raise ModelDownloadCancelled("Download cancelled.")
        if unsupported:
            raise _RangeUnsupported()
        if errors:
            raise errors[0]
        for index, start, end in pending:
            part = _download_part_path(destination, index)
            if not part.is_file() or part.stat().st_size != end - start:
                raise RuntimeError(
                    f"{destination.name} is still missing segment bytes. "
                    "Press Download again and it resumes from the bytes "
                    "already on disk.")
    while state["assembled_segments"] < len(segments):
        _check_download_stop(cancel_event)
        index = segments[state["assembled_segments"]][0]
        part = _download_part_path(destination, index)
        with open(destination, "ab") as out, open(part, "rb") as source:
            shutil.copyfileobj(source, out, 1024 * 1024)
            out.flush()
            os.fsync(out.fileno())
        state["assembled_segments"] += 1
        _write_download_state(destination, state)
        part.unlink()
    local = destination.stat().st_size
    if local != remote:
        raise RuntimeError(f"{destination.name} stopped at {local} of "
                           f"{remote} bytes. Press Download again and it "
                           "resumes, not starts over.")
    _delete_download_sidecars(destination)
    progress.finish()
    if local < spec.get("minimum_bytes", 1):
        raise RuntimeError(f"{destination.name} is suspiciously small "
                           f"({local} bytes), so it may be an error page.")
    return {"bytes": local, "remote_bytes": remote, "skipped": False}


def download_model_file(spec, destination, on_progress=None,
                        cancel_event=None, remote_bytes="auto", retries=4):
    """One file, resumable by HTTP Range, exact-size skip and verify.

    Downloads land on the real destination, exactly like the installer,
    so a partial from either tool resumes in the other.  A known
    remainder of at least DOWNLOAD_SEGMENT_THRESHOLD_BYTES is split into
    segments downloaded at once (see the shared on-disk spec above); a
    valid state file always continues segmented, an existing contiguous
    partial becomes the prefix and only the remainder is segmented, and
    exact-size skip applies only when no state file exists.  Smaller or
    unknown-size files, and servers that ignore Range, stay on the
    single-stream path.  Transient network failures retry from the bytes
    already on disk; a 404 or a too-big local file is reported, not
    retried or deleted.
    """
    destination = Path(destination)
    destination.parent.mkdir(parents=True, exist_ok=True)
    if remote_bytes == "auto":
        remote, etag = _remote_info(spec["url"])
    else:
        remote, etag = remote_bytes, None
        local = destination.stat().st_size if destination.is_file() else 0
        if remote and (_download_state_path(destination).is_file()
                       or (local < remote and remote - local
                           >= DOWNLOAD_SEGMENT_THRESHOLD_BYTES)):
            # The caller supplied the size, but a segmented resume also
            # needs the ETag; one HEAD, and only trusted when its size
            # does not contradict the caller's.
            probe, probe_etag = _remote_info(spec["url"])
            etag = probe_etag if probe in (None, remote) else None
    state = _load_download_state(spec, destination, remote, etag)
    if state is None and remote:
        local = destination.stat().st_size if destination.is_file() else 0
        if (local < remote
                and remote - local >= DOWNLOAD_SEGMENT_THRESHOLD_BYTES):
            state = {"version": 1, "url": spec["url"],
                     "remote_bytes": remote, "etag": etag,
                     "prefix_bytes": local,
                     "segment_bytes": DOWNLOAD_SEGMENT_BYTES,
                     "assembled_segments": 0}
            _write_download_state(destination, state)
            _download_parts_dir(destination).mkdir(parents=True,
                                                   exist_ok=True)
            if not destination.exists():
                destination.touch()
    if state is not None:
        try:
            return _download_segmented(spec, destination, state,
                                       on_progress, cancel_event, retries)
        except _RangeUnsupported:
            # The server ignores Range: drop the sidecars (the destination
            # is a valid contiguous prefix) and use the single stream.
            remote = remote or state["remote_bytes"]
            _delete_download_sidecars(destination)
    attempt = 0
    while True:
        retry_after = None
        try:
            return _download_once(spec, destination, on_progress,
                                  cancel_event, remote)
        except (ModelDownloadCancelled, ValueError):
            raise
        except urllib.error.HTTPError as exc:
            if exc.code in (401, 403) and _is_hf_url(spec["url"]):
                raise _gated_download_error(
                    destination.name, destination, exc.code) from exc
            if exc.code < 500 and exc.code != 429:
                raise RuntimeError(
                    f"{destination.name}: server said HTTP {exc.code} "
                    f"for {spec['url']}") from exc
            if exc.code in (429, 503):
                retry_after = _retry_after_seconds(exc.headers)
            error = exc
        except (urllib.error.URLError, ConnectionError, TimeoutError,
                http.client.HTTPException, OSError) as exc:
            error = exc
        attempt += 1
        if attempt > retries or (cancel_event is not None
                                 and cancel_event.is_set()):
            raise RuntimeError(
                f"{destination.name} download failed ({error}). "
                "Press Download again and it resumes from the bytes "
                "already on disk.") from error
        _download_wait(retry_after if retry_after is not None else
                       min(30, DOWNLOAD_RETRY_DELAY_SECONDS * attempt),
                       cancel_event)


def _ensure_pip_packages(packages, python=None, runner=None, cfg=None):
    """pip-install a pack's app-Python packages if they are missing.

    Guarded: package names come from the internal catalog and still have
    to match a plain name pattern (never an option, URL, or path), an
    already-importable package is left alone, and a pip failure stops
    the pack download with the real error rather than fetching a model
    that could not run.  The interpreter is install.json's Python (the
    one Setup and the launcher use) or this process; when those differ,
    this process is ensured too, because ONNX inference runs here.
    Returns the packages actually installed.
    """
    packages = list(packages or [])
    for name in packages:
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*", str(name)):
            raise RuntimeError(f"Refusing suspicious pip package {name!r}.")
    if not packages:
        return []
    runner = runner or subprocess.run
    if python is not None:
        interpreters = [str(python)]
    else:
        chosen = (cfg if cfg is not None else install_config()).get("python")
        interpreters = []
        for candidate in (chosen, sys.executable):
            if candidate and str(candidate) not in interpreters:
                interpreters.append(str(candidate))
    installed = []
    probe = ("import importlib.util,sys;"
             "sys.exit(0 if all(importlib.util.find_spec(n) for n in "
             "sys.argv[1:]) else 1)")
    for interpreter in interpreters:
        check = runner([interpreter, "-s", "-c", probe] + packages,
                       capture_output=True, text=True, timeout=120)
        if check.returncode == 0:
            continue
        done = runner([interpreter, "-s", "-m", "pip", "install"]
                      + packages, capture_output=True, text=True,
                      timeout=900)
        if done.returncode != 0:
            tail = ((done.stdout or "") + (done.stderr or "")).strip()[-600:]
            raise RuntimeError(
                f"Installing {', '.join(packages)} into {interpreter} "
                f"failed, so nothing was downloaded: {tail}")
        installed.extend(p for p in packages if p not in installed)
    return installed


def _ensure_gguf_node(comfy, cancel_event=None, download_dir=None,
                      require_ideogram=False):
    """Install the ComfyUI-GGUF custom node if it is missing.

    Same zip and pip step as install.ps1, guarded: zip members cannot
    escape the extract folder, an existing half-installed node folder is
    reported instead of deleted, and a pip failure stops the pack
    download with the real error rather than fetching 15 GB that could
    not run.  Returns True when it installed or replaced the node
    (ComfyUI then needs a restart to load it).

    With require_ideogram (the Ideogram GGUF packs, 2.2.2), an
    installed city96 build is not enough: it cannot load Ideogram
    GGUFs at all.  The old folder is moved aside to
    ComfyUI-GGUF-city96-backup beside ComfyUI -- never deleted, and
    outside custom_nodes so ComfyUI cannot load both builds -- then
    molbal's fork is installed in its place.  Without
    require_ideogram an existing install is left exactly as it is.
    """
    comfy = Path(comfy)
    node_dir = comfy / "custom_nodes" / "ComfyUI-GGUF"
    if (node_dir / "nodes.py").is_file():
        if not require_ideogram or gguf_node_supports_ideogram(comfy):
            return False
        backup = comfy / GGUF_NODE_BACKUP
        suffix = 2
        while backup.exists():
            backup = comfy / f"{GGUF_NODE_BACKUP}-{suffix}"
            suffix += 1
        shutil.move(str(node_dir), str(backup))
    if node_dir.exists():
        raise RuntimeError(
            f"{node_dir} exists but has no nodes.py, so ComfyUI-GGUF is "
            "half-installed. Delete that one folder by hand, then press "
            "Download again. Nothing was changed.")
    folder = Path(download_dir) if download_dir else ROOT_DIR / "downloads"
    archive = folder / GGUF_NODE_ARCHIVE
    download_model_file({"url": GGUF_NODE_URL, "minimum_bytes": 10_000},
                        archive, cancel_event=cancel_event)
    extract = Path(tempfile.mkdtemp(prefix="gguf-extract-", dir=folder))
    try:
        with zipfile.ZipFile(archive) as bundle:
            for member in bundle.namelist():
                target = (extract / member).resolve()
                if extract.resolve() not in target.parents and target != extract.resolve():
                    raise RuntimeError("The ComfyUI-GGUF zip contains a "
                                       "path outside its folder; refusing "
                                       "to extract it.")
            bundle.extractall(extract)
        source = next((p.parent for p in extract.rglob("nodes.py")), None)
        if source is None:
            raise RuntimeError("The ComfyUI-GGUF zip had no nodes.py.")
        node_dir.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(source), str(node_dir))
    finally:
        shutil.rmtree(extract, ignore_errors=True)
    requirements = node_dir / "requirements.txt"
    if requirements.is_file():
        python = install_config().get("python") or sys.executable
        done = subprocess.run(
            [str(python), "-s", "-m", "pip", "install", "-r",
             str(requirements)], capture_output=True, text=True,
            timeout=900)
        if done.returncode != 0:
            tail = (done.stdout + done.stderr).strip()[-600:]
            raise RuntimeError("ComfyUI-GGUF was extracted, but installing "
                               f"its requirements failed: {tail}")
    return True


def _ensure_rebels_krea_node(comfy, cancel_event=None, download_dir=None):
    """Install the ComfyUI-Rebels-Krea2-Outpaint node if missing.

    The Krea 2 engine's registered-outpaint nodes (RealRebelAI,
    MIT; the vendored pipeline code inside is Apache-2.0 and its
    LICENSE/NOTICE files ride along in the extracted folder).
    Same guards as the GGUF installer: zip members cannot escape
    the extract folder, a half-installed folder is reported
    instead of deleted.  Returns True when it newly installed the
    node (ComfyUI then needs a restart to load it).
    """
    comfy = Path(comfy)
    node_dir = comfy / "custom_nodes" / "ComfyUI-Rebels-Krea2-Outpaint"
    if (node_dir / "nodes.py").is_file():
        return False
    if node_dir.exists():
        raise RuntimeError(
            f"{node_dir} exists but has no nodes.py, so the Krea 2 "
            "outpaint node is half-installed. Delete that one folder "
            "by hand, then press Download again. Nothing was changed.")
    folder = Path(download_dir) if download_dir else ROOT_DIR / "downloads"
    archive = folder / "ComfyUI-Rebels-Krea2-Outpaint-main.zip"
    download_model_file({"url": REBELS_KREA_NODE_URL,
                         "minimum_bytes": 10_000},
                        archive, cancel_event=cancel_event)
    extract = Path(tempfile.mkdtemp(prefix="rebels-krea-extract-",
                                     dir=folder))
    try:
        with zipfile.ZipFile(archive) as bundle:
            for member in bundle.namelist():
                target = (extract / member).resolve()
                if extract.resolve() not in target.parents and target != extract.resolve():
                    raise RuntimeError("The Krea 2 outpaint node zip "
                                       "contains a path outside its "
                                       "folder; refusing to extract it.")
            bundle.extractall(extract)
        source = next((p.parent for p in extract.rglob("nodes.py")), None)
        if source is None:
            raise RuntimeError("The Krea 2 outpaint node zip had no "
                               "nodes.py.")
        node_dir.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(source), str(node_dir))
    finally:
        shutil.rmtree(extract, ignore_errors=True)
    requirements = node_dir / "requirements.txt"
    if requirements.is_file():
        python = install_config().get("python") or sys.executable
        done = subprocess.run(
            [str(python), "-s", "-m", "pip", "install", "-r",
             str(requirements)], capture_output=True, text=True,
            timeout=900)
        if done.returncode != 0:
            tail = (done.stdout + done.stderr).strip()[-600:]
            raise RuntimeError("The Krea 2 outpaint node was extracted, "
                               "but installing its requirements failed: "
                               f"{tail}")
    return True



def _ensure_moss_node(comfy, cancel_event=None, download_dir=None):
    """Install the moss-anypaint node if missing.

    The MOSS AnyPaint nodes (alexw5702-afk, MIT).
    Same guards as the GGUF installer: zip members cannot escape
    the extract folder, a half-installed folder is reported
    instead of deleted.  Returns True when it newly installed the
    node (ComfyUI then needs a restart to load it).
    """
    comfy = Path(comfy)
    node_dir = comfy / "custom_nodes" / "moss-anypaint"
    if (node_dir / "nodes.py").is_file():
        return False
    if node_dir.exists():
        raise RuntimeError(
            f"{node_dir} exists but has no nodes.py, so the Krea 2 "
            "outpaint node is half-installed. Delete that one folder "
            "by hand, then press Download again. Nothing was changed.")
    folder = Path(download_dir) if download_dir else ROOT_DIR / "downloads"
    archive = folder / "moss-anypaint-main.zip"
    download_model_file({"url": MOSS_NODE_URL,
                         "minimum_bytes": 10_000},
                        archive, cancel_event=cancel_event)
    extract = Path(tempfile.mkdtemp(prefix="moss-anypaint-extract-",
                                     dir=folder))
    try:
        with zipfile.ZipFile(archive) as bundle:
            for member in bundle.namelist():
                target = (extract / member).resolve()
                if extract.resolve() not in target.parents and target != extract.resolve():
                    raise RuntimeError("The MOSS AnyPaint node zip "
                                       "contains a path outside its "
                                       "folder; refusing to extract it.")
            bundle.extractall(extract)
        source = next((p.parent for p in extract.rglob("nodes.py")), None)
        if source is None:
            raise RuntimeError("The MOSS AnyPaint node zip had no "
                               "nodes.py.")
        node_dir.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(source), str(node_dir))
    finally:
        shutil.rmtree(extract, ignore_errors=True)
    requirements = node_dir / "requirements.txt"
    if requirements.is_file():
        python = install_config().get("python") or sys.executable
        done = subprocess.run(
            [str(python), "-s", "-m", "pip", "install", "-r",
             str(requirements)], capture_output=True, text=True,
            timeout=900)
        if done.returncode != 0:
            tail = (done.stdout + done.stderr).strip()[-600:]
            raise RuntimeError("The MOSS AnyPaint node was extracted, "
                               "but installing its requirements failed: "
                               f"{tail}")
    return True

MODEL_DOWNLOADS = {}
MODEL_DOWNLOAD_LOCK = threading.Lock()
MODEL_CANCEL_EVENTS = {}


def _model_job_snapshot(job_id):
    with MODEL_DOWNLOAD_LOCK:
        job = MODEL_DOWNLOADS.get(job_id)
        if job is None:
            return None
        job = dict(job, files=[dict(f) for f in job["files"]])
    job["bytes_done"] = sum(f["bytes_done"] for f in job["files"])
    totals = [f["bytes_total"] for f in job["files"]]
    job["bytes_total"] = sum(totals) if totals and all(totals) else None
    job["percent"] = (round(100.0 * job["bytes_done"] / job["bytes_total"], 1)
                      if job["bytes_total"] else None)
    # A finished download's elapsed stops when it did (1.4).
    job["elapsed_seconds"] = round(
        (job.get("finished_at") or time.time()) - job["started_at"])
    return job


def _model_download_worker(job_id, key, comfy, packs):
    pack = packs[key]
    cancel_event = MODEL_CANCEL_EVENTS.get(job_id)
    def set_job(**values):
        if values.get("status") in TERMINAL_JOB_STATUSES:
            values.setdefault("finished_at", time.time())
        with MODEL_DOWNLOAD_LOCK:
            MODEL_DOWNLOADS[job_id].update(values)
    def set_file(index, **values):
        with MODEL_DOWNLOAD_LOCK:
            MODEL_DOWNLOADS[job_id]["files"][index].update(values)
    try:
        node_new = False
        fork_needed = bool(pack.get("requires_gguf_fork"))
        if pack.get("requires_node") == "comfyui-gguf" and (
                not gguf_node_installed(comfy)
                or (fork_needed
                    and not gguf_node_supports_ideogram(comfy))):
            set_job(message=("Installing the ComfyUI-GGUF fork "
                             "(molbal, adds Ideogram 4.6) first (zip "
                             "plus its pip requirements)..."
                             if fork_needed else
                             "Installing the ComfyUI-GGUF custom node "
                             "first (zip plus its pip requirements)..."))
            node_new = _ensure_gguf_node(comfy, cancel_event,
                                         require_ideogram=fork_needed)
        if pack.get("requires_node") == "rebels-krea2-outpaint" and not rebels_krea_node_installed(comfy):
            set_job(message="Installing the Krea 2 outpaint custom node "
                            "first (RealRebelAI, MIT)...")
            node_new = _ensure_rebels_krea_node(comfy, cancel_event)
        if pack.get("requires_node") == "moss-anypaint" and not moss_node_installed(comfy):
            set_job(message="Installing the MOSS AnyPaint custom node "
                            "first (alexw5702-afk, MIT)...")
            node_new = _ensure_moss_node(comfy, cancel_event)
        if pack.get("pip_packages"):
            set_job(message="Checking this pack's Python packages ("
                            + ", ".join(pack["pip_packages"])
                            + "), pip-installing any that are missing...")
            _ensure_pip_packages(pack["pip_packages"])
        # Exact remote sizes up front, so the bar is real bytes from the
        # first second and finished files skip on proof, not a guess.
        plans = []
        for index, spec in enumerate(pack["files"]):
            # A location with only a segmented state file still counts,
            # and bytes on disk include parts, so the resume starts from
            # the location that really has the most.
            existing = [p for p in _file_locations(comfy, spec)
                        if p.is_file() or _download_state_path(p).is_file()]
            destination = (max(existing, key=_download_bytes_on_disk)
                           if existing else _file_locations(comfy, spec)[0])
            remote = _remote_size(spec["url"])
            local = _download_bytes_on_disk(destination)
            set_file(index, bytes_done=min(local, remote) if remote else local,
                     bytes_total=remote)
            plans.append((index, spec, destination, remote))
        set_job(message=f"Downloading {pack['label']} in segments, up to "
                        f"{DOWNLOAD_CONNECTIONS} connections across up to 4 "
                        "files at once. Partials resume; finished files are "
                        "skipped at exact size.")
        errors = []
        def fetch(plan):
            index, spec, destination, remote = plan
            set_file(index, state="downloading")
            try:
                done = download_model_file(
                    spec, destination,
                    on_progress=lambda n, total, i=index: set_file(
                        i, bytes_done=n, bytes_total=total),
                    cancel_event=cancel_event, remote_bytes=remote)
            except ModelDownloadCancelled:
                set_file(index, state="cancelled")
                raise
            except Exception as exc:
                set_file(index, state="error", error=str(exc))
                return str(exc)
            for folder in spec.get("hardlink_folders") or []:
                link = Path(comfy) / "models" / folder / spec["name"]
                if not link.exists():
                    try:
                        link.parent.mkdir(parents=True, exist_ok=True)
                        os.link(destination, link)
                    except OSError:
                        pass  # the real file is in models/unet either way
            set_file(index, state="skipped" if done["skipped"] else "done",
                     bytes_done=done["bytes"],
                     bytes_total=done["remote_bytes"] or done["bytes"])
            return None
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
            futures = [pool.submit(fetch, plan) for plan in plans]
            for future in futures:
                try:
                    error = future.result()
                except ModelDownloadCancelled:
                    error = None
                if error:
                    errors.append(error)
        if cancel_event is not None and cancel_event.is_set():
            set_job(status="cancelled",
                    message="Download cancelled. Partial files are kept, "
                            "so Download again resumes them.")
        elif errors:
            set_job(status="error", message=" ".join(errors))
        else:
            set_job(status="done", message=(
                f"{pack['label']} is installed."
                + (" The ComfyUI-GGUF node was installed or updated, "
                   "so restart PanGen (ComfyUI) before using "
                   f"{pack['label']}."
                   if node_new else
                   " If the model chooser does not show it, close and "
                   "reopen PanGen.")))
    except ModelDownloadCancelled:
        set_job(status="cancelled",
                message="Download cancelled. Partial files are kept.")
    except Exception as exc:
        set_job(status="error", message=str(exc))


def start_model_download(key, licence_accepted=False, comfy_dir=None,
                         packs=None, profile=None):
    """Validate, then run one pack download in a thread.  One download at
    a time, so two packs can never race on a shared file."""
    packs = packs if packs is not None else MODEL_PACKS
    profile = profile or ACTIVE_PROFILE
    if key not in packs:
        raise ValueError(f"Unknown model pack: {key!r}")
    pack = packs[key]
    comfy = _comfy_dir(comfy_dir)
    if not comfy or not comfy.is_dir():
        raise ValueError("install.json does not point at a ComfyUI folder "
                         "this app can see. Run PanGen-Setup-2.0.exe "
                         "first.")
    if pack.get("profiles") and profile not in pack["profiles"]:
        raise ValueError(f"{pack['label']} is for the "
                         f"{'/'.join(pack['profiles'])} profile only; this "
                         f"install is {profile}. Nothing was downloaded.")
    licence = pack.get("licence") or {}
    if licence.get("requires_acceptance") and licence_accepted is not True:
        raise ValueError(f"{pack['label']} is under the "
                         f"{licence.get('name', 'model licence')} "
                         f"({licence.get('text', '')}) Tick the licence "
                         "box to confirm you accept it first. Nothing was "
                         "downloaded.")
    with MODEL_DOWNLOAD_LOCK:
        running = [j for j in MODEL_DOWNLOADS.values()
                   if j["status"] == "running"]
        if running:
            raise ValueError(f"{running[0]['label']} is already "
                             "downloading. One pack at a time, so shared "
                             "files never race.")
        job_id = uuid.uuid4().hex
        MODEL_CANCEL_EVENTS[job_id] = threading.Event()
        MODEL_DOWNLOADS[job_id] = {
            "id": job_id, "pack": key, "label": pack["label"],
            "status": "running", "message": "Starting...",
            "started_at": time.time(),
            "files": [{"name": spec["name"], "shared": bool(spec.get("shared")),
                       "state": "queued", "bytes_done": 0,
                       "bytes_total": None, "error": None}
                      for spec in pack["files"]],
        }
    threading.Thread(target=_model_download_worker,
                     args=(job_id, key, comfy, packs), daemon=True).start()
    return job_id


# ---------------------------------------------------------------------------
# Painted-mask edit, AI upscale, AI background removal
#
# Masked edit adapts this app's own FLUX.1 Fill graph (same clip order,
# guidance, DifferentialDiffusion) with LoadImageMask and noise_mask=True.
# Upscale is ComfyUI core nodes only.  Background removal is direct ONNX
# in this process, CPU, with the model file owned by the model manager
# under ComfyUI models/background_removal/ purely so one catalog, one
# downloader, and one remover cover it.  numpy and onnxruntime are
# imported lazily, so the app still starts without them.
# ---------------------------------------------------------------------------

def _payload_bytes(payload, label, field="image_base64"):
    encoded = payload.get(field) if isinstance(payload, dict) else None
    if not encoded:
        raise ValueError(f"Add an image first — {label} needs one.")
    if not isinstance(encoded, str):
        raise ValueError(f"That {label} image data could not be read.")
    try:
        raw = base64.b64decode("".join(encoded.split()), validate=True)
    except Exception:
        raise ValueError(
            f"That {label} image data could not be read — it may be "
            "incomplete. Add the file again.") from None
    return raw


def _payload_image(payload, label, field="image_base64"):
    return _decode_image_bytes(_payload_bytes(payload, label, field), label)

def resolve_mask_model(requested=None, profile=None, cfg=None):
    """The FLUX.1 Fill model for a masked edit, or a clear refusal.

    The Extend chooser may sit on Qwen; that is not an error here, the
    best installed FLUX Fill is picked instead.  An explicitly chosen
    FLUX Fill that is missing keeps the chooser's exact error.  A
    Klein-only (or Qwen-only) install is told which pack to add: there is
    no verified Klein mask graph, so this never falls back to a
    whole-frame Klein edit.
    """
    profile = profile or ACTIVE_PROFILE
    options = {o["key"]: o for o in wallpaper_models(profile, cfg)}
    flux = [options[k] for k in WALLPAPER_MODEL_ORDER[profile]
            if options[k].get("engine") != "qwen"]
    wanted = (requested or "").strip().lower()
    if wanted and wanted not in options:
        raise ValueError(f"Unknown wallpaper model: {requested!r}")
    if wanted in {o["key"] for o in flux}:
        chosen = resolve_wallpaper_model(wanted, profile, cfg)
    else:
        chosen = next((o for o in flux if o["installed"]), None)
        if chosen is None:
            # A GGUF without its shared files should say "incomplete"
            # and name them below, not pretend nothing is there.
            chosen = next((o for o in flux if o.get("any_present")), None)
        if chosen is None and any(o["installed"] is None for o in flux):
            chosen = flux[0]  # ComfyUI folder unknown; do not lock out
        if chosen is None:
            toggle = flux[0]["installer_toggle"]
            raise ValueError(
                "Masked edit needs FLUX.1 Fill, and no FLUX Fill model "
                "is installed. FLUX.2 Klein and Qwen cannot do a painted "
                f'mask in this app. Download or resume "{toggle}" in Models, or '
                f'run PanGen-Setup-2.0.exe again and turn on '
                f'"{toggle}".')
    comfy = _comfy_dir(cfg=cfg)
    if comfy and comfy.is_dir():
        pack = MODEL_PACKS["flux_fill_" + chosen["key"]]
        missing = [f["name"] for f in
                   (_file_status(comfy, s) for s in pack["files"])
                   if not f["installed"]]
        if missing:
            raise ValueError(
                f'"{chosen["installer_toggle"]}" is incomplete, so '
                f"masked edit cannot run. Missing or partial: "
                f"{', '.join(missing)}. Download or resume "
                f'"{chosen["installer_toggle"]}" in Models.')
    return chosen


MASK_MAX_LONG_SIDE = 2560
MASK_MIN_SHORT_SIDE = 128


def mask_generation_size(size, profile=None, resolution="standard"):
    """Source and mask share this exact size: aspect kept, 16px grid.

    Pixel cap alone was not a guard: a 20000x100 banner stayed an
    enormous, 80px-tall canvas.  The long side is capped too, and a
    canvas whose short side would fall below 128px is refused plainly
    instead of being sent to FLUX Fill to fail or smear.  A small image
    is never blown up beyond rounding to the 16px grid.
    """
    profile = profile or ACTIVE_PROFILE
    try:
        width, height = int(size[0]), int(size[1])
    except (TypeError, ValueError, IndexError):
        raise ValueError("Image dimensions must be positive") from None
    if min(width, height) <= 0:
        raise ValueError("Image dimensions must be positive")
    cap = (MASK_SAFE_PIXELS if str(resolution).lower() == "safe"
           else MASK_MAX_PIXELS)[profile]
    scale = min(1.0, (cap / (width * height)) ** 0.5,
                MASK_MAX_LONG_SIDE / max(width, height))
    dims = [max(16, round(v * scale / 16) * 16) for v in (width, height)]
    while ((dims[0] * dims[1] > cap or max(dims) > MASK_MAX_LONG_SIDE)
           and max(dims) > 16):
        dims[dims.index(max(dims))] -= 16  # rounding up never beats a cap
    if min(dims) < MASK_MIN_SHORT_SIDE:
        raise ValueError(
            f"That image is too small or too extreme in shape for a "
            f"painted-mask edit: {width}x{height} would generate at "
            f"{dims[0]}x{dims[1]}, below the {MASK_MIN_SHORT_SIDE}px "
            "short-side floor. Use a less extreme image, or Extend it "
            "into a fixed frame first.")
    return tuple(dims)

def prepare_mask(mask, source_size, generation_size,
                 feather=MASK_DEFAULT_FEATHER, grow=MASK_GROW_PX):
    """White = edit, at generation size, grown then feathered.

    The painted area grows about 8 generation pixels so the transition
    sits in newly generated paint rather than on the object edge, then a
    Gaussian feather (the UI slider, 0-16) softens it.  This one
    feathered mask goes to the model AND drives the final composite, so
    what the model was allowed to change is exactly what is kept.
    """
    feather = max(0.0, min(16.0, float(feather)))
    mask = mask.convert("L")
    if mask.size != tuple(source_size):
        mask = mask.resize(tuple(source_size), Image.NEAREST)
    mask = mask.point(lambda v: 255 if v > 32 else 0)
    if mask.getextrema()[1] == 0:
        raise ValueError("The painted mask is empty. Paint the area to "
                         "change first.")
    if mask.size != tuple(generation_size):
        mask = mask.resize(tuple(generation_size), Image.NEAREST)
        if mask.getextrema()[1] == 0:
            raise ValueError("That painted area is too small to survive "
                             "the generation size. Paint a larger area.")
    for _ in range(int(grow)):  # 3x3 max, 8 times = 8px, faster than 17x17
        mask = mask.filter(ImageFilter.MaxFilter(3))
    if feather:
        mask = mask.filter(ImageFilter.GaussianBlur(feather))
    return mask


def composite_masked_edit(original, generated, feathered_mask):
    """Generated paint inside the feathered mask, original everywhere
    else, at the exact original size.  Bilinear mask sizing, not Lanczos:
    Lanczos ringing would put faint non-zero mask where the original must
    stay pixel-exact.

    A transparent original is blended in premultiplied space, so the
    RGB hidden under its alpha cannot tint the feathered seam; where
    the mask is solidly 0 or 255 the exact original/generated pixels
    are put back, so premultiply rounding never touches them."""
    if generated.size != original.size:
        generated = generated.resize(original.size, Image.LANCZOS)
    mask = feathered_mask
    if mask.size != original.size:
        mask = mask.resize(original.size, Image.BILINEAR)
    if original.mode != "RGBA":
        return Image.composite(generated.convert(original.mode),
                               original, mask)
    paint = generated.convert("RGBA")
    blended = Image.composite(paint.convert("RGBa"),
                              original.convert("RGBa"),
                              mask).convert("RGBA")
    blended.paste(original, mask=mask.point(lambda v: 255 if v == 0 else 0))
    blended.paste(paint, mask=mask.point(lambda v: 255 if v == 255 else 0))
    return blended


def build_mask_workflow(image_name, mask_name, prompt, seed, steps=28,
                        guidance=30.0, profile=None, model=None):
    """FLUX.1 Fill GGUF inpainting: this app's outpaint graph with a
    painted LoadImageMask instead of ImagePadForOutpaint, and
    noise_mask=True (the mask, not a pad, decides what is regenerated).
    Source and mask arrive pre-sized identical on a 16px grid."""
    profile = profile or ACTIVE_PROFILE
    cfg = PROFILES[profile]
    workflow = {
        "1": {"class_type": "UnetLoaderGGUF", "inputs": {
            "unet_name": (model or {}).get("file", cfg["unet"])}},
        "2": {"class_type": "DualCLIPLoader", "inputs": {
            # Same established order as build_workflow: clip-l, t5.
            "clip_name1": MODEL_FILES["clip_l"],
            "clip_name2": MODEL_FILES["t5"],
            "type": "flux", "device": cfg["clip_device"]}},
        "3": {"class_type": "VAELoader",
              "inputs": {"vae_name": MODEL_FILES["vae"]}},
        "4": {"class_type": "LoadImage", "inputs": {"image": image_name}},
        "5": {"class_type": "LoadImageMask", "inputs": {
            "image": mask_name, "channel": "red"}},
        "6": {"class_type": "CLIPTextEncode",
              "inputs": {"text": prompt, "clip": ["2", 0]}},
        "7": {"class_type": "FluxGuidance", "inputs": {
            "conditioning": ["6", 0], "guidance": float(guidance)}},
        "8": {"class_type": "ConditioningZeroOut",
              "inputs": {"conditioning": ["7", 0]}},
        "9": {"class_type": "DifferentialDiffusion",
              "inputs": {"model": ["1", 0], "strength": 1.0}},
        "10": {"class_type": "InpaintModelConditioning", "inputs": {
            "positive": ["7", 0], "negative": ["8", 0], "vae": ["3", 0],
            "pixels": ["4", 0], "mask": ["5", 0], "noise_mask": True}},
        "11": {"class_type": "KSampler", "inputs": {
            "model": ["9", 0], "seed": int(seed), "steps": int(steps),
            "cfg": 1.0, "sampler_name": "euler", "scheduler": "normal",
            "positive": ["10", 0], "negative": ["10", 1],
            "latent_image": ["10", 2], "denoise": 1.0}},
        "12": {"class_type": "VAEDecode",
               "inputs": {"samples": ["11", 0], "vae": ["3", 0]}},
        "13": {"class_type": "SaveImage", "inputs": {
            "images": ["12", 0], "filename_prefix": "mask_edit"}},
    }
    if cfg["tiled_vae"]:
        workflow["12"] = {"class_type": "VAEDecodeTiled", "inputs": {
            "samples": ["11", 0], "vae": ["3", 0], "tile_size": 512,
            "overlap": 64, "temporal_size": 64, "temporal_overlap": 8}}
    return workflow


def upscale_model_def(key=None):
    key = str(key or "realesrgan").strip().lower()
    if key not in UPSCALE_MODELS:
        raise ValueError(f"Unknown upscale model: {key!r}")
    return dict(UPSCALE_MODELS[key], key=key)


def is_ultrawide_upscale_frame(size):
    """A smaller 32:9 desktop frame the native 4x pass can cover.

    PanGen's own 3754x1056 Extend result is the normal case.  The 1%
    aspect tolerance also accepts the nearby generation grids
    (3760x1056, 2496x704), while 21:9 and 16:9 stay out.  A frame so
    small that 7680x2160 would be over 4x is out too: the model makes
    4x, and this app never stretches past it."""
    try:
        width, height = int(size[0]), int(size[1])
    except (TypeError, ValueError, IndexError):
        return False
    target_w, target_h = UPSCALE_ULTRAWIDE_TARGET
    return (0 < width < target_w and 0 < height < target_h
            and target_w <= width * 4 and target_h <= height * 4
            and abs((width / height) / (32 / 9) - 1)
            <= UPSCALE_ULTRAWIDE_TOLERANCE)


def default_upscale_scale(size=None, is_batch=False):
    """The composer's default, mirrored in windows/NativeLogic.cs.

    One 32:9 frame defaults to panhead2016's exact 7680x2160 monitor file.
    Everything else -- iPhone, iPad, portrait, and every batch, mixed
    or not -- defaults to 2x, so a queue never gets 7680 forced onto
    it because one photo happened to be ultrawide."""
    return (UPSCALE_ULTRAWIDE_SCALE
            if not is_batch and is_ultrawide_upscale_frame(size) else "2")


def upscale_target_plan(size, scale="2", target_width=None):
    """Native 4x and exact final sizes.  2x, the full 4x, exact
    7680x2160 for a smaller 32:9 frame, or a custom width with the
    aspect preserved; anything over 4x is refused, never quietly
    stretched past what the model made, and huge outputs are refused
    with the numbers.  Every target starts from the same native 4x
    model pass; under-4x targets are sized down from it."""
    width, height = int(size[0]), int(size[1])
    if min(width, height) <= 0:
        raise ValueError("Image dimensions must be positive")
    wanted = str(scale or "2").strip().lower().rstrip("x")
    if wanted in ("2", "4"):
        factor = int(wanted)
        final = (width * factor, height * factor)
        label = f"{factor}x"
    elif wanted == UPSCALE_ULTRAWIDE_SCALE:
        if not is_ultrawide_upscale_frame((width, height)):
            raise ValueError(
                f"7680x2160 ultrawide is for a smaller 32:9 frame the "
                f"4x model can cover; this image is {width}x{height}. "
                f"Pick 2x, the full 4x, or a custom width instead.")
        # Exact by construction, never rounded from the aspect:
        # 3754x1056 lands on 7680x2160, not 7508x2112 or 7680x2161.
        final = UPSCALE_ULTRAWIDE_TARGET
        label = "7680x2160 ultrawide (exact)"
    elif wanted == "custom":
        if not isinstance(target_width, int) or isinstance(target_width, bool):
            raise ValueError("Enter a custom target width in whole pixels "
                             "first.")
        target = target_width
        if target <= width:
            raise ValueError(
                f"A custom upscale width must be larger than the image "
                f"({width}px wide); {target}px is not an upscale.")
        if target > width * 4:
            raise ValueError(
                f"{target}px is more than 4x this {width}px image "
                f"({width * 4}px). The model makes 4x and this app will "
                "not stretch past it. Pick 4x or a width up to "
                f"{width * 4}px, or upscale the result again.")
        final = (target, max(1, round(height * target / width)))
        label = f"custom {target}px wide"
    else:
        raise ValueError(
            f"This backend does not know the upscale size {scale!r} "
            f"the window sent (it knows 2x, 4x, "
            f"{UPSCALE_ULTRAWIDE_SCALE} and custom). If PanGen was "
            f"just updated, close it and open it again so the backend "
            f"restarts too.")
    native = (width * 4, height * 4)
    if final[0] * final[1] > UPSCALE_MAX_FINAL_PIXELS:
        raise ValueError(
            f"That final file would be {final[0]}x{final[1]} "
            f"({final[0] * final[1] / 1e6:.0f} MP), over the "
            f"{UPSCALE_MAX_FINAL_PIXELS // 1_000_000} MP cap. Pick a "
            "smaller target or a smaller image.")
    return {"native": native, "final": final, "label": label,
            "factor": round(final[0] / width, 4),
            "input_size": [width, height],
            "final_size": list(final), "native_size": list(native)}


def upscale_plan(size, scale="2", target_width=None, state=False):
    """Target plan; plain adds the 160 MP native-pass cap.  A state
    upscale caps each layer pass instead, so a legal derivative (a
    7508x2112 state result at 2x, 63.4 MP final) is never refused by
    plain 253 MP math.  The 64 MP final cap applies to both."""
    plan = upscale_target_plan(size, scale, target_width)
    plan["method"] = "wallpaper_state" if state else "plain"
    native = plan["native"]
    if not state and native[0] * native[1] > UPSCALE_MAX_NATIVE_PIXELS:
        raise ValueError(
            f"The model's native 4x pass would be {native[0]}x"
            f"{native[1]} ({native[0] * native[1] / 1e6:.0f} MP), over "
            f"the {UPSCALE_MAX_NATIVE_PIXELS // 1_000_000} MP safety "
            "cap even though the final file is smaller. Use a smaller "
            "image.")
    return plan


def build_upscale_workflow(image_name, model_file, final_size=None,
                           native_size=None):
    """ComfyUI core only: UpscaleModelLoader + ImageUpscaleWithModel
    (which tiles internally), plus an area ImageScale to the exact
    target when the target is under the native 4x."""
    workflow = {
        "1": {"class_type": "LoadImage", "inputs": {"image": image_name}},
        "2": {"class_type": "UpscaleModelLoader",
              "inputs": {"model_name": model_file}},
        "3": {"class_type": "ImageUpscaleWithModel", "inputs": {
            "upscale_model": ["2", 0], "image": ["1", 0]}},
    }
    last = "3"
    if final_size and tuple(final_size) != tuple(native_size or ()):
        workflow["4"] = {"class_type": "ImageScale", "inputs": {
            "image": ["3", 0], "upscale_method": "area",
            "width": int(final_size[0]), "height": int(final_size[1]),
            "crop": "disabled"}}
        last = "4"
    workflow[str(int(last) + 1)] = {"class_type": "SaveImage", "inputs": {
        "images": [last, 0], "filename_prefix": "ai_upscale"}}
    return workflow


def _layer_pass_targets(source, target):
    """Model-pass targets for one layer, or [] when no AI is needed.

    A layer no larger on either axis is Lanczos/copy.  Otherwise the
    4x model runs as many disclosed cascaded passes as the larger axis
    needs -- refusing a state upscale whose native-to-target ratio
    passes 4x would be a regression, and Lanczos-stretching a 4x pass
    would break the promise.  Ultrawide 4x, for example:
    2496x704 -> (4x, area) 3754x1056 -> (4x) 15016x4224 exact.
    """
    if target[0] <= source[0] and target[1] <= source[1]:
        return []
    ratio = max(target[0] / source[0], target[1] / source[1])
    passes = max(1, math.ceil(math.log(ratio, 4) - 1e-12))
    targets, current = [], tuple(source)
    for index in range(passes):
        remaining = passes - index - 1
        if remaining == 0:
            size = tuple(target)
        else:
            size = tuple(max(min(target[a], current[a]),
                             math.ceil(target[a] / (4 ** remaining)))
                         for a in (0, 1))
        targets.append(size); current = size
    return targets


def _comfy_upscale_once(image, target, model, progress, cancel_event, label):
    native = (image.width * 4, image.height * 4)
    _check_cancelled(cancel_event)
    name = upload_image(image, f"ai_upscale_{uuid.uuid4().hex[:12]}.png")
    _check_cancelled(cancel_event)
    result = run_comfy(
        build_upscale_workflow(name, model["file"], tuple(target), native),
        lambda m: progress(label + m) if progress else None,
        cancel_event=cancel_event)
    _check_cancelled(cancel_event)
    if result.size != tuple(target):
        raise ComfyError(
            f"ComfyUI returned {result.size[0]}x{result.size[1]} for an "
            f"upscale pass that had to be {target[0]}x{target[1]}, so "
            f"PanGen refused it instead of quietly stretching it. "
            f"Nothing was saved for this photo.")
    return result.convert("RGB")


def _ai_upscale_pass(image, target, model, progress=None, cancel_event=None,
                     label=""):
    """One 4x model pass sized to target; external tiling only when the
    full 4x would pass the 160 MP pass cap.  Returns (image, tiles)."""
    native = (image.width * 4, image.height * 4)
    if native[0] * native[1] <= UPSCALE_MAX_NATIVE_PIXELS:
        return _comfy_upscale_once(image, target, model, progress,
                                   cancel_event, label), 1
    core, overlap = 1600, 64
    def edges(length):
        points = list(range(0, length, core)) + [length]
        return list(zip(points, points[1:]))
    def mapped(value, source, dest):
        return round(value * dest / source)
    out = Image.new("RGB", tuple(target))
    tiles = [(x, y) for y in edges(image.height) for x in edges(image.width)]
    for number, ((x0, x1), (y0, y1)) in enumerate(tiles, 1):
        _check_cancelled(cancel_event)
        if progress:
            progress(f"{label}tile {number} of {len(tiles)} "
                     f"(64px overlap)...")
        ex0, ey0 = max(0, x0 - overlap), max(0, y0 - overlap)
        ex1, ey1 = min(image.width, x1 + overlap), min(image.height, y1 + overlap)
        tile = image.crop((ex0, ey0, ex1, ey1))
        tx = lambda v: mapped(v, image.width, target[0])
        ty = lambda v: mapped(v, image.height, target[1])
        expanded = (tx(ex1) - tx(ex0), ty(ey1) - ty(ey0))
        rendered = _comfy_upscale_once(tile, expanded, model, progress,
                                       cancel_event, label)
        out.paste(rendered.crop((tx(x0) - tx(ex0), ty(y0) - ty(ey0),
                                 tx(x1) - tx(ex0), ty(y1) - ty(ey0))),
                  (tx(x0), ty(y0)))
    return out, len(tiles)


def render_upscale_layer(image, target, model, progress=None,
                         cancel_event=None, label="layer"):
    """The one layer renderer: frame, known and original alike."""
    # Callers pass the dict from upscale_model_def; a bare model
    # key string is resolved here so it can never reach
    # _comfy_upscale_once, where model["file"] on a string died
    # with "string indices must be integers, not 'str'" (the
    # Full-frame delivery upscale, fixed in 2.2.1).
    if isinstance(model, str):
        model = upscale_model_def(model)
    image = flatten_on_white(image)[0]
    target = (int(target[0]), int(target[1]))
    source = image.size
    sx, sy = target[0] / source[0], target[1] / source[1]
    info = {"source_size": list(source), "target_size": list(target),
            "layer_scale_x": round(sx, 6), "layer_scale_y": round(sy, 6),
            "anisotropy_percent": round((sx / sy - 1) * 100, 4),
            "passes": []}
    targets = _layer_pass_targets(source, target)
    if not targets:
        info["method"] = "copy" if target == source else "lanczos"
        return (image.copy() if target == source
                else image.resize(target, Image.LANCZOS)), info
    info["method"] = "ai"
    current = image
    for number, size in enumerate(targets, 1):
        _check_cancelled(cancel_event)
        if progress:
            progress(f"Upscaling the {label}: model pass {number} of "
                     f"{len(targets)}, {current.width}x{current.height} "
                     f"to {size[0]}x{size[1]}...")
        native = (current.width * 4, current.height * 4)
        current, tiles = _ai_upscale_pass(
            current, size, model, progress, cancel_event,
            f"{label} pass {number} of {len(targets)}: ")
        info["passes"].append({"from": [native[0] // 4, native[1] // 4],
                               "model_native_size": list(native),
                               "to": list(size), "tiles": tiles,
                               "tile_overlap_input_px": 64 if tiles > 1 else 0})
    return current, info


def state_upscale(manifest, target, model, progress=None, cancel_event=None,
                  data_dir=None):
    """Render a wallpaper at target from its stored layers.

    Geometry is mapped directly native-coordinate -> target, never
    native -> finished file -> target double rounding.  Seam work is
    remeasured at target size (generation coefficients are never
    reused); a generation-time correspondence refusal stays sticky.
    The exact target inherits the native canvas rounding, including a
    fraction of a percent of anisotropy, recorded per layer -- it is
    not crop-corrected.  Texture grain uses Image.effect_noise and is
    not byte-deterministic.
    """
    target = (int(target[0]), int(target[1]))
    folder = _generation_dir(manifest["generation_id"], data_dir)
    coordinate = tuple(manifest["coordinate_size"])
    native_original = _placement_from(manifest["placements"]["native_original"])
    original_at = aligned_placement(native_original, coordinate, target)
    # 2.0.4 Large subject: native_original is the VISIBLE rectangle.
    # The layer that belongs there is the same window of the original
    # at the placed scale, so the placed rectangle is mapped too --
    # unclamped, overflow and all -- and the rendered original is
    # cropped to the visible window before the composite.
    placement_record = (manifest.get("placements") or {}).get("placement")
    placed_at = None
    if (placement_record and placement_record.get("mode") == PLACEMENT_LARGE
            and not placement_record.get("fell_back")):
        placed_at = scaled_placement(
            _placement_from(placement_record["placed"]), coordinate, target)
    known = manifest.get("known")
    known_at = (aligned_placement(_placement_from(known["rect_in_coordinate"]),
                                  coordinate, target) if known else None)
    blob = (_result_data_dir(data_dir) / "originals" /
            f"{manifest['original']['sha256']}.bin").read_bytes()
    original = flatten_on_white(_decode_image_bytes(blob, "original"))[0]
    layers, seams = {}, {}
    seam_scale = min(target) / 1080.0
    def repair(from_size, to_size):
        return max(4, math.ceil(SEAM_REPAIR_GENERATION_PX *
                                max(to_size[0] / from_size[0],
                                    to_size[1] / from_size[1])))
    if not _generated_edges(target, original_at):
        image, layers["original"] = render_upscale_layer(
            original, target, model, progress, cancel_event, "original photo")
        seams = {"known": None, "original": None}
        return image, {"layers": layers, "seams": seams,
                       "coordinate_size": list(coordinate),
                       "native_original": asdict(native_original),
                       "target_original": asdict(original_at),
                       "target_known": asdict(known_at) if known_at else None,
                       "original_oriented_size": list(original.size),
                       "generated_edges": False}
    frame = _decode_image_bytes((folder / "frame.png").read_bytes(), "frame")
    if manifest["frame"].get("crop"):
        frame = frame.crop(tuple(manifest["frame"]["crop"]))
    image, layers["frame"] = render_upscale_layer(
        frame, target, model, progress, cancel_event, "native generated frame")
    qwen = manifest["engine"] == "qwen"
    if known:
        known_image = _decode_image_bytes((folder / "known.png").read_bytes(),
                                          "known frame")
        rendered, layers["known"] = render_upscale_layer(
            known_image, (known_at.width, known_at.height), model, progress,
            cancel_event, "previous generated stage")
        if progress:
            progress("Joining the previous stage back at the target size...")
        image, seams["known"] = composite_photo_back(
            image, rendered, known_at, interior_redrawn=True,
            join_texture=True,
            repair_px=repair(coordinate, target), seam_scale=seam_scale,
            redraw_allowed=manifest["seam"].get("known_redraw_allowed", True),
            cancel_event=cancel_event)
    if placed_at is not None:
        full_layer, layers["original"] = render_upscale_layer(
            original, (placed_at.width, placed_at.height), model, progress,
            cancel_event, "original photo")
        rendered = full_layer.crop((
            original_at.x - placed_at.x, original_at.y - placed_at.y,
            original_at.right - placed_at.x,
            original_at.bottom - placed_at.y))
    else:
        rendered, layers["original"] = render_upscale_layer(
            original, (original_at.width, original_at.height), model,
            progress, cancel_event, "original photo")
    if progress:
        progress("Joining your original photo back at the target size...")
    original_repair = (repair(tuple(known["canvas_size"]),
                              (known_at.width, known_at.height))
                       if known else repair(coordinate, target))
    image, seams["original"] = composite_photo_back(
        image, rendered, original_at, interior_redrawn=qwen,
        repair_px=original_repair, seam_scale=seam_scale,
        redraw_allowed=manifest["seam"].get("original_redraw_allowed", True),
        cancel_event=cancel_event)
    _check_cancelled(cancel_event)
    return image, {"layers": layers, "seams": seams,
                   "coordinate_size": list(coordinate),
                   "native_original": asdict(native_original),
                   "generation_final_original":
                       manifest["placements"]["generation_final_original"],
                   "placement": placement_record,
                   "target_original": asdict(original_at),
                   "target_placed": asdict(placed_at) if placed_at else None,
                   "target_known": asdict(known_at) if known_at else None,
                   "original_oriented_size": list(original.size),
                   "generated_edges": True,
                   "seam_scale": seam_scale}

def _require_pack_file(pack_key, filename, cfg=None):
    """(comfy, status); status is None when the ComfyUI folder is
    unknown, so a guess never locks the user out of a ComfyUI tool."""
    comfy = _comfy_dir(cfg=cfg)
    if not comfy or not comfy.is_dir():
        return comfy, None
    spec = next(s for s in MODEL_PACKS[pack_key]["files"]
                if s["name"] == filename)
    return comfy, _file_status(comfy, spec)


def require_upscale_model(key=None, cfg=None):
    model = upscale_model_def(key)
    _, status = _require_pack_file("ai_upscale", model["file"], cfg)
    if status is not None and not status["installed"]:
        raise ValueError(
            f'"{UPSCALE_INSTALLER_TOGGLE}" is not installed '
            f"({model['file']} is {status['state']} in ComfyUI "
            f"models/upscale_models), so AI upscale cannot run. "
            f'Download "{UPSCALE_INSTALLER_TOGGLE}" in Models, or run '
            f"PanGen-Setup-2.0.exe again and turn on "
            f'"{UPSCALE_INSTALLER_TOGGLE}".')
    return model


def require_background_model(cfg=None):
    """The BiRefNet file on disk.  Unlike a ComfyUI tool this runs in
    this process, so an unknown ComfyUI folder is a real refusal."""
    comfy, status = _require_pack_file(
        "ai_background_removal", BACKGROUND_MODEL_FILE, cfg)
    if status is None:
        raise ValueError(
            "install.json does not point at a ComfyUI folder this app "
            f'can see, so the "{BACKGROUND_INSTALLER_TOGGLE}" model '
            "cannot be found. Run PanGen-Setup-2.0.exe first.")
    if not status["installed"]:
        raise ValueError(
            f'"{BACKGROUND_INSTALLER_TOGGLE}" is not installed '
            f"({BACKGROUND_MODEL_FILE} is {status['state']} in ComfyUI "
            f"models/{BACKGROUND_MODEL_FOLDER}), so the AI cutout "
            f'cannot run. Download "{BACKGROUND_INSTALLER_TOGGLE}" in '
            "Models (about 224 MB, plus the CPU onnxruntime package), "
            "or run PanGen-Setup-2.0.exe again and turn on "
            f'"{BACKGROUND_INSTALLER_TOGGLE}". The solid-background '
            "flood fill works without it.")
    return Path(status["path"])


def _installed_background_model(cfg=None):
    """The installed BiRefNet file, or None -- never a refusal.

    Cut out a logo checks this before Klein runs: a missing or partial
    pack is a disclosed key-cleanup / flood-fill fallback in the route
    note and the result, not a failure discovered after a GPU pass.
    The same catalog status Models uses decides, so a still-downloading
    file is not a model here either.
    """
    _comfy, status = _require_pack_file(
        "ai_background_removal", BACKGROUND_MODEL_FILE, cfg)
    if status is None or not status["installed"]:
        return None
    return Path(status["path"])


def _numpy():
    try:
        import numpy
    except ImportError as exc:
        raise RuntimeError(
            "numpy is not in this app's Python, so the AI cutout cannot "
            "run. It normally ships with ComfyUI's Python; reinstalling "
            f'"{BACKGROUND_INSTALLER_TOGGLE}" in Models pip-installs '
            "onnxruntime, which brings numpy with it.") from exc
    return numpy


def birefnet_preprocess(image):
    """The author's recipe: squish to 1024x1024 bilinear (aspect not
    kept, on purpose), /255, ImageNet mean/std, NCHW float32."""
    np = _numpy()
    rgb, _ = flatten_on_white(image)
    squished = rgb.resize((1024, 1024), Image.BILINEAR)
    array = np.asarray(squished).astype(np.float32) / 255.0
    mean = np.array([0.485, 0.456, 0.406], dtype=np.float32)
    std = np.array([0.229, 0.224, 0.225], dtype=np.float32)
    array = (array - mean) / std
    return np.ascontiguousarray(array.transpose(2, 0, 1)[None],
                                dtype=np.float32)


def birefnet_matte(output, size):
    """Model output to an L matte at the original size.  Logits or an
    already-sigmoid matte are told apart by range."""
    np = _numpy()
    array = np.asarray(output, dtype=np.float32).squeeze()
    if array.ndim != 2:
        raise RuntimeError(f"BiRefNet returned shape {array.shape}, not "
                           "a single matte.")
    if float(array.min()) < 0.0 or float(array.max()) > 1.0:
        array = 1.0 / (1.0 + np.exp(-np.clip(array, -30.0, 30.0)))
    matte = Image.fromarray(
        np.round(np.clip(array, 0.0, 1.0) * 255).astype(np.uint8), "L")
    return matte if matte.size == tuple(size) else matte.resize(
        tuple(size), Image.BILINEAR)


_BIREFNET_SESSIONS = {}
_BIREFNET_LOCK = threading.Lock()


def _birefnet_session(path):
    """Cached CPU ONNX session, so a 50-photo batch loads 224 MB once."""
    path = Path(path)
    key = (str(path), path.stat().st_mtime, path.stat().st_size)
    with _BIREFNET_LOCK:
        if key in _BIREFNET_SESSIONS:
            return _BIREFNET_SESSIONS[key]
        try:
            import importlib
            importlib.invalidate_caches()  # a just-pip-installed package
            import onnxruntime
        except ImportError as exc:
            raise RuntimeError(
                "onnxruntime (CPU) is not in this app's Python, so the "
                f'AI cutout cannot run. Download "{BACKGROUND_INSTALLER_TOGGLE}" '
                "in Models and it pip-installs onnxruntime for you, or "
                f"run: {sys.executable} -s -m pip install onnxruntime"
            ) from exc
        session = onnxruntime.InferenceSession(
            str(path), providers=["CPUExecutionProvider"])
        _BIREFNET_SESSIONS.clear()
        _BIREFNET_SESSIONS[key] = session
        return session


def remove_background_ai(image, session=None, model_path=None):
    """Original RGB untouched, alpha = matte x any alpha already there."""
    if session is None:
        session = _birefnet_session(model_path or require_background_model())
    try:
        input_name = session.get_inputs()[0].name
    except Exception:
        input_name = "input"
    outputs = session.run(None, {input_name: birefnet_preprocess(image)})
    matte = birefnet_matte(outputs[0] if isinstance(outputs, (list, tuple))
                           else outputs, image.size)
    result = image.convert("RGBA")
    result.putalpha(ImageChops.multiply(result.getchannel("A"), matte))
    return result


def wallpaper_steps(supplied=None, engine="flux"):
    """Blank steps means auto: Qwen 25, FLUX Fill 28, Krea 2 8.  Klein
    9B is fixed at 4 in its own branch below and in its worker."""
    if supplied is None or (isinstance(supplied, str)
                            and not supplied.strip()):
        if engine == "qwen":
            return 25
        if engine == "klein9b":
            return 4
        if engine == "krea2":
            return 8
        if engine == "full_frame":
            return 25
        if engine == "ideogram":
            return 12
        if engine == "moss":
            return 8
        return 28
    if isinstance(supplied, bool):
        raise ValueError("Steps must be a whole number, or blank for auto.")
    try:
        if isinstance(supplied, float) and not supplied.is_integer():
            raise ValueError
        steps = int(str(supplied).strip(), 10) if isinstance(supplied, str) else int(supplied)
    except (TypeError, ValueError, OverflowError):
        raise ValueError("Steps must be a whole number, or blank for auto.") from None
    return max(10, min(60, steps))


def _job_worker(job_id, payload):
    try:
        original_bytes = _payload_bytes(payload, "Extend")
        source, flattened = flatten_on_white(
            _decode_image_bytes(original_bytes, "Extend"))
        preset_key = payload.get("preset", "iphone")
        if preset_key not in PRESETS:
            raise ValueError("Unknown preset or resolution mode")
        # An explicit engine with no model named means that
        # engine's default model (2.1.0) -- never the other
        # engine's default, which would run the wrong engine and
        # label it as the chosen one.  resolve_wallpaper_model
        # then refuses cleanly if that pack is not installed.
        requested_model = payload.get("model") or None
        if requested_model is None and payload.get("engine") in (
                "qwen", "flux_fill", "klein9b", "krea2", "full_frame",
                "ideogram", "moss"):
            requested_model = default_model_key_for_engine(
                payload["engine"])
        model = resolve_wallpaper_model(requested_model)
        if not installed_modes()["wallpaper"] and model.get("installed") is not True:
            raise ValueError(
                f'"{model["installer_toggle"]}" is not installed, so '
                f'Make wallpaper cannot run. Download '
                f'"{model["installer_toggle"]}" in Models, or run '
                f'PanGen-Setup-2.0.exe again and turn it on there.')
        mode_key = resolve_mode_key(
            preset_key, payload.get("resolution") or payload.get("mode"),
            engine=model.get("engine", "flux"))
        attempts = max(1, min(6, int(payload.get("attempts", 1))))
        steps = wallpaper_steps(payload.get("steps"), model.get("engine"))
        guidance = max(1.0, min(60.0, float(payload.get("guidance") or 30)))
        seed = _parse_seed(payload.get("seed"))
        raw_prompt = payload.get("prompt") or ""
        if not isinstance(raw_prompt, str):
            raise ValueError("Prompt must be text.")
        cancel_event = CANCEL_EVENTS.get(job_id)
        tracker = ProgressTracker(job_id, attempts)
        # Auto-describe (2.2.0): an empty prompt box is captioned
        # locally and the caption becomes the job's prompt BEFORE
        # every engine's own prompt handling below, so each engine
        # consumes it exactly like typed text -- the default Qwen
        # route included (its Scene: slot takes the caption whole).
        # A typed prompt is never captioned over.  The caption also
        # replaces the payload's prompt, so History records it as
        # the prompt that ran and a rerun puts it back in the box
        # to read, edit and rerun like any prompt.
        auto_caption = None
        auto_note = None
        if not raw_prompt.strip() and _auto_describe_enabled():
            auto_caption, auto_note = auto_describe(
                source, tracker.update, cancel_event)
            if auto_caption:
                raw_prompt = auto_caption
                payload["prompt"] = auto_caption
        prompt = wallpaper_prompt(raw_prompt)
        auto_fallback = bool(payload.get("auto_fallback", True))
        ultrawide_7680 = bool(payload.get("ultrawide_7680", False))
        if model.get("engine") == "qwen":
            # The route decides the words; OOM Safe below reuses this
            # exact prompt and model, never a different route.
            prompt = qwen_prompt_for_variant(raw_prompt, _qwen_variant(model))
        if model.get("engine") == "ideogram":
            # An instruction to the editor, exactly as written; a
            # blank prompt gets the route's own default.
            prompt = raw_prompt.strip() or IDEOGRAM_DEFAULT_PROMPT
        if model.get("engine") == "moss":
            # AnyPaint's prompt describes the complete desired
            # output; blank gets a plain whole-scene default.
            prompt = raw_prompt.strip() or MOSS_DEFAULT_PROMPT
        if model.get("engine") == "full_frame":
            # The Edit route takes the user's words as the scene
            # instruction, exactly as written; a blank prompt gets
            # the route's own built-in default, never another
            # engine's prompt handling.
            prompt = raw_prompt.strip() or FULL_FRAME_DEFAULT_PROMPT
        out_dir = require_output_folder()  # one snapshot for the whole job
        results = []
        actual_mode = mode_key
        state_out = {}
        # The composer's Placement choice (2.0.4): top-level payload
        # keys, normalised here once; an absent or unrecognised value
        # is whole-photo placement, exactly as before it existed.
        placement_spec = normalize_placement_spec({
            "mode": payload.get("placement"),
            "offset": payload.get("placement_offset", 0.5)})
        def _generate(mode, this_seed):
            state_out.clear()
            if (model.get("engine") == "qwen"
                    and model.get("qwen_route") == "single_pass"):
                # 2.2.15 trial: one whole-frame pass, never the
                # staging loop; staged defs never carry the field,
                # so they can never land here (pinned both ways).
                return generate_qwen_single_one(
                    source, preset_key, mode, prompt, this_seed, steps,
                    ultrawide_7680, tracker.update, model=model,
                    cancel_event=cancel_event, state_out=state_out,
                    placement_spec=placement_spec)
            if model.get("engine") == "qwen":
                return generate_qwen_one(
                    source, preset_key, mode, prompt, this_seed, steps,
                    ultrawide_7680, tracker.update, model=model,
                    cancel_event=cancel_event, state_out=state_out,
                    placement_spec=placement_spec)
            if model.get("engine") == "klein9b":
                return generate_klein9b_one(
                    source, preset_key, mode, prompt, this_seed, steps,
                    guidance, ultrawide_7680, tracker.update, model=model,
                    cancel_event=cancel_event, state_out=state_out,
                    placement_spec=placement_spec)
            if model.get("engine") == "krea2":
                return generate_krea2_one(
                    source, preset_key, mode, prompt, this_seed, steps,
                    guidance, ultrawide_7680, tracker.update, model=model,
                    cancel_event=cancel_event, state_out=state_out,
                    placement_spec=placement_spec)
            if model.get("engine") == "ideogram":
                return generate_ideogram_one(
                    source, preset_key, mode, prompt, this_seed, steps,
                    guidance, ultrawide_7680, tracker.update, model=model,
                    cancel_event=cancel_event, state_out=state_out,
                    placement_spec=placement_spec)
            if model.get("engine") == "moss":
                return generate_moss_one(
                    source, preset_key, mode, prompt, this_seed, steps,
                    guidance, ultrawide_7680, tracker.update, model=model,
                    cancel_event=cancel_event, state_out=state_out,
                    placement_spec=placement_spec)
            if model.get("engine") == "full_frame":
                return generate_fullframe_one(
                    source, preset_key, mode, prompt, this_seed, steps,
                    guidance, ultrawide_7680, tracker.update, model=model,
                    cancel_event=cancel_event, state_out=state_out,
                    placement_spec=placement_spec)
            return generate_fill_one(
                source, preset_key, mode, prompt, this_seed, steps,
                guidance, ultrawide_7680, tracker.update, model=model,
                cancel_event=cancel_event, state_out=state_out,
                placement_spec=placement_spec)
        for attempt in range(attempts):
            this_seed = _seed_offset(seed, attempt)
            if cancel_event is not None and cancel_event.is_set():
                raise GenerationCancelled("Cancelled.")
            tracker.update(
                f"Candidate {attempt + 1} of {attempts}, seed {this_seed}, "
                f"{model['label']}...",
                {"candidate": attempt + 1, "phase": "starting"})
            try:
                image, info = _generate(actual_mode, this_seed)
            except GenerationCancelled:
                raise
            except Exception as exc:
                if (is_oom(exc) and model.get("engine") == "qwen"
                        and _qwen_variant(model) == "v1"):
                    # Standard already IS the ~1 MP Safe canvas for v1;
                    # an identical retry would only OOM again slowly.
                    raise ComfyError(
                        "The Qwen v1 test ran out of VRAM on its roughly "
                        "1 MP safe canvas (Standard and Safe are the same "
                        "canvas there), so PanGen did not retry the "
                        "identical pass. Close other GPU programs, or "
                        "use a Qwen v2 route in Safe mode.") from exc
                if auto_fallback and actual_mode != "safe" and is_oom(exc):
                    actual_mode = "safe"
                    tracker.restart_candidate()
                    tracker.update(
                        f"{model['label']} ran out of VRAM. Retrying once "
                        "in Safe mode on the same route; the result will "
                        "be labelled with the resolution actually generated.",
                        {"model_key": model.get("key"),
                         "qwen_variant": model.get("qwen_variant")})
                    image, info = _generate(actual_mode, this_seed)
                    info["oom_fallback_from"] = mode_key
                else:
                    raise
            _check_cancelled(cancel_event)
            token = (model.get("filename_token") or
                     WALLPAPER_MODEL_DEFS.get(model.get("key"), {}).get(
                         "filename_token"))
            parts = ([preset_key, token, actual_mode]
                     if model.get("engine") in ("qwen", "klein9b", "krea2", "full_frame") and token
                     else [preset_key, actual_mode])
            name = make_output_name(parts, this_seed,
                                    payload.get("source_name", ""),
                                    output_dir=out_dir, data_dir=APP_DATA_DIR)
            path = out_dir / name
            result_id = _new_result_id()
            save_output_png(image, path, result_id=result_id)
            info.update({"file": name, "kind": "extend", "output": preset_key,
                         "engine": info.get("engine") or (
                             "qwen" if model.get("engine") == "qwen"
                             else model.get("engine")),
                         "seed": this_seed, "steps": steps,
                         "guidance": guidance, "prompt": prompt,
                         # The kept attempt's exact words: a repetition
                         # retry may have added the measured-plain
                         # scene, and the sidecar must not claim the
                         # first attempt's prompt made this frame.
                         "prompt_sent": info.get("prompt_sent", prompt),
                         "prompt_route": info.get(
                             "prompt_route", model.get("prompt_route")),
                         # Auto-describe provenance (2.2.0): the
                         # flag labels the caption everywhere the
                         # prompt is shown; the note is set only
                         # when a caption was attempted or expected
                         # and could not be produced.
                         "prompt_auto_described": auto_caption is not None,
                         "auto_describe_note": auto_note,
                         "model_label": info.get("model_label", model.get("label")),
                         "passes": info.get("passes", info.get("outpaint_passes")),
                         "input_transparency_flattened_on_white": flattened,
                         "source_name": payload.get("source_name") or None,
                         "result_id": result_id,
                         "output_pixel_sha256": _pixel_sha256(image)})
            try:
                _store_wallpaper_state(
                    dict(state_out), info, original_bytes, result_id,
                    source_name=payload.get("source_name") or None,
                    flattened=flattened)
                info["generation_id"] = result_id
                info["wallpaper_state"] = "stored"
            except Exception as exc:
                # Never lose a finished generation to its bookkeeping.
                info["generation_id"] = None
                info["wallpaper_state"] = "missing"
                info["wallpaper_state_error"] = (
                    f"The wallpaper is saved, but its full-resolution "
                    f"upscale data could not be stored ({exc}), so a later "
                    f"upscale will use the finished pixels only.")
            _write_sidecar(out_dir / (name + ".json"), info)
            _record_history_quietly(info, payload)
            results.append(info)
            _set_job(job_id, results=results)
        tracker.finish(
            "Done. The whole picture was regenerated by the "
            "Full-frame engine -- the photo was repainted, not "
            "composited back."
            if model.get("engine") == "full_frame" else
            "Done. The real photo was composited back over its "
            "exact rectangle.")
        _set_job(job_id, status="done")
    except GenerationCancelled:
        _set_job(job_id, status="cancelled",
                 message="Cancelled. ComfyUI was told to interrupt; finished candidates, if any, are kept below.")
    except Exception as exc:  # shown in the local UI, not swallowed
        _set_job(job_id, status="error", message=str(exc))


def _klein_worker(job_id,payload,kind):
    # Create runs here too (2.0): Klein, or Qwen text-to-image
    # when picked/defaulted -- one worker so attempts, seeds, OOM
    # Safe retry, exact final sizing and History behave identically
    # whichever model made the picture.  The legacy Logo/General
    # endpoints are Klein-only, exactly as before.
    try:
        create_model=None; create_plan=None
        if kind=="create" and payload.get("output"):
            create_model=resolve_create_model(
                _payload_edit_model(payload,"create_model"))
            if create_model["key"]=="qwen_edit":
                require_qwen_edit_nodes()
        else:
            require_klein()
        qwen_create=bool(create_model and create_model["key"]=="qwen_edit")
        attempts=max(1,min(8,int(payload.get("attempts",4 if kind=="logo" else 1))))
        # Klein is distilled: Create is fixed at 4 steps; Qwen Create
        # is the official base template's 25.  The legacy
        # Logo/General endpoints keep their old 1-8 override.
        steps=(25 if qwen_create else 4) if kind=="create" else max(1,min(8,int(payload.get("steps") or 4)))
        seed=_parse_seed(payload.get("seed"))
        resolution=(payload.get("resolution") or "standard").lower()
        plan=None; final_size=None
        if kind=="logo":
            shape=payload.get("shape","wide"); sizes=LOGO_SIZES[ACTIVE_PROFILE]
            if shape not in sizes: raise ValueError("Unknown logo shape")
            prompt=logo_prompt(payload.get("text",""),payload.get("theme",""),
                payload.get("style","retro_pinball"),payload.get("colours",""),payload.get("background","white"))
            standard,safe=sizes[shape]
            size,mode=(safe,"safe") if resolution=="safe" else (standard,"standard")
        elif payload.get("output"):
            # Qwen: the prompt exactly as typed, no style suffix and
            # no wrapper.  Klein keeps its legacy style handling.
            raw_prompt=payload.get("prompt","")
            if not isinstance(raw_prompt,str) or not raw_prompt.strip():
                raise ValueError("Enter a prompt first")
            prompt=raw_prompt if qwen_create else general_prompt(
                raw_prompt,payload.get("style","none"))
            create_plan=create_model_plan(
                payload["output"],create_model["key"],resolution=resolution)
            plan=create_plan
            shape=plan["output"]; size=tuple(plan["native"])
            safe=tuple(plan["safe_native"])
            standard=size; mode=plan["mode"]
            final_size=(tuple(plan["final"])
                        if plan["kind"]=="fixed" else None)
        else:
            shape=payload.get("shape","square"); sizes=GENERAL_SIZES[ACTIVE_PROFILE]
            if shape not in sizes: raise ValueError("Unknown aspect preset")
            prompt=general_prompt(payload.get("prompt",""),payload.get("style","none"))
            standard,safe=sizes[shape]
            size,mode=(safe,"safe") if resolution=="safe" else (standard,"standard")
        cancel_event=CANCEL_EVENTS.get(job_id); tracker=ProgressTracker(job_id,attempts)
        out_dir=require_output_folder(); results=[]
        for attempt in range(attempts):
            this_seed=seed+attempt; fallback=False
            if cancel_event is not None and cancel_event.is_set(): raise GenerationCancelled("Cancelled.")
            state={"candidate":attempt+1,"passes_total":1,"pass_current":1,"step":0,
                   "steps":steps,"phase":"generating","step_progress":False}
            label=(f"{kind.title()} candidate {attempt+1} of {attempts}, seed {this_seed}, "
                   f"native {size[0]}x{size[1]}"
                   +(f", final file {final_size[0]}x{final_size[1]}" if final_size else "")+". ")
            tracker.update(label+"Starting...",dict(state))
            def _step(value,maximum,state=state,label=label):
                state.update(step=value,steps=maximum,step_progress=True)
                tracker.update(label+f"Step {value} of {maximum}.",dict(state))
            def _run():
                workflow=(build_qwen_create_workflow(
                              prompt,this_seed,size,steps)
                          if qwen_create else
                          build_klein_workflow(prompt,this_seed,steps,size,prefix=kind))
                return run_comfy(workflow,
                    lambda m:tracker.update(label+m,dict(state)),
                    on_step=_step,cancel_event=cancel_event,on_feed=feed_callback(state))
            try:
                image=_run()
            except GenerationCancelled:
                raise
            except Exception as exc:
                if not (is_oom(exc) and size!=safe): raise
                size,mode,fallback=safe,"safe",True
                tracker.restart_candidate(); state.update(step=0,step_progress=False,passes_total=1,pass_current=1)
                tracker.update(f"Ran out of VRAM. Retrying in Safe {size[0]}x{size[1]}...",dict(state))
                image=_run()
            tracker.update(label+"Finished.",dict(state,step=state["steps"],pass_completed=1))
            native_size=image.size
            if final_size and image.size!=final_size:
                image=image.resize(final_size,Image.LANCZOS)
            name=make_output_name([kind,shape,mode]+(["qwen"] if qwen_create else []),this_seed,payload.get("source_name",""),output_dir=out_dir,data_dir=APP_DATA_DIR)
            result_id=_new_result_id(); save_output_png(image, out_dir/name, result_id=result_id)
            info={"file":name,"kind":kind,"shape":shape,"output":shape,"mode":mode,"seed":this_seed,"steps":steps,
                  "cfg":1.0,"prompt":prompt,"hardware_profile":ACTIVE_PROFILE,
                  "model_file":(QWEN_FILES["unet"] if qwen_create else KLEIN_FILES["unet"]),
                  "model":("Qwen-Image 2.1 base INT8 text-to-image (Qwen Research License: non-commercial use only)"
                           if qwen_create else
                           "FLUX.2 Klein 4B distilled FP8 (Apache 2.0)"),
                  "native_generation_resolution":list(native_size),"final_file_resolution":list(image.size),
                  "vector_output":False,"source_name":payload.get("source_name") or None}
            if kind=="create" and create_model is not None:
                info.update({"create_model_key":create_model["key"],
                             "create_model_label":create_model["label"],
                             "create_plan":create_plan,
                             "prompt_sent":prompt})
            if plan and plan["kind"]=="fixed":
                info["final_sizing"]="Lanczos resize from the disclosed native generation; not native generation at the final size and not an AI upscale"
            if fallback: info["oom_fallback_from"]=list(standard)
            if kind=="logo":
                info["exact_text_requested"]=payload.get("text","")
                info["text_caveat"]="AI text can misspell; check spelling. Raster PNG, not vector."
            if payload.get("transparent"):
                tname=name[:-4]+"-transparent.png"
                cutout,key=make_transparent_background(image)
                save_output_png(cutout, out_dir/tname)
                info["transparent_file"]=tname
                info["transparency"]=((f"{key['label']} cleanup: Klein painted a {key['kind']} screen instead of transparency, so it was keyed out with its outline; the original PNG is kept")
                    if key else "best-effort flood fill from a plain solid background only; Klein output itself is opaque and the original PNG is kept")
            _write_sidecar(out_dir/(name+".json"),info)
            _record_history_quietly(info,payload)
            results.append(info); _set_job(job_id,results=results)
        tracker.finish("Done. Check logo spelling letter by letter." if kind=="logo" else "Done.")
        _set_job(job_id,status="done")
    except GenerationCancelled:
        _set_job(job_id,status="cancelled",message="Cancelled. ComfyUI was told to interrupt; finished candidates, if any, are kept below.")
    except Exception as exc:
        _set_job(job_id,status="error",message=str(exc))



def _edit_worker(job_id, payload):
    try:
        model = resolve_edit_model(_payload_edit_model(payload, "edit_model"),
                                   "edit")
        qwen = model["key"] == "qwen_edit"
        short = "Qwen" if qwen else "Klein"
        prompt = payload.get("prompt")
        if prompt is None:
            prompt = ""
        if not isinstance(prompt, str):
            raise ValueError("The edit instruction must be text.")
        if not prompt.strip():
            raise ValueError("Describe the edit first.")
        # Verbatim from here: no wrapper, no preservation suffix, not
        # even a strip -- what was typed is what the model is asked.
        opened = _payload_image(payload, "Edit")
        original_size = opened.size
        source, flattened = flatten_on_white(opened)
        plan = edit_model_plan(model["key"], "edit", ACTIVE_PROFILE,
                               payload.get("resolution"), original_size)
        attempts = max(1, min(6, int(payload.get("attempts", 1))))
        seed = _parse_seed(payload.get("seed"))
        cancel_event = CANCEL_EVENTS.get(job_id)
        _check_cancelled(cancel_event)
        if qwen:
            require_qwen_edit_nodes()
        tracker = ProgressTracker(job_id, attempts)
        out_dir = require_output_folder()  # one snapshot for the whole job
        name_in = upload_image(
            source, f"{'qwen' if qwen else 'klein'}_edit_"
                    f"{uuid.uuid4().hex[:12]}.png")
        results = []
        for attempt in range(attempts):
            this_seed = _seed_offset(seed, attempt)
            fallback = False
            fallback_from = None
            _check_cancelled(cancel_event)
            state = {"candidate": attempt + 1, "passes_total": 1,
                     "pass_current": 1, "step": 0, "steps": plan["steps"],
                     "phase": "generating", "step_progress": False}

            def make_label():
                estimate = plan["native_estimate"]
                size_text = (f"{plan['resolution']} budget, about "
                             f"{plan['megapixels']:g} MP" if qwen else
                             f"{plan['megapixels']:g} MP")
                return (f"Edit candidate {attempt + 1} of {attempts}, seed "
                        f"{this_seed}, {short} "
                        + ("instruction edit" if qwen else "reference edit")
                        + f" at {size_text} (native about "
                        f"{estimate[0]}x{estimate[1]}), final file "
                        f"{original_size[0]}x{original_size[1]} exact. "
                        + ("Transparent input was flattened onto white. "
                           if flattened else ""))

            label = make_label()
            tracker.update(label + "Starting...", dict(state))

            def _step(value, maximum, state=state):
                state.update(step=value, steps=maximum, step_progress=True)
                tracker.update(label + f"Step {value} of {maximum}.",
                               dict(state))

            def _run():
                workflow = (build_qwen_edit_workflow(
                                name_in, prompt, this_seed, plan["resolution"],
                                plan["steps"]) if qwen else
                            build_klein_edit_workflow(
                                name_in, prompt, this_seed,
                                megapixels=plan["megapixels"]))
                return run_comfy(
                    workflow,
                    lambda m: tracker.update(label + m, dict(state)),
                    on_step=_step, cancel_event=cancel_event,
                    on_feed=feed_callback(state))

            try:
                image = _run()
            except GenerationCancelled:
                raise
            except Exception as exc:
                if not (is_oom(exc) and plan["mode"] == "standard"):
                    raise
                fallback_from = (f"{plan['budget_resolution']} budget "
                                 f"(about {plan['megapixels']:g} MP)"
                                 if qwen else "1.0 MP")
                # Same seed, same model, Safe once; every remaining
                # candidate stays Safe and a Safe OOM is the answer.
                plan = edit_model_plan(model["key"], "edit", ACTIVE_PROFILE,
                                       "safe", original_size,
                                       validate=False)
                fallback = True
                label = make_label()
                tracker.restart_candidate()
                state.update(step=0, steps=plan["steps"],
                             step_progress=False, passes_total=1,
                             pass_current=1)
                tracker.update(
                    "Ran out of VRAM. Retrying once at "
                    + (f"the {plan['resolution']} Safe budget" if qwen
                       else "0.6 MP")
                    + "; the result will be labelled with the size "
                      "actually generated.", dict(state))
                image = _run()
            _check_cancelled(cancel_event)
            tracker.update(label + "Finished.",
                           dict(state, step=state["steps"], pass_completed=1))
            native_size = image.size  # actual, never the estimate
            if image.size != original_size:
                image = image.resize(original_size, Image.LANCZOS)
            mode = plan["mode"]
            name = make_output_name(["edit", mode], this_seed,
                                    payload.get("source_name", ""),
                                    output_dir=out_dir, data_dir=APP_DATA_DIR)
            _check_cancelled(cancel_event)  # never save a cancelled edit
            result_id = _new_result_id()
            save_output_png(image, out_dir / name, result_id=result_id)
            info = {
                "file": name, "kind": "edit", "output": "original",
                "mode": mode, "seed": this_seed, "steps": plan["steps"],
                "cfg": 1.0, "prompt": prompt,
                "hardware_profile": ACTIVE_PROFILE,
                "edit_model_key": model["key"],
                "edit_model_label": model["label"], "edit_plan": dict(plan),
                "model_key": None,
                "model_file": (QWEN_FILES["unet"] if qwen
                               else KLEIN_FILES["unet"]),
                "model_files": model["files"],
                "model": ("Qwen-Image 2.1 INT8 base instruction edit "
                          "(Qwen Research License, non-commercial)"
                          if qwen else
                          "FLUX.2 Klein 4B distilled FP8 (Apache 2.0)"),
                "method": ("official core ComfyUI Qwen-Image 2.1 base "
                           "Image Edit graph, prompt verbatim, no LoRA; "
                           "the whole frame is regenerated from the "
                           "reference" if qwen else
                           "official ComfyUI Klein ReferenceLatent image "
                           "edit; the whole frame is regenerated from "
                           "the reference"),
                "megapixels": plan["megapixels"],
                "resolution": plan["resolution"],
                "budget_resolution": plan["budget_resolution"],
                "grid": plan["grid"],
                "native_generation_resolution": list(native_size),
                "final_file_resolution": list(image.size),
                "original_size": list(original_size),
                "final_sizing": "Lanczos back to the exact original size; "
                                "native generation was about "
                                f"{plan['megapixels']:g} MP",
                "input_transparency_flattened_on_white": flattened,
                "caveat": "Faces, exact text, spelling, colours, and "
                          "untouched details can drift because the whole "
                          "frame is regenerated. Output is opaque. "
                          "Check at zoom and proofread logos letter by "
                          "letter.",
                "vector_output": False,
                "source_name": payload.get("source_name") or None,
            }
            if fallback:
                info["oom_fallback_from"] = fallback_from
            if payload.get("transparent"):
                tname = name[:-4] + "-transparent.png"
                cutout, key = make_transparent_background(image)
                save_output_png(cutout, out_dir / tname)
                info["transparent_file"] = tname
                info["transparency"] = (
                    f"{key['label']} cleanup: the edit model painted a "
                    f"{key['kind']} screen instead of transparency, so "
                    "it was keyed out with its outline; the original PNG "
                    "is kept" if key else
                    "best-effort flood fill from a plain solid background "
                    "only; the edit itself is opaque and the original "
                    "PNG is kept")
            _write_sidecar(out_dir / (name + ".json"), info)
            _record_history_quietly(info, payload)
            results.append(info)
            _set_job(job_id, results=results)
        tracker.finish(f"Done. {short} regenerated the whole frame, so "
                       "check text, colours, and details you wanted kept.")
        _set_job(job_id, status="done")
    except GenerationCancelled:
        _set_job(job_id, status="cancelled",
                 message="Cancelled. ComfyUI was told to interrupt; finished candidates, if any, are kept below.")
    except Exception as exc:
        _set_job(job_id, status="error", message=str(exc))


def _mask_worker(job_id, payload):
    try:
        prompt = (payload.get("prompt") or "").strip()
        if not prompt:
            raise ValueError("Describe what should be in the painted "
                             "area first.")
        if not payload.get("mask_base64"):
            raise ValueError("Paint the area to change first.")
        opened = _payload_image(payload, "Paint area")
        original_size = opened.size
        source, flattened = flatten_on_white(opened)
        # The composite keeps the real original, alpha included; only
        # the model's copy is flattened onto white.
        original = opened.convert("RGBA") if flattened else source
        mask = _payload_image(payload, "painted mask", field="mask_base64")
        model = resolve_mask_model(payload.get("model") or None)
        resolution = (payload.get("resolution") or "standard").lower()
        mode = "safe" if resolution == "safe" else "standard"
        generation = mask_generation_size(original_size, resolution=mode)
        feather = payload.get("mask_feather")
        feather = MASK_DEFAULT_FEATHER if feather in (None, "") else \
            max(0.0, min(16.0, float(feather)))
        feathered = prepare_mask(mask, original_size, generation, feather)
        attempts = max(1, min(6, int(payload.get("attempts", 1))))
        steps = wallpaper_steps(payload.get("steps"), "flux")
        guidance = max(1.0, min(60.0, float(payload.get("guidance") or 30)))
        seed = _parse_seed(payload.get("seed"))
        cancel_event = CANCEL_EVENTS.get(job_id)
        tracker = ProgressTracker(job_id, attempts)
        out_dir = require_output_folder()  # one snapshot for the whole job
        token = uuid.uuid4().hex[:12]
        name_in = upload_image(source.resize(generation, Image.LANCZOS),
                               f"mask_edit_{token}.png")
        mask_in = upload_image(feathered.convert("RGB"),
                               f"mask_edit_mask_{token}.png")
        results = []
        for attempt in range(attempts):
            this_seed = _seed_offset(seed, attempt)
            if cancel_event is not None and cancel_event.is_set():
                raise GenerationCancelled("Cancelled.")
            state = {"candidate": attempt + 1, "passes_total": 1,
                     "pass_current": 1, "step": 0, "steps": steps,
                     "phase": "generating", "step_progress": False}
            label = (f"Masked edit candidate {attempt + 1} of {attempts}, "
                     f"seed {this_seed}, {model['label']}, native "
                     f"{generation[0]}x{generation[1]}, final file "
                     f"{original_size[0]}x{original_size[1]} exact. ")
            tracker.update(label + "Starting...", dict(state))
            def _step(value, maximum, state=state, label=label):
                state.update(step=value, steps=maximum, step_progress=True)
                tracker.update(label + f"Step {value} of {maximum}.",
                               dict(state))
            generated = run_comfy(
                build_mask_workflow(name_in, mask_in, prompt, this_seed,
                                    steps, guidance, model=model),
                lambda m: tracker.update(label + m, dict(state)),
                on_step=_step, cancel_event=cancel_event,
                on_feed=feed_callback(state))
            tracker.update(label + "Finished.",
                           dict(state, step=state["steps"], pass_completed=1))
            image = composite_masked_edit(original, generated, feathered)
            name = make_output_name(["mask-edit", mode], this_seed,
                                    payload.get("source_name", ""),
                                    output_dir=out_dir, data_dir=APP_DATA_DIR)
            result_id = _new_result_id()
            save_output_png(image, out_dir / name, result_id=result_id)
            info = {
                "file": name, "kind": "mask_edit", "output": "original",
                "mode": mode, "seed": this_seed, "steps": steps,
                "cfg": 1.0, "guidance": guidance, "prompt": prompt,
                "hardware_profile": ACTIVE_PROFILE,
                "model_file": model["file"], "model": model["label"],
                "model_key": model["key"],
                "method": "FLUX.1 Fill LoadImageMask inpainting, "
                          "noise_mask=True, DifferentialDiffusion; the "
                          "same feathered mask composites the original "
                          "back, pixel-exact outside the transition",
                "mask_grow_generation_px": MASK_GROW_PX,
                "mask_feather_generation_px": feather,
                "native_generation_resolution": list(generated.size),
                "planned_generation_resolution": list(generation),
                "final_file_resolution": list(image.size),
                "original_size": list(original_size),
                "model_input_transparency_flattened_on_white": flattened,
                "original_alpha_preserved_outside_mask": flattened,
                "caveat": "Only the painted area, grown and feathered, "
                          "is generated, at the disclosed native size and "
                          "sized back. FLUX Fill wants a description of "
                          "what should be in the area, not an instruction; "
                          "text and faces inside the mask can still come "
                          "out wrong. Judge the seam at zoom.",
                "vector_output": False,
                "source_name": payload.get("source_name") or None,
            }
            _write_sidecar(out_dir / (name + ".json"), info)
            _record_history_quietly(info, payload)
            results.append(info)
            _set_job(job_id, results=results)
        tracker.finish("Done. Outside the feathered mask this is your "
                       "original, pixel-exact; judge the seam at zoom.")
        _set_job(job_id, status="done")
    except GenerationCancelled:
        _set_job(job_id, status="cancelled",
                 message="Cancelled. ComfyUI was told to interrupt; finished candidates, if any, are kept below.")
    except Exception as exc:
        _set_job(job_id, status="error", message=str(exc))


def _tool_tracker(job_id, phase, message):
    """One indeterminate pass: phase and elapsed are real, a percent
    would not be."""
    tracker = ProgressTracker(job_id, 1)
    state = {"candidate": 1, "passes_total": 1, "pass_current": 1,
             "step": 0, "phase": phase, "step_progress": False,
             "indeterminate": True}
    tracker.update(message, dict(state))
    return tracker, state


def _upscale_rgb(rgba, reach=48):
    """The RGB an upscale model may see: visible colours exact, the
    transparent surround filled with the nearest visible colour.

    The model and the area ImageScale after it are 3-channel and the
    alpha is reattached afterwards, so whatever sits under alpha=0
    bleeds into the semi-transparent edge -- garbage bars would tint
    it magenta, plain black or white would halo it.  Extending the
    letter's own colours outward (48px, far past the model's local
    edge and the downscale kernel) leaves the edge the letter's
    colour; farther out is black, and the saved PNG zeroes alpha=0
    anyway.  Breadth-first from the boundary only, so a mostly
    transparent logo costs its edge band, not its whole area."""
    width = rgba.width
    alpha = rgba.getchannel("A")
    known = bytearray(alpha.tobytes().translate(
        bytes(0 if v == 0 else 1 for v in range(256))))
    data = bytearray(_zero_transparent_rgb(rgba).convert("RGB").tobytes())
    # Boundary = visible minus its erosion, found in C, not per pixel.
    solid = alpha.point(lambda v: 255 if v else 0)
    boundary = ImageChops.subtract(solid, solid.filter(ImageFilter.MinFilter(3)))
    queue = deque(m.start() for m in re.finditer(rb"\xff", boundary.tobytes()))
    for _ in range(reach):
        if not queue:
            break
        for _ in range(len(queue)):
            i = queue.popleft()
            x = i % width
            for j in ((i - 1 if x else -1), (i + 1 if x < width - 1 else -1),
                      i - width, i + width):
                if 0 <= j < len(known) and not known[j]:
                    known[j] = 1
                    data[3 * j:3 * j + 3] = data[3 * i:3 * i + 3]
                    queue.append(j)
    return Image.frombytes("RGB", rgba.size, bytes(data))


def _upscale_worker(job_id, payload):
    try:
        raw = _payload_bytes(payload, "Upscale")
        opened = _decode_image_bytes(raw, "Upscale")
        model = require_upscale_model(payload.get("upscale_model"))
        # Always reverify here: a window-supplied ID never authorizes
        # state without the exact size and pixel hash.
        found = identify_upscale_input(raw, opened,
                                       payload.get("source_result_id"))
        state = found["method"] == "wallpaper_state"
        plan = upscale_plan(opened.size, payload.get("upscale_scale", "2"),
                            payload.get("upscale_width"), state=state)
        cancel_event = CANCEL_EVENTS.get(job_id)
        out_dir = require_output_folder()
        label = (f"AI upscale {plan['label']} with {model['label']}, "
                 f"final {plan['final'][0]}x{plan['final'][1]}"
                 + (" from the full-resolution wallpaper layers. "
                    if state else " from the finished pixels. "))
        tracker, phase = _tool_tracker(job_id, "upscaling", label + "Starting...")
        def progress(message):
            phase["phase"] = "upscaling on the GPU (no sampler steps to count)"
            tracker.update(message, dict(phase))
        detail = {}
        alpha = None
        if state:
            image, detail = state_upscale(found["manifest"], plan["final"],
                                          model, progress, cancel_event)
        else:
            rgba = _transparent_rgba(opened)
            alpha = rgba.getchannel("A") if rgba is not None else None
            if alpha is not None and alpha.getextrema()[1] == 0:
                image = Image.new("RGBA", plan["final"], (0, 0, 0, 0))
                detail = {"fully_transparent_shortcut": True}
            else:
                rgb = _upscale_rgb(rgba) if rgba is not None else opened.convert("RGB")
                grayscale = (ImageChops.difference(
                    rgb.getchannel("R"), rgb.getchannel("G")).getextrema() == (0, 0)
                    and ImageChops.difference(
                        rgb.getchannel("G"), rgb.getchannel("B")).getextrema() == (0, 0))
                progress(label + "Upscaling on your GPU...")
                image, tiles = _ai_upscale_pass(rgb, plan["final"], model,
                                                progress, cancel_event, label)
                if grayscale:
                    image = image.convert("L").convert("RGB")
                detail = {"tiles": tiles, "exact_grayscale_preserved": grayscale}
                if alpha is not None:
                    image = image.convert("RGBA")
                    image.putalpha(alpha.resize(plan["final"], Image.LANCZOS))
        _check_cancelled(cancel_event)
        phase["phase"] = "saving"
        tracker.update(label + "Saving...", dict(phase))
        name = make_output_name(
            ["upscale", model["key"],
             f"{plan['final'][0]}x{plan['final'][1]}"], None,
            payload.get("source_name", ""), output_dir=out_dir,
            data_dir=APP_DATA_DIR)
        result_id = _new_result_id()
        save_output_png(image, out_dir / name, result_id=result_id)
        original_note = None
        if state:
            layer = detail["layers"].get("original") or {}
            original_note = {"lanczos": "downscaled once, direct from the "
                             "full-resolution original",
                             "copy": "exact original size",
                             "ai": "AI-enlarged: detail beyond the original "
                             "is model-invented"}.get(layer.get("method"))
        info = {
            "file": name, "kind": "upscale", "output": "upscale",
            "mode": plan["label"], "seed": None, "prompt": "",
            "hardware_profile": ACTIVE_PROFILE,
            "model_file": model["file"], "model": model["label"],
            "model_key": None, "upscale_model": model["key"],
            "licence": model["licence"], "result_id": result_id,
            "output_pixel_sha256": _pixel_sha256(image),
            "upscale_method": found["method"],
            "upscale_reason": found["reason"],
            "parent_result_id": found["result_id"] if state else None,
            "generation_id": found["generation_id"] if state else None,
            "wallpaper_state": "stored" if state else None,
            "method": ("full-resolution wallpaper state: no generated "
                       "edges, so your original photo only, rendered "
                       "from its real source"
                       if state and not detail.get("generated_edges") else
                       "full-resolution wallpaper state: native frame"
                       + (", previous stage" if detail.get("target_known") else "")
                       + " and original photo each rendered from their "
                         "real source (disclosed cascaded 4x model passes "
                         "where a layer needs over 4x, external tiling "
                         "only over the 160 MP pass cap), composited with "
                         "the seam remeasured at the target size"
                       if state else
                       "ComfyUI core UpscaleModelLoader + "
                       "ImageUpscaleWithModel (tiles internally)"
                       + ("" if plan["final"] == plan["native"] else
                          ", then area ImageScale to the exact target")),
            "native_generation_resolution": (detail.get("coordinate_size")
                                             if state else list(plan["native"])),
            "final_file_resolution": list(image.size),
            "original_size": list(opened.size),
            "upscale_factor": plan["factor"],
            "alpha_preserved": alpha is not None,
            "state_detail": detail if state else None,
            "plain_detail": None if state else detail,
            "original_treatment": original_note,
            "caveat": ("The subject comes from your real original photo: "
                       "pixel-exact direct rendering beyond the seam "
                       "feather (the feather band itself is a blend), "
                       "and detail beyond the original size is "
                       "model-invented. The generated area is invented "
                       "detail, not true detail, and cascaded passes can "
                       "look crunchier. The exact target inherits the "
                       "native canvas rounding. Judge faces and text at "
                       "zoom."
                       if state else
                       "A real 4x model pass, never stretched past 4x. "
                       "It invents plausible detail, not true detail, and "
                       "can look waxy or crunchy on faces and text. "
                       "Transparency is Lanczos-sized and reattached, so "
                       "semi-transparent cutout edges can halo slightly. "
                       + found["note"]),
            "vector_output": False,
            "source_name": payload.get("source_name") or None,
        }
        _write_sidecar(out_dir / (name + ".json"), info)
        _record_history_quietly(info, dict(payload, prompt=""))
        _set_job(job_id, results=[info])
        tracker.finish("Done. Your original photo was rendered from its "
                       "full resolution; the generated area is invented "
                       "detail — judge the seam at zoom." if state else
                       "Done. Invented detail, not true detail — judge "
                       "faces and text at zoom.")
        _set_job(job_id, status="done")
    except GenerationCancelled:
        _set_job(job_id, status="cancelled",
                 message="Cancelled. ComfyUI was told to interrupt.")
    except Exception as exc:
        _set_job(job_id, status="error", message=str(exc))

def _cut_out_background(opened, method, cancel_event=None, notify=None,
                        model_path=None):
    """The one Remove background cutout, shared by that tool and stage
    2 of Cut out a logo, so the two can never drift apart.

    A confident key screen outranks everything: the AI matte keeps the
    screen's outline around and between letters and the flood fill
    never reaches a counter, so both would hand back the fringe the
    cleanup exists to remove.  ``method`` is the tool's own "ai" /
    "solid", or "auto" for Cut out a logo: BiRefNet when the preflight
    found it installed, otherwise the solid flood fill, truthfully
    labelled a fallback.  An installed BiRefNet that errors in "auto"
    (a missing onnxruntime, say) also falls back to the flood fill --
    Klein was told to paint one flat colour, the opaque intermediate
    is kept either way, and the error is recorded in the result --
    while the explicit AI tool still surfaces its error plainly.
    ``notify(phase, message)`` is the caller's progress.
    """
    notify = notify or (lambda phase, message: None)
    _check_cancelled(cancel_event)
    key = detect_key_screen(opened)
    _check_cancelled(cancel_event)
    if key:
        notify(f"cleaning up the {key['kind']} screen",
               f"{key['kind'].title()}-screen cleanup: the screen, "
               "its glow and the outline it leaves between and around "
               "the letters are being taken out...")
        image = remove_key_screen(opened, key)
        _check_cancelled(cancel_event)
        return {
            "image": image, "key": key,
            "method_used": f"{key['label']}-cleanup",
            "native": opened.size,
            "model_label": f"{key['kind'].title()}-screen cleanup (automatic)",
            "model_file": None, "birefnet_error": None,
            "detail": (f"confident {key['label']} spotted on the border "
                       f"(median {tuple(key['colour'])}): sure screen "
                       "anywhere in the frame, the tinted glow and soft "
                       "edges unmixed from the nearest letter and local "
                       "screen colours, leftover screen colour clamped "
                       "out, letter interiors untouched"),
            "caveat": (f"Artwork the same colour as the {key['kind']} "
                       "screen, or lettering that colour with no outline "
                       "between it and the screen, goes with the screen "
                       "-- no keyer can tell them apart. Everything "
                       "else keeps its own colours.")}

    def flood(fallback=None, birefnet_error=None):
        notify("flood-filling from the border",
               ("BiRefNet could not run, so the solid-background flood "
                "fill is removing the flat background instead..."
                if birefnet_error else
                "Solid-background flood fill: only background connected "
                "to an edge is removed..."))
        image = _flood_fill_transparent(opened, cancel_event=cancel_event)
        _check_cancelled(cancel_event)
        return {
            "image": image, "key": None,
            "method_used": ("solid-flood-fill-fallback" if fallback
                            else "solid-flood-fill"),
            "native": opened.size,
            "model_label": ("Solid-background flood fill (fallback)"
                            if fallback else "Solid-background flood fill"),
            "model_file": None, "birefnet_error": birefnet_error,
            "detail": ("border-voted solid-background flood fill, "
                       "tolerance 32; enclosed areas stay"
                       + (f"; fallback because {fallback}" if fallback
                          else "")),
            "caveat": ("Best on one flat colour. A busy or gradient "
                       "background, or a subject touching an edge in a "
                       "similar colour, will leak or eat edges.")}

    def ai(path):
        notify("loading BiRefNet (cached after the first photo)",
               "Loading BiRefNet on CPU...")
        session = _birefnet_session(path)
        _check_cancelled(cancel_event)
        notify("running BiRefNet on CPU (no steps to count)",
               "Running BiRefNet on CPU, 1024x1024 matte, "
               "original colours kept...")
        image = remove_background_ai(opened, session=session)
        # One ONNX call cannot be interrupted mid-inference; the
        # cancel lands here, before anything is saved.
        _check_cancelled(cancel_event)
        return {
            "image": image, "key": None, "method_used": "birefnet",
            "native": (1024, 1024),
            "model_label": "BiRefNet-general-lite (MIT, CPU ONNX)",
            "model_file": BACKGROUND_MODEL_FILE, "birefnet_error": None,
            "detail": ("1024x1024 squished matte, ImageNet normalisation, "
                       "matte sized back and multiplied into any existing "
                       "alpha; visible colours untouched, fully "
                       "transparent pixels zeroed"),
            "caveat": ("The matte is made at 1024x1024, so hair and fine "
                       "edges on a large photo are softer than the photo. "
                       "For a logo on one flat colour the flood fill is "
                       "usually cleaner.")}

    if method == "solid":
        return flood()
    if method == "ai":
        return ai(model_path or require_background_model())
    if method != "auto":
        raise ValueError(f"Unknown background method: {method!r}")
    if not model_path:
        return flood(fallback="BiRefNet is not installed and Klein did "
                              "not paint a confident key screen")
    try:
        return ai(model_path)
    except GenerationCancelled:
        raise
    except Exception as exc:
        _check_cancelled(cancel_event)
        return flood(fallback="the installed BiRefNet could not run",
                     birefnet_error=str(exc))


def _background_worker(job_id, payload):
    try:
        opened = _payload_image(payload, "Remove background")
        method = str(payload.get("background_method") or "ai").lower()
        if method not in ("ai", "solid"):
            raise ValueError(f"Unknown background method: {method!r}")
        cancel_event = CANCEL_EVENTS.get(job_id)
        out_dir = require_output_folder()  # one snapshot for the whole job
        tracker = state = None

        def notify(phase, message):
            nonlocal tracker, state
            if tracker is None:
                tracker, state = _tool_tracker(job_id, phase, message)
            else:
                state["phase"] = phase
                tracker.update(message, dict(state))

        cut = _cut_out_background(opened, method, cancel_event, notify)
        image, key = cut["image"], cut["key"]
        native, detail = cut["native"], cut["detail"]
        model_label, model_file = cut["model_label"], cut["model_file"]
        _check_cancelled(cancel_event)
        state["phase"] = "saving"
        tracker.update("Saving the transparent PNG...", dict(state))
        name = make_output_name(
            ["background", key["label"] if key else method], None,
            payload.get("source_name", ""), output_dir=out_dir,
            data_dir=APP_DATA_DIR)
        result_id = _new_result_id()
        save_output_png(image, out_dir / name, result_id=result_id)
        info = {
            "file": name, "kind": "background", "output": "background",
            "mode": key["label"] if key else method, "seed": None,
            "prompt": "",
            "hardware_profile": ACTIVE_PROFILE,
            "model_file": model_file, "model": model_label,
            "model_key": None, "background_method": method,
            "background_cleanup": key["label"] if key else None,
            "method": detail,
            "native_generation_resolution": list(native),
            "final_file_resolution": list(image.size),
            "original_size": list(opened.size),
            "caveat": cut["caveat"],
            "vector_output": False,
            "source_name": payload.get("source_name") or None,
        }
        _write_sidecar(out_dir / (name + ".json"), info)
        _record_history_quietly(info, dict(payload, prompt=""))
        _set_job(job_id, results=[info])
        tracker.finish(
            f"Done. {key['kind'].title()}-screen cleanup: transparent "
            "PNG at the original size, outline taken out between and "
            "around the letters; check the edges at zoom." if key else
            "Done. Transparent PNG at the original size; check the "
            "edges at zoom.")
        _set_job(job_id, status="done")
    except GenerationCancelled:
        _set_job(job_id, status="cancelled",
                 message="Cancelled. Nothing was saved for this photo.")
    except Exception as exc:
        _set_job(job_id, status="error", message=str(exc))


def _logo_worker(job_id, payload):
    """Cut out a logo: Qwen or Klein isolation, then background removal.

    Everything that can refuse does so before stage 1 runs -- the
    picked model installed, the image, its size, seed, trim choice and the output
    folder snapshot -- and BiRefNet is checked then too, so a missing
    pack is a disclosed key-cleanup / flood fallback, never a late
    failure.  The key colour is chosen from the source itself (a
    green logo never gets a green screen), the opaque stage-1 picture is
    saved untrimmed as the fallback before stage 2, and a cancelled or
    failed candidate never claims a final.  Since 2.2.8 every stage-1
    picture is measured for a logo before stage 2 (logo_blank_check):
    a blank screen retries with the other engine, then with a fresh
    seed, and only a candidate no try could fill fails -- with a
    message that blames stage 1, where the failure was.  Since
    2.2.9 the Qwen route first asks the on-disk Qwen3-VL where the
    logo is and runs the whole pipeline on the crop around it
    (locate_logo), falling back to the full frame whenever the
    locate cannot produce a usable box, and once more when the
    crop route produces no logo; the Klein route is unchanged.
    Since 2.2.12 the crop route's safety net catches hard
    failures too, not just the blank chain's no-logo outcome:
    a stage-1 error out of ComfyUI (a ComfyError, not a
    ValueError) earns the same one full-frame attempt, with
    the error kept on the fallback result's record, and a
    job where both routes fail names both errors.
    """
    try:
        model = resolve_edit_model(_payload_edit_model(payload, "logo_model"),
                                   "logo")
        first_key = model["key"]

        def engine_bits(row):
            """(is Qwen, short name, full stage-1 name) for one row."""
            is_qwen = row["key"] == "qwen_edit"
            return (is_qwen, "Qwen" if is_qwen else "Klein",
                    "Qwen-Image 2.1 INT8 base instruction edit "
                    "(Qwen Research License, non-commercial)" if is_qwen
                    else "FLUX.2 Klein 4B distilled FP8 (Apache 2.0)")

        qwen, short, stage1_name = engine_bits(model)
        extra = payload.get("prompt")
        if extra is None:
            extra = ""
        if not isinstance(extra, str):
            raise ValueError("The extra instructions must be text.")
        if not extra.strip():
            extra = ""  # optional: blank is the normal one-press run
        trim = _trim_logo_option(payload.get("trim_logo"))
        opened = _payload_image(payload, "Cut out a logo")
        original_size = opened.size
        source, flattened = flatten_on_white(opened)
        other_key = ("klein_edit" if first_key == "qwen_edit"
                     else "qwen_edit")
        attempts = max(1, min(6, int(payload.get("attempts", 1))))
        seed = _parse_seed(payload.get("seed"))
        background_model = _installed_background_model()
        cancel_event = CANCEL_EVENTS.get(job_id)
        _check_cancelled(cancel_event)
        if qwen:
            require_qwen_edit_nodes()
        tracker = ProgressTracker(job_id, attempts)
        out_dir = require_output_folder()  # one snapshot for the whole job
        results = []

        def run_route(route_source, route_size, route_key_image,
                      route_attempts, locate_fields, route_frame_word,
                      upscale_input=False):
            """One run of the candidate pipeline on one picture.

            Everything route-shaped is a parameter -- the picture
            stage 1 isolates and stage 2 cleans (the whole photo,
            or the crop around the located logo), the size stage 1
            is sized back to, the image the key colour is chosen
            from, the attempts the route gets, the locate record
            its results carry, and the word its sizing records use
            for the frame -- and everything job-shaped (the
            engines, the seed, the tracker, the output folder, the
            shared results list) comes from the worker around it.
            Returns the short name of the engine that produced the
            route's last candidate.
            """
            plan = edit_model_plan(model["key"], "logo", ACTIVE_PROFILE,
                                   payload.get("resolution"), route_size)
            # One plan per engine for the whole route: a Safe
            # downgrade after a VRAM failure holds for the route's
            # later candidates, exactly as the single-route
            # worker's one plan did (2.2.8).
            plans = {first_key: plan}
            other_state = {"checked": False, "model": None}

            def other_logo_model():
                """The other logo engine's row, or None when it cannot run.

                Resolved once, lazily, only when a blank stage 1
                actually needs it (2.2.8): a pack that is not
                installed -- or, for Qwen, a ComfyUI too old for
                its nodes -- makes the fallback step skip silently
                to the fresh-seed retry, never fail the job.  The
                chosen engine's own refusal at the top of this
                worker stays as loud as it always was.
                """
                if not other_state["checked"]:
                    other_state["checked"] = True
                    try:
                        row = resolve_edit_model(other_key, "logo")
                        if row["key"] == "qwen_edit":
                            require_qwen_edit_nodes()
                        plans.setdefault(
                            row["key"],
                            edit_model_plan(row["key"], "logo",
                                            ACTIVE_PROFILE,
                                            payload.get("resolution"),
                                            route_size))
                        other_state["model"] = row
                    except Exception:
                        other_state["model"] = None
                return other_state["model"]

            key_colour = choose_logo_key_colour(route_key_image)

            def prompt_for(row):
                """Each engine's own extraction wording, same key colour."""
                return (qwen_logo_extraction_prompt(key_colour["kind"],
                                                    extra)
                        if row["key"] == "qwen_edit" else
                        logo_extraction_prompt(key_colour["kind"], extra))

            prompt_sent = prompt_for(model)
            if upscale_input:
                input_image, input_scale = logo_route_input(route_source,
                                                            plan)
            else:
                input_image, input_scale = route_source, 1.0
            name_in = upload_image(
                input_image, f"just_the_logo_{uuid.uuid4().hex[:12]}.png")
            route_short = short
            for attempt in range(route_attempts):
                this_seed = _seed_offset(seed, attempt)
                _check_cancelled(cancel_event)
                state = {"candidate": attempt + 1, "passes_total": 2,
                         "pass_current": 1, "stage_current": 1,
                         "stage_total": 2, "step": 0, "steps": plan["steps"],
                         "phase": "generating", "step_progress": False}

                def stage1_label(trow, tseed, tplan):
                    t_qwen, t_short, _t_name = engine_bits(trow)
                    estimate = tplan["native_estimate"]
                    return (f"Cut out a logo candidate {attempt + 1} of "
                            f"{route_attempts}, seed {tseed}. 1 of 2 — {t_short} "
                            f"isolating the logo on a {key_colour['label']} "
                            "screen at "
                            + (f"the {tplan['resolution']} budget, about "
                               f"{tplan['megapixels']:g} MP" if t_qwen else
                               f"{tplan['megapixels']:g} MP")
                            + f" (native about {estimate[0]}x{estimate[1]}), "
                            "then sized back "
                            f"to {route_size[0]}x{route_size[1]} exact. "
                            + ("Transparent input was flattened onto white. "
                               if flattened else ""))

                def run_stage1(trow, tseed):
                    """One engine's stage 1 for this candidate, with the
                    one VRAM retry at Safe.

                    Returns (image, plan, oom_fallback, oom_from,
                    prompt_sent, native_size) with the image flattened
                    and sized back to the original.  The engine's plan
                    lives in ``plans``, so a Safe downgrade holds for
                    the rest of the job.
                    """
                    t_qwen, t_short, _t_name = engine_bits(trow)
                    tplan = plans[trow["key"]]
                    tprompt = prompt_for(trow)
                    label = stage1_label(trow, tseed, tplan)
                    state.update(step=0, steps=tplan["steps"],
                                 step_progress=False, passes_total=2,
                                 pass_current=1, stage_current=1,
                                 stage_total=2, phase="generating")
                    tracker.update(label + "Starting...", dict(state))

                    def _step(value, maximum, state=state):
                        state.update(step=value, steps=maximum,
                                     step_progress=True)
                        tracker.update(label + f"Step {value} of {maximum}.",
                                       dict(state))

                    def _run(run_plan, run_prompt):
                        workflow = (build_qwen_edit_workflow(
                                        name_in, run_prompt, tseed,
                                        run_plan["resolution"],
                                        run_plan["steps"],
                                        prefix="qwen_logo") if t_qwen else
                                    build_klein_edit_workflow(
                                        name_in, run_prompt, tseed,
                                        megapixels=run_plan["megapixels"]))
                        return run_comfy(
                            workflow,
                            lambda m: tracker.update(label + m, dict(state)),
                            on_step=_step, cancel_event=cancel_event,
                            on_feed=feed_callback(state))

                    oom = False
                    oom_from = None
                    try:
                        image = _run(tplan, tprompt)
                    except GenerationCancelled:
                        raise
                    except Exception as exc:
                        if not (is_oom(exc) and tplan["mode"] == "standard"):
                            raise
                        oom_from = (f"{tplan['budget_resolution']} budget "
                                    f"(about {tplan['megapixels']:g} MP)"
                                    if t_qwen else "1.0 MP")
                        tplan = edit_model_plan(trow["key"], "logo",
                                                ACTIVE_PROFILE, "safe",
                                                route_size, validate=False)
                        plans[trow["key"]] = tplan
                        oom = True
                        label = stage1_label(trow, tseed, tplan)
                        tracker.restart_candidate()
                        state.update(step=0, steps=tplan["steps"],
                                     step_progress=False, passes_total=2,
                                     pass_current=1, stage_current=1,
                                     stage_total=2)
                        tracker.update(
                            "Ran out of VRAM. Retrying once at "
                            + (f"the {tplan['resolution']} Safe budget"
                               if t_qwen else "0.6 MP")
                            + "; the result will be labelled with the size "
                              "actually generated.",
                            dict(state))
                        image = _run(tplan, tprompt)
                    # Cancel between the stages lands here, before
                    # anything is saved for this candidate.
                    _check_cancelled(cancel_event)
                    native_size = image.size  # actual, never the estimate
                    image = flatten_on_white(image)[0]  # stage 1 is opaque
                    if image.size != route_size:
                        image = image.resize(route_size, Image.LANCZOS)
                    return image, tplan, oom, oom_from, tprompt, native_size

                # Stage 1, with the blank-screen fallback chain (2.2.8).
                # A model asked to isolate a logo on a flat screen can
                # paint the screen and no logo at all -- on a full-scene
                # backglass photo the chosen engine did exactly that
                # twice in a row, and stage 2 then keyed out the only
                # colour present and failed with a message blaming the
                # background removal.  So every stage-1 picture is
                # measured before stage 2: a blank goes to the other
                # engine, then to a fresh seed on the first engine, and
                # only a candidate no try could fill fails -- saying so,
                # not blaming stage 2.  Each try's opaque picture is
                # saved as its intermediate as soon as it lands, so the
                # last one is kept whichever way the candidate ends.
                fresh_seed = _seed_offset(seed, route_attempts + attempt)
                chain = [(model, this_seed)]
                blank_tries = []
                produced = None
                while chain:
                    trow, tseed = chain.pop(0)
                    (image, tplan, oom, oom_from, tprompt,
                     native_size) = run_stage1(trow, tseed)
                    t_qwen, t_short, _t_name = engine_bits(trow)
                    mode = tplan["mode"]
                    name = make_output_name(["just-the-logo", mode], tseed,
                                            payload.get("source_name", ""),
                                            output_dir=out_dir,
                                            data_dir=APP_DATA_DIR)
                    intermediate = name[:-4] + "-intermediate.png"
                    save_output_png(image, out_dir / intermediate)
                    check = logo_blank_check(image, key_colour["kind"])
                    if not check["blank"]:
                        produced = {"row": trow, "seed": tseed, "plan": tplan,
                                    "oom": oom, "oom_from": oom_from,
                                    "prompt": tprompt, "native": native_size,
                                    "image": image, "name": name,
                                    "intermediate": intermediate}
                        break
                    blank_tries.append({
                        "model_key": trow["key"], "seed": tseed,
                        "non_key_fraction": check["non_key_fraction"],
                        "intermediate_file": intermediate})
                    if len(blank_tries) == 1:
                        other = other_logo_model()
                        if other is not None:
                            chain.append((other, this_seed))
                            tracker.update(
                                f"{t_short} drew a blank screen — no logo "
                                f"on it. Retrying with "
                                f"{engine_bits(other)[1]}.",
                                dict(state, step=0, step_progress=False))
                        else:
                            chain.append((model, fresh_seed))
                            tracker.update(
                                f"{t_short} drew a blank screen — no logo "
                                "on it. Retrying with a fresh seed.",
                                dict(state, step=0, step_progress=False))
                    elif trow["key"] != first_key:
                        chain.append((model, fresh_seed))
                        tracker.update(
                            f"{t_short} drew a blank screen too — no logo "
                            f"on it. Retrying {route_short} with a fresh seed.",
                            dict(state, step=0, step_progress=False))
                if produced is None:
                    tried = []
                    for entry in blank_tries:
                        name_short = ("Qwen" if entry["model_key"]
                                      == "qwen_edit" else "Klein")
                        if name_short not in tried:
                            tried.append(name_short)
                    raise ValueError(
                        "Cut out a logo could not get a logo out of this "
                        f"photo: {' and '.join(tried)} drew nothing but "
                        f"the plain {key_colour['label']} screen on every "
                        "try — the logo never appeared, so there was no "
                        "logo to cut out. The last blank picture is kept "
                        "in the output folder as "
                        f"{blank_tries[-1]['intermediate_file']}. Try the "
                        "other Model in the panel, or crop the photo "
                        "tighter around the logo and try again.")
                model_used = produced["row"]
                qwen, route_short, stage1_name = engine_bits(model_used)
                plan = produced["plan"]
                fallback, fallback_from = produced["oom"], produced["oom_from"]
                prompt_sent = produced["prompt"]
                native_size = produced["native"]
                image = produced["image"]
                name = produced["name"]
                intermediate = produced["intermediate"]
                used_seed = produced["seed"]
                label = stage1_label(model_used, produced["seed"], plan)
                tracker.update(label + f"{route_short} finished.",
                               dict(state, step=state["steps"],
                                    pass_completed=1))
                mode = plan["mode"]
                state.update(pass_current=2, stage_current=2, step=0,
                             step_progress=False, phase="removing background")
                stage2 = (f"Cut out a logo candidate {attempt + 1} of "
                          f"{route_attempts}, seed {used_seed}. 2 of 2 — removing "
                          "background. ")
                tracker.update(stage2 + f"Checking what {route_short} painted...",
                               dict(state))

                def notify(phase, message, state=state, stage2=stage2):
                    state["phase"] = phase
                    tracker.update(stage2 + message, dict(state))

                cut = _cut_out_background(image, "auto", cancel_event, notify,
                                          model_path=background_model)
                _check_cancelled(cancel_event)
                cutout = cut["image"].convert("RGBA")
                # Pixel-real colour for a Qwen-produced candidate
                # (2.2.8): stage 2's alpha over the photo's own pixels
                # whenever the in-place redraw verifies against the
                # photo; the redrawn pixels otherwise, with the record
                # saying which.  A Klein-produced candidate is a
                # centred redraw with nothing to verify against, so
                # its cutout keeps the redrawn pixels untouched.
                colour = {"source": "redrawn", "shift": None, "mae": None,
                          "mae_zero": None, "samples": 0, "recovered": 0,
                          "defringed": 0, "solidified": 0}
                if model_used["key"] == "qwen_edit":
                    cutout, colour = pixel_real_logo_colour(cutout, image,
                                                            route_source)
                pre_trim_size = cutout.size
                try:
                    if trim:
                        final, trimmed = trim_transparent_margins(cutout)
                    else:
                        _visible_alpha_box(cutout)
                        final, trimmed = cutout, False
                except ValueError as exc:
                    raise ValueError(f"{exc} The intermediate is "
                                     f"{intermediate}.") from None
                _check_cancelled(cancel_event)
                result_id = _new_result_id()
                save_output_png(final, out_dir / name, result_id=result_id)
                if colour["source"] == "original":
                    colour_note = (
                        f"The lettering and colours are the photo's own "
                        f"pixels — {route_short} only decided what is logo and "
                        "what is background. Check the outline and edges "
                        "at zoom. ")
                elif model_used["key"] == "qwen_edit":
                    colour_note = (
                        f"{route_short} regenerates the whole frame, and this "
                        "redraw could not be verified against the photo "
                        "in place, so the logo keeps the redrawn pixels: "
                        "proofread the spelling letter by letter and "
                        "check the colours, outline and edges at zoom. ")
                else:
                    colour_note = (
                        f"{route_short} regenerates the whole frame, so this "
                        "logo is not pixel-exact: proofread the spelling "
                        "letter by letter and check the colours, outline "
                        "and edges at zoom. ")
                info = {
                    "file": name, "intermediate_file": intermediate,
                    "kind": "logo", "output": "logo", "mode": mode,
                    "seed": used_seed, "steps": plan["steps"], "cfg": 1.0, "passes": 2,
                    "prompt": extra, "prompt_sent": prompt_sent,
                    "trim_logo": trim, "trimmed": trimmed,
                    "trim_padding_px": LOGO_TRIM_PADDING if trim else None,
                    "pre_trim_size": list(pre_trim_size),
                    "hardware_profile": ACTIVE_PROFILE,
                    "edit_model_key": model_used["key"],
                    "edit_model_label": model_used["label"],
                    "logo_model_key": model_used["key"],
                    "edit_plan": dict(plan),
                    "intermediate_label": f"{route_short} intermediate (opaque)",
                    "model_file": (QWEN_FILES["unet"] if qwen
                                   else KLEIN_FILES["unet"]),
                    "model_files": model_used["files"],
                    "model": stage1_name + " + " + cut["model_label"],
                    "model_key": None,
                    "method": ("1 of 2 " + ("official core ComfyUI Qwen-Image "
                                            "2.1 base Image Edit, no LoRA, "
                                            if qwen else
                                            "official ComfyUI Klein "
                                            "ReferenceLatent image edit ")
                               + "on a plain key colour, sized back "
                               f"to the exact {route_frame_word} and kept opaque as the "
                               "intermediate; 2 of 2 " + cut["detail"]),
                    "stage1_model": stage1_name,
                    "stage1_model_key": model_used["key"],
                    "stage1_model_label": model_used["label"],
                    "stage1_model_requested": first_key,
                    "stage1_blank_retries": blank_tries,
                    "colour_source": colour["source"],
                    "colour_shift_px": colour["shift"],
                    "colour_align_mae": colour["mae"],
                    "colour_align_mae_zero": colour["mae_zero"],
                    "colour_recovered_px": colour["recovered"],
                    "colour_defringed_px": colour["defringed"],
                    "colour_solidified_px": colour["solidified"],
                    "locate_status": locate_fields["status"],
                    "locate_box_px": locate_fields["box"],
                    "locate_crop_px": locate_fields["crop"],
                    "locate_input_scale": input_scale,
                    "locate_raw": locate_fields["raw"],
                    "stage1_plan": dict(plan), "stage1_steps": plan["steps"],
                    "stage1_resolution": plan["resolution"],
                    "stage1_budget_resolution": plan["budget_resolution"],
                    "stage1_grid": plan["grid"],
                    "stage1_model_file": (QWEN_FILES["unet"] if qwen
                                          else KLEIN_FILES["unet"]),
                    "stage1_prompt_sent": prompt_sent,
                    "stage1_key_colour": key_colour["kind"],
                    "stage1_key_colour_hex": key_colour["hex"],
                    "stage1_key_colour_rgb": list(key_colour["colour"]),
                    "stage1_key_colour_saturated_fractions":
                        key_colour["saturated_fractions"],
                    "stage1_native_resolution": list(native_size),
                    "stage1_megapixels": plan["megapixels"],
                    "stage1_oom_fallback": fallback,
                    "stage2_method": cut["method_used"],
                    "stage2_model": cut["model_label"],
                    "stage2_model_file": cut["model_file"],
                    "stage2_detail": cut["detail"],
                    "stage2_native_resolution": list(cut["native"]),
                    "stage2_key_screen": (cut["key"]["kind"]
                                          if cut["key"] else None),
                    "stage2_birefnet_installed": background_model is not None,
                    "stage2_birefnet_error": cut["birefnet_error"],
                    "megapixels": plan["megapixels"],
                    "resolution": plan["resolution"],
                    "budget_resolution": plan["budget_resolution"],
                    "grid": plan["grid"],
                    "native_generation_resolution": list(native_size),
                    "final_file_resolution": list(final.size),
                    "original_size": list(original_size),
                    "final_sizing": (f"{route_short} sized Lanczos back to the exact "
                                     f"{route_frame_word} before the background came out"
                                     + (f", then fully transparent margins "
                                        f"trimmed with {LOGO_TRIM_PADDING}px "
                                        "of padding" if trim else
                                        "; original canvas kept")),
                    "input_transparency_flattened_on_white": flattened,
                    "caveat": (colour_note
                               + cut["caveat"] + f" The opaque {route_short} "
                               "intermediate is kept as a fallback."
                               + (f" {engine_bits(model)[1]} drew a blank "
                                  f"screen first — no logo on it — so this "
                                  f"logo is {route_short}'s, from the retry."
                                  if blank_tries else "")
                               + locate_fields["note"]),
                    "vector_output": False,
                    "source_name": payload.get("source_name") or None,
                }
                if fallback:
                    info["oom_fallback_from"] = fallback_from
                if locate_fields.get("error"):
                    # The crop route's hard failure, kept on the
                    # full-frame result it fell back to (2.2.12):
                    # the record says the first try errored, and
                    # with what, beside the caveat's prose.
                    info["locate_crop_error"] = locate_fields["error"]
                _write_sidecar(out_dir / (name + ".json"), info)
                history_payload = dict(payload, prompt=extra, action="logo",
                                       trim_logo=trim)
                if isinstance(payload.get("settings"), dict):
                    history_payload["settings"] = dict(
                        payload["settings"], action="logo", trim_logo=trim)
                _record_history_quietly(info, history_payload)
                results.append(info)
                _set_job(job_id, results=results)
                tracker.update(
                    stage2 + f"Finished: transparent PNG "
                    f"{final.width}x{final.height}.",
                    dict(state, pass_completed=2))
            return route_short

        # Locate, crop, then extract (2.2.9): on the Qwen route
        # the vision model finds the logo first and the pipeline
        # runs on the crop around it, where the logo is the
        # picture's subject instead of a corner of it.  Any locate
        # outcome short of a usable box -- vision model missing,
        # call failed, no box read, a box that cannot be the
        # logo -- runs the full-frame route exactly as 2.2.8 did,
        # and a crop route that produces no logo earns one
        # full-frame attempt before the job can fail.  The Klein
        # route never locates: a centred redraw has no place in
        # the photo to crop to.
        locate = {"status": "not_qwen_route", "box": None,
                  "crop": None, "raw": None, "note": ""}
        if first_key == "qwen_edit":
            def _locate_progress(message, _state=None):
                tracker.update(message, {
                    "candidate": 1, "passes_total": 2,
                    "pass_current": 1, "stage_current": 1,
                    "stage_total": 2, "step": 0, "steps": 0,
                    "phase": "locating", "step_progress": False})

            found = locate_logo(source, extra,
                                progress=_locate_progress,
                                cancel_event=cancel_event)
            locate["status"] = found["status"]
            locate["box"] = found["box"]
            locate["raw"] = found["raw"]
            if found["box"] is not None:
                locate["crop"] = list(logo_crop_rect(
                    tuple(found["box"]), original_size))
        if locate["crop"] is not None:
            crop_source = source.crop(tuple(locate["crop"]))
            crop_fields = dict(
                locate, status="crop",
                note=" PanGen found the logo in the photo and "
                     "worked on the crop around it, so this "
                     "cutout comes from that part of the photo.")
            try:
                short = run_route(crop_source, crop_source.size,
                                  crop_source, attempts, crop_fields,
                                  "crop", upscale_input=True)
            except GenerationCancelled:
                raise
            except Exception as crop_exc:
                # The crop route failed and produced nothing: one
                # full-frame attempt before the job can fail
                # (2.2.9).  The net was a ValueError alone until
                # 2.2.12 -- wide enough for the blank chain's "no
                # logo" outcome, which is a ValueError, but a HARD
                # stage-1 failure is a ComfyError (a RuntimeError:
                # ComfyUI itself erroring mid-generation) and flew
                # straight past it, dead-ending the job on the
                # first 2.2.11 run of the backglass photo even
                # though the full-frame attempt existed for
                # exactly this situation.  A candidate already
                # finished keeps today's behaviour: the error
                # propagates, finished results stay.
                if results:
                    raise
                if isinstance(crop_exc, ValueError):
                    tracker.update(
                        "The crop around the located logo produced no "
                        "logo — trying once on the whole photo.",
                        {"candidate": 1, "passes_total": 2,
                         "pass_current": 1, "stage_current": 1,
                         "stage_total": 2, "step": 0, "steps": 0,
                         "phase": "generating", "step_progress": False})
                    full_fields = dict(
                        locate, status="crop_failed_full_frame",
                        note=" PanGen found the logo and tried the "
                             "crop around it first; that produced no "
                             "logo, so this cutout is from one more "
                             "try on the whole photo.")
                else:
                    tracker.update(
                        "The crop around the located logo hit an "
                        "error — trying once on the whole photo.",
                        {"candidate": 1, "passes_total": 2,
                         "pass_current": 1, "stage_current": 1,
                         "stage_total": 2, "step": 0, "steps": 0,
                         "phase": "generating", "step_progress": False})
                    full_fields = dict(
                        locate, status="crop_error_full_frame",
                        error=str(crop_exc),
                        note=" PanGen found the logo and tried the "
                             "crop around it first; that try failed "
                             f"with an error — {crop_exc} — so this "
                             "cutout is from one more try on the "
                             "whole photo.")
                try:
                    short = run_route(source, original_size, opened,
                                      1, full_fields, "original")
                except GenerationCancelled:
                    raise
                except Exception as full_exc:
                    raise ValueError(
                        "Cut out a logo could not get a logo out "
                        "of this photo. PanGen located the logo "
                        "and tried the crop around it first: "
                        f"{crop_exc} It then tried once on the "
                        f"whole photo: {full_exc}") from None
        else:
            short = run_route(source, original_size, opened,
                              attempts, dict(locate), "original")

        sizes = ", ".join(f"{r['final_file_resolution'][0]}x"
                          f"{r['final_file_resolution'][1]}" for r in results)
        tracker.finish(
            f"Done. Transparent logo PNG {sizes}, opaque {short} "
            f"intermediate kept beside it. {short} regenerated the whole "
            "frame, so proofread the spelling and colours."
            + (" A first pass drew a blank screen and was retried; "
               "each result's record names the engine that produced "
               "its logo."
               if any(r["stage1_blank_retries"] for r in results) else "")
            + (" BiRefNet could not run, so the solid flood fill "
               "fallback was used; the sidecar has the error."
               if any(r["stage2_birefnet_error"] for r in results) else ""))
        _set_job(job_id, status="done")
    except GenerationCancelled:
        _set_job(job_id, status="cancelled",
                 message="Cancelled. No final logo was saved for the "
                         "cancelled candidate (its opaque stage-1 "
                         "intermediate is in the output folder if stage 1 "
                         "had finished); finished candidates, if any, "
                         "are kept below.")
    except Exception as exc:
        _set_job(job_id, status="error", message=str(exc))


def _unified_worker(job_id, payload):
    """Route once, server-side, then run the specialised worker."""
    try:
        route = decide_route(bool(payload.get("image_base64")),
                             payload.get("action", "auto"),
                             payload.get("output", "auto"),
                             payload.get("prompt", ""),
                             payload.get("input_size"),
                             has_mask=bool(payload.get("mask_base64")),
                             is_batch=bool(payload.get("batch")),
                             options=payload)
    except Exception as exc:
        _set_job(job_id, status="error", message=str(exc))
        return
    _set_job(job_id, route=route, message=route["note"])
    if route["route"] == "extend":
        _job_worker(job_id, dict(payload, preset=route["preset"]))
    elif route["route"] == "edit":
        _edit_worker(job_id, payload)
    elif route["route"] == "mask_edit":
        _mask_worker(job_id, payload)
    elif route["route"] == "upscale":
        _upscale_worker(job_id, payload)
    elif route["route"] == "background":
        _background_worker(job_id, payload)
    elif route["route"] == "logo":
        _logo_worker(job_id, payload)
    else:
        _klein_worker(job_id, dict(payload, output=route["output"]), "create")


def _ui_preset_info():
    info = {}
    for key, preset in PRESETS.items():
        flux = {}
        for resolution in ("standard", "safe"):
            mode_key = resolve_mode_key(key, resolution)
            mode = preset["modes"][mode_key]
            flux[resolution] = {"key": mode_key, "label": mode["label"],
                                "generation": list(mode["generation"])}
        info[key] = {
            "label": preset["label"], "final": list(preset["final"]),
            "anchor": preset["anchor"], "flux": flux,
            "qwen": ({"standard": list(QWEN_SIZES[key]["full"]),
                      "safe": list(QWEN_SIZES[key]["safe"])}
                     if ACTIVE_PROFILE == "16gb" else None),
            # V1 trained at <= about 1 MP: Standard is not a bigger
            # canvas in disguise, it is the Safe canvas, said in data.
            "qwen_v1": ({"standard": list(QWEN_SIZES[key]["safe"]),
                         "safe": list(QWEN_SIZES[key]["safe"])}
                        if ACTIVE_PROFILE == "16gb" else None),
        }
    return info


def _ui_create_plans():
    plans = {}
    for output in FIXED_OUTPUTS + SHAPE_OUTPUTS:
        plans[output] = {}
        for resolution in ("standard", "safe"):
            plan = create_size_plan(output, resolution=resolution)
            plans[output][resolution] = {
                "kind": plan["kind"], "native": list(plan["native"]),
                "final": list(plan["final"])}
    return plans

def _active_jobs():
    """Work a close would stop: running generation jobs (a batch item
    in flight is one of these -- the window sends one job per photo)
    plus running model downloads.  The only registries there are."""
    with JOBS_LOCK:
        generation = sum(1 for j in JOBS.values()
                         if j.get("status") == "running")
    with MODEL_DOWNLOAD_LOCK:
        downloads = sum(1 for j in MODEL_DOWNLOADS.values()
                        if j.get("status") == "running")
    return generation + downloads


def _active_generation_jobs():
    with JOBS_LOCK:
        return sum(1 for j in JOBS.values() if j.get("status") == "running")


def _backend_identity():
    """What the launcher compares against the file on disk, and what a
    close needs to know before it stops anything."""
    current = _config_fingerprint()
    return {"version": VERSION, "app_version": VERSION,
            "backend_build": BACKEND_BUILD, "active_jobs": _active_jobs(),
            "profile": ACTIVE_PROFILE,
            "config_fingerprint": CONFIG_FINGERPRINT,
            "startup_config_fingerprint": CONFIG_FINGERPRINT,
            "current_config_fingerprint": current,
            "config_changed": current != CONFIG_FINGERPRINT,
            "install_root": str(ROOT_DIR),
            "pid": os.getpid()}


def _ui_info():
    """Everything the native window needs at startup, as JSON.

    Exactly the values the old page used to be injected with -- profile and
    its note, install warnings, the wallpaper model chooser and its
    default, preset sizes and create plans -- from the same functions, so
    the native app and the backend can never disagree about sizes or
    models.  ``warnings`` is an alias of ``install_warnings``.
    """
    if ACTIVE_PROFILE == "12gb":
        note = ("12GB profile: Klein's text encoder runs on CPU, edits "
                "generate at about 1 MP (Safe 0.6 MP), and Create "
                "generates bigger than 8GB (1248 square, 1632x912 "
                "landscape) with tiled VAE and no --lowvram. "
                "Optional Qwen Edit (17.29 GB, unticked) does smarter "
                "Edit and Cut out a logo at about 1 MP, slow and not yet "
                "run in PanGen on a real 3060; no Qwen wallpaper. "
                "Extend is FLUX.1 Fill Q3_K_S (Q6_K at 9.86 GB would "
                "spill on 12GB) with CPU text "
                "encoders and tiled VAE: iPhone 896x1952, iPad "
                "1152x1536, ultrawide 2496x704, Mac 1632x1056, 16:9 "
                "frames 1760x992, all native. This is NOT full-res "
                "generation; the real photo is still composited back "
                "at final size. Untested on a real 3060 12GB yet.")
    elif ACTIVE_PROFILE == "8gb":
        note = ("8GB profile: Klein is the edit model (Qwen is not "
                "offered: its text encoder alone is 9.35 GB); Klein's "
                "text encoder runs on CPU and edits "
                "generate at about 1 MP (Safe 0.6 MP), so expect slower "
                "runs and keep system RAM free. Extend is FLUX.1 Fill "
                "Q3_K_S with CPU text encoders and tiled VAE: iPhone "
                "768x1664, iPad 960x1280, ultrawide 2048x576, Mac "
                "1360x880, 16:9 frames 1456x816, all native. This is "
                "NOT full-res generation; the real photo is still "
                "composited back at final size.")
    else:
        note = ("16GB+ profile: Qwen v2 \u00b7 Recommended generates the "
                "whole scene at about 1.75 MP a stage (Safe about 1 MP), "
                "staging automatically when a frame is too extreme for "
                "one pass; Qwen v2 · Original is the manual v7 fallback, "
                "and Qwen v1 · Big zoom-out (test) is one softer "
                "about-1 MP pass. FLUX Fill "
                "Standard is full/working resolution built strip by "
                "strip — iPhone 1328x2864, iPad 1328x1760, ultrawide "
                "3760x1056, Mac 3024x1968, 3840x2160, 2560x1440, "
                "1920x1088 — and can be very slow. Direct 7680x2160 "
                "generation is never claimed. Edit and Cut out a logo "
                "default to the same Qwen pack when installed (no new "
                "download), with Klein (fast) beside it.")
    warnings = []
    try:
        require_klein()
    except ValueError as exc:
        warnings.append(str(exc))
    models = wallpaper_models()
    if models and all(m["installed"] is False for m in models):
        warnings.append(
            'Extend has no wallpaper model. Run '
            'PanGen-Setup-2.0.exe again and turn on '
            + ('"Qwen 2.1 Outpaint" or "FLUX.1 Fill Q6_K".'
               if ACTIVE_PROFILE == "16gb" else '"FLUX.1 Fill Q3_K_S".'))
    return {"ok": True, "app": "PanGen", "profile": ACTIVE_PROFILE,
            **_backend_identity(), "profile_note": note,
            "install_warnings": warnings, "warnings": warnings,
            "installed_modes": installed_modes(),
            "wallpaper_models": models,
            "default_wallpaper_model": default_wallpaper_model_key(),
            **_edit_models_payload(),
            "preset_info": _ui_preset_info(),
            "create_plans": _ui_create_plans()}


def _exit_backend_soon(delay=0.1, exit_process=os._exit):
    """Exit after the shutdown response has left; factored out so a
    test can prove the route without exiting the test process."""
    timer = threading.Timer(delay, exit_process, args=(0,))
    timer.daemon = True
    timer.start()
    return timer


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def _foreign_request(self):
        """A browser page or rebound hostname is not the native app.

        The native client sends no Origin and talks to loopback.  A
        foreign Origin, an opaque ``null`` origin, or a non-loopback
        Host is refused before any route can read outputs, start work
        or shut the backend down.
        """
        loopback = {"127.0.0.1", "localhost", "::1"}
        origin = self.headers.get("Origin")
        if origin:
            try:
                host = urllib.parse.urlparse(origin).hostname
            except ValueError:
                return True
            if host not in loopback:
                return True
        host_header = self.headers.get("Host")
        if host_header:
            try:
                host = urllib.parse.urlparse("//" + host_header).hostname
            except ValueError:
                return True
            if host not in loopback:
                return True
        return False

    def _refuse_foreign(self):
        if not self._foreign_request():
            return False
        self._send(403, {"ok": False,
                         "error": "This local backend only answers the "
                                  "native PanGen app."})
        return True

    def _send(self, code, body, content_type="application/json"):
        if isinstance(body, (dict, list)):
            body = json.dumps(body).encode()
        elif isinstance(body, str):
            body = body.encode()
        self.send_response(code)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _send_file(self, path, download_name):
        self.send_response(200)
        self.send_header("Content-Type", "application/zip")
        self.send_header("Content-Length", str(Path(path).stat().st_size))
        self.send_header("Content-Disposition",
                         f'attachment; filename="{download_name}"')
        self.end_headers()
        with open(path, "rb") as handle:
            while True:
                chunk = handle.read(1024 * 1024)
                if not chunk:
                    break
                self.wfile.write(chunk)

    def do_GET(self):
        if self._refuse_foreign():
            return
        parsed = urllib.parse.urlparse(self.path)
        self.path = parsed.path
        query = urllib.parse.parse_qs(parsed.query)
        if self.path == "/":
            # No webpage here, ever: this port is the native app's backend.
            self._send(200, {"ok": True, "app": "PanGen", "version": VERSION,
                             "app_version": VERSION,
                             "backend": True, "profile": ACTIVE_PROFILE,
                             "message": "This is the local backend for the "
                                        "native PanGen app. "
                                        "Open PanGen.exe."})
        elif self.path == "/ui-info":
            self._send(200, _ui_info())
        elif self.path.startswith("/job/"):
            job_id = self.path.split("/", 2)[2]
            with JOBS_LOCK:
                job = dict(JOBS.get(job_id, {"status": "error", "message": "Unknown job"}))
            if job.get("status") == "running" and job.get("progress"):
                job["progress"] = dict(job["progress"])
                job["progress"]["elapsed_seconds"] = round(
                    time.time() - job["progress"]["started_at"])
            self._send(200, job)
        elif self.path.startswith("/output/"):
            # The strict output rule, not basename-and-hope: one safe
            # PNG directly in output/, no hidden file, sidecar,
            # traversal or symlink.
            files = safe_output_files(
                [urllib.parse.unquote(self.path[8:])])
            if files:
                self._send(200, files[0].read_bytes(), "image/png")
            else:
                self._send(404, {"error": "not found"})
        elif self.path == "/output-folder":
            self._send(200, dict(output_folder_state(), ok=True))
        elif self.path == "/history":
            self._send(200, {"ok": True, "history": load_history(),
                             "limit": HISTORY_LIMIT})
        elif self.path == "/presets":
            self._send(200, {"ok": True, "presets": load_presets()})
        elif self.path == "/result-data/storage":
            self._send(200, dict(result_data_storage(), ok=True))
        elif re.fullmatch(r"/result-data/[0-9a-f]{32}", self.path):
            row = _load_result_index()["results"].get(self.path.split("/")[2])
            self._send(200 if row else 404,
                       dict(row, ok=True) if row else
                       {"ok": False, "error": "Unknown result."})
        elif re.fullmatch(r"/result-data/[0-9a-f]{32}/png", self.path):
            # The recorded folder for THIS result, so a same-named file
            # elsewhere or a parent truncated from History still loads
            # the right PNG (strict name, direct child, no symlink).
            row = _load_result_index()["results"].get(
                self.path.split("/")[2]) or {}
            name = _safe_output_name(row.get("file"))
            found = (_safe_file_in(row["output_dir"], name)
                     if name and row.get("output_dir") else None)
            if found:
                self._send(200, found.read_bytes(), "image/png")
            else:
                self._send(404, {"ok": False,
                                 "error": "That result PNG is missing."})
        elif re.fullmatch(r"/result-data/[0-9a-f]{32}/original", self.path):
            payload = stored_original_payload(self.path.split("/")[2])
            self._send(200 if payload else 404, payload or
                       {"ok": False,
                        "error": "No stored original for that result."})
        elif self.path == "/models":
            self._send(200, dict(model_packs_status(), ok=True))
        elif re.fullmatch(r"/models/download/[A-Za-z0-9]+", self.path):
            job = _model_job_snapshot(self.path.rsplit("/", 1)[1])
            self._send(200 if job else 404,
                       {"ok": bool(job), "job": job} if job else
                       {"ok": False, "error": "Unknown model download."})
        elif self.path.startswith("/thumb/"):
            name = urllib.parse.unquote(self.path[7:])
            try:
                size = int((query.get("size") or [THUMBNAIL_MAX])[0])
                thumb = output_thumbnail(name, size=size)
            except ValueError as exc:
                self._send(400, {"ok": False, "error": str(exc)})
                return
            except Exception:
                thumb = None
            if thumb:
                self._send(200, thumb.read_bytes(),
                           "image/png" if thumb.suffix == ".png"
                           else "image/jpeg")
            else:
                self._send(404, {"error": "not found"})
        elif self.path == "/health":
            self._send(200, {"ok": True, "app": "PanGen", "comfyui": COMFY_URL, "profile": ACTIVE_PROFILE,
                             **_backend_identity(),
                             "installed_modes": installed_modes(),
                             "wallpaper_models": wallpaper_models(),
                             "default_wallpaper_model": default_wallpaper_model_key(),
                             **_edit_models_payload(),
                             "logo_general_model": KLEIN_FILES["unet"],
                             "klein_model": KLEIN_FILES["unet"]})
        else:
            self._send(404, {"error": "not found"})

    def do_DELETE(self):
        if self._refuse_foreign():
            return
        self.path = urllib.parse.urlparse(self.path).path
        history = re.fullmatch(r"/history(?:/([A-Za-z0-9]+))?", self.path)
        preset = re.fullmatch(r"/presets/([A-Za-z0-9]+)", self.path)
        if history:
            # Records only; deleting a file is POST /delete-result.
            self._send(200, {"ok": True,
                             "removed": delete_history(history.group(1))})
        elif preset:
            self._send(200, {"ok": True,
                             "removed": delete_preset(preset.group(1))})
        else:
            self._send(404, {"error": "not found"})

    def do_POST(self):
        if self._refuse_foreign():
            return
        self.path = urllib.parse.urlparse(self.path).path
        cancel = re.fullmatch(r"/job/([A-Za-z0-9]+)/cancel", self.path)
        if cancel:
            job_id = cancel.group(1)
            event = CANCEL_EVENTS.get(job_id)
            with JOBS_LOCK:
                running = JOBS.get(job_id, {}).get("status") == "running"
            if event is None or not running:
                self._send(200, {"ok": False, "message": "That job is not running."})
                return
            event.set()
            # No blind /interrupt here: it could stop somebody else's
            # running prompt while PanGen's was only queued.  The job
            # loop sees the event within its poll, refreshes the queue
            # state, then deletes a pending prompt or interrupts only
            # its own running one (_stop_comfy_prompt).
            _set_job(job_id, message="Cancelling...")
            self._send(200, {"ok": True, "interrupted": False})
            return
        model_cancel = re.fullmatch(
            r"/models/download/([A-Za-z0-9]+)/cancel", self.path)
        if self.path not in ("/route", "/unified", "/edit", "/generate",
                             "/logo", "/general", "/batch-zip",
                             "/open-output", "/history", "/presets",
                             "/set-wallpaper", "/models/download",
                             "/models/remove", "/decode-webp",
                             "/delete-result", "/delete-all", "/output-folder",
                             "/upscale-identify",
                             "/result-data/clear-wallpaper-state",
                             "/shutdown-backend") and not model_cancel:
            self._send(404, {"error": "not found"})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if length < 0:
                raise ValueError
        except ValueError:
            self._send(400, {"ok": False, "error": "That request had an invalid size."})
            return
        try:
            raw = self.rfile.read(length).decode("utf-8") if length else ""
        except UnicodeDecodeError:
            self._send(400, {"ok": False, "error": "That request was not valid text."})
            return
        if self.path == "/batch-zip" and "application/x-www-form-urlencoded" in (
                self.headers.get("Content-Type") or ""):
            # A plain form post is still accepted alongside JSON, so a
            # client can stream a 50-image zip to disk.
            form = urllib.parse.parse_qs(raw)
            try:
                payload = {"files": json.loads((form.get("files") or ["[]"])[0])}
            except Exception:
                self._send(400, {"ok": False, "error": "That batch file list was not valid JSON."})
                return
        else:
            try:
                payload = json.loads(raw) if raw else {}
            except Exception:
                self._send(400, {"ok": False, "error": "That request was not valid JSON."})
                return
        if not isinstance(payload, dict):
            self._send(400, {"ok": False, "error": "That request must be a JSON object."})
            return
        if self.path == "/shutdown-backend":
            # Closing the window stops the backend (panhead2016, 2026-12-14),
            # and an update replaces a stale one the same way.  Answer
            # first, then leave from another thread: os._exit, because a
            # clean server shutdown can wait on idle keep-alive
            # connections and worker threads, and everything on disk is
            # already written atomically (history, presets, outputs,
            # partial downloads).  Loopback only, like the whole server.
            # The window asks first when active_jobs says work is running.
            self._send(200, {"ok": True, **_backend_identity(),
                             "message": "Backend stopping."})
            self.wfile.flush()
            _exit_backend_soon()
            return
        if model_cancel:
            event = MODEL_CANCEL_EVENTS.get(model_cancel.group(1))
            if event is None:
                self._send(404, {"ok": False, "error": "Unknown model download."})
                return
            event.set()
            self._send(200, {"ok": True,
                             "message": "Cancelling; partial files are kept."})
            return
        if self.path in ("/history", "/presets", "/set-wallpaper",
                         "/models/download", "/models/remove"):
            try:
                if self.path == "/history":
                    # Workers record history themselves; this is the
                    # fallback for a finished output named by the client.
                    files = safe_output_files([payload.get("file", "")])
                    if not files:
                        raise ValueError("That file is not an output PNG.")
                    info = {k: payload.get(k) for k in
                            ("kind", "output", "model", "model_key", "seed",
                             "mode", "source_name",
                             "native_generation_resolution",
                             "final_file_resolution", "transparent_file",
                             "intermediate_file", "trim_logo", "trimmed",
                             "trim_padding_px", "pre_trim_size",
                             "original_size", "stage1_model",
                             "stage1_model_file", "stage1_prompt_sent",
                             "stage1_key_colour", "stage1_key_colour_hex",
                             "stage1_key_colour_rgb",
                             "stage1_key_colour_saturated_fractions",
                             "stage1_native_resolution", "stage1_megapixels",
                             "stage1_oom_fallback", "stage2_method",
                             "stage2_model", "stage2_model_file",
                             "stage2_detail", "stage2_native_resolution",
                             "stage2_key_screen",
                             "stage2_birefnet_installed",
                             "stage2_birefnet_error", "caveat",
                             "prompt", "prompt_sent", "prompt_route",
                             "model_label", "model_files", "qwen_variant",
                             "passes", "outpaint_passes", "app_version",
                             "version")}
                    info["file"] = files[0].name
                    info["output_dir"] = str(files[0].parent)
                    if not _safe_output_name(info.get("transparent_file")):
                        info["transparent_file"] = None
                    if not _safe_output_name(info.get("intermediate_file")):
                        info["intermediate_file"] = None
                    self._send(200, {"ok": True,
                                     "entry": record_history(info, payload)})
                elif self.path == "/presets":
                    self._send(200, {"ok": True, "preset": save_preset(
                        payload.get("name"), payload.get("prompt", ""),
                        payload.get("settings"))})
                elif self.path == "/set-wallpaper":
                    files = safe_output_files([payload.get("file", "")])
                    if not files:
                        raise ValueError("That file is not an output PNG.")
                    ok, message = set_windows_wallpaper(files[0])
                    self._send(200, {"ok": ok, "message": message})
                elif self.path == "/models/download":
                    job_id = start_model_download(
                        payload.get("pack"),
                        licence_accepted=payload.get("licence_accepted") is True)
                    self._send(200, {"ok": True,
                                     "job": _model_job_snapshot(job_id)})
                else:  # /models/remove; confirm must be exactly true
                    self._send(200, dict(remove_model_pack(
                        payload.get("pack"),
                        confirm=payload.get("confirm") is True), ok=True))
            except ValueError as exc:
                self._send(400, {"ok": False, "error": str(exc)})
            return
        if self.path == "/delete-result":
            # The Delete button: history row and actual output file.
            # A refused name is 400; a locked file is 409 with the
            # history row still there to try again from.
            if not isinstance(payload, dict):
                self._send(400, {"ok": False,
                                 "error": "That is not an output PNG "
                                          "this app can delete."})
                return
            try:
                self._send(200, delete_result(payload.get("file"),
                                              payload.get("id")))
            except ValueError as exc:
                self._send(400, {"ok": False, "error": str(exc)})
            except OSError as exc:
                self._send(409, {"ok": False, "error": str(exc)})
            return
        if self.path == "/delete-all":
            # The Delete all button (2.0.3): every result in the
            # current output folder, each through delete_result().
            # preview counts the scope for the confirmation and
            # deletes nothing; a locked file lands in the answer's
            # failed list with its history row kept, never a 409
            # that would abandon the rest of the folder.
            if not isinstance(payload, dict):
                self._send(400, {"ok": False,
                                 "error": "That request was not valid."})
                return
            try:
                self._send(200, delete_all_results(
                    preview=payload.get("preview") is True))
            except ValueError as exc:
                self._send(400, {"ok": False, "error": str(exc)})
            return
        if self.path in ("/upscale-identify",
                         "/result-data/clear-wallpaper-state"):
            try:
                if self.path == "/upscale-identify":
                    raw = _payload_bytes(payload, "Upscale")
                    found = identify_upscale_input(
                        raw, explicit_id=payload.get("source_result_id"))
                    manifest = found.pop("manifest", None)
                    if manifest:
                        found["coordinate_size"] = manifest["coordinate_size"]
                        found["original_size"] = manifest["original"]["oriented_size"]
                    self._send(200, dict(found, ok=True))
                else:
                    self._send(200, clear_wallpaper_state(
                        confirm=payload.get("confirm") is True))
            except ValueError as exc:
                self._send(400, {"ok": False, "error": str(exc)})
            return
        if self.path == "/decode-webp":
            try:
                self._send(200, decode_webp_for_display(payload))
            except ValueError as exc:
                self._send(400, {"ok": False, "error": str(exc)})
            return
        if self.path == "/output-folder":
            if _active_generation_jobs():
                self._send(409, {"ok": False, "error":
                                 "A generation is running, so the output "
                                 "folder was not changed. Let it finish or "
                                 "cancel it first."})
                return
            try:
                state = set_output_folder(payload.get("path"),
                                          reset=payload.get("reset") is True)
            except ValueError as exc:
                self._send(400, {"ok": False, "error": str(exc)})
                return
            self._send(200, dict(state, ok=True))
            return
        if self.path == "/open-output":
            state = output_folder_state()
            self._send(200, {"ok": False, "path": state["path"],
                             "available": state["available"],
                             "error": state["error"],
                             "message": f"Outputs are in {state['path']}"})
            return
        if self.path == "/batch-zip":
            files = payload.get("files") or []
            if not isinstance(files, list):
                self._send(400, {"ok": False, "error": "Batch files must be a list."})
                return
            if not safe_output_files(files):
                self._send(404, {"error": "No batch files to download."})
                return
            handle, temp_name = tempfile.mkstemp(
                prefix="pangen-batch-", suffix=".zip")
            os.close(handle)
            try:
                write_batch_zip(files, temp_name)
                self._send_file(temp_name, "pangen-batch.zip")
            finally:
                Path(temp_name).unlink(missing_ok=True)
            return
        if self.path == "/route":
            try:
                route = decide_route(bool(payload.get("has_image")),
                                     payload.get("action", "auto"),
                                     payload.get("output", "auto"),
                                     payload.get("prompt", ""),
                                     payload.get("input_size"),
                                     has_mask=bool(payload.get("has_mask")),
                                     is_batch=bool(payload.get("batch")),
                                     options=payload)
                # Fresh edit rows ride with every route answer: files
                # changed outside the app update the picker and the
                # concrete job/queue pick together, never one alone.
                self._send(200, dict(route, ok=True,
                                     **_edit_models_payload()))
            except Exception as exc:
                refusal = {"ok": False, "error": str(exc),
                           **_edit_models_payload()}
                if isinstance(exc, RouteRefusal):
                    # Keep the decided kind (and the refused model) so
                    # an Auto edit with missing Qwen keeps its picker.
                    refusal.update(route=exc.route,
                                   edit_model_key=exc.edit_model_key)
                self._send(200, refusal)
            return
        _prune_jobs()
        job_id = uuid.uuid4().hex
        CANCEL_EVENTS[job_id] = threading.Event()
        with JOBS_LOCK:
            JOBS[job_id] = {"status": "running", "message": "Starting...", "results": []}
        if self.path == "/unified":
            threading.Thread(target=_unified_worker, args=(job_id, payload), daemon=True).start()
        elif self.path == "/edit":
            threading.Thread(target=_edit_worker, args=(job_id, payload), daemon=True).start()
        elif self.path == "/generate":
            threading.Thread(target=_job_worker, args=(job_id, payload), daemon=True).start()
        else:  # legacy /logo and /general, kept working
            threading.Thread(target=_klein_worker, args=(job_id, payload, self.path[1:]), daemon=True).start()
        self._send(200, {"job_id": job_id})


def main():
    # Backend only: never opens a browser or any other window, whatever
    # the environment says.  (WALLPAPER_APP_NO_BROWSER may still be set by
    # older scripts; it is simply irrelevant now.)  The native program
    # starts this, waits for /health, and shows its own window.
    OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
    try:
        migrate_sidecars()
    except Exception:
        pass            # logged in app-data/logs; never blocks serving
    server = ThreadingHTTPServer((HOST, PORT), Handler)
    print(f"PanGen {VERSION} backend: http://{HOST}:{PORT}/")
    print(f"ComfyUI: {COMFY_URL}")
    server.serve_forever()


if __name__ == "__main__":
    main()
