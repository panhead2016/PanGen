# PanGen changelog

A panhead2016 production from Panhead Industries. All rights reserved, and several lefts too. No pans were harmed, although several GPUs were asked to think very hard.

## How the versions work

- **0.1–0.24** are retroactive numbers for the development builds made before PanGen had proper version numbers.
- Each separately packaged and delivered rebuild gets its own 0.x number, including builds that turned out broken and separately delivered hotfixes. Plans, research, and unbuilt ideas do not get version numbers.
- **1.0** was the first numbered release.
- **1.1, 1.2, 1.3, 1.4, 1.5, 1.5.1, 1.6…** are smaller releases and bugfixes. An AMD **1.6-beta.1** pre-release also exists; stable 1.6 was Qwen Edit, 1.6.1 fixes the upscale, the first AMD beta of the 2.0 line is **2.0-beta.1** (the earlier AMD beta was 1.7-beta.1).
- **2.0** is the current stable major release (Nvidia).
- **2.0-beta.1** is the AMD beta of that 2.0 build, not a full release. These notes end at **PanGen 2.0-beta.1**.

Model weights have always downloaded separately rather than being bundled with the program. Outputs are PNG.

---

---

## 2.0-beta.1 — The AMD beta of PanGen 2.0
**December 17, 2026**

**AMD beta — untested on real AMD hardware.** Numbering, plainly: the
last AMD beta was 1.7-beta.1 (a port of stable 1.6.1). This one ports
the final stable **2.0**, so it is 2.0-beta.1. It is a GitHub
pre-release only; stable 2.0 stays the Latest release. Anyone on
1.7-beta.1: use this beta Setup by hand. Betas are manual — this beta
never installs stable over its own folder, and stable Setup refuses
beta folders.

### Added
- Everything stable gained in 1.6.2–2.0, on the six Nvidia/AMD
  8/12/16 GB profiles: latest-60 results restore, the plain-background
  wallpaper method with the repetition backstop, Qwen Create, and the
  full 2.0 app: E1 left panel with results on the right, F1b buttons
  on every result tile (Upscale, Before/after, Open folder, Save a
  copy, Use as next input, plus the tidy ··· menu), no inspector and
  no right-click menu, the G1 cast iron + amber look, H1 whole-tile
  hover, the green Complete! banner with the steak-sizzle sound, no
  Best quality toggle (the Model dropdown in Options is the one model
  choice), no results search, an obvious Output folder button, and
  the installer with hidden logs behind Show logs and the All models
  button.
- AMD profiles keep their 1.7-beta.1 rules: AMD 16 GB Qwen INT8
  wallpaper and Edit/logo experimental, AMD 12 GB Klein only (no
  Qwen), AMD 8 GB reduced Klein with a 32 MP upscale cap and no
  Fill, Fill Q6_K experimental/unticked on AMD 16 GB, Q3_K_S
  experimental/unticked on AMD 12 GB, Q8_0 disabled on AMD.

### Known issues
- No AMD card has run this build yet. Detection, the AMD portable,
  Qwen INT8, Klein FP8, GGUF Fill, upscale seams and driver behaviour
  on real AMD hardware are all unverified; one card passing would not
  prove the other tiers.

## 2.0 — Left panel, results right
**December 16, 2026**

People were confused by the buttons, so the whole window was reworked around the concept panhead2016 picked: a fixed left control panel, big results on the right, plain text and no tab icons. No generation, model or prompt changes beyond UI routing — the 1.6.4 plain-background method, Qwen Edit/Create, PNG-only output and full-resolution upscale state are untouched.

### Changed
- **E1 layout (same 2.0, replaced in place):** one top toolbar carries the skillet and PanGen (version as small subtext), plain-text Wallpaper / Edit / Create / Upscale tabs with no icons, and **Output folder** first on the right (amber outline; Change / Open / Reset in one tidy dialog), then History, Models, Settings, Help & limits. A fixed-width left panel holds labelled sections — Your image (tidy dashed drop box, Pick photos / Choose folder / Paste image), Size cards plus every Other sizes chip the task really offers, the collapsed Background prompt row (Default / Training prompt, Saved, Edit… expanding in place), Options (Attempts, Seed, Resolution, the real Model picker), a big amber Generate directly under Options and a small hint under it. Steps, guidance, checks, also-make and Auto are in the open below Generate; the panel scrolls and nothing hides in a More drawer. Big result cards fill the right, newest first, with a status bar along the bottom (Ready, output path, profile/GPU). The layout is the picked mockup's own measurements, 1:1 at its 3823x2128 window and scaled as one drawing on smaller windows. Same version 2.0: the updater will not offer this as an update to an existing 2.0 install — download Setup again from the release and run it manually (models, history, output and settings stay).
- **Hover** changes colour only — nothing moves; no icon glyphs on tabs or toolbar buttons (logo mark, drop-zone glyph and the Output folder glyph stay). **Settings** toggles animations and the completion sound (sound on by default).
- **Model names, plainly**: the **Model** dropdown in **Options** beside Attempts, Seed and Resolution is the only model choice — every Wallpaper model the profile offers (Qwen v2, Qwen v2 · Original, the Qwen v1 test and the FLUX.1 Fill quantizations on 16 GB; FLUX.1 Fill below it), and Qwen or Klein (fast) for Edit, Cut out a logo and Create, remembered separately. 8/12 GB defaults stay honest and a missing model still refuses plainly with no silent substitution.
- **Results grid**: big tiles on the right, newest first, each with its real thumbnail, title, dimensions and its own buttons (see F1b below). Generate creates a progress tile in the grid immediately (batch shows queued tiles and counts, Pause stays).
- **Upscale on everything**: every finished image gets Upscale on its tile — ultrawide one-click 7680x2160, others 2x/4x (7680 wide where sensible) — using the 1.6.1 full-resolution state, plain fallback disclosed.
- **Plain names**: Edit choices are Change something / **Cut out a logo** (renamed from Just the logo everywhere user-facing; internal ids and old History still work) / Remove background / Paint an area. Create is words plus size cards and chips. First open shows “Make your first wallpaper” instead of a wall of buttons, without hiding restored results.
- **Drop anywhere**: dragging over the window shows the current task/size. Favorites filters the grid (History keeps its own search and filters, Cut out a logo included; there is no results search bar — it matched filenames and prompts, not subjects, so searching a name hid everything), Ctrl+V pastes a photo, Spacebar opens the selected preview big.
- **Installer redesign**: cast iron and amber, skillet welcome, three steps with progress dots — 1 Where it lives (existing install card: your models & history stay, or pick a folder), 2 Graphics card auto-detected with plain names, 3 Models with sizes and only what's needed ticked — then install progress and a big Launch PanGen skillet button. All safety preserved: install-detection priority, same-folder preservation, downgrade/beta refusal, segmented resumable downloads, terminal progress gate, uninstaller never deletes user data.
- Everything else stays: batch/resume, History search/rerun/delete, latest-60 restore, output folder strip, Models/storage, updater, silly About/patch notes, closing stops the backend, terminal progress, exact drop text “Drop an image or a whole folder here”.
- **All models** button in Setup's Models step ticks every pack in one click, all FLUX.1 quantizations (Q6/Q8/Q3) included, with the download total updating; licence boxes are never ticked for you — Setup scrolls to them. Packs already installed start ticked, so updates remember your ticks. The Install button no longer runs off the edge of the installer window.
- Version 2.0 everywhere, including Windows metadata 2.0.0. AMD 1.7-beta.1 and Mac betas are untouched and need a deliberate port of this UI later; they were not renumbered.
- Upscale target/model and Remove background are cards in the same left-panel shell (2x / 4x / 7680 wide / Custom width; RealESRGAN / Remacri), and every dropdown is a half-panel field. Generate sits directly under Options, with no card between them.
- Results and History are strictly **newest first** — top-left/top, oldest at the bottom — including the restored 60 and batch finish order; favorites filtering keeps that order.

