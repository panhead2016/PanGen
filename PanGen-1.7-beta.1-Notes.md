# PanGen 1.7-beta.1 — AMD beta

**AMD beta — untested on real AMD hardware.** Numbering, plainly: an
AMD 1.6-beta.1 pre-release already existed, then stable 1.5.1, 1.6 and
1.6.1 followed, so this beta is 1.7-beta.1. It ports everything stable
gained in those releases to the six Nvidia/AMD 8/12/16 GB profiles.
Nvidia matches stable 1.6.1. **No AMD card has run it yet** — a real
newer AMD 16 GB PC is the proof gate, and one card passing would not
prove the other tiers.

Anyone on 1.6-beta.1: use this beta Setup by hand. Do not take a stable
update for a beta folder; stable Setup refuses beta folders, beta Setup
refuses stable or unproven folders, and this beta never installs stable
over its own folder. Stable 1.6/1.6.1 are older than 1.7-beta.1 and are
never offered as an update. Betas are manual.

## Who it is for

A tester with a newer AMD card, ideally 16 GB, Windows 11, the latest
AMD Adrenalin driver (reboot after installing it), and 32 GB of system
RAM recommended. RX 7600/XT and RDNA2 or older are not supported — the
RX 7600 XT is 16 GB but still unsupported. Changing vendor needs a
fresh folder. Models download separately; outputs stay PNG.

## What is new since 1.6-beta.1

- **Install detection.** Setup reads the folder and version it
  registered, ignores stale or corrupt entries, restores the saved
  profile, refuses a downgrade, and refuses a stable or unproven folder
  plainly instead of overwriting it. Clean wallpaper names: Qwen v2,
  Qwen v2 · Original, Qwen v1 · Big zoom-out (test); internal IDs
  unchanged.
- **Qwen Edit and Just the logo.** Base Qwen-Image 2.1 instruction
  editing, no ausboss LoRA, ComfyUI's official recipe, your prompt sent
  exactly as typed, 25 Edit / 40 logo steps, separate remembered picks,
  and a plain refusal if Qwen is missing — never silent Klein.
  - **AMD 16 GB:** same INT8 trio and stable 16 GB sizes (Standard 1536,
    about 2.36 MP; Safe 992). **Experimental and untested on real AMD.**
    Test Safe first and check the picture is not black.
  - **AMD 12 GB stays Klein Edit/logo.** Nvidia RTX 3060 CUDA evidence
    does not prove Windows ROCm INT8, and no credible single-card
    Windows AMD 12 GB Qwen-Image 2.1 INT8 run was found; the AMD INT8
    proof found was a 32 GB card. Offering a 17.29 GB download on that
    evidence would not be honest.
  - AMD 8 GB stays Klein only. Nvidia 12 GB keeps its optional unticked
    17.29 GB Qwen Edit pack; no Qwen wallpaper on 12 GB.
- **Full-resolution upscale, JSON out of output.** New wallpapers keep
  the raw native frame, previous stage where staged, exact original
  bytes and placements in local app-data. Upscaling that exact file
  renders each layer from its real source with a remeasured seam,
  disclosed cascades and tiling, and strict ID/pixel-hash matching.
  AMD 8 GB keeps a 32 MP final cap; other profiles 64 MP. Outputs are
  PNGs only, sidecars live in app-data, foreign JSON is untouched, and
  Models shows wallpaper-data storage and clear-out.

## Enabled, disabled, unverified

- AMD 16 GB: Qwen INT8 wallpaper and Edit/logo experimental, Klein FP8,
  core tiled upscale, CPU BiRefNet. Fill Q6_K experimental and unticked.
  Q8_0 disabled.
- AMD 12 GB: Klein FP8, upscale, CPU background removal. Fill Q3_K_S
  experimental and unticked. No Qwen.
- AMD 8 GB: reduced Klein sizes, edits about 0.6 MP, 32 MP upscale cap,
  CPU background removal. No Qwen, no Fill.
- Unverified: all real AMD behaviour — detection, the current AMD
  portable, Qwen INT8 wallpaper/Edit, Klein FP8, GGUF Fill speed,
  upscale seams, cascades, tiling and driver behaviour.

## Exact friend test steps (AMD 16 GB)

Close games and other GPU apps first. Note the exact GPU, VRAM,
Adrenalin driver version, Windows version and system RAM. Time each
step and say whether the picture is correct, black, noisy or wrong —
"it finished" alone is not a pass.

1. Install with `PanGen-Setup-1.7-beta.1.exe` into a fresh folder (or
   point it at the old 1.6-beta.1 beta folder; never a stable folder).
   Confirm Setup detected the AMD card and AMD 16 GB, or say exactly
   what it showed. Leave Fill unticked for the first pass. Note the
   model download total Setup showed and whether downloads resumed
   cleanly if interrupted.
2. Open PanGen. Help & limits → About → **Copy diagnostics**; save that
   text. Press **Check for updates**: it should say no newer full
   release than 1.7-beta.1 (stable 1.6.1 must not be offered), or name
   a future newer stable and refuse to install it here.
3. Edit image → Remove background on a small photo (CPU BiRefNet).
4. Create image, Safe, small/square, one candidate (first Klein).
5. Make wallpaper, one ordinary photo, iPhone, **Safe**, Qwen v2, one
   candidate. Check it is not black, then the same photo **Standard**.
6. Edit image → Whole image, **Qwen**, **Safe** first, one clear
   instruction. Check not black and that it followed the instruction.
   Then Standard if Safe passed. The whole frame is regenerated, so
   faces and text can drift — say how much.
7. Edit image → Just the logo with Qwen on a logo screenshot. Proofread
   the lettering at zoom; transparent PNG expected.
8. Make one ultrawide wallpaper, then Upscale that exact file to exact
   7680x2160. PanGen should say full-resolution wallpaper data was
   found before Generate. Judge the seam at zoom. Also try 2x on a
   smaller new wallpaper.
9. Check the output folder holds PNGs only — no JSON beside them.
   Models should show a wallpaper-data total.
10. Optional last: download FLUX.1 Fill Q6_K in Models and try one
    Paint area. Time it; GGUF on Windows AMD may be very slow. Stop and
    send logs rather than waiting hours.
11. On any failure, do not change flags first. Failure can look like a
    black or noisy picture, a wrong picture that still "finished", HIP
    out of memory, a driver/kernel crash, NaN, very slow GGUF, or a
    visible upscale seam/cascade/tiling join. Dynamic VRAM is the named
    next test after a HIP out-of-memory failure, not a default.

## Logs to send back

Copy diagnostics text, `logs/setup.log`, `logs/launcher.log`,
`logs/diagnostics.txt`, the full last ComfyUI error shown in PanGen,
exact GPU/VRAM/driver/Windows/RAM, which step failed, timings, and the
result PNG or a screenshot if the picture was wrong. No token or
password is needed.

## Downloads

| File | SHA-256 |
|---|---|
| `PanGen-Setup-1.7-beta.1.exe` | `2e5ad2967494308a4712fcc22c35d1716ff99d7290d4667fa59912b33facdaaa` |
| `PanGen-1.7-beta.1.zip` | `00b8d427b17ce26f5b262f8f3214a8bfaa391cd31fa2ed52c02410e99f62e9b4` |

© Panhead Industries. panhead2016.
