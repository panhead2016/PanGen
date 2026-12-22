# PanGen 2.2.9 QA — Cut out a logo finds the logo first

**Release:** PanGen 2.2.9 (patch). **Date:** December 21, 2026.
**Artefacts:** `PanGen-Setup-2.2.9.exe` — 72,532,362 bytes,
SHA-256 `f1c39718373a1a1b919f721c1f8407de0aa8cbe8893172812fdb0e1961d4b9e0`;
`PanGen-2.2.9.zip` — 68,042,030 bytes,
SHA-256 `8275ad1a42ae89715ca569ea99710e18178322b395492e7af3d015c17f57cd27`.
The canonical `PanGen-Setup.exe` / `PanGen.zip` in `your_files/`
are byte-identical copies (same hashes).

## The defect

Proven on a real photo the day 2.2.8 shipped. On a pinball
backglass listing photo (749×662 — the HARLEM GLOBETROTTERS
wordmark small at the top of a packed backglass, wall, frame
and listing caption around it), the full-frame Qwen stage 1 of
Cut out a logo has now failed three ways: a solid blank key
screen twice on a 12 GB machine, and on a 16 GB machine a
hallucinated ZOOMED fragment — giant black/gold letterforms
that exist nowhere in the photo. 2.2.8's pixel-real colour
swap works exactly as designed, but it can only rescue an
isolation that is genuinely in place; a zoomed hallucination
has no valid alignment, so there was nothing true to swap
through. The model was being asked to find the logo and
isolate it in the same pass, on a frame where the logo is a
small part of a busy scene.

## The fix — locate, crop, then extract (Qwen route only)

The full chain, in order, for one Cut out a logo job whose
first engine is Qwen:

1. **Locate (once per job).** The Qwen3-VL already on disk —
   the same file Auto-describe uses, through the same core
   ComfyUI nodes (CLIPLoader type `ideogram4` → Generate Text
   → Save Text, greedy sampling) — is shown a ≤1024px thumbnail
   of the photo and asked for ONLY a JSON bounding box of the
   main logo/wordmark, in 0–1000 relative coordinates. Extra
   instructions typed for the job are appended to the request
   ("keep only logo and stars" locates the logo and the stars
   as one unit).
