# PanGen 2.2.15 QA — Qwen v2 gets a single-pass trial mode

**Release:** PanGen 2.2.15 (patch). **Date:** December 22, 2026.
**Artefacts:** `PanGen-Setup-2.2.15.exe` — 72,557,588 bytes,
SHA-256 `04a3f2686fe166ff7706542cb51d8ed59635d5547409a24aa59a6a7f701ada23`;
`PanGen-2.2.15.zip` — 68,135,962 bytes,
SHA-256 `ddab0e6e7064101fd26af408d76c79701d79d79141523fc8e187d7cb58c06199`.
The canonical `PanGen-Setup.exe` / `PanGen.zip` in `your_files/`
are byte-identical copies (same hashes). GitHub release
492459400 (tag `v2.2.15`, Latest, not a pre-release), commit
`1d6f2c393d8c5b6b63c0d8129a15935e63a578dd`; both assets read back from GitHub with exact
sizes and hashes.

## Why this exists

PanGen's default Qwen route has always run ausboss's v2
outpaint LoRA as a STAGED route: the planner breaks the frame
into nested stages inside the LoRA's training rules, and each
pass sees a strip of the frame plus the picture so far.
ausboss's own published recipe for that LoRA is the opposite
shape — ONE pass at about 1–2 MP with the whole target frame
in view. Staging is what tamed extreme frames, so the recipe
was never what shipped; but on dark, low-signal photos the
staged passes cannot plan a scene globally (each pass only
sees its strip), and the results read as murky, incoherent
fill beside a pixel-real subject. 2.2.15 adds the recipe as a
trial mode of the same engine so the two can be A/B'd on
exactly that class of photo. Nothing else changes.

## The build

- **One new selector entry**, `Qwen v2 · Single pass (trial)`,
  directly under Qwen v2 · Recommended in the 16 GB list. It
  is a separate model def on the same engine, the same
  `training` variant, the same size table and prompt route,
  and the same "Qwen 2.1 Outpaint" pack — no new model, no
  new download; a missing pack refuses with the standard
  message. `QWEN_VARIANT_KEYS` is untouched (it is pinned),
  and the default does not move.
- **The route** (`generate_qwen_single_one`): the one-stage
  plan geometry from the staged route's own planner (the
  photo placed whole on the grey `#808080` canvas at the full
  target aspect, at the route's usual QWEN_SIZES working
  size — 1.75 MP Standard, about 1 MP Safe), ONE generation
  pass with the whole frame in view, then the finished frame
  is AI-upscaled to the requested output size through the
  existing Remacri upscale path, then the original is
  composited back through the shared `_qwen_composite_stage`
  finish — the same v4 seam repair and whole-field grain
  match, on the edge-for-edge mapped rectangle
  (`aligned_placement`, the staged route's own mapping).
- **Cross-mode isolation, pinned both ways.** Dispatch keys
  on the def's `qwen_route` field, which only the new def
  carries; the single-pass generator never calls the staging
  loop, and the staged generator never calls it. The staged
  route's plan, seeds, prompts and History are byte-identical
  to 2.2.14 for the same inputs.
- **Prompt behaviour is the default route's**: the worker
  applies the training format before dispatch (typed words
  win; an empty box arrives as the trigger plus
  auto-describe's Scene caption), and the plain-background
  Scene sentence is added under the identical condition
  `generate_qwen_one` uses (photo measures plain, prompt is
  the trigger alone). History and the sidecar name the route
  (`model_key` `qwen_v2_single_pass`, filename token
  `qwen-single-pass`), and the stored generation state has
  the one-stage Qwen shape, so a later upscale recomposites
  from the working frame exactly as a one-stage staged run's
  does.
- **Measured once, never re-rolled.** The finished frame is
  measured with the same repetition assessment the staged
  route uses and the result is recorded in
  `repetition_qc` — but the trial never retries: one pass is
  the thing being tested, so a flagged frame is reported,
  not quietly re-rolled into a different experiment.

## Fixtures

- Python: 680 tests, all passing (667 at 2.2.14, +13 new in
  `tests/test_pangen_2_2_15_single_pass.py`: the def/order/
  default/pack contract, including required pack specs
  identical to the default route's and the standard
  missing-pack refusal; one-pass route proof — exactly one
  Qwen workflow on the full-frame canvas for a frame the
  staged planner wants in two stages, the canvas's photo
  region byte-equal to the placed source, the delivery
  upscale called with the whole generated frame, the
  requested size and the Remacri def; generator-level
  isolation both ways with the other generator rigged to
  raise; geometry pins for ultrawide 32:9, iPhone tall, iPad
  and 16:9 — the composited original lands on the
  mathematically correct rectangle and is pixel-exact beyond
  the v4 feather, the staged route's own terms; one
  end-to-end run through the REAL Remacri upscale path
  against a fake ComfyUI answering both workflow kinds;
  the prompt path — captioned prompt sent verbatim, plain
  photo + trigger alone earns the Scene sentence, plain
  photo + caption does not; and worker-level dispatch tests
  driving `_job_worker` end to end with recorder generators:
  a single-pass job reaches only the single-pass generator
  and lands in the sidecar and History under its own key and
  label, a staged job reaches only the staged one). Three
  older pins moved deliberately and are the only ones that
  did: the 16 GB order assertions (the trial sits at index 1)
  and the all-models short-label map (the trial's label is
  in it now).
- C#: 649 checks, all passing (640 at 2.2.14, +9 new:
  `SinglePass2215Tests.cs` pins the version, the def and its
  label, the route field appearing exactly once inside the
  model defs, the order behind the unchanged default, the
  dispatch branch ahead of the staged call, and a
  single-pass body that plans one stage, uses the Remacri
  upscale and the shared composite, and never names the
  staging loop; +1 mocked-updater scenario in
  `UpdateTests.cs`: 2.2.15 offered to a 2.2.14 install with
  its exact Setup asset; a 2.2.15 install is up to date).
- No-real-names scan green over the shipped files.
- This folder's launch capture (`01-launch-2215.png`, header
  crop beside it): the shipped Setup's binary starts healthy
  under Wine and the header reads 2.2.15.

## Accepted residuals

- The delivery upscale needs the AI Upscale (Remacri) model,
  the same dependency Full-frame has carried since 2.1.0: a
  machine with the Qwen pack but no Upscale pack fails at
  the upscale step, after the pass. The trial inherits the
  established behaviour rather than growing a second,
  quieter fallback that would change what is being A/B'd.
- A softer generated field on detailed photos is the mode's
  known trade, not a defect: about 1–2 MP of generation plus
  an upscale, against the staged route's native-resolution
  stages. It is stated in the engine list note and the
  changelog, and it is why the default does not move.
- The repetition check records but never re-rolls (above):
  a banded single-pass frame ships as measured, with the
  flag on its record, where the staged route would have
  retried. That asymmetry is deliberate — it keeps the A/B
  honest — and it is on the result's record for the user to
  see.

## The honest limit

The fixtures prove the route's wiring, geometry and
isolation against synthetic photos and fake models; no
fixture is a dark backstage photo on a real GPU. **This
mode is UNPROVEN for its purpose until the user A/Bs it on
his two dark backstage photos (ps_001 and ps_002), blank
prompt, staged vs single-pass.** If the single-pass frames
plan a coherent room where the staged ones filled murk, the
trial has earned its place; if they do not, the mode stays
a labelled trial and the default route remains the
recommendation. Either way the staged route is untouched,
so nothing already working is at risk.