- **F1b + G1 (same 2.0, replaced in place):** the pan is cast iron now, and the heat is amber — #171412 and #D98E32 everywhere, window, Setup, splash, dialogs and icon alike, and not a drop of the old colour left in the UI. The inspector and the right-click menu are gone. Every result tile carries **Upscale / Before/after / Open folder** and **Save a copy / Use as next input / ···**; a result with no before picture simply has five buttons and the rows reflow, no dead grey button and no gap. **···** is a custom cast-iron menu: Make another size, Edit this, Favorite/Unfavorite, Set as wallpaper, Copy image, the logo intermediate or best-effort transparent save only when that file exists, Details, and Delete under its own line. Clicking the picture, Spacebar, or Details opens the finished file full-size with its details underneath and no duplicate buttons. A green **Complete!** banner above Results names what finished and its size, with View and a dismiss cross, fading after about six seconds while the **NEW** badge stays; images landing in one burst share one counting banner and one sizzle, errors keep their own line, and the taskbar still flashes. The completion sound is a proper little sizzle, embedded in the exe, on by default and still a Settings toggle. Left-panel fixes: the prompt preview is one clean line and the prompt is never shown twice, dropdowns lose their pale native edges and their chevrons sit safely inside, Attempts gets a dark stepper instead of the white spinner, focus rings are keyboard-only (no ghost tab outlines or stray card lines), both panels and the prompt box draw the same thin cast-iron scrollbar, Create's Landscape and Portrait cards carry 16 : 9 and 2 : 3 so the grid lines up, Upscale no longer offers a prompt-routing Auto it has no prompt for (backend defaults untouched), and Seed "Random" reads as a placeholder, not a disabled field.
- **Setup logs hide:** installing shows clean status, bar and byte progress; the log itself is behind **Show logs** (Hide logs when open), in update mode too, and a failure opens it by itself with the error said plainly either way. Downloads, licences, All models, progress accuracy and terminal states are exactly as they were.

- **Hover and boxes fix (same 2.0, replaced in place, December 17, 2026):** real Windows showed the hover lift clipping top borders and jumping labels, a leftover tab timer flickering, ghost border fringes, and field labels growing over Attempts/Seed/Resolution so their top borders vanished, with a pale native frame still on combos. Hover and press are now colour only everywhere (tabs, buttons, tiles, chips, menus, Setup and dialogs), labels stay in their slots, combos have no native frame, and the ··· menu and open dropdowns are clamped on screen. Nothing else changed.

- **Whole-tile hover fix (same 2.0, replaced in place, December 17, 2026):** hovering a result tile only lit up its bottom half, because the picture is its own control and the card was told the pointer had left it. The whole tile now lights up wherever the pointer is on it — picture, title or buttons: the amber border all the way round, the card and the letterbox around the picture one step lighter, the picture itself untouched, and nothing moves. Progress and queued tiles match. Nothing else changed.

- **No Best quality card (same 2.0, replaced in place, December 17, 2026):** the Best quality checkbox card above Generate is gone, and Generate moves up directly under Options with no leftover gap. It never routed anything the **Model** dropdown in Options did not already offer — it only selected a row in that dropdown — so every model is still reachable by name: Wallpaper's Qwen v2 / Qwen v2 · Original / Qwen v1 test / FLUX.1 Fill quantizations as your profile offers them, Qwen or Klein (fast) for Edit, Cut out a logo and Create (Klein only on 8 GB), FLUX.1 Fill only for Paint an area, and the Remove background and Upscale pills as they were. Defaults are unchanged (Qwen where it was Qwen), a missing model still refuses plainly with no silent substitution, and a saved window keeps the exact models that were picked when it closed — the old checkbox state is simply dropped, so nothing changes model behind your back. Nothing else changed.

### QA and honest limits
- QA counts and Wine renders are recorded in the release notes for this build; Wine is not real Windows. Hover feel, taskbar flash/sizzle, drag-over, tile menu and full-size view, grid scrolling with 60 restored cards, and the installer steps still need a real Windows check. No claim of perfect.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

---

## 0.1 — The first local wallpaper generator
**December 14, 2026**

### Added
- The first local ComfyUI wallpaper setup, using FLUX.1 Fill GGUF.
- Whole-photo extension without cropping the source: generate outside the photo, then composite the original back.
- iPhone and iPad frames centred and bottom-anchored; ultrawide working resolution of 3754×1056.
- Full-resolution attempts for iPhone/iPad where possible, with Safe fallbacks for VRAM trouble.
- PNG output with a JSON sidecar recording the run.
- Installer and separately downloaded models, including the FLUX.1 Fill licence step.

### Known issues
- Eleven unit tests passed, but this build had not yet been GPU-verified when delivered.
- Ultrawide was not generated natively at 7680×2160; the optional 7680 sizing was Lanczos only.
- The first real one-pass portrait-to-ultrawide dock test repeated/cloned the subject into the generated sides.

## 0.2 — 8 GB profile
**December 14, 2026**

### Added
- An 8 GB VRAM profile beside the 16 GB path, using smaller native generation sizes and Safe fallbacks.
- The same never-crop, generate-outside, original-composited-back method on both profiles.

### Known issues
- Thirteen unit tests passed; real 8 GB generation, speed, memory peaks, and seam quality were still unverified.
- 32 GB of system RAM was strongly recommended for the 8 GB route.

## 0.3 — Wallpaper, Logo, and General
**December 14, 2026**

### Added
- FLUX.2 Klein 4B for Logo and General prompt-to-image modes.
- Installer choices for Everything, Logo + General only, or Wallpaper only.
- A lighter install route that skips FLUX Fill and its Hugging Face licence step when wallpaper extension is not needed.
- Installer follow-up work to download up to four selected model files in parallel, resume partials, and skip files only at exact server-reported size.

### Known issues
- General was prompt-to-image only, with no image-to-image editing yet.
- Generated logos were raster PNGs, and their spelling needed checking letter by letter.

## 0.4 — Q8 strip-by-strip quality attempt
**December 14, 2026**

### Changed
- The 16 GB wallpaper route moved to FLUX.1 Fill Q8_0, CPU text encoders, one side at a time, at most 192 px of new background per pass, limited context, 28 steps, and guidance 30.
- Background-only prompts replaced Gemini-style instructions for FLUX Fill.
- The 8 GB profile stayed on Q3_K_S.

### Known issues
- On the real 16 GB PC, the dock retest was only at step 8 of 28 on pass 1 of 16 after about 300 seconds, consistent with likely VRAM spill, although VRAM was not independently measured.

## 0.5 — Model picker and Qwen arrives
**December 14, 2026**

### Added
- A model picker: Qwen-Image 2.1 with the ausboss Outpaint LoRA v2, plus FLUX Fill Q6_K, Q8_0, and Q3_K_S on 16 GB.
- Qwen whole-scene outpainting on a flat grey pad, with the original photo composited back; ultrawide native generation 2496×704 to a 3754×1056 file.
- A separate Qwen model download behind its non-commercial licence gate.
- Real progress bar, Cancel, and a prettier dark UI. Wallpaper candidates defaulted to one.

### Real GPU evidence
- FLUX strips on the dock photo produced visible vertical bands and repeated dock sections.
- Qwen on the same photo produced one coherent dock, lake, and trees, with no bands or clones.

## 0.6 — Qwen becomes the 16 GB default
**December 14, 2026**

### Changed
- Qwen moved first in the 16 GB chooser and became the default whenever its files were installed.
- FLUX Q6_K became the automatic fallback. The 8 GB profile still defaulted to Q3_K_S.

### Notes
- Thirty-seven unit tests passed. This was the point where the local generator stopped feeling like a science experiment and started beating the cloud route on the dock test.

## 0.7 — The full Windows program, browser edition
**December 14, 2026**

### Added
- A GUI Setup program and one-screen image studio with Auto, Edit, Create, and Extend routing.
- Batch/folder generation with resume, brush/paint-area masked edits, before/after slider with zoom, AI upscale including Remacri, transparent background removal, History, saved prompts/presets, an in-app model manager, Set as wallpaper, Open output folder, and batch-done notifications.
- Original, iPhone, iPad, Ultrawide, Mac 3024×1964, 3840×2160, 2560×1440, and 1920×1080 sizes, with native versus final resolution labelled.
- Model toggles in Setup, licence gates, reuse of an existing install and exact model files, and no deletion of existing models or output by default.

