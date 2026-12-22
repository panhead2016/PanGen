# PanGen 2.2.12 QA — A sampler error no longer ends a logo cutout

**Release:** PanGen 2.2.12 (patch). **Date:** December 21, 2026.
**Artefacts:** `PanGen-Setup-2.2.12.exe` — 72,542,207 bytes,
SHA-256 `715fac04bef631e8b0072d6514ae378e09ef2d6aa8c160ae9702e779ce9518c6`;
`PanGen-2.2.12.zip` — 68,084,519 bytes,
SHA-256 `df54a206f3d816d6d099a4d3d6dd36b9edb670c8a1016ed6bfe0a603e7d125d0`.
The canonical `PanGen-Setup.exe` / `PanGen.zip` in `your_files/`
are byte-identical copies (same hashes). GitHub release
492229691 (tag `v2.2.12`, Latest, not a pre-release), commit
`e8f8f2b40776cfdd1bebb64216afc4dc28928298`; both assets read back
from GitHub with exact sizes and hashes.

## The failure

The first 2.2.11 run of Cut out a logo (Qwen) on the clean
1200×1084 backglass reproduction — the file that had produced
the first full-lockup success on 2.2.10 an hour earlier (seed
904434168) — failed outright at Stage 1 of 2: "ComfyUI
generation failed in KSampler: [Errno 22] Invalid argument",
35 seconds elapsed, 0%, status Stopped. Extra instructions
were empty. Something 2.2.11 changed was the standing
suspicion, with two named suspects: the taller crop the new
lockup definition earns (the subsidiary title line now sits
inside the located box), and the longer stage-1 prompt.

## The diagnosis (reproduce-first; the geometry is innocent)

- **The diff is small and fully accounted for.** Between the
  shipped 2.2.10 and 2.2.11 zips, `app/wallpaper_app.py`
  differs only in the version string, the two prompt texts
  (the shared lockup definition), and stage 2's thin-feature
  recovery with its wiring into the swap. The size-preparation
  code — `logo_crop_rect`, `edit_model_plan`,
  `logo_route_input`, the workflow builders — is
  byte-identical. The C# diffs are version strings only; the
  launcher is byte-identical and has served hundreds of
  KSampler jobs in this app's life.
- **Every plausible geometry checks out.** Eight candidate
  locate boxes for this photo (the 2.2.10-style box, the
  taller 2.2.11-style box including the subsidiary line, a
  generous box, top-line-only, a tight wordmark, a huge box,
  and two deliberately wrong small boxes) were pushed through
  the real chain — `parse_logo_locate_box` → `logo_crop_rect`
  → `edit_model_plan` → `logo_route_input` →
  `build_qwen_edit_workflow` — on the real 1200×1084 file.
  Every resulting native size is on the 32 grid, has even
  latent dimensions, avoids the node's own avoided 1024 side
  (the avoidance loop demonstrably fires: one tight box drops
  the node resolution 1536 → 1504, native 2272×992), respects
  the plan's short-side floor, and lands at 8,800–9,400 visual
  tokens — the same band as the full-frame shape (9,408) and
  the 2.2.10 success. The 2.2.11-style box yields native
  1920×1248; the 2.2.10-style box 2208×1088. No input the
  route can produce for this photo is an invalid sampler
  shape. This battery is pinned in
  `tests/test_pangen_2_2_12_logo_hardfail.py` so it stays true.
- **The prompt cannot produce this error either.** At 1,373
  characters it is an ordinary prompt for this app, and a text
  problem would surface in the encode node, not inside
  KSampler. The error is an `OSError` raised by ComfyUI inside
  its sampler node before any sampling progress (0% at ~35s ≈
  model load plus encode): a documented ComfyUI runtime fault
  class (ComfyUI's own issue #6178 shows this exact error in
  KSampler; the same error is documented from output-stream
  flushing and memory-map faults). Nothing PanGen sends — no
  size, prompt, seed or step count — is changed-or-invalid in
  a way that produces it.
- **The defect PanGen owns is the landing.** The crop route's
  fallback caught only `ValueError` — the blank chain's
  "no logo" outcome. A hard generation failure is a
  `ComfyError`, which extends `RuntimeError`, so it flew
  straight past the safety net and dead-ended the job, even
  though the one full-frame attempt existed for exactly this
  situation.

## The fix

In `_logo_worker`'s orchestration only (no size, prompt,
locate, swap or Klein code moves):

- A hard failure on the crop route now earns the same one
  full-frame attempt the blank outcome always had. A cancel
  still cancels (re-raised before the wider net); a route
  that already produced results never falls back (the error
  propagates with the finished results kept, as today).
- The fallback result records the original error:
  `locate_status` is `crop_error_full_frame`, the new
  `locate_crop_error` field carries the error text on the
  result record, its sidecar and its History entry, and the
  result's note says the first try failed and with what.
- If the full-frame attempt also fails, the job's message
  names both errors in the chain format the blank path
  already used.
- A hard failure on the full-frame route itself (no crop
  involved) behaves exactly as before, its error intact.

## Fixtures

- Python: 647 tests, all passing (637 at 2.2.11, +10 new in
  `tests/test_pangen_2_2_12_logo_hardfail.py`: the geometry
  battery on the real backglass file, the prompt-is-the-only-
  free-variable pin, crop hard-error → fallback succeeds with
  the error recorded in record/sidecar/History, both-fail
  message naming both errors, full-frame-only hard error
  intact, cancel still cancelling, finished-candidate
  semantics, version pins). The 2.2.8–2.2.11 logo suites pass
  unchanged, including the blank path's exact fallback
  wording.
- C#: 628 checks, all passing (622 at 2.2.11, +5 new in
  `LogoHardfail2212Tests.cs`, +1 mocked-updater scenario:
  2.2.12 offered to a 2.2.11 install with its exact Setup
  asset; a 2.2.12 install is up to date).
- No-real-names scan green over the repo.
- This folder's launch capture (`01-launch-2212.png`, header
  crop beside it): the shipped Setup's binary starts healthy
  under Wine and the header reads 2.2.12.

## The honest limit

The real sampler on the user's GPU cannot run here, and the
fault itself is ComfyUI-internal and intermittent by nature —
no fixture can prove it will not recur. What 2.2.12 proves is
that if it does recur on the crop route, the job no longer
dies with it: the whole-photo try runs, and whatever happens
is recorded with both errors named. **The verdict is the
user's rerun of Cut out a logo (Qwen) on the same CPR
backglass file** — the run that failed at 21:44 CST on
2.2.11.
