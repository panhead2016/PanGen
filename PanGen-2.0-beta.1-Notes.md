# PanGen 2.0-beta.1 — AMD beta

**AMD beta — untested on real AMD hardware.** Numbering, plainly: the
last AMD beta was 1.7-beta.1, a port of stable 1.6.1. This beta ports
the final stable **2.0** — the build Dalton approved on real Windows
("Look incredible. That's the one.") — so it is **2.0-beta.1**. It is
a GitHub pre-release only; stable 2.0 stays the Latest release, and
this beta is not in the PanGen Releases space. **No AMD card has run
it yet** — a real newer AMD 16 GB PC is the proof gate, and one card
passing would not prove the other tiers.

Anyone on 1.7-beta.1: use this beta Setup by hand. Do not take a
stable update for a beta folder; stable Setup refuses beta folders,
beta Setup refuses stable or unproven folders, and this beta never
installs stable over its own folder. Betas are manual.

## Who it is for

A tester with a newer AMD card, ideally 16 GB, Windows 11, the latest
AMD Adrenalin driver (reboot after installing it), and 32 GB of system
RAM recommended. RX 7600/XT and RDNA2 or older are not supported — the
RX 7600 XT is 16 GB but still unsupported. Changing vendor needs a
fresh folder. Nvidia profiles are included and match stable 2.0.
Models download separately; outputs stay PNG.

## What is new since 1.7-beta.1

Everything stable gained in 1.6.2–2.0, on the six Nvidia/AMD
8/12/16 GB profiles:

- Latest-60 results restore as working cards, the plain-background
  wallpaper method with the repetition backstop, and Qwen Create.
- The full 2.0 app: E1 left panel with results on the right, F1b
  buttons on every result tile (Upscale, Before/after, Open folder,
  Save a copy, Use as next input, plus the tidy ··· menu), no
  inspector and no right-click menu, the G1 cast iron + amber look,
  H1 whole-tile hover (the whole tile lights, colour only, nothing
  moves), the green Complete! banner with the steak-sizzle sound,
  History/results newest first.
- **No Best quality toggle.** The Model dropdown in Options is the
  one model choice, exactly as in stable 2.0; your saved model picks
  carry over untouched.
- No results search bar. Output folder is an obvious button, first
  in the toolbar. The installer hides its log behind **Show logs**
  (it opens by itself on failure) and has the **All models** button.

## Enabled, disabled, unverified

- AMD 16 GB: Qwen INT8 wallpaper and Edit/logo experimental, Klein
  FP8, core tiled upscale, CPU BiRefNet. Fill Q6_K experimental and
  unticked. Q8_0 disabled.
- AMD 12 GB: Klein FP8, upscale, CPU background removal. Fill
  Q3_K_S experimental and unticked. No Qwen.
- AMD 8 GB: reduced Klein sizes, edits about 0.6 MP, 32 MP upscale
  cap, CPU background removal. No Qwen, no Fill.
- Unverified: all real AMD behaviour — detection, the current AMD
  portable, Qwen INT8 wallpaper/Edit, Klein FP8, GGUF Fill speed,
  upscale seams, cascades, tiling and driver behaviour.

## Exact friend test steps (AMD 16 GB)

Close games and other GPU apps first. Note the exact GPU, VRAM,
Adrenalin driver version, Windows version and system RAM. Time each
step and say whether the picture is correct, black, noisy or wrong —
"it finished" alone is not a pass.

1. Install with `PanGen-Setup-2.0-beta.1.exe` into a fresh folder
   (or point it at the old 1.7-beta.1 beta folder; never a stable
   folder). Confirm Setup detected the AMD card and AMD 16 GB, or
   say exactly what it showed. Leave Fill unticked for the first
   pass.
2. Wallpaper: extend a photo to iPhone at Safe first — check the
   picture is not black — then Standard, then Ultrawide.
3. Edit one photo with Qwen (Safe first), then Klein, and compare.
4. Create one image from words. Upscale one result. Cut out a logo.
5. Send back the exact GPU/driver, the timings, and anything that
   looks wrong, with logs\setup.log and logs\launcher.log.