### Fixed
- Qwen progress jumping from 0% to 100%: the websocket connect timeout had stayed on the socket during model loading, so later sampler steps never arrived. Real sampler progress and measured ETA replaced the fake-looking bar.

### Known issues
- The window was a Microsoft Edge `--app` window. It worked as a program shell, but it was not the standalone app panhead2016 wanted.
- Unsigned, so SmartScreen could warn. Paid code signing was judged not worth it.
- Batch running needed the window open, and an in-progress photo could duplicate once after an interruption.

## 0.8 — Native Windows app
**December 14, 2026**

### Changed
- Rebuilt as a native .NET 8 WinForms program with its own window and controls.
- No Edge, WebView2, Electron, CEF, default-browser fallback, or visible webpage. The old HTML route was deleted.
- ComfyUI kept a minimised console for logs; the local backend ran invisibly.
- Batch resume became disk-based in the install folder.

### Notes
- Eighty-seven Python tests were independently rerun, with 113 C# checks reported.
- Outputs stayed PNG only, especially for transparency. No PNG/JPG/WebP output selector was added.

### Known issues
- WebP sources could generate but did not yet preview natively.
- Paint/mask and before/after were dialogs, and the batch window still had to stay open while running.

## 0.9 — WebP previews
**December 14, 2026**

### Fixed
- Dropped-in WebP sources now show the actual picture in the drop area, batch thumbnails, paint/mask, and before/after.
- The invisible backend decodes WebP to PNG for display, preserving alpha and EXIF orientation. Generation still uses the original full-resolution WebP; animated WebP uses the first frame.
- Corrupt or oversized WebP files get plain errors instead of mysterious blanks.

### Notes
- Ninety-two Python tests were independently verified.

## 0.10 — The broken DPI build
**December 14, 2026**

### Attempted
- A systemic DPI/autoscale and measured-text rebuild after the real Windows Setup screenshot showed clipped, jumbled text.

### Known issue — do not install this one
- It made Setup worse: a clipped title sliver, blank options area, and footer buttons only. It was delivered, opened, and immediately superseded. Panhead Industries regrets the invisible options.

## 0.11 — Manual layout and a proper 12 GB profile
**December 14, 2026**

### Fixed
- Layout redone manual-only: PerMonitorV2, `AutoScaleMode.None`, hand layout on show/resize/DPI change, and no intermediate clipping column in Setup.
- Setup was Wine-rendered cleanly at 96, 144, and 192 DPI, and the real Windows UI was then confirmed working.

### Added
- A proper 12 GB profile instead of treating a 12 GB card like 8 GB: Klein edit/create, upscale, and background-removal defaults; Qwen still 16 GB-only; FLUX Fill Q3_K_S optional; larger sizes than 8 GB and no `--lowvram`.

### Notes
- Ninety-six Python tests were independently verified. Actual 12 GB generation was not yet proven at delivery.

## 0.12 — Segmented downloader
**December 14, 2026**

### Added
- Large model downloads split into 64 MiB segments across 12 connections total, shared by Setup and the in-app Models manager.
- Crash-safe resume, preservation of existing contiguous partials, exact range validation, safe single-stream fallback, and live speed/ETA.

### Real-world evidence
- A deliberate full redownload had been crawling at about 20 Mbps on a gigabit line. The segmented build was confirmed much faster.

## 0.13 — PanGen gets its name
**December 14, 2026**

### Changed
- Local Generator became **PanGen**, including Setup, shortcuts, and installer naming, while keeping the same folder, models, output, and app data reusable.
- Exact drop wording: **“Drop an image or a whole folder here.”**

### Fixed
- Broken main-window layout caused by docked flow rows overriding hand-placed bounds. One manual layout system replaced Flow/Table layout.
- Setup “Finishing up” could no longer overwrite a finished, failed, or cancelled terminal state; Launch became the obvious next step.
- Same-folder migration preserved ComfyUI, models and partials, output, History, presets, and batch state.

### Notes
- The actual main window was rendered and inspected at multiple DPI settings and sizes before delivery. One hundred twenty-two Python tests were independently rerun.

## 0.14 — Auto routing, no flashing, exact 7680
**December 14, 2026**

### Fixed
- Auto no longer misrouted the general “background continuing” wallpaper prompt into a whole-image Edit.
- Progress polls stopped re-laying out and repainting the whole results side once per second, addressing the flashing/erasing and ghost outlines in code.
- The Model picker moved onto the main screen instead of hiding under Advanced.

### Changed
- One smaller 32:9 frame, such as PanGen's 3754×1056 ultrawide, now defaults in Upscale to **exact 7680×2160**, using the native 4x model pass sized to the monitor.
- Full 4x remains available. iPhone/iPad stay 2x, and batches still default to 2x rather than forcing 7680 onto a mixed queue.

### Notes
- One hundred twenty-four Python tests were independently verified.

## 0.15 — Task-first redesign
**December 14, 2026**

### Changed
- Four clear tasks: **Make wallpaper**, **Edit image**, **Create image**, and **Upscale**.
- Only the chosen job's controls appear. Wallpaper gets iPhone/iPad/Ultrawide/Mac buttons, More sizes, a visible Model picker, and the background prompt prefilled only when empty.
- Edit contains Whole image, Paint an area, and Remove background. Create starts from a prompt. Upscale shows only target and model.
- Auto and technical controls moved under Details & advanced; Generate stays visible.
- Dark charcoal-navy rounded design system with restrained violet.

### Notes
- No features were removed to make it simpler. One hundred twenty-four Python tests were rerun and the screens rendered and inspected.

## 0.16 — Typing, scrolling, green glow, and Delete
**December 14, 2026**

### Fixed
- Typing in the prompt no longer jumped focus to Advanced on every letter.
- The right results/History side gained working scrollbar and mouse-wheel scrolling.
- Confident green, blue, or magenta key screens are detected and keyed properly, including tight gaps and counters between logo letters, with edge despill instead of a glowing outline.
- Prompt and UI polish from the 12 GB PC test.

### Added
- **Delete** on result cards and in History: after confirmation it removes the actual output PNG, sidecar, thumbnail/companion where safe, and the History entry.

### Notes
- One hundred thirty-seven Python tests were independently rerun. The 12 GB PC retest broadly worked great, with one new bug found next.

## 0.17 — Transparent previews, close means close, seam attempt one
**December 14, 2026**

### Fixed
- Transparent logo previews no longer showed multicoloured glitch bars. The old JPEG thumbnail had dropped alpha and exposed hidden RGB; real transparency now gets alpha PNG thumbnails, a versioned cache, and checkerboards across result cards, History, drop area, queue, before/after, and paint canvas.
- Backend build-hash handshake: updates restart a proven stale PanGen backend instead of leaving an old one to reject new settings.
- Closing PanGen stops its own backend and ComfyUI. Idle close has no prompt; running work gets one prompt defaulting to No. Stop PanGen.bat became rescue-only.
- Missing-wallpaper-model guidance stopped nagging outside the wallpaper task.
- First seam fix: tone-match only the generated side while keeping the photo rectangle byte-identical.

### Known issue
- The real Ella red-lace ultrawide still showed a thin dark seam line beside her hand. The generated room itself already looked better than the cloud version; the rectangle was the problem.

### Notes
- One hundred sixty-three Python tests were independently rerun.

## 0.18 — Seam v2: exact edges
**December 14, 2026**

### Fixed
- Final photo placement aligned edge-for-edge to the generation rectangle for Qwen and FLUX, closing a likely roughly 2 px exposed sliver from separate native/final rounding.
- The first few generated pixels beside the photo were repaired on the generated side only.

### Known issue
- The real retest still showed the whole straight rectangle. Tones were close, but the real photo was sharper and grainier than Qwen's redraw, so a zero-pixel hard paste remained visible.

### Notes
- One hundred sixty-nine Python tests were independently rerun.

## 0.19 — Seam v3, briefly defeated by Pillow
**December 15, 2026**