2. **Validate.** The reply is parsed defensively — a JSON
   object under any of the usual key spellings, keyed prose
   numbers, a JSON list, or exactly four bare numbers; any
   richer reply counts as no box. Coordinates read as 0–1000
   relative unless a value exceeds 1000 (then pixels); corners
   are ordered and clamped to the photo. The box is refused as
   **implausible** if it degenerates to a sliver (a side under
   8px or under 2% of the photo's side) and as **whole-frame**
   if it covers more than 92% of the photo.
3. **Crop.** The located box grows by a margin of 15% of the
   box per side (minimum 4px), clamped to the photo. If the
   crop is smaller than the edit route's native working size,
   an upscaled copy (Lanczos) is what the EDITOR receives; the
   route frame and the colour-swap source remain the untouched
   natural crop. The box, the crop rectangle and the upscale
   factor are PanGen's own numbers, recorded in the result's
   sidecar and History as `locate_status`, `locate_box_px`,
   `locate_crop_px`, `locate_input_scale` and `locate_raw`,
   beside 2.2.8's `colour_*` fields.
4. **Extract on the crop.** The existing pipeline runs on the
   crop unchanged: Qwen's in-place stage 1 → the 2.2.8 blank
   check → stage 2 (chroma key, BiRefNet, flood) → the
   pixel-real colour swap, whose source is the crop of the
   original photo and whose ±8px alignment verification is
   computed in crop space. The crop transform itself is exact
   — PanGen computed it — not estimated. The 2.2.8 blank
   fallback chain (other engine, then a fresh-seed retry)
   applies inside the crop route exactly as it did full-frame.
5. **One full-frame attempt.** If the crop route ultimately
   produces no logo (every attempt blank or failed), the job
   runs the full-frame route once with a single attempt. If
   that also fails, the failure message spells out the whole
   chain: the crop attempt's failure, then the full-frame
   attempt's.

**Fallbacks before the crop ever happens** — each runs the
full-frame route exactly as 2.2.8 did, with the reason
recorded in `locate_status`: the vision model is not installed
(`unavailable`), the locate call itself failed (`failed`), the
reply held no readable box (`no_box`), the box was a sliver
(`implausible`), or the box was effectively the whole frame
(`whole_frame` — a dominant-logo photo, which the full-frame
route already serves). A job whose first engine is Klein never
calls the vision model at all (`not_qwen_route`).

**The Klein route is unchanged.** Its stage 1 is a centred
redraw of the whole frame with no spatial correspondence to
the photo, so there is nothing to crop to; it keeps its
redrawn pixels and its proofread warning, word for word. The
Edit panel's Qwen logo caption now says the logo is found
first, and keeps the 2.2.8 pixel-real promise inside the new
sentence (both pinned word-for-word by the C# source checks).

## What the fixtures prove

`tests/test_pangen_2_2_9_logo_locate.py` (29 tests) drives the
real worker with stubbed model calls and canned locate
replies:

- The decision layer: a valid tight box routes to the crop;
  whole-frame, sliver, malformed, number-carrying-prose,
  VLM-failure and VLM-unavailable replies all route full-frame
  with the matching recorded status; pixel-valued and reversed
  boxes are normalised.
- End to end in crop space: a synthetic busy scene (a small
  two-line wordmark at the top of a detailed field) with a
  canned locate box produces a cutout whose every opaque pixel
  is **byte-identical to the source crop's pixels** — including
  fine detail the stubbed stage 1 deliberately dropped,
  restored by the swap from the crop of the original.
- The blank chain works inside the crop route (Qwen blank →
  Klein produces, on the crop); a crop route that produces
  nothing earns exactly one full-frame attempt (status
  `crop_failed_full_frame`); when both routes fail, the error
  names both halves of the chain.
- The locate graph is pinned (V2 dotted Autogrow keys, V1
  plain-link fallback, extra instructions in the request,
  greedy sampling), and a source-order pin keeps the locate
  call ahead of the crop route in the worker.

The pre-existing logo suites (2.2.8's pixel-real/blank/Apply
tests and the 1.3/1.6 logo tests, 60 tests) pass unchanged on
the restructured worker — with the vision model unavailable,
the worker behaves exactly as 2.2.8.

## Suites

- Python: **610 tests, OK** (581 at 2.2.8 + 29 new).
- C#: **609 checks passed** (604 at 2.2.8 + 5: the mocked
  updater offering 2.2.9 to a 2.2.8 install, the renumber
  identity for 2.2.9, and the caption/version pins in
  `LogoLocate229Tests.cs`).
- Wine: `01-launch-229.png` — the shipped
  `PanGen-Setup-2.2.9.exe` installed and launched against the
  mock backend; the header crop shows the version reading
  **2.2.9**. `run.sh` reproduces it. The logo panel itself is
  not Wine-captured: no kept harness scripts navigation to it,
  and the caption is pinned against the shipped source instead
  (see above).

## Proof-gate honesty

The fixtures prove the routing, the parsing, the crop math
and the pixel-real swap. They cannot prove the two things
that only exist on a real GPU: **the Qwen3-VL's locating
accuracy on a real photo, and the real Qwen edit's behaviour
on a crop.** Neither can run in this environment. The verdict
is the user's (and the second user's) rerun of Cut out a logo
with Qwen on the same Globetrotters backglass photo that
failed three ways on 2.2.7/2.2.8. If the locate is off, the
run's own sidecar says so — `locate_box_px` and
`locate_crop_px` are recorded beside the colour numbers, so a
bad box is diagnosable from the real run instead of guessed
at. Until that rerun, this fix is shipped-but-unproven on real
hardware, exactly like 2.2.8's was.
