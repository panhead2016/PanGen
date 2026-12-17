# PanGen for Mac

**2.0-beta.3 — the final Windows 2.0 face (E1 + F1b + G1 + H1), on top of
beta.2's segmented downloads, auto-updater and engine memory-cap fix.** Cross-built on Linux
(.NET 8 + Avalonia 11.2.8, osx-arm64 self-contained single-file publish,
hand-assembled `.app`, rcodesign ad-hoc signature, ZIP only — no DMG,
no notarization, no CI launch test). 1.0-beta.1 launched on a real Mac
(Apple M5, 16 GB, macOS 27.2) only after clearing quarantine with
`xattr -dr com.apple.quarantine` — its loose managed .dll files in
Contents/MacOS could not be sealed by rcodesign, so macOS called it
"damaged". 2.0-beta.1 single-file publishes so Contents/MacOS holds only
Mach-O and the whole bundle seals (build fails if any file is unsealed);
it is still ad-hoc signed and not notarized, so first launch may still
need Open Anyway or the xattr command. This build itself is untested on
real Mac hardware. A panhead2016 production,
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
- **Edit / Create** — the Model dropdown in Options is the only model
  choice (no Best quality switch, same as final Windows 2.0): Qwen =
  Qwen-Image 2.1 4-bit without the outpaint LoRA, prompt verbatim,
  25 steps; Klein (fast) = FLUX.2 Klein 4B 4-bit, optional download.
  Wallpaper's dropdown says Qwen v2; its Standard/Safe canvas is a
  separate Canvas choice. Instruction edit only; the engine has no
  masks.
- **2.0 final interface (E1/F1b/G1/H1)** — left control panel +
  results right, cast iron + amber (no purple), Output folder button
  first on the toolbar's right, results grid newest-first with
  latest-60 restore, progress tile, NEW badge, green Complete! banner
  + steak-sizzle sound (afplay; Settings toggle), F1b tile buttons
  (Upscale, Before/after when a before exists, Open folder, Save a
  copy, Use as next input) + ··· menu (Make another size, Edit this,
  Favorite, Set as wallpaper, Copy image, Details, Delete), full-size
  view on picture click/Spacebar (no inspector, no right-click menu),
  whole-tile hover in colour/border only, favorites (no results
  search bar), drop anywhere, paste, status bar, first-run download
  banner.
- **Plain-background vertical method** (Windows 1.6.4) — measured plain
  backgrounds get the plain Scene sentence on the first attempt and the
  one-stage exception inside the training kept range.
- **Resize** — plain Lanczos, labelled as not AI. mlx-serve has no AI
  upscale endpoint.
- Batch with failure isolation, real SSE progress with terminal
  done/error/cancelled/stopped states, cancel by disconnect, persistent
  output folder, PNG + JSON sidecars, History, first-run Setup with
  machine checks, licence acceptance, resume-capable checksum-verified
  downloads, logs and Copy diagnostics. Closing the app stops the engine
  it started.

## What's out, plainly

Mask/Fill repair, Paint, AI upscale (Upscale is Lanczos, labelled),
Cut out a logo / Remove background, 1.75 MP canvases, DMG,
notarization.

New in 2.0-beta.3: the E1/F1b/G1/H1 interface above;
the Model dropdown as sole model choice; Complete! banner + sizzle.
Kept from 2.0-beta.2: downloads in 64 MiB segments over up to 12
connections, resuming a beta.1 single-stream partial as the prefix
(no byte refetched); a Mac-only auto-updater (mac-v* pre-releases,
digest-verified ZIP, in-place PanGen.app swap, Application Support
untouched, quarantine stripped from the verified bundle only); an
explicit --max-resident-mem cap per RAM tier (14336MB on 16 GB —
the automatic low-memory cap of 11.84 GB was below Qwen's 12.43 GB
estimate and refused every load on a real Mac); History
rerun/delete; queue restore + pause + retry-failed; silent
repetition-QC retry (one, never surfaced); paste hardening.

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