### Changed
- Proper seam composite based on the proven December 9 method: exact aligned placement, local blurred gain map, boundary correction, measured unsharp/grain only when the redraw is softer, an 82 px feather at 3754×1056, subject protection, and refusal to use the blend if the redraw does not correspond.

### Known issue — broken on first real run
- It crashed with `module 'PIL.ImageMath' has no attribute 'eval'` because the test VM had an older Pillow than Setup installs. The seam itself had not yet had its real GPU chance.

## 0.20 — Pillow hotfix
**December 15, 2026**

### Fixed
- Removed `ImageMath` entirely and audited PanGen for other removed or deprecated Pillow APIs.
- One hundred seventy-five Python tests passed under current Pillow 13.0.0.

### Real GPU evidence
- “Close.” The bedding seam was essentially gone.
- Remaining flaw: fingertips cut off by the source photo ended flat at the edge.

## 0.21 — Edge completion across the board
**December 15, 2026**
*Development name: v4*

### Changed
- General edge-completion instruction for anything cut off by any edge — no photo-, person-, colour-, filename-, or crop-specific hacks.
- Boundary repair preserves the model's painted continuation instead of flat-filling over it.
- Protected subjects get a narrow smooth transition instead of a one-pixel razor edge.
- Same path for single photos and batches, all presets, with no extra generation pass.

### Real GPU evidence
- No seam lines and the hand completed.
- Qwen invented merged legs and a red shoe-like blob instead of proper feet where the lower body had been cut off.

### Notes
- One hundred eighty-one Python tests passed under Pillow 13.

## 0.22 — Anatomy words and Explorer comes to the front
**December 15, 2026**
*Development name: v5*

### Changed
- One concise general anatomy instruction: same pose and clothing, correct proportions, separate limbs, natural joints and length, complete hands and feet, and clothing/skin/footwear kept distinct.

### Fixed
- Open output folder had been launched by the invisible backend, which had no Windows foreground rights. Native PanGen now opens the folder itself, finds the exact Explorer window/tab, restores it if minimised, and brings it forward.

### Real GPU evidence
- Room, seam, and hand good; legs far too long, beige bow/garter artifacts, and feet out of frame. Prompt words were reaching their limit.

## 0.23 — Stop contradicting Qwen
**December 15, 2026**
*Development name: v6*

### Changed
- Checked the ausboss recipe directly: PanGen's sampler settings already matched, but the prefilled “empty background” prompt contradicted the appended “complete anything cut off” instruction.
- New prefill begins “the same scene and background continuing naturally…” The exact old default maps to the new one; edited or user-written prompts are never rewritten.
- Shorter edge instruction: extra frame is more surroundings, never a reason to stretch a subject; no invented accessories.

### Known issue
- Ella's portrait-to-ultrawide keeps only about 23% of the canvas, while ausboss v2 training kept 45–93%. The real v6 result still stretched dress and legs toward the edge. No more prompt tweaks alone.

## 0.24 — Staged extreme outpainting and Rerun that reruns
**December 15, 2026**
*Development name: v7*

### Added
- Automatic staged Qwen v2 outpainting for extreme extensions. Geometry alone chooses the fewest stages that keep at least 45% known image per stage and extend no side by more than 1.0×.
- Nested stages in final-native coordinates, bottom anchor fixed, same prompt and sampler each stage, stage-specific seeds and progress.
- Each stage restores previous known content and the original photo through the clean seam composite. Normal extensions remain one pass.
- The Ella ultrawide takes two stages at about 47.5% known each instead of asking Qwen to invent roughly 77% of the frame at once.

### Fixed
- History Rerun had only restored settings, without the photo or any generation, and its next step was easy to miss. It now closes History, restores task/size/prompt/model/settings/seed, shows a prominent banner, immediately asks for the original photo when needed, and then Generate works. Bad History data produces a plain error and changes nothing.

### Real GPU evidence
- No visible seam, hand and fingertips right, and a much more coherent room and bed.
- Not fully solved: the red gown became one long tapering mass exiting the bottom/off the bed, and Qwen invented a black rectangular mat on the bedding.

### Notes
- One hundred ninety-two Python tests were independently rerun under Pillow 13; 293 C# checks were reported.

---

## 1.0 — The first numbered release
**December 15, 2026**

The overnight “make everything as perfect as possible” release. The diagnosis mattered as much as the code: 0.24's stage math was not wrong. Stage 1 had already invented the merged tapering gown and most of the black mat, then stage 2 faithfully preserved them. PanGen's long generic/anatomy prompt was also materially outside ausboss's documented training captions.

### Qwen wallpaper routes
- **Qwen v2 · Current** kept the exact 0.24/v7 route as the default, verified unchanged in tested inputs.
- **Qwen v2 · Training-prompt test** used identical stages, seeds, sizes, workflow, and seam, changing only the words: trigger alone for a blank or untouched default, or custom words verbatim after `Scene:`, with no long edge/anatomy lecture.
- **Qwen v1 · Big zoom-out test** added the older, broader-layout ausboss v1 LoRA as one explicit roughly 1 MP pass — ultrawide 1920×544 — with softer native detail disclosed and the original composited back through the existing seam.
- No test route was silently substituted. Progress, filenames, sidecars, and History record the actual route, files, prompt, passes, and native size.
- Qwen remains 16 GB-only; 12 GB and 8 GB profiles were unchanged. The five-file Qwen pack is about 17.6 GB, separately downloaded under the Qwen Research License. Weights are never bundled.

### Added and improved
- Version 1.0 across the app, Setup, uninstaller, Help/About, executable metadata 1.0.0.0, backend health/logs, new History/sidecars, README, and changelog. The backend build-hash handshake still distinguishes stale code.
- Silly About tab under Help & limits: Panhead Industries, all rights reserved and several lefts too, no pans harmed, version/build, output/logs/changelog, and accurate third-party licences kept separate from the jokes.
- Model picker before the prompt, cleaner neutral states, drag feedback, shortcuts, and Help & limits.
- Remembers last task/settings, per-task prompts, and window; seed clears on startup.
- Batch pause after the current photo, truthful counts, Clear confirmation, latest 60 result cards, and safer resume/cancel.
- History up to 5,000 entries with search/filter, dimension search, Show in folder, full prompts, and corrupt-file backup.
- Aspect-aware result cards and one-click **Upscale to 7680x2160** for eligible ultrawides.
- Models reattach downloads, show disk-free status, and use honest installed/partial wording.

### Reliability and safety
- Partial, under-minimum, still-downloading, and missing-shared-file models are no longer treated as installed, including Klein. Removal is refused during active work.
- ComfyUI cancel/timeout deletes pending prompts or interrupts running ones; completed-no-image fails immediately; progress is sampler-node aware; memory-error detection no longer matches words like room, zoom, or bloom.
- Atomic PNG and sidecar writes; old History entries still load and are not rewritten.
- Strict output PNG serving, foreign Origin/non-loopback Host refusal, alpha-preserving thumbnails, and health version/profile/config fingerprints.
- Border-voted solid flood fill, extreme mask guards, background cancel checks, real seed 0 and seed range checks, plain corrupt-image/ComfyUI errors, and correct 16-bit grayscale scaling.
- Fixes for double-Generate, running-state mutations, Setup close/mutex/profile restore, uninstaller behaviour, backend folder identity, OOM detection/Rerun mode, WebP/transparency paths, and more.
- PNG-only output, no crop/fill substitute, the existing seam, one-pass normal frames, batch/single use, all presets, and exact 7680 placement preserved.

### QA and honest limits
- Two hundred twelve Python tests under Pillow 13.0.0, five skipped, independently reran; 309 C# checks reported; main, dropdown, About, and other screens rendered and inspected.
- At delivery, Training-prompt and v1 quality were not GPU-proven, so Current stayed default. Paint/mask and compare were not newly reached in final mock QA.
- No automatic caption or hard quality gate was shipped: unproven integration and false rejections across reclining, occluded, or edge-exiting subjects would be worse than honest route choices.

