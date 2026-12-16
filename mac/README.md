# PanGen for Mac

**1.0-beta.1 — UNTESTED ON REAL MAC HARDWARE.** Cross-built on Linux
(.NET 8 + Avalonia 11.2.8, osx-arm64 self-contained, hand-assembled
`.app`, rcodesign ad-hoc signature, ZIP only — no DMG, no Apple
`codesign --verify`, no CI launch test). A panhead2016 production,
Panhead Industries.

Local image studio for Apple Silicon, macOS 26.2+, designed for 16 GB
unified memory. The engine is pinned mlx-serve v26.12.4, downloaded on
first run and run as a private loopback server (one resident model).
Models are never bundled.

## What's in

- **Make wallpaper** — Qwen-Image 2.1 MLX 4-bit + ausboss outpaint LoRA
  v2, Training prompt by default (Original prompt kept), staged
  generative outpaint inside the model's training range (≥45% known, at
  most 1.0× a side), flat `#808080`, whole photo never cropped, original
  composited back with the v4 seam treatment (edge-band tone fit with
  refusal, local gain map, both-sides boundary correction,
  continuation-safe line repair, subject-protected feather, measured
  texture match). About 1 MP a stage because the engine conditions Qwen
  references at about 1024×1024; Safe tier about 0.6 MP; one OOM retry in
  Safe. iPhone/iPad/ultrawide/Mac/4K/1440p/1080p plus Square/Landscape/
  Portrait (final = native), optional exact 7680×2160 sized up.
- **Edit image / Create image** — FLUX.2 Klein 4B 4-bit, optional
  download. Instruction edit only; the engine has no masks.
- **Resize** — plain Lanczos, labelled as not AI. mlx-serve has no AI
  upscale endpoint.
- Batch with failure isolation, real SSE progress with terminal
  done/error/cancelled/stopped states, cancel by disconnect, persistent
  output folder, PNG + JSON sidecars, History, first-run Setup with
  machine checks, licence acceptance, resume-capable checksum-verified
  downloads, logs and Copy diagnostics. Closing the app stops the engine
  it started.

## What's out, plainly

Mask/Fill repair, AI upscale, logo cutout cleanup, 1.75 MP canvases, an
updater, queue restore after quitting, segmented parallel downloads
(one connection, real speed shown), DMG, notarization.

Port differences from Windows, stated in code and sidecars: Gaussian blur
is a three-box approximation by sigma (not byte-exact Pillow), grain is
deterministic from the job seed, and mlx-serve has no sampler/scheduler/
denoise fields (fixed FlowMatchEuler, ~1 MP reference conditioning,
4-bit weights). Same seed ≠ same Windows image.

## Build

```bash
dotnet run --project Tests -c Release          # core + fake-engine tests
DOTNET=dotnet RCODESIGN=/path/to/rcodesign scripts/build-mac.sh
```

`scripts/build-mac.sh` documents what a future macOS host would do with
Apple's `codesign`/`hdiutil`; none of that was done for 1.0-beta.1.

## Licences

PanGen's own code carries no invented licence file in this beta.
Third-party pieces stay their owners': Qwen-Image 2.1 + ausboss LoRA
under the Qwen Research License (non-commercial only; downloaded after
acceptance), FLUX.2 Klein 4B Apache-2.0, mlx-serve MIT with its notices,
.NET/Avalonia/SkiaSharp/HarfBuzz under their own licences. See About in
the app.
