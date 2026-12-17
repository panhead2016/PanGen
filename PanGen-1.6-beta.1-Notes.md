# PanGen 1.6-beta.1 — AMD beta

**AMD beta — untested on real AMD hardware.** A test build for one
job: find out whether PanGen's AMD profiles work on a real AMD card.
Nvidia behaviour is 1.5 aside from cleaner profile names and the beta
version. This is a prerelease, so stable 1.5 will not be offered it by
its updater. Later betas are manual; this beta only pops up for a
newer full release.

## Who it is for

A tester with a newer AMD card, ideally 16 GB (for example RX 9070/XT
or RX 7800 XT), Windows 11, the latest AMD Adrenalin driver (reboot
after installing it), and 32 GB of system RAM recommended. RX 7600/XT
and RDNA2 or older are not supported by the beta.1 portable. Profiles:
Nvidia 8 GB, Nvidia 12 GB, Nvidia 16 GB, AMD 8 GB, AMD 12 GB,
AMD 16 GB. Changing vendor needs a fresh folder.

## Enabled, disabled, unverified

- AMD 16 GB: same Qwen INT8 ConvRot + ausboss files as Nvidia 16 GB,
  Klein FP8 Edit/Create, core tiled upscale, CPU BiRefNet background
  removal. FLUX.1 Fill Q6_K experimental and unticked. Q8_0 disabled.
- AMD 12 GB: Klein FP8, upscale, CPU background removal. Fill Q3_K_S
  experimental and unticked. No Qwen.
- AMD 8 GB: reduced Klein sizes, edits about 0.6 MP, upscale capped
  at 32 MP final, CPU background removal. No Qwen, no Fill.
- Unverified: the exact current AMD portable stack, Qwen INT8 +
  ausboss on 16 GB AMD, Klein FP8 on RDNA3, GGUF Fill correctness and
  speed, and AMD 8/12 GB anything. One card passing does not prove
  the other tiers. Models download separately; outputs stay PNG.

## Exact friend test steps (AMD 16 GB)

Close games and other GPU apps first. Note the exact GPU, VRAM,
Adrenalin driver version, Windows version and system RAM. Time each
step and say whether the picture is correct, black, noisy or wrong —
"it finished" alone is not a pass. PanGen has no no-LoRA Qwen mode in
the UI, so that research step is not invented here.

1. Install with `PanGen-Setup-1.6-beta.1.exe` into a fresh folder.
   Confirm Setup detected the AMD card and AMD 16 GB (or say exactly
   what it showed). Leave Fill unticked for the first pass.
2. Open PanGen. Help & limits → About → **Copy diagnostics**; save
   that text.
3. Edit image → Remove background on a small photo (CPU BiRefNet).
4. Upscale a small image 2x.
5. Create image, Safe, small/square, one candidate (Klein).
6. Make wallpaper, one ordinary photo, iPhone, **Safe**, Training
   prompt, one candidate (Qwen). Check it is not black.
7. Same photo, **Standard**, one candidate.
8. If relevant, upscale an ultrawide result to exact 7680x2160.
9. Optional last: download FLUX.1 Fill Q6_K in Models and try one
   Paint area or Fill wallpaper. Time it; GGUF on Windows AMD may be
   very slow. Stop and send logs rather than waiting hours.
10. On any failure, do not change flags first. Dynamic VRAM is the
    named next test after a HIP out-of-memory failure, not a default.

## Logs to send back

Copy diagnostics text, `logs/setup.log`, `logs/launcher.log`,
`logs/diagnostics.txt`, the full last ComfyUI error shown in PanGen,
exact GPU/driver/Windows/RAM, which step failed, timing, and the
result PNG or a screenshot if the picture was wrong. No token or
password is needed.

## Downloads

| File | SHA-256 |
|---|---|
| `PanGen-Setup-1.6-beta.1.exe` | `07f15da3ae713337ea569a95eaf3b7de49acb67caebf85f9c289d368a7463484` |
| `PanGen-1.6-beta.1.zip` | `83cf890094c8bb1cd1d1e49319e8c5d3d9bd00988d5c691b885d98c8489cbd94` |

© Panhead Industries. panhead2016.