### What the real GPU then proved
- Training-prompt Ella red-lace ultrawide: no visible seam or black mat, natural hand, coherent room; the gown exits the bottom as a long train rather than showing separate legs/feet. Different seed from 0.24, so promising rather than a controlled proof.
- Three more hard ultrawides landed: a tight blue-backdrop close-up, a doorway with a convincing reflection in the door glass, and a long patterned hallway whose perspective held together. Only noted nit: a faint horizontal smear in the blue backdrop.
- Four strong hard tests are strong evidence, not a guarantee across 2,000+ photos.

## 1.1 — Training prompt takes the wheel
**December 15, 2026**

### Changed
- **Qwen v2 · Training prompt** is now first in the 16 GB Model dropdown and the 16 GB Make wallpaper default, including Auto wallpaper extension when its files are installed and the backend default if a request omits the model.
- Its prompt construction, staged geometry, sampler/workflow, seam composite, seeds, sizes, filename token, and custom-prompt behaviour are unchanged from the 1.0 test that landed on the real-GPU hard tests.
- **Qwen v2 · Original prompt** keeps the exact 0.24/1.0 Current route as a manual fallback.
- **Qwen v1 · Big zoom-out test** remains explicit and still GPU-untested.
- Internal route IDs stayed stable, so History Rerun restores the exact route recorded for old Current and Training-prompt test results. Old History versions and labels are not rewritten.
- A normal 1.0 install remembered on Current moves once to Training prompt. Other usable remembered models stay put, missing or partial models use the truthful fallback, and later explicit choices are never overridden again.
- Qwen remains 16 GB-only; 12 GB and 8 GB profiles are unchanged. The Qwen pack is still about 17.6 GB and weights are never bundled.
- About was rewritten around panhead2016 and Panhead Industries, with the accurate third-party licences kept separate from the jokes.
- A separate **Patch notes** tab beside Help & limits and About shows this complete history, from 0.1 through 1.1, generated from the same changelog text so the app and document cannot drift.
- Version 1.1 everywhere current work is recorded, including Windows metadata 1.1.0.0; the backend build-hash handshake remains.

### QA and honest limits
- Two hundred sixteen Python tests under Pillow 13.0.0, five skipped, independently reran; 312 C# checks reported; final main window, Model dropdown, and About rendered and inspected.
- Route-quality evidence is the four real 1.0 hard tests. The 1.1 upgrade itself — default migration, Auto, fallback, old History Rerun, and About on real Windows — still deserves a quick check before a huge batch.
- Seed variance and occasional artifacts remain possible. PanGen is very good; it is not magic, and the skillet has been formally advised not to claim otherwise.

## 1.2 — Choose your output folder
**December 15, 2026**

### Added
- A permanent **Output folder** strip at the top of the results side of the main window, showing where new images go (full path on hover), with **Change…** using the native folder picker, **Open**, and **Reset to default**.
- The default is still the output folder inside the install. A chosen folder is remembered per install in app-data, across restarts and same-folder updates, on the 16 GB, 12 GB, and 8 GB profiles alike.
- Every task follows it: wallpaper, edit, create, painted area, upscale (including one-click 7680×2160), background removal, batches, transparent companions, and JSON sidecars. Filenames still never overwrite anything, including names History knows from another folder.

### Changed
- Changing the folder never moves, copies, or deletes old images. New History entries record the folder each result was actually made in; older entries keep resolving to the legacy output folder, and their recorded versions are not rewritten.
- History thumbnails, Rerun, Delete, Show in folder, result cards, before/after, set as wallpaper, use as next input, Open output folder, and batch ZIP all use each result's recorded folder. Delete still removes only the exact recorded PNG, sidecar, and companion.
- A missing, disconnected, or unwritable chosen folder is reported plainly at startup and at generation time. PanGen does not quietly write somewhere else; change the folder or reset to the default.
- The folder cannot change while a generation is running, so a job never splits across folders. The uninstaller never deletes a custom output folder.
- Version 1.2 everywhere current work is recorded, including Windows metadata 1.2.0.0; the backend build-hash handshake remains.

### QA and honest limits
- Automated tests cover the default, persistence, change/reset, missing and unwritable folders, spaces and Unicode, collisions, old and new History, safe Delete, batch ZIP, and version/patch notes; the final window and dialogs were rendered and inspected.
- This build has not yet had its real Windows/GPU check. Try one image in a new folder and one old History result before a huge batch.

## 1.3 — Just the logo
**December 15, 2026**

The two-step logo job becomes one press. What used to mean asking Klein to isolate a logo, saving that, then running background removal on it by hand is now a mode of its own — built so the whole job is: drop the screenshot, press Generate, get the transparent logo.

