# PanGen 2.2.13 QA — Cut out a logo leaves clean edges

**Release:** PanGen 2.2.13 (patch). **Date:** December 21, 2026.
**Artefacts:** `PanGen-Setup-2.2.13.exe` — 72,550,515 bytes,
SHA-256 `4eecf4b0fb999bf51d7b3d2b84b5f41179acfcda4045f05b4b9e5e28f3ab1708`;
`PanGen-2.2.13.zip` — 68,104,299 bytes,
SHA-256 `fab253751b410958fbf59d04e166f9b8f32e0dde396833d2ec05bfae701dfb59`.
The canonical `PanGen-Setup.exe` / `PanGen.zip` in `your_files/`
are byte-identical copies (same hashes). GitHub release
492281011 (tag `v2.2.13`, Latest, not a pre-release), commit
`c0757f01017e3d5019763be98ce5bf1bfe9f75e6`; both assets read back
from GitHub with exact sizes and hashes.

## The defect

The 2.2.12 rerun of Cut out a logo (Qwen) on the clean
1200×1084 backglass reproduction completed and pulled the
entire lockup — the script line, both wordmark lines, the
subsidiary title line and the full star fields — in the
source's own pixels. The user's verdict: "It pulled it!! but
it's still a little splotchy." The splotch is dark matte
fringing and blotches around the letter and star edges: the
redraw's silhouette runs slightly fat in places, so the
final alpha keeps a rim of the source's own dark-blue
background (and the JPEG-ringed edge pixels beside the
outlines), which the pixel-real swap then faithfully copies
into the cutout. Against transparency it reads as dark
splotches hugging the artwork.

## The diagnosis

- **The rim enters at the swap, not at stage 2.** Stage 2's
  key-screen path (`remove_key_screen`) already unmixes the
  screen colour from the redraw's edges; nothing in the
  stage-2 result carries the photo's background. The
  background arrives only when `pixel_real_logo_colour`
  re-homes the redraw's alpha onto the source photo: every
  pixel the fat silhouette claims gets the source pixel under
  it, and the source pixel just outside the artwork is the
  background (or a JPEG blend of background and outline).
- **So the fix belongs in the swap's cleanup**, working from
  the source itself, in the alpha's boundary band and in any
  background pocket the fat silhouette enclosed. No other
  stage moved: locate, prompts, stage 1, stage 2, the
  alignment gate, the thin-feature recovery and the Klein
  route are all unchanged.

## The fix

`logo_defringe`, run inside `pixel_real_logo_colour` after
the thin-feature recovery, on the Qwen route only:

- The **local background** is estimated per edge region from
  the source colours of the transparent pixels just outside
  the alpha (median per 8px grid cell over a radius-6
  window; a cell buried inside a thick part of the silhouette
  inherits the nearest judged cell's estimate). The method
  names no colour: any logo on any fairly uniform local
  background works.
- In the **boundary band** (kept pixels within 3px of
  transparency): a pixel whose source colour is the local
  background (max-channel distance ≤ 28) becomes
  transparent; a pixel wearing one of the logo's own colours
  (the support palette, within 48) keeps its claim; anything
  else is treated as the blend it is — its coverage is the
  projection of (colour − background) onto (nearest palette
  colour − background), its alpha is lowered to that
  coverage (never raised), and its colour is unmixed, so no
  background tint rides into the composite.
- The **support palette** is the colours under the kept
  alpha with two refusals: a colour the photo's frame edge
  wears (the background itself, within the kill limit) may
  not vouch, and a colour worn only in the silhouette's
  outer ring that is explainable as a blend of the
  background and another candidate colour — the JPEG halo's
  exact shape — is fringe, not artwork. A thin outline's
  flat colour is no blend and stays; a colour worn deeper
  in stays however it sits. Fallbacks keep a logo the
  refusals would empty on the plainer palette rather than
  none.
- **Background pockets** beyond the band (the notch between
  a star's points is the shape that proved the need) are
  flooded away where they connect back to the outside
  through background pixels or through pixels the band pass
  already lowered or cleared. A palette colour blocks the
  flood, and a background-coloured region the artwork fully
  encloses is never reached.
- Interior pixels are never visited. Where the geometry
  cannot judge (no local estimate, no palette colour, a
  degenerate colour span), the pixel is kept: the defringe
  degrades to the 2.2.12 result rather than guessing at
  artwork. What changed is counted as `colour_defringed_px`
  on the result record, its sidecar and its History entry,
  beside the existing colour_* fields.

## Fixtures

- Python: 656 tests, all passing (647 at 2.2.12, +9 new in
  `tests/test_pangen_2_2_13_logo_defringe.py`: a bright logo
  on a dark flat background with a deliberately fat redraw
  silhouette comes out with no background- or halo-coloured
  opaque pixels hugging the edges, the halo ring unmixed to
  a semi-transparent outline colour, the star's notch pocket
  removed, the artwork byte-exact, the deep interior
  byte-untouched, an edge colour approaching the background
  kept whole with zero changes, no verification → no
  defringe, and a full worker job on the fat redraw that
  records `colour_defringed_px` in the result, the sidecar
  and History). The 2.2.8–2.2.12 logo suites pass unchanged
  — in particular the 2.2.11 recovery's exact recovered
  silhouettes, which the defringe runs after and must not
  eat.
- C#: 634 checks, all passing (628 at 2.2.12, +5 new in
  `LogoDefringe2213Tests.cs`, +1 mocked-updater scenario:
  2.2.13 offered to a 2.2.12 install with its exact Setup
  asset; a 2.2.13 install is up to date).
- No-real-names scan green over the shipped files.
- This folder's launch capture (`01-launch-2213.png`, header
  crop beside it): the shipped Setup's binary starts healthy
  under Wine and the header reads 2.2.13.

## Accepted residuals

- A halo ring sitting three or more pixels inside a very
  fat silhouette can keep palette support and survive as a
  semi-transparent edge; the observed defect is a one-to-two
  pixel rim, which the band and the blend refusal cover.
- A logo colour that is identical to its background (within
  the kill limit) and worn only at the very edge reads as
  background there — the same trade the recovery makes with
  its frame-border rule. A colour that merely approaches the
  background (beyond the limit) is kept, pinned by fixture.
- A background pocket completely walled off by untouched
  artwork pixels is left alone by design.

## The honest limit

The fixtures prove the defringe against synthetic fat
silhouettes, halos and pockets, and the whole prior logo
suite proves it does not disturb what already worked; no
fixture is the real photo. **The verdict is the user's
rerun of Cut out a logo (Qwen) on the same CPR backglass
file** — the same complete lockup (script line, both
wordmark lines, the subsidiary line, the full star fields),
edges clean against transparency, or it isn't done. The
same rerun on the second user's 12GB machine — the machine
and input class that started the logo work — is the other
half of the gate.
