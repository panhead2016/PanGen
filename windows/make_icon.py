#!/usr/bin/env python3
"""Generate icon.png / icon.ico: G1 cast iron and amber -- dark rounded
square, amber dusk, mountains and a spark. Plain PIL, no assets needed."""
from pathlib import Path

from PIL import Image, ImageDraw

HERE = Path(__file__).resolve().parent
S = 512


def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
# Vertical dusk gradient inside a rounded square.
grad = Image.new("RGB", (1, S))
for y in range(S):
    t = y / (S - 1)
    grad.putpixel((0, y), lerp((23, 20, 18), (120, 74, 30), t) if t < 0.62
                  else lerp((120, 74, 30), (217, 142, 50), (t - 0.62) / 0.38))
grad = grad.resize((S, S))
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle([8, 8, S - 8, S - 8], radius=104, fill=255)
img.paste(grad, (0, 0), mask)

d = ImageDraw.Draw(img)
# Sun / moon.
d.ellipse([330, 92, 420, 182], fill=(255, 224, 168, 255))
# Back ridge, then front ridge in near-black cast iron.
d.polygon([(0, 360), (130, 220), (240, 320), (340, 240), (512, 370), (512, 512), (0, 512)],
          fill=(61, 42, 23, 255))
d.polygon([(0, 430), (170, 300), (300, 410), (400, 330), (512, 430), (512, 512), (0, 512)],
          fill=(18, 16, 14, 255))
# Four-point spark, top left.
cx, cy, r, w = 128, 128, 62, 13
d.polygon([(cx, cy - r), (cx + w, cy - w), (cx + r, cy), (cx + w, cy + w),
           (cx, cy + r), (cx - w, cy + w), (cx - r, cy), (cx - w, cy - w)],
          fill=(245, 240, 232, 255))
cx, cy, r, w = 228, 86, 26, 6
d.polygon([(cx, cy - r), (cx + w, cy - w), (cx + r, cy), (cx + w, cy + w),
           (cx, cy + r), (cx - w, cy + w), (cx - r, cy), (cx - w, cy - w)],
          fill=(255, 240, 210, 235))
# Re-apply the rounded corners the ridges painted over.
img.putalpha(mask)

img.save(HERE / "icon.png")
img.save(HERE / "icon.ico",
         sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("wrote", HERE / "icon.png", HERE / "icon.ico")