### Added
- **Just the logo**, second in Edit image's new 2x2 mode grid (Whole image, Just the logo, Paint an area, Remove background), labelled "Transparent PNG, one go".
- **Extra instructions (optional):** leave the box blank and the built-in extraction prompt does the work, or type anything specific and it is added verbatim. Each Edit mode remembers its own words, so switching modes never loses them.
- Stage 1, FLUX.2 Klein isolates only the complete main logo — wordmark, integral artwork and outline — centred and uncropped on one plain flat key colour, with the screenshot's interface, scores, other text, other logos, objects and people gone. The key colour is chosen from the image itself, not blindly green: PanGen measures how much saturated green, blue and magenta the source already contains, using the same thresholds the key-screen cleanup uses, and asks for whichever is least present, so a green logo never gets a green screen. Klein generates at about 1 MP (Safe 0.6 MP, 4 steps) and is sized back to the exact original size.
- Stage 2, the same shared cutout as Remove background takes that background out: a confident green, blue or magenta key screen is cleaned up properly first, counters, glow and outline included; otherwise BiRefNet runs on CPU if it is installed; if BiRefNet is missing, or installed but errors, the solid-background flood fill runs instead and is labelled a fallback in the result and sidecar. The route note says which before Generate is pressed, and everything that can refuse does so before Klein runs, so a missing pack is never a late failure.
- **Trim empty transparent margins**, on by default: fully transparent margins come off with 8px of transparent padding kept around every visible pixel, clamped to the canvas. Untick it to keep the original canvas. The tick is remembered, and saved prompts carry it.
- The opaque, untrimmed Klein picture is kept beside every result as a fallback (**Klein intermediate (opaque)** on the card), including when stage 2 finds no logo to save. The transparent result shows on a checkerboard.
- Everything else works as usual: candidates, seed and resolution, real two-stage progress, cancel (no final claimed for a cancelled candidate), an out-of-VRAM retry once at 0.6 MP with the real size labelled, a whole folder one image at a time with one failure never stopping the queue, History with its own **Just the logo** filter, Rerun (one candidate at that result's recorded seed, like every rerun), Delete removing the final PNG, sidecar, history row and intermediate together, batch ZIP, and the output folder chosen in 1.2. Old text-to-image logo entries keep their own identity in History.
- Version 1.3 everywhere current work is recorded, including Windows metadata 1.3.0.0; the backend build-hash handshake remains.

### Changed
- Auto is not hijacked: Just the logo is an explicit mode only, so an ordinary edit that mentions a logo stays an ordinary edit, and no prompt wording can wander into it.
- Remove background and stage 2 of Just the logo now share one cutout, so the two can never drift apart.

### QA and honest limits
- Klein redraws the whole frame rather than cutting your pixels out, so this is not pixel-exact: exact text, spelling, colours and fine detail can drift. Proofread the result letter by letter at zoom — the app says so on the mode itself, in Help, and on every result. Raster PNG, never vector.
- Two hundred thirty-seven Python tests under Pillow 13.0.0 and 339 C# checks passed, covering key-colour choice, the optional prompt, explicit-only routing, key cleanup with counters, BiRefNet and both flood fallbacks, trim keeping every visible pixel, cancel between stages, attempts and seeds, the out-of-VRAM retry, validation before Klein, batch failure isolation, custom folder, History, ZIP and Delete, intermediate naming, presets and settings, and the window's payloads, modes, cards and filters. Edit image, Just the logo, a transparent result, About and these patch notes were rendered and inspected.
- No real GPU proof yet: Just the logo has not run on a real Windows PC or a 12 GB 3060, so Klein's isolation quality, speed and memory on that card are unverified. Try one logo and proofread it before a huge batch.

## 1.4 — The bar stops when the job does
**December 15, 2026**

### Fixed
- When a generation failed, its progress bar kept going. The cause was plain once found: the backend marked the job failed but left its last running progress snapshot untouched, and the window rendered that snapshot unchanged. A job with no sampler steps to count — upscale, background removal, Just the logo's cutout stage, or anything that failed before its first plan — kept its moving stripe forever, and a sampler bar kept promising an ETA for work that had already ended.
- Terminal is now terminal everywhere. The moment a job fails, is cancelled, or finishes, the bar stops where it stands: no stripe, no creeping percent, no ETA, no "waiting for sampler steps", and elapsed frozen at the moment it ended. A failure says **Failed** as the headline, in red, with the actual error message right under it.
- Endings with no backend snapshot stop too: a job the backend refused or never started, and a backend that stops answering (shown as **Stopped**, with the job left exactly as recorded). Generation also got the same progress gate Setup has had since 0.13, so no late poll can resurrect a finished job's bar, and the backend ignores late updates to a terminal job.
- Batches keep their manners: one photo failing shows its failure honestly and the queue carries on; when the batch ends, everything stops. Model downloads stripe only while actually running, and their elapsed time stops when they do.
- Generate and the controls return to idle after a failure, so fixing the problem and pressing Generate again needs no restart. Real sampler steps and ETA while a job is actually running are unchanged, and a progress tick still never relayouts the results.
- Version 1.4 everywhere current work is recorded, including Windows metadata 1.4.0.0; the backend build-hash handshake remains.

### QA and honest limits
- Reproduced first: the new terminal-progress check failed against the 1.3 code exactly as reported, then passed. Automated tests cover failed, cancelled, stopped and done snapshots (indeterminate and sampler), backend freezing and late-update refusal, download elapsed, and the window's gate; the failed state was rendered and inspected.
- No real Windows/GPU proof yet: the exact failure that prompted this has not been rerun on a real PC, so one deliberate failure there is the real check.

## 1.5 — PanGen checks GitHub itself
**December 15, 2026**

The skillet can fetch its own updates now. One honest limit first, because it matters for this exact release: **1.5 is the first version with the updater, so 1.4 will not pop up for 1.5.** Install 1.5 by hand this once; from 1.5 onward, PanGen tells you itself.

### Added
- Once per launch, after the main window is open and usable, PanGen makes one unauthenticated request to the public panhead2016/PanGen repo on GitHub and asks what the latest release is. Opening PanGen never waits on the internet, Setup and the uninstaller never check, and only a genuinely newer release appears. Offline, a slow or rate-limiting GitHub, malformed answers, drafts, prereleases, the same version and older ones are all silence on startup, with one line in the log. Versions compare numerically, so 1.10 really is newer than 1.9.
- A proper PanGen popup, not a system message box: the new version and yours, the release title, and a short readable cut of the notes with the checksum table left out. **Full release notes** opens the GitHub release page, **Later** asks again next launch, and **Skip this version** skips only that one — a still-newer release pops up again. Nothing nags twice in one session.
- **Update now** downloads exactly that release's `PanGen-Setup-<version>.exe`, from that repo's own GitHub release address with every redirect hop judged, showing real bytes and a Cancel button. It runs only after the exact size and SHA-256 match GitHub's API. No Setup file, no digest, a foreign address or a mismatch means a plain refusal and the release page instead — PanGen never guesses at an executable and never runs one unverified.
- Setup learned an update mode. The verified Setup runs from a temp folder, waits for PanGen to close (closing stops its backend and ComfyUI, so nothing is locked), replaces the program in that same folder and only that folder, and reopens PanGen. The model packs already there are detected and left exactly as they are — finished files, partial downloads and download state untouched, no model server even asked, and no licence ticks to redo. ComfyUI, output, your chosen output folder, History, saved prompts, the batch queue, settings and `install.json` are all kept. A ZIP install updates the same way and gains no shortcuts or registry entry it did not already have.
- A running generation, batch or model download is never stopped for an update: Update now says what is running and to finish or cancel it first. **Help & limits → About** has **Check for updates**, which always answers — up to date included — and ignores Skip, plus the **Check for updates when PanGen opens** tick, on by default. Both settings live per install in `app-data/update-settings.json`, so same-folder updates keep them.
- Privacy, briefly: the check is one ordinary GitHub request carrying your IP address and PanGen's version. No token, no account, no identifiers, no telemetry, nothing about your photos or this install. Your photos still never leave this PC, and the cloud still gets no snacks.
- Version 1.5 everywhere current work is recorded, including Windows metadata 1.5.0.0; the backend build-hash handshake remains. The Apps entry's publisher is Panhead Industries.

### QA and honest limits
- Automated tests cover numeric version comparison, draft, prerelease and malformed releases, missing Setup and missing digest, foreign download and redirect addresses, exact-size and SHA-256 refusal, cancelled downloads leaving nothing behind, Skip and the startup tick, notes excerpts without checksum tables, model-pack detection, and the exact update command line, all against an in-process fake GitHub. The real public API's shape was checked with one request. No fake test release was published, and there is no setting or environment variable that can point the updater at another server.
- The popup and About's update controls were rendered and inspected. No real Windows proof yet: a genuine newer release has not yet been downloaded, handed to Setup and relaunched on a real PC, because that needs the next release to exist. Setup is not code-signed, so Windows SmartScreen may warn the first time a downloaded Setup runs — More info, then Run anyway. PanGen does not try to talk Windows out of that warning.
- A release that ever needs a new model file will still get it the normal way, in Models or Setup by hand with its licence ticks, never silently behind an update.

## 1.6-beta.1 — AMD beta, untested on real AMD hardware
**December 15, 2026**

A test build, said plainly: **no AMD card has run this yet.** Nvidia
behaviour is 1.5 aside from cleaner profile names and the beta version.
Stable 1.5 will not be offered this prerelease by its updater, later
betas are manual, and a newer full release is the only update this beta
will pop up for.

### Added
- Six profiles everywhere: **Nvidia 8 GB, Nvidia 12 GB, Nvidia 16 GB,
  AMD 8 GB, AMD 12 GB and AMD 16 GB**. Old Nvidia install IDs, History
  and sidecars are unchanged and need no migration.
- Detection runs nvidia-smi first, exactly as 1.5, then discrete AMD
  through DXGI dedicated memory (display-driver registry fallback).
  All six can be picked by hand. RX 7600/XT and RDNA2 or older are
  named as unsupported by the beta.1 portable rather than guessed at.
- AMD Setup downloads ComfyUI's official AMD Windows portable, discovers
  `ComfyUI/main.py` plus `python_embeded` whatever the archive root is
  called, and launches it with `--windows-standalone-build` and
  profile memory flags. Changing vendor in an existing folder is
  refused plainly — a fresh folder is required, and the other vendor's
  ComfyUI, models and output are never deleted or reused.
- **AMD 16 GB:** the same Qwen INT8 ConvRot + ausboss files, Klein FP8,
  core tiled upscale and CPU BiRefNet. Fill Q6_K is experimental and
  unticked; Q8_0 is disabled.
- **AMD 12 GB:** Klein FP8 with CPU text encoder and tiled VAE, upscale
  and CPU background removal. Fill Q3_K_S is experimental and unticked;
  Qwen is disabled.
- **AMD 8 GB:** reduced Klein sizes, edits about 0.6 MP, upscale capped
  at 32 MP final, and CPU background removal. No Qwen and no Fill.
- HIP out-of-memory recognition, with driver/kernel crashes and NaN
  named as what they are instead of Safe-retried blindly. Dynamic VRAM
  is not a default; after a HIP memory failure it is the named next
  test in diagnostics.
- **Copy diagnostics** in About: version, profile, card, ComfyUI build
  and flags, the Setup Python/PyTorch/ROCm-or-CUDA probe from
  `logs/diagnostics.txt`, and exactly which logs to send back.
- Beta-aware version comparison: 1.5 is before 1.6-beta.1, which is
  before full 1.6. Prereleases are still refused by the updater.
- Version 1.6-beta.1 everywhere current work is recorded, including
  Informational metadata; Assembly/File version is 1.6.0.0 because
  those fields cannot carry a beta suffix. The backend build-hash
  handshake remains. Models still download separately and outputs
  stay PNG. Legacy .ps1 installers are Nvidia-only and refuse AMD.

### QA and honest limits
- Automated tests cover all six selections, old install migration,
  detection fixtures, beta comparison, vendor routing and refusal,
  ROCm error strings and Nvidia regression; screens were rendered and
  inspected with a mock AMD card.
- **Unverified:** the exact current AMD portable stack, Qwen INT8 +
  ausboss on a 16 GB AMD card, Klein FP8 on RDNA3, GGUF Fill speed,
  and AMD 8/12 GB anything. Windows 11, the latest Adrenalin driver
  and 32 GB of system RAM are the beta requirements. One 16 GB pass
  would not prove the other tiers or architectures.

## 1.5.1 — Setup remembers where it lives
**December 15, 2026**

Setup wrote down where it installed PanGen every single time, and then never read its own note. It does now. One honest limit first: **this is the first true updater jump test.** 1.5 has the updater and its version reader accepts a third number, so 1.5 should pop up for 1.5.1 by itself and update in place — but that genuine popup, download, handoff and relaunch has not happened on a real PC yet, because it needed this release to exist.

### Added
- Setup finds your existing install. An install beside Setup still comes first (a deliberate, portable choice), then the folder Setup registered in Windows Apps last time — so a custom folder on C: is remembered, no browsing every time — then the PanGen and old-name AppData defaults, then a fresh folder. The old-name registry entry is tried too. A stale, missing or corrupt entry is quietly ignored, never an error, and looking creates no registry entries or shortcuts: a ZIP install stays exactly as unregistered as it was.
- The folder note says what is actually there. A registered older install is named ("PanGen 1.5 is already installed here — Setup will update it to 1.5.1 and reuse ComfyUI, models and output, never delete them"), the same version is a repair/reinstall and stays allowed, and a newer install is refused plainly rather than downgraded by habit. A version is only claimed for the folder Setup recorded it for; a folder you pick by hand always wins and is re-judged, and its saved profile is still restored.
- Stable Setup will not install over an AMD beta folder. An amd-* profile or a beta version registered for that folder refuses it with the reason and "choose a different folder" — Install is disabled for that folder, nothing crashes, and Nvidia installs are unaffected. Update mode got the same cheap guard.
- Cleaner model names, display only. **Qwen v2 · Training prompt is now just Qwen v2 — same route, cleaner name** (it still uses ausboss's prompt format, which its note explains). Qwen v2 · Original prompt is now **Qwen v2 · Original**, and Qwen v1 · Big zoom-out test is now **Qwen v1 · Big zoom-out (test)**, still plainly a test. Internal route IDs, prompts, geometry, workflows, remembered settings and History Rerun are unchanged; old History entries keep their recorded labels and rerun the exact route that made them. Klein, FLUX Fill and the upscalers keep their names.
- Version 1.5.1 everywhere current work is recorded, including Windows metadata 1.5.1.0; the backend build-hash handshake remains. No generation, model or prompt changes.

### QA and honest limits
- Automated tests cover the registered install valid, stale, missing, corrupt and under the old key, the full priority order, older, same and newer wording, the AMD beta refusal, 1.5 reading v1.5.1 and expecting exactly `PanGen-Setup-1.5.1.exe`, and the model rename proving route IDs and prompt bytes unchanged. Setup fresh, with an existing install detected, and refusing an AMD folder, plus About, were rendered and inspected.
- No real Windows proof yet: the real registry on a real PC, the true 1.5-to-1.5.1 updater jump, and SmartScreen's mood about an unsigned Setup all still need their own check. The pan knows where it lives; Windows may still ask who signed it. Nobody did.

## 1.6 — Qwen does the editing
**December 16, 2026**

Klein was fast and did not always listen. Qwen listens better. One honest limit first: **Qwen Edit has not been run in PanGen on a real GPU yet** — the graph is ComfyUI's official core Qwen-Image 2.1 base Image Edit template, unit-tested node for node, but speed, memory and quality on a real card are still the real check.

### Added
- **Qwen** beside **Klein (fast)** in a visible Model picker after the edit modes and before the prompt, for Whole image, Just the logo and an Auto edit. Whole image and Just the logo remember separate picks, and neither is the wallpaper model. Qwen is the base Qwen-Image 2.1 instruction editor: no outpaint LoRA, no prompt enhancer, no mask, your instruction sent exactly as typed, CFG 1, Euler/simple, 25 fixed steps for Edit and 40 for Just the logo. The wallpaper steps override is ignored there, and the size line says so.
- **16 GB: zero new downloads** if the Qwen pack is installed — Edit uses the exact INT8 trio already on disk (7.26 + 9.35 + 0.68 = 17.29 GB), LoRAs not required. Qwen is the dynamic default for Whole image and Just the logo when installed, Klein otherwise. Standard is a 1536 pixel budget (about 2.36 MP, 32px grid), Safe 992.
- **12 GB: an optional, unticked Qwen 2.1 Edit (12GB) pack** in Setup and Models, 17.29 GB with the Qwen Research License tick, Edit and Just the logo only — **no Qwen wallpaper**. About 1 MP (992 budget, Safe 768) and slow; measured on real RTX 3060 12 GB cards in ComfyUI with 32 GB system RAM, 16 GB RAM untested, and not yet run in PanGen itself. Whole image still defaults to Klein; Just the logo defaults to Qwen once the pack is installed, because lettering is what it was downloaded for.
- **8 GB: Klein only.** Qwen's text encoder alone is 9.35 GB, and the app says so instead of offering a download that cannot work.
- Explicit means explicit. A missing Qwen stays selectable and refuses plainly, naming its pack in Models — PanGen never quietly uses Klein instead. Downloading Qwen later updates a default nobody picked; an explicit pick stays. Old History, saved prompts and queues were Klein and rerun Klein exactly; new History Rerun restores the exact model that ran, and a missing or wrong-profile model is named, never substituted. Batch tokens tell Qwen work from Klein work, with Klein's old tokens unchanged.
- Just the logo kept its whole second stage — least-present key colour, key cleanup, BiRefNet, flood fallback, trim, transparent PNG and the opaque intermediate, now named for the model that made it. Qwen's stage-1 prompt is fidelity first: same position, same size, exact spelling, everything else replaced by the key colour. Candidates, seeds, real sampler steps, terminal progress, cancel before saving, batches, History, sidecars and one out-of-VRAM Safe retry with the same seed and model work for both models. A computed 1024px side is stepped around, extreme shapes under a 128px short side are refused, the actual native size is recorded, and the final file is the exact original size.
- A reused ComfyUI folder too old for Qwen Edit's `QwenImage21Cache` node (ComfyUI v0.37 or newer has it; Setup downloads the latest portable but reuses an existing folder) is named plainly before anything is uploaded. The cache is never silently dropped. Shared Qwen files are removal-safe per profile, so removing one profile's pack never keeps 17.29 GB for a pack that card cannot run, or deletes files a usable pack still needs.
- Help & limits says when to use which, that the whole frame is regenerated and faces and text can drift, and the plain prompt tips: one clear instruction, name what to keep, exact words in quotes. Wallpaper, Create, Paint area and Remove background are unchanged — Klein Edit/Create graphs, the Qwen wallpaper graph and Klein's logo prompt are pinned byte for byte by golden hashes.
- Version 1.6 everywhere current work is recorded, including Windows metadata 1.6.0.0; the backend build-hash handshake remains. Numbering, plainly: an AMD 1.6-beta.1 pre-release already exists, stable 1.6 is Qwen Edit, and the next AMD beta will be 1.7-beta. Stable Setup and update mode both refuse an AMD beta folder (an amd-* profile or a beta version registered for that exact folder), so this release cannot wipe an AMD install; choose a different folder for stable.

### QA and honest limits
- 276 Python tests and 397 C# checks cover the catalog, resolver, defaults, route plans, the Qwen graph with no LoRA, verbatim prompts, geometry guards, fake-ComfyUI Edit and logo workers, out-of-VRAM and cancel, History and Rerun, packs and shared removal, goldens, settings, legacy files, payloads, batch tokens and Help.
- Qwen's documented ratios stop at 16:9/9:16. No invented aspect cap was added — ultrawide screenshots, panoramas and wide logos are real work, the pixel budget is fixed, out-of-VRAM retries once in Safe, and only the 128px short-side floor refuses — but extreme shapes are unverified and can drift or fail.
- No real GPU proof yet, said again because it is the whole point of the next check: one Qwen edit and one logo on a real 16 GB card, proofread at zoom, before a huge batch. The whole frame is regenerated either way, so faces, exact text and fine detail can drift. Raster PNG, never vector.

## 1.6.1 — The upscale uses the real photo
**December 16, 2026**

The flaw, plainly: panhead2016 caught it. A Qwen ultrawide final is 3754×1056, so a 4096px original was composited in at about 1056px tall — and Upscale then stretched that shrunken copy to 2160, throwing away subject detail that was sitting right there. The same class of loss hit iPhone, iPad, Mac and 16:9 whenever the original was bigger than its placement. That was not a perfect upscale. This release is the fix, and the honest limits are below rather than hidden.

### Fixed
- **Full-resolution wallpaper state.** Every new wallpaper (Qwen and FLUX Fill) keeps, in local `app-data/result-data` and never leaving this PC: the raw native final-stage frame before any Lanczos sizing, the immediate previous stage at its own canvas size when staged, the exact original file bytes deduplicated by hash, and native-coordinate placements. Generation pixels, geometry, graphs and prompts are unchanged; the PNG gains one small `PanGen-Result-ID` text chunk, disclosed here.
- **State upscale.** Upscaling that exact file renders frame, previous stage and original each from their real source, mapped directly native → target with no double rounding, and rejoins them with the seam remeasured at the target size (a generation-time correspondence refusal stays sticky). Beyond the feather the original is pixel-exact direct rendering; the feather band is a blend; detail beyond the original is model-invented and labelled. A layer needing over 4x gets disclosed cascaded model passes instead of a refusal or a stretch, and a pass over 160 MP is tiled with overlap. The 64 MP final cap stays. A state derivative carries the same generation forward, so 2x then 2x does not fall back. The exact target inherits the native canvas rounding, recorded per layer.
- **Identification without guessing.** A known ID plus exact size and pixel hash, or a unique exact-pixel match: renamed, copied, moved and losslessly recompressed files work. Copies whose pixels changed (edits, resizes, JPEGs, most screenshots and clipboard copies), pre-1.6.1 wallpapers and pictures from elsewhere use the finished pixels only, and the route note says which before Generate. No attach-original guesswork for old wallpapers — their sidecars cannot prove the placement.
- **JSON out of the output folder.** Outputs are PNGs only; sidecars live in app-data, and a batch ZIP still includes each sidecar inside the exported ZIP. PanGen's own old sidecars in recorded folders are moved once, exact bytes verified before any source is unlinked; foreign or uncertain JSON is never touched, conflicts keep both, and Delete never deletes loose output JSON.
- Plain upscale fixes: a websocket activity listener so a long upscale cannot look inactive, wrong returned sizes refused instead of stretched, strict whole-pixel custom width, exact grayscale kept grayscale, fully transparent pictures skip the GPU, structured route plans, and phase progress by layer/pass/tile/seam.
- Models shows the wallpaper-data total and **Clear wallpaper upscale data…** (PNGs, History and sidecars stay; ComfyUI's own copies are not removed). Disk, honestly: several MB per Qwen wallpaper, FLUX can be more, and 2,000 wallpapers can be many GB, potentially tens. Clearing History is not a disk clear-out. Setup/update preserve app-data; the default uninstall keeps it, and the opt-in everything box names wallpaper upscale data and copied originals. Stable Setup/update still refuse AMD-beta folders; the next AMD beta is **1.7-beta**.

### QA and honest limits
- 293 Python tests and 402 C# checks; synthetic and mock-ComfyUI tests prove the 7680 geometry (original 3116,0,1444,2160; known 1640,0,4400,2160), byte-exact direct original beyond the feather, cascades, tiling shape, identity, lifecycle and migration. They do **not** prove real-GPU Remacri seam quality, cascade crunch, tiling seams, 12/8 GB behaviour or RAM on huge targets — judge the first real one at zoom. Texture grain is not byte-deterministic. No claim of perfect.

## 1.7-beta.1 — AMD beta catches up, still untested on real AMD hardware
**December 16, 2026**

Numbering, plainly: an AMD **1.6-beta.1** pre-release already existed,
then stable 1.5.1, 1.6 and 1.6.1 followed, so this AMD beta is
**1.7-beta.1**. **No AMD card has run it yet.** The six profiles,
official ComfyUI AMD portable, unsupported RX 7600/XT and RDNA2-or-older
blocks, diagnostics, Windows 11, latest Adrenalin and 32 GB RAM
recommendation are unchanged. Changing vendor still needs a fresh folder.

### Ported from stable
- **Install detection (stable 1.5.1), adapted.** Beta Setup reads its
  registered folder and version, ignores stale or corrupt entries,
  restores the saved profile, refuses a downgrade, and refuses a stable
  or unproven folder plainly instead of overwriting it. A portable beta
  folder is proved by its amd-* profile or the comfy_build /
  detected_vendor markers only beta Setup writes. Stable Setup already
  refuses beta folders. Clean wallpaper names: **Qwen v2**,
  **Qwen v2 · Original**, **Qwen v1 · Big zoom-out (test)**; internal
  IDs unchanged.
- **Qwen Edit and Just the logo (stable 1.6).** Base Qwen-Image 2.1
  instruction editing, no ausboss LoRA, ComfyUI's official recipe,
  verbatim prompt, cache-node preflight, 25 Edit / 40 logo steps,
  separate remembered picks, explicit missing-model refusal with no
  silent Klein, exact Rerun, and the same logo cleanup pipeline.
  **AMD 16 GB** uses the same INT8 trio and stable 16 GB sizes
  (Standard 1536, about 2.36 MP; Safe 992) and is **experimental and
  untested on real AMD** — test Safe first and check the picture is not
  black. **AMD 12 GB stays Klein Edit/logo:** Nvidia CUDA evidence does
  not prove Windows ROCm INT8, and no credible single-card 12 GB AMD
  Qwen-Image 2.1 INT8 run was found. AMD 8 GB stays Klein only. Nvidia
  profiles match stable, including the optional unticked 17.29 GB
  Nvidia 12 GB Qwen Edit pack and no Qwen wallpaper on 12 GB.
- **Full-resolution upscale and JSON out of output (stable 1.6.1).**
  New wallpapers keep raw native frame, previous stage where staged,
  exact original bytes and placements in local app-data; state upscale
  renders each layer from its real source with a remeasured seam,
  disclosed cascades and tiling, strict ID/pixel-hash identification,
  and plain refusal instead of guessing. AMD 8 GB keeps its 32 MP final
  cap; other profiles keep 64 MP. Outputs are PNGs only, sidecars live
  in app-data with verified migration, foreign JSON is untouched, and
  Models shows wallpaper-data storage and clear-out.

### Updater safety
- Betas are manual. 1.7-beta.1 is newer than stable 1.6/1.6.1, so they
  are never offered as an update. A future newer stable is named
  plainly by a manual check and logged on startup, but this beta never
  downloads or installs stable over its own folder. Anyone on
  1.6-beta.1 should use this beta Setup by hand, not a stable update.

### QA and honest limits
- Automated Python and C# tests plus Wine mock-UI renders cover the six
  profiles, unsupported blocks, detection and refusals, updater ordering,
  the AMD 16/12 GB Qwen decision, and the full-resolution geometry.
  Mock UI proves UI only. **All real AMD behaviour remains unverified:**
  detection on a real card, the current AMD portable, Qwen INT8
  wallpaper and Edit, Klein FP8, GGUF Fill speed, upscale seams and
  driver behaviour. One card passing would not prove the other tiers.
- Version 1.7-beta.1 everywhere current work is recorded; Assembly/File
  version is 1.7.0.0 because those fields cannot carry a beta suffix.
  Models download separately and outputs stay PNG.

---

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.
