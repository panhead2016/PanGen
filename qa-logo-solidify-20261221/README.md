# PanGen 2.2.14 QA — Cut out a logo stands faint elements back up

**Release:** PanGen 2.2.14 (patch). **Date:** December 21, 2026.
**Artefacts:** `PanGen-Setup-2.2.14.exe` — 72,553,965 bytes,
SHA-256 `65bff4fe89a94606a06c96c0404ae05d97ca8c659b66ae9b80c50aea2ccafc5c`;
`PanGen-2.2.14.zip` — 68,119,105 bytes,
SHA-256 `8e4e3accc8658bcb5178cda34c4ab4c2b9ef507d76c2611bfbc28ff120b7bfe3`.
The canonical `PanGen-Setup.exe` / `PanGen.zip` in `your_files/`
are byte-identical copies (same hashes). GitHub release
492347789 (tag `v2.2.14`, Latest, not a pre-release), commit
`3b194adc7bf40ef56841154a1c0cd74f6fb20d1f`; both assets read back
from GitHub with exact sizes and hashes.

## The defect

The 2.2.13 rerun of Cut out a logo (Qwen) on the clean
1200×1084 backglass reproduction pulled the complete lockup —
the script line, both wordmark lines, the subsidiary title
line and the full star fields — in the source's own pixels,
with the dark matte splotch gone: the edges were clean. The
user's verdict: "It's SOOOOOO close!!!" One residual: the
thinnest elements — the script lettering, the subsidiary
title line, the smallest stars — rendered faint and washed,
and some small stars read hollow.

## The diagnosis

- **The faintness is coverage, not colour.** Every pixel of
  those elements wears the right colour — the photo's own,
  placed by the verified swap. What they lack is alpha. At
  logo working sizes the thinnest elements are nearly all
  edge, and stage 2 hands its boundary ring back at partial
  alpha, so an element the redraw kept small can sit at half
  alpha across its whole body; the defringe then lowers the
  genuinely blended pixels to their measured coverage. Each
  step is honest, and the sum of the honesty is a washed
  script line and hollow stars.
- **The two earlier passes cannot fix it.** The recovery
  (2.2.11) grows from pixels kept solidly enough (alpha at
  least half); a uniformly faint element has no such pixel
  to start from, and a distant one is beyond its few-pixel
  reach besides. The defringe (2.2.13) deliberately leaves
  palette-coloured pixels' claims alone. What neither pass
  uses is the colour evidence itself: a faint pixel wearing
  the logo's own flat colour, unmixed and unambiguous, is
  the logo at full claim — its alpha is low because of how
  it was measured, not because the artwork is half there.
- **So the fix is a third finishing pass in the same swap**,
  after the defringe, resolving the coverage uncertainty in
  the logo's favour exactly where the colour evidence is
  confident. No other stage moved: locate, prompts, stage 1,
  stage 2, the alignment gate, the recovery, the defringe
  and the Klein route are all unchanged. (The defringe's
  palette and local-background helpers were extracted
  verbatim into shared functions so both passes judge by
  them; the 2.2.13 fixture suite passes unchanged, byte for
  byte.)

## The fix

`logo_solidify`, run inside `pixel_real_logo_colour` after
the defringe (the stage ordering is explicit in the code:
recovery → defringe → solidify), on the Qwen route only:

- A kept pixel at partial alpha whose **source** colour —
  judged on the photo's own pixel through the measured
  shift, like every other stage of the swap, never on the
  stored colour the defringe may have unmixed — is within
  the match limit (48, the defringe's own "the logo wears
  this colour" limit) of the support palette is raised
  toward opaque, scaled by closeness: an exact match
  restores full alpha, a looser match restores part
  (`alpha + (255 − alpha) × (1 − distance/48)`). Only the
  alpha ever changes; the pixel's colour is never touched.
- **The halo does not revive**, by three locks, any one
  sufficient. A pixel the defringe lowered is a pixel whose
  source colour matched no palette colour within the match
  limit, so solidify never reaches it — pinned by running
  the 2.2.13 fringe fixture through the full chain and
  getting the defringe-only chain back byte for byte, halo
  pixel included, with a solidified count of zero. A pixel
  whose source colour is the local background (the
  defringe's kill test) is never raised. And a pixel whose
  source colour is explainable as a blend of the local
  background and a logo colour — the halo's exact shape —
  gets no raise at all, unless its colour is essentially a
  palette colour itself (within 12), and then the raise is
  at most half the distance to opaque: genuinely ambiguous
  evidence buys partial confidence, never full.
- Fully transparent pixels stay transparent and opaque
  pixels are untouched; solidify only raises partial-alpha
  kept pixels. A cutout solidify cannot judge (no support
  palette, no local background estimate, no source mapping)
  comes back unchanged. What changed is counted as
  `colour_solidified_px` on the result record, its sidecar
  and its History entry, beside the existing colour_*
  fields.

## Fixtures

- Python: 667 tests, all passing (656 at 2.2.13, +11 new in
  `tests/test_pangen_2_2_14_logo_solidify.py`: a faint small
  star and thin stroke at uniform partial alpha come out
  solid in the source's own colours, centre and tip alike;
  solidify moves alpha only, byte-compared against the
  defringe-only chain; the 2.2.13 fringe fixture passes
  through the full chain byte-identical to the defringe-only
  chain with a solidified count of zero — the halo does not
  revive; the raise scales with closeness (distance 24 of
  48 → halfway); background-coloured and foreign-coloured
  partial pixels never move; transparent and opaque pixels
  are untouched and no colour byte changes anywhere; a
  colour that is both a palette colour and an exact 50/50
  background blend rises exactly halfway and never fully,
  while the unblended palette colour beside it rises fully;
  no verification → no solidify; and a full worker job
  records `colour_solidified_px` in the result, the sidecar
  and History). The 2.2.8–2.2.13 logo suites pass — the
  defringe suite unchanged, which also proves the shared-
  helper extraction did not move the defringe's behaviour.
- C#: 640 checks, all passing (634 at 2.2.13, +5 new in
  `LogoSolidify2214Tests.cs` — including a pin on the stage
  ordering, recovery before defringe before solidify — and
  +1 mocked-updater scenario: 2.2.14 offered to a 2.2.13
  install with its exact Setup asset; a 2.2.14 install is
  up to date).
- No-real-names scan green over the shipped files.
- This folder's launch capture (`01-launch-2214.png`, header
  crop beside it): the shipped Setup's binary starts healthy
  under Wine and the header reads 2.2.14.

## Accepted residuals

- A logo element so thin that the photo holds it only as
  background blends keeps its coverage matte: it is
  indistinguishable from the halo, and the halo rule wins.
  The observed faint elements wear flat logo colours at
  partial alpha — the case solidify exists for.
- A logo whose every pixel is faint (nothing kept solidly
  enough to name its colours) has no support palette and is
  left as the defringe left it — the same limit the
  defringe's own palette starts from.

## The honest limit

The fixtures prove the solidify against synthetic faint
elements, blends and halos, and the whole prior logo suite
proves it does not disturb what already worked; no fixture
is the real photo. **The verdict is the user's rerun of Cut
out a logo (Qwen) on the same CPR backglass file** — the
same complete lockup (script line, both wordmark lines, the
subsidiary line, the full star fields), the thin elements
standing solid this time, edges still clean, or it isn't
done. The same rerun on the second user's 12GB machine —
the machine and input class that started the logo work —
is the other half of the gate.
