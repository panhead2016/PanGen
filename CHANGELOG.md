# PanGen changelog

A panhead2016 production from Panhead Industries. All rights reserved, and several lefts too. No pans were harmed, although several GPUs were asked to think very hard.

## How the versions work

- **0.1–0.24** are retroactive numbers for the development builds made before PanGen had proper version numbers.
- Each separately packaged and delivered rebuild gets its own 0.x number, including builds that turned out broken and separately delivered hotfixes. Plans, research, and unbuilt ideas do not get version numbers.
- **1.0** was the first numbered release.
- **1.1, 1.2, 1.3, 1.4, 1.5, 1.5.1, 1.6, 1.6.1, 1.6.2, 1.6.3, 1.6.4, 1.6.5…** are smaller releases and bugfixes. An AMD **1.6-beta.1** pre-release also exists; stable 1.6 was Qwen Edit, 1.6.1 fixed the upscale, 1.6.2 restores the results pane and adds a plain-background repetition check, 1.6.3 fixes that check's missed band shape, 1.6.4 changes the plain-background method itself, 1.6.5 adds Qwen Create, **2.0** is the left-panel/results rework, and the existing AMD **1.7-beta.1** pre-release stays as-is (not renumbered).
- **2.0** is the current major release; **2.0.1**, **2.0.2**, **2.0.3** and **2.0.4** are its bug-fix releases so far.
- **The 2.x line was renumbered on December 19, 2026.** The first days shipped a new minor version per engine (2.1.0 through 2.7.2 in two days), which made the line look far older than it is. The numbers below are the calm scheme that replaced them; each affected entry keeps its original number noted, and no release or download was removed in the renumbering — same builds, new labels. From here on: a patch version is the default, a minor version is a batch of features, and a major version is a new generation.
- **2.1.0** is the engine wave: six Wallpaper engines join Qwen across one minor version — FLUX.1 Fill, FLUX.2 Klein 9B, Krea 2, Full-frame (Gemini-style whole-picture regeneration on Qwen Edit; the one engine that does not composite the original back), Ideogram 4.6 dev and MOSS AnyPaint. Each keeps its own entry below, with its originally released number noted (2.1.0, 2.2.0, 2.3.0, 2.4.0, 2.5.0 and 2.6.0 respectively).
- **2.1.1** fixes staged-pass join banding on fine grain in the Qwen route (originally released as 2.4.1).
- **2.1.2** fixes licence-gated pack downloads (a Hugging Face token setting), a pack that could sit at [partial] forever, and the Ideogram 4.6 engine's graph wiring (originally released as 2.6.1).
- **2.2.0** adds Auto-describe: an empty Wallpaper prompt box now gets a locally written whole-picture description of the photo as its prompt, on every engine (originally released as 2.7.0).
- **2.2.1** fixes the generated field's grain not matching the photo's grain (the composited original's rectangle reading through on uniform textures like sand), the dotted vertical lines at the Qwen route's stage joins, and a Full-frame crash in the upscaling phase (originally released as 2.7.1).
- **2.2.2** adds a GGUF route for the Ideogram 4.6 engine (molbal's Q6_K build by default, Q4_K_M lighter) so it runs on the GPU on 16 GB cards instead of swapping through the CPU (originally released as 2.7.2).
- **2.2.3** fixes the two ways 2.2.1's grain work still failed on the real beach photo: the seam repair's rebuilt scanlines now carry the scanline's own texture instead of flat tone ramps (the dotted stage joins), and the field grain gate no longer mistakes a soft generated field for scene structure (the MOSS grain step). It is also the crossover release for the renumbering above — see its entry.
- **2.2.4** is a pure UI optimization pass: nothing visual or behavioural changes. A History restore builds only the results the window can show (the rest are built as scrolling nears them, their grid slots reserved from the first frame), picture wells resample once per size instead of once per repaint, tile hover checks coalesce, the progress stripe ticks at 4 Hz at the same travel speed, the results scrollbar repaints only its own strip, and the History, Models and Settings dialogs are built on their buttons' first hover so the click only shows them.
- **2.2.5** fixes the renumber crossover for real: version comparisons (the Setup folder verdict and the updater) are renumber-aware, so an install from the old numbering (2.7.2 and friends) is updated, not refused as a downgrade; a refused Install button now looks disabled and the refusal is repeated beside the buttons. It also adds a Settings toggle, "Start with an empty prompt" (off by default): on, the prompt box opens empty each launch instead of restoring the words left in it. And it stops calling an empty prompt box "No prompt yet": on Wallpaper with auto-describe on, the card now says the captioner will write the prompt, and anything else is plainly "Empty".
- **2.2.6** fixes the model tiles painting over the panel in Edit: the Wallpaper engine tiles (and the image row's buttons) now hide on every task that does not place them, instead of staying visible at their Wallpaper position across the Options fields and the Generate button.
- **2.2.7** brings the Also make trio to one photo, adds a Show explanations choice, renames a button honestly, keeps an empty prompt empty, and centres the prompt card's buttons: the "iPhone + iPad + Ultrawide" trio and its checkboxes now show for a single loaded photo too, not just a batch, and the extra frames ride that photo's Generate; Settings gains "Show explanations" (on by default), which hides the Technical Detail block and the Advanced notes when off — controls only, nothing else moves; the button that loads the built-in default prompt says "Default prompt" now, not "Use background prompt"; "Start with an empty prompt" now holds for the whole session instead of only at launch, so size and task switches no longer refill the box; and the prompt card's Saved/Edit… buttons keep their centred place instead of drifting low.
- **2.2.8** fixes three defects reported the same day: Cut out a logo keeps the photo's own pixels on the Qwen route — the model only decides what is logo and what is background, and the saved lettering and colours are the photo's own, verified against the photo in place (a small shift is measured and corrected; anything that cannot be verified keeps the redrawn pixels and says so); a blank stage 1 — the plain key screen with no logo on it — is measured before stage 2, retries with the other engine and then with a fresh seed, and fails with a message that blames stage 1, not the background removal; and applying a saved prompt now refreshes the prompt card at once instead of leaving the old prompt on it until Edit…/Done.
- **2.2.9** fixes Cut out a logo's aim on the Qwen route: the Qwen3-VL already on disk locates the main logo first, PanGen crops that region with a margin, and the whole pipeline — in-place isolation, blank detection, background removal, and the pixel-real colour swap against the crop of the original photo — runs on the crop, where the logo is the picture's subject instead of a corner of it; any locate outcome short of a usable box runs the full-frame route unchanged, a crop that produces no logo earns one full-frame attempt, and the Klein route is unchanged.
- **2.2.10** fixes the locate step's aim on stacked logos: the vision model is now asked for the complete lockup — every line of the lettering as one unit, topmost to bottommost, with the logo's own flanking decoration (stars the named case) inside the box by default — and the crop's vertical margin grows to a full box height per side, so a box that still lands on one line keeps the line below or above inside the extraction area.
- **2.2.11** completes the logo lockup and restores its fine detail: one lockup definition now serves both the locate step and Qwen's extraction prompt, so the title's own smaller subsidiary line — the one that completes the title and can sit across a gap from the wordmark — is part of the logo in both places (words that merely sit nearby are not), and the pixel-real swap grows the cutout's alpha back over the photo's own thin outline pixels the redraw's silhouette lost, judged on the source's colours alone so background and scene pixels stay out.
- **2.2.12** keeps a logo cutout alive through a hard failure in the sampler: the first 2.2.11 run of the clean backglass reproduction died at Stage 1 of 2 with an error from inside ComfyUI's sampler itself — checked first, and the sizes PanGen prepared for that photo are valid in every form the locate step could plausibly hand them (the size code is unchanged from 2.2.10, where the same file succeeded), so nothing PanGen sent caused it — but the error dead-ended the job, because the crop route's safety net only caught the blank-result outcome, not a hard failure.  A hard failure on the crop route now earns the same one try on the whole photo the blank outcome always had, with the original error kept on the result's record and in History, and a job where both tries fail names both errors.
- **2.2.13** cleans up the edges of a logo cutout: the 2.2.12 rerun on the backglass art pulled the complete lockup in the photo's own pixels, but the redraw's silhouette runs fat in places, so the cutout kept a rim of the photo's own background (and the JPEG-ringed pixels beside the outlines), which read against transparency as dark splotches hugging the artwork. After a verified swap the cutout is now defringed against the source itself: edge pixels that are the local background are removed, blended edge pixels have their coverage re-derived and their colour unmixed so no background tint rides along, and a background pocket the fat silhouette enclosed is taken out where it connects back to the outside — while the logo's own colours, thin outlines included, keep their full claim, and a logo colour that merely approaches its background is kept rather than eroded.
- **2.2.14** stands a logo cutout's faint elements back up: the 2.2.13 rerun on the backglass art pulled the complete lockup with clean edges, but the thinnest elements — the script lettering, the title's subsidiary line, the smallest stars — came out faint and washed, some stars hollow, because their pixels are part-transparent by nature at working size and the defringe had lowered blended edge pixels to their measured coverage. After the defringe, a kept pixel whose colour is unambiguously one of the logo's own colours is now raised back toward opaque, scaled by how closely the colour matches — an exact match stands fully, a looser one partly — while a pixel explainable as a blend of the background and a logo colour gets no raise at all, so the halo stays gone; only the alpha changes, never the colour.
- **2.2.15** adds a single-pass trial mode to the Qwen v2 wallpaper engine: the whole target frame generated in one pass at the route's usual working size — the LoRA maker's own published recipe — then AI-upscaled to the requested size, with the original composited back as always. It is unproven until it is A/B'd against the staged route on dark, low-detail photos, its known trade is a softer generated field on detailed photos, and the default does not move.
- These notes end at **PanGen 2.2.15**.

Model weights have always downloaded separately rather than being bundled with the program. Outputs are PNG.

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

## 1.6.2 — The results pane remembers, and plain backgrounds get checked
**December 16, 2026**

History always survived closing PanGen; the main results pane just started blank, which made it look like it had not. And a plain studio background could come back with its one soft light band repeated into stripes. This release fixes the first and takes a measured, narrow swing at the second — with the limits stated plainly below, because the second one is not solved in general.

### Added
- **Results pane restore.** On launch, after the window is usable, the latest 60 finished images come back as working cards — the same shared builder as session cards, so they are real cards, not pictures of cards. Transparent results keep their checkerboard, batch results are included in finish order, recorded wallpaper state and each result's own custom output folder are kept, and Delete, 7680 upscale where it applies, and before/after from the stored original (for a wallpaper whose data is still there) all work. A heading note says what was restored; missing files are skipped and counted there while their records stay in History, which still has all 5,000 records. Loading is asynchronous and chunked, duplicates are deduplicated by id or file, and review fixes mean a card deleted, removed or cleared during restore cannot be resurrected, delete stays safe, and one corrupt record is isolated instead of taking the pane down.
- **Plain-background repetition check, Qwen v2 wallpapers only.** The first attempt is unchanged — same geometry, same prompt, same seed. The finished frame is then measured, and only one narrow shape flags: a large generated side, beside a near-plain strip of the photo itself, soft on the generated side, with at least two repeated soft bands. A flagged frame earns at most two extra whole-candidate generative retries at deterministic derived seeds, the least-banded attempt is kept, progress discloses every retry and why, and `repetition_qc` (attempts, seeds, scores, what was kept) is recorded in the sidecar and History. A scoped plain-background Scene sentence is added only after a flagged trigger-only training prompt; custom and Original prompt words are never rewritten, the v1 big zoom-out test and FLUX are untouched, and an exception in the check itself never fails a generation the GPU already paid for — the frame is kept and the error recorded. No blur, colour or gradient fill is involved anywhere: retries are whole generative attempts, and the original photo is still composited back exactly.
- Version 1.6.2 everywhere current work is recorded, including Windows metadata 1.6.2.0; the backend build-hash handshake remains (the hash is taken from the backend file itself, so it changes with the code). Stable Setup and update mode still refuse AMD-beta folders; the AMD and Mac lines are untouched by this release, and the next AMD beta is still **1.7-beta**.

### QA and honest limits
- 325 Python tests (5 skipped, Pillow 13.0.0) and 420 C# checks pass, and the Release build is clean. Restore was also rendered in Wine against a mock backend (matrix of missing, state, transparent, batch and custom-folder cards, before/after, 7680, delete, 5,000 records becoming exactly 60 thumbnails, duplicate replacement, empty History), plus main, Help and About. Wine and mocks are not real Windows, and cold thumbnail timing with real 7680 PNGs is unmeasured.
- **The repetition check is not a general vertical fix.** Vertical single-sided top extension remains the harder case: ausboss v2 was trained on only 68 pairs, with direction counts undisclosed, so nobody can promise how much top-only extension it ever saw. Soft sunset or cloud strata can look like repeated bands and may retry when nothing was wrong; grainy photos may not flag at all; one band, bad anatomy and busy-scene weirdness are missed by design. A flagged photo can take up to three times as long. **The real-GPU retest is still pending** — the check is proven on measured synthetic and mock frames, not yet on the photo that prompted it. No claim of perfect.

## 1.6.3 — The check learns the shape it missed
**December 16, 2026**

Plainly: 1.6.2's repetition check missed on its first real retest. The same plain studio photo came back with the same repeated bands above the head, and the check let it through — because it only counted two bands of the same kind, and this frame's profile was a pink plateau truncated by the frame edge, one deep lavender trough and one pink peak. Two pink bands, one qualifying band of either kind, a higher banding score than the frame 1.6.2 did flag, and no retry. That was a detector bug, and this release is the fix. The results pane restore from 1.6.2 is unchanged.

### Fixed
- **Bands are counted the way they actually repeat.** Beside the 1.6.2 rule (two bands of one kind), a frame now also flags on a strong oscillation of either kind, on a flat band truncated by the far frame edge repeated by a matching band inside, or on one strong band corroborated by a perpendicular pane-like shadow running the whole depth of the generated side, in the same colour channel. Thresholds were set from the measured miss (trough prominence 60, peak 35, edge swing 60, pane shadow 43) against the controls that must not flag: one soft band, one band with a subject continuing from the seam, clean sky, sunset strata in the photo itself, windows, siding, doors and carpet. Independent review tightened every new rule before shipping — far edge only, same-channel pane, weaker of both depth halves — after synthetic vignettes and curtain folds showed how the first draft could false-flag.
- **Least-banded means least-banded.** The score now sums every interior swing of either kind and nothing else, so a pink-lavender-pink frame cannot outscore the frame it repeats and still be kept, and clean frames no longer score like failures.
- Everything else about the check is as 1.6.2 left it: first attempt byte-for-byte the old path, at most two extra whole-candidate generative retries at deterministic seeds (kept at two deliberately — a third mostly buys time when the failure is systematic, and false flags burn full generations), least-banded kept, progress discloses the retry and now the reason is recorded in `repetition_qc`, the plain Scene sentence only after a flagged trigger-only training prompt, custom and Original words never rewritten, v1 and FLUX untouched, a check error never fails a finished generation, and no blur, colour or gradient fill anywhere. The original photo is still composited back exactly.
- Version 1.6.3 everywhere current work is recorded, including Windows metadata 1.6.3.0; the backend build-hash handshake remains. Stable Setup and update mode still refuse AMD-beta folders; the AMD and Mac lines are untouched by this release, and the next AMD beta is still **1.7-beta**.

### QA and honest limits
- 335 Python tests (5 skipped, Pillow 13.0.0) and 420 C# checks pass, and the Release build is clean. The missed profile shape is encoded as synthetic fixtures — no real photo in the tests — beside the 1.6.2 controls, and both real measured frames now flag while the clean-sky frame still does not. Main, Help and About were rendered in Wine and inspected; Wine is not real Windows.
- **Still not a general vertical fix, and still no claim of perfect.** The detector catches the band shapes it has now been shown; a new shape can miss again, soft sunset or cloud strata may still retry when nothing was wrong, grainy photos may not flag, and one band, anatomy and busy-scene weirdness remain missed by design. If every attempt bands, the least-banded is kept and the sidecar says so. A flagged photo can take up to three times as long. **The real-GPU retest is the proof** — the same photo and seed that exposed 1.6.2, judged above the head.


## 1.6.4 — Plain backgrounds change method, not thresholds
**December 16, 2026**

Plainly: 1.6.3's kept frame still was not right. The same plain studio photo came back with a pink band and a faint pane shadow above the head — less striped than before, still fake. It scored 5.6 on the repetition check, under every threshold, because one soft band is deliberately not counted as repetition. Two releases of detector widening had not fixed the picture, so this release stops looping on the detector and changes how the first attempt is generated. The detector stays, unchanged, as a backstop only.

### Changed
- **Plain is measured before generating, and described from the first attempt.** When the background beside every large extension measures near-plain (plain cells, low texture, no repeated bands of its own, plus stronger guards than the check because this reading now steers the first attempt: colour swing along the strip, a sharp step across a side strip, and repeated bands across the strip — so sunset strata, a horizon, and curtain folds, whose cells read plain, keep the old path), the Qwen v2 training prompt gains a Scene sentence describing the finished picture — a subject against a plain, empty, unbroken background, soft light and colour changing only gradually. ausboss's training captions carried a whole-picture Scene description on 75% of pairs; describing the target is closer to that distribution than captioning the source, which could name a light band as an object worth repeating. Positive words only, no forbidden-object nouns (at CFG 1 there is no negative pass, so naming panes would prime them). Custom prompt words and the Original route are never rewritten; the v1 test and FLUX are untouched.
- **A plain frame inside the training range is no longer staged.** A square photo bottom-anchored on iPhone keeps 45.9% of the frame — inside ausboss v2's 45–93% training range — but the top alone is 1.18x the photo's height, so the per-side rule staged it, and stage 2 treated stage 1's invented band as real content to continue and repeat. Now, when the background measures plain on every large side, the kept fraction is at least 45%, and no side exceeds 1.25x the photo, PanGen generates in one stage and the wall is planned as one smooth continuation. Structured scenes keep both staging rules exactly, as far as the measurement can tell — a single doorway or window reaching into an otherwise plain strip can still read as plain, which is on the retest list — the portrait-to-ultrawide route that works is unchanged — and a plain frame outside the kept range (a square photo to ultrawide, 28% kept) still stages, with the Scene sentence.
- Sampler recipe unchanged on primary-source evidence: 25 steps, CFG 1, euler/simple, LoRA strength 1.0, flat #808080 pad, reference resolution 0. A negative prompt does nothing at CFG 1, and raising CFG, steps or LoRA strength away from the trained recipe was not justified by any measurement here.
- The plain measurement, whether the Scene sentence went on the first attempt, and whether the one-stage exception applied are recorded in `repetition_qc.plain_background` in the sidecar and History. A measurement failure reads as not plain and the old path runs; it never fails a generation.
- Version 1.6.4 everywhere current work is recorded, including Windows metadata 1.6.4.0; the backend build-hash handshake remains. Stable Setup and update mode still refuse AMD-beta folders; the AMD and Mac lines are untouched by this release, and the next AMD beta is still **1.7-beta**.

### QA and honest limits
- 349 Python tests passed (5 skipped) under Pillow 13.0.0 and 420 C# checks passed. Synthetic fixtures pin the plain measurement (plain wall, structured room, one plain side beside a busy side), the one-stage exception bounds, Scene-on-first-attempt scoping, and that geometry planning, custom/Original words and explicit stage overrides are untouched. Main, Help and About were rendered in Wine and inspected; Wine is not real Windows.
- **This is a method change, not a proven fix, and no claim of perfect.** One stage at 45.9% kept is inside the training kept range but past the author's per-side guidance, and the Scene sentence is an inference from the training captions, not an ablation anyone published. The proof is the same plain studio photo on a real GPU, judged above the head, beside a clean-sky square (which must stay clean) and ultrawide spot-checks (which must not regress). If the first attempt still bands, the detector backstop and its two retries behave exactly as in 1.6.3, and a flagged photo can still take up to three times as long.

---

## 1.6.5 — Qwen Create
**December 16, 2026**

Create image is no longer Klein-only. It gets the same visible Qwen / Klein (fast) picker as Edit, remembered separately from the Edit and Just the logo picks.

### Added
- **Qwen Create**: the base Qwen-Image 2.1 text-to-image model at the official ComfyUI template recipe — 25 steps, CFG 1, euler/simple, denoise 1, no outpaint LoRA, no reference image, and no prompt enhancer (a separate optional model, off by default in the template). Your prompt is sent exactly as typed; at CFG 1 there is no negative pass.
- **Defaults**: on 16 GB Qwen is the Create default when its pack is installed — the same trio as Qwen wallpapers/Edit, no new download — at a native about 2.36 MP (Standard) or about 0.98 MP (Safe). Klein (fast, 4 steps) is the fallback and stays the Create default on 12 GB and 8 GB. On 12 GB Qwen Create is an explicit pick once the optional 17.29 GB pack is installed, at about 0.98 MP (Safe about 0.59 MP), slow, 32 GB RAM tested and 16 GB untested. On 8 GB Create is Klein only: Qwen's text encoder alone is 9.35 GB.
- **No silent substitution**: an explicit Qwen pick that is not installed (or on 8 GB) refuses plainly and names the pack/profile; Klein is never quietly used instead, and a missing Klein no longer blocks a Qwen Create.
- **Exact sizes**: shapes finish at the native generation; a fixed frame (iPhone, ultrawide, …) is Lanczos-sized from the disclosed native size to the exact final PNG, with both numbers in the route note, size detail and sidecar. Attempts, seeds, cancel and the one OOM Safe retry behave as Klein Create did. History and Rerun restore the exact Create model that ran; entries from before this release rerun Klein, exactly as they were made.
- Version 1.6.5 everywhere current work is recorded, including Windows metadata 1.6.5.0. The 1.6.4 plain-background method is untouched. The AMD and Mac lines are untouched; the next AMD beta is still **1.7-beta**.

### QA and honest limits
- 356 Python tests passed (5 skipped) under Pillow 13.0.0 and 421 C# checks passed. Synthetic fixtures pin the Qwen/Klein Create plans and sizes per profile, defaults, explicit-pick refusals, the golden Qwen Create graph (no LoRA, no reference, verbatim prompt), route naming, and History exact-model settings. Main, Create and Help were rendered in Wine and inspected; Wine is not real Windows.
- **Qwen Create has not been run in PanGen on a real GPU yet** — quality, speed and VRAM on 16 GB, and the reduced 12 GB route, are unproven until tested. No claim of perfect. The proof is a Create on a real card judged beside Klein at the same prompt and seed, plus a fixed-frame size check.

---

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

---

## 2.0.1 — No run headings in Results
**December 18, 2026**

A bug-fix release, and the first one the auto-updater will offer to existing 2.0 installs (2.0.1 is newer than 2.0, so it arrives as an update rather than a manual re-download).

### Added
- **Check for updates in Settings:** a button that runs the same update check PanGen makes once at launch — same GitHub release, same version comparison, same size-and-SHA-256-verified download. A newer release opens the usual update popup; if you're current it says so ("You're up to date — PanGen 2.0.1 is the latest release."), and if the check can't complete it says that plainly instead of pretending. About keeps its own button and the startup tick, on the same single check path.

### Changed
- **Qwen v2 is now "Qwen v2 · Recommended":** the default wallpaper model's dropdown label says what it is. Display only — the internal route is unchanged, so saved model picks, persisted state and History reruns keep working exactly as before. Qwen v2 · Original (the fallback) and Qwen v1 · Big zoom-out (test) keep their names.
- **Saved prompts change only the prompt words:** applying a saved prompt used to restore everything it was saved with — model, size, seed, the lot — silently moving settings you had deliberately changed since. It now changes only the prompt text; the record still stores its settings, and History Rerun (a different feature) still restores full settings as it always has.

### Fixed
- **ComfyUI's console window is gone:** it used to sit minimized on the taskbar for as long as PanGen ran. It now starts with no window at all; its output goes to logs\launcher.log instead, so a failed start is still diagnosable (the startup timeout message points there now). Closing PanGen still stops ComfyUI the same way — the shutdown already fell back to stopping its process tree when there was no window to close.
- The text heading rows that each run used to add to the Results list ("Wallpaper · …", "Upscale · (no prompt needed)", "Batch · N photos to run…") are gone. They piled up at the bottom of the list as a log nobody read, and adding one scrolled the view down to it — away from the newest picture at the top — so a batch meant scrolling back up after every run. Results now hold pictures and progress tiles only, newest first, and nothing scrolls the view away from the top.
- A batch failure banner now appears at the top of the list, where the newest card stands, instead of at the bottom (still capped like the cards, oldest trimmed first).

### Unchanged
- History still records every run's task, prompt and seed exactly as before — the headings were only ever a Results-list display. Generation, models, prompts, the Complete! banner, progress tiles and the batch panel are untouched.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

---

## 2.0.2 — Cancel works again
**December 18, 2026**

A bug-fix release. The auto-updater offers it to 2.0.1 installs (2.0.2 is newer than 2.0.1).

### Fixed
- **Cancel generation could not be clicked while a job ran.** The button was on screen the whole time, painted muted, and clicking it did nothing — so a run you wanted to stop could only be waited out. Cause: while a job runs, PanGen locks the settings panel so the settings on screen stay the settings that were sent, and it did that by switching the whole panel off — in Windows, switching a panel off switches off everything inside it, Cancel included. The lock is now applied control by control, and the action row (Cancel generation, and Pause / Cancel all in a batch) is never part of it: Cancel stays in its full colours and clickable for the whole run, while the prompt, size, model and the rest stay locked exactly as before. The panel can also be scrolled while a job runs; the settings in it still can't be changed.

### Unchanged
- Everything else: generation, models, prompts, the batch panel, History, and the backend's cancel path itself (it was wired correctly — the button simply could never be pressed). The other Cancel buttons — model downloads, the installer, the update popup — were checked and were never affected by this.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

---

## 2.0.3 — Delete all, viewer zoom and the trio button
**December 18, 2026**

A small-addition release. The auto-updater offers it to 2.0.2 installs (2.0.3 is newer than 2.0.2).

### Added
- **Scroll-wheel zoom in the full-size viewer.** The viewer that opens from a result picture (click, Spacebar, or Details) now zooms with the mouse wheel, centred on the cursor, in smooth steps from fit up to 8x — rendered from the full-resolution file the viewer already loads, so zooming in really reveals detail. Drag to pan while zoomed (the cursor turns to a hand, then a move cross while dragging), double-click toggles between fit and 100%, and the viewer always opens at fit. The details underneath and the Close button never move, and the wheel zooms the picture only — it never scrolls the Results list behind the viewer.
- **The "iPhone + iPad + Ultrawide" button, in the Also make area.** One click sets the job up and starts it: Size becomes iPhone, iPad and Ultrawide are ticked in Also make, Mac and every other frame are unticked — the composer shows exactly what will run — and Generate is pressed with all its usual guards. Attempts multiply per size as they already do with Also make, the batch progress reports each size, and the exact 7680×2160 resize still rides along with the Ultrawide result when it is ticked in Options. It appears exactly where and when Also make does: Wallpaper batches only.
- **Delete all, in the Results header.** One button clears Results and deletes every PanGen result in the current output folder. It asks first, naming the stakes exactly: how many files, the folder they are in, and that their History entries and stored originals go too and it cannot be undone (No is the default answer). Each file is deleted by the same code path as a single result's Delete, so transparent companions, Cut out a logo intermediates, thumbnails and stored originals follow the same rules — including the shared-owner case, where a file another surviving History entry owns as its own result is kept. Batch-queue references are scrubbed the same way single Delete scrubs them, and if the current input was one of the deleted outputs it is cleared. A file Windows refuses (locked, in use) keeps its card and its History entry, and the outcome line says how many files were deleted and how many couldn't be, naming the first one and why. With nothing recorded in the folder, the button just says so — no scary confirmation for zero files. Changing the output folder retargets the button: it always acts on the folder PanGen is currently using.

### Unchanged
- Single-result Delete, History, the models and the prompts are untouched, and generation itself is unchanged — the trio button only sets the existing Size and Also make controls and presses the existing Generate. Results in other folders are never in Delete all's scope: a same-named file elsewhere is a different result and stays, file and History entry alike.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

---

## 2.0.4 — Large subject placement, and the seam fix
**December 18, 2026**

A patch release: one small addition and one fix. The auto-updater offers it to 2.0.3 installs (2.0.4 is newer than 2.0.3).

### Added
- **Placement, in the Wallpaper composer: "Whole photo" or "Large subject".** Whole photo is what PanGen has always done and stays the default: the photo sits in the frame complete, and the space around it is generated. That is also its weakness on a phone frame — a wide photo (16:9) placed whole in the tall iPhone frame fills only about a quarter of the frame's height, so the subject comes out small and most of the wallpaper is invented wall. **Large subject** scales the photo up instead, to about **65% of the frame height**, anchored to the bottom as before: the photo overflows the left and right edges of the frame, the parts outside are trimmed away, and PanGen generates only what is still missing — usually just the strip above the photo. The part of the photo that stays is the original at that larger scale, composited back pixel-exact by the same path as always. The choice appears only where it can change anything — a vertical size (iPhone or iPad) is the run's size or is ticked in Also make; on Ultrawide and Mac it would be meaningless and does not appear. One choice covers the whole run: in an iPhone + iPad + Ultrawide run, the two phone frames use it and the ultrawide is unaffected.
- **Drag the kept window in the preview.** With Large subject picked for a vertical size, the photo preview shows the placed photo with the frame window outlined in amber and the trimmed sides dimmed. Drag sideways to choose which part is kept — the head-versus-feet trade on a lying-down shot. The drag is clamped so the photo always covers the full frame width: no side gap can ever be chosen. If a photo is too narrow to cover the frame width at the large scale (or already fills the frame placed whole), that photo is placed whole instead and the run's status line says so. The placement — mode and offset — is saved with the run like any other setting: History Rerun and saved presets bring it back, and each result's stored generation state records it, so a later upscale or recomposite of that result reproduces the identical framing.

### Fixed
- **The visible seam where the photo meets the generated background, worst in Ultrawide.** On plain or regularly patterned surfaces — beadboard, dotted paper, sand — a finished wallpaper could show a hard vertical line at the photo's edge: fine real grain on the photo side, a smoother generated surface on the other. Tracing the route found three places a seam can come from, and this release fixes the two that are PanGen's own compositing:
  - *The composite boundary itself (fixed).* The composite protects the photo from blending wherever the model's redraw "differs" from the photo — but it measured that difference on the sharp images, so a pattern the model redrew a few pixels out of register (exactly what beadboard grooves and dotted paper do) read as "different" along the whole edge, the protection pinned the photo fully opaque right up to the edge, and the blend collapsed to a few pixels: a hard line. Protection is now measured on blurred (low-frequency) content, where a shifted pattern agrees with itself and a genuinely different subject still protects. The blend width also follows the frame's width now, not only its short side — an ultrawide seam blends over ~146px instead of ~82px (7680-wide recomposites: ~210px).
  - *The generated band beside the seam (fixed).* The tone/texture matching measured the model's redraw *inside* the photo's area, but the band that actually shows is the generated surface *outside* it, which the model leaves smoothest. Each generated edge now gets its own measurement — the photo's grain just inside the edge against the generated band just outside — and where the band is flatter, it is sharpened and grained up toward the photo's level, calibrated so it does not overshoot, fading out over ~140px so the treatment has no edge of its own. Measured on a synthetic beadboard-style test (grainy photo, smooth shifted redraw), the texture step from deep inside the photo to just outside the edge drops from about 2.4 to about 0.1–0.5.
  - *Joins inside the generated region (described honestly, not changed).* A pattern's scale can still step where a staged pass's known region was itself generated at a different scale — that comes from how the intermediate passes are sized, and changing it trades against generation quality in ways that cannot be validated without the GPU, so it is left as it is rather than papered over. FLUX strip joins are not crossfaded either: each strip is generated with 512px of real neighbouring context, so the joins are the model's own, and blending round-tripped pixels over real ones at the photo edge would soften the photo itself.
  - The photo's interior is untouched by all of this: outside the blend margin at its edge, the original pixels are byte-for-byte the photo, as before — the headless tests assert exactly that, and assert the placement state above still round-trips. The same composite is used at every size and by the exact-7680 recomposite, so the fix applies to iPhone and iPad too (a fainter join of the same family was measured there). Real-generation proof is still the GPU's word: these changes are verified on synthetic composites and in the app's own tests, not on a live ComfyUI run.

### Unchanged
- Whole-photo placement is pixel-for-pixel the behaviour of every earlier release, and it is still the default. Prompts, models, Attempts, batch and Also make work exactly as before; a run that never touches Placement sends the same job it sent in 2.0.3.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.1.0 — FLUX Fill joins Wallpaper as a second engine
**December 18, 2026**

A minor release: a new generation engine is a major feature. The auto-updater offers it to 2.0.4 installs (2.1.0 is newer than 2.0.4).

### Added
- **An Engine choice in the Wallpaper composer: Qwen (the default, behaviour unchanged) or FLUX Fill.** Qwen builds a wallpaper in staged passes, and on plain or regularly patterned surfaces those passes can seam — the problem 2.0.4's composite fix softened but cannot remove at the source. FLUX.1 Fill is a purpose-built outpaint model, and it takes the opposite route: **one inpaint pass over the whole canvas**, no staged passes, no segmentation, so there are no pass joins to step. The photo is placed on the target canvas with the current Placement setting (Whole photo or Large subject), everything outside the photo is masked for generation — plus the same seam-margin strip inside the photo's edges that 2.0.4's composite blends across, so the model redraws that strip itself instead of the composite only blending over it — and afterwards the original is composited back with the same margin, feather and tone treatment as a Qwen frame. The photo's interior stays pixel-real, the identical guarantee to the Qwen route.
- **Nothing new to download.** The engine reuses the FLUX.1 Fill GGUF pack the Paint an area tool already ships (Q6_K on 16GB, Q3_K_S on the smaller profiles, Q8_0 available) — the Model picker simply shows the Fill quants when FLUX Fill is the engine, and Qwen's models when Qwen is. If the Fill pack is not installed, the picker shows the app's standard not-installed state pointing at Models, and Generate refuses cleanly, exactly like any other missing model.
- **The engine is a setting like any other.** It is saved with presets and History, History Details shows which engine made each result, and a Fill result's stored generation state has the same shape as any other result's, so the exact-7680×2160 upscale ride-along and later recomposites work for Fill results exactly as they do for Qwen ones. Full parity otherwise: every Wallpaper size (iPhone, iPad, Ultrawide, Mac, landscape and square), Attempts, batch, Also make and the trio button.
- **Prompts stay honest.** Your prompt text goes to Fill with the Fill route's own prompt handling — your words first, as written; the Qwen prompt presets and the Qwen training-prompt formatting only ever apply to Qwen models, and the Model picker never shows one engine's models under the other, so a Qwen preset can never label a Fill run. Saved presets still apply their text only, as since 2.0.1.

### Unchanged
- The Qwen route is untouched: same staged passes, same prompts, same defaults. The older strip-by-strip FLUX expansion remains in the codebase as the fallback it always was, but the Wallpaper engine choice now runs Fill the single-pass way.
- Which engine makes the prettier wallpaper on a plain wall is a GPU question: this release is verified in the app's tests and UI, and the A/B on real generations is yours to call.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.1.0 — FLUX.2 Klein 9B joins Wallpaper as a third engine (originally released as 2.2.0)
**December 19, 2026**

A minor release: a new generation engine is a major feature. It ships as one of the six engine releases grouped under 2.1.0.

### Added
- **A third Engine choice in the Wallpaper composer: FLUX.2 Klein 9B**, beside Qwen (the default, behaviour unchanged) and FLUX Fill. The route follows ComfyUI's official "Image Outpainting: FLUX.2 Klein 9B" template: **one pass over the whole canvas** — the photo is placed on the target canvas with the current Placement setting (Whole photo or Large subject), the padded canvas is encoded and handed to the sampler as the reference, and the model extends the scene in a single distilled pass (4 steps). Afterwards the original is composited back with the same margin, feather and tone treatment as the other engines, including the seam-margin strip inside the photo's edges that the model redraws itself — so the photo's interior stays pixel-real, the identical guarantee to the Qwen and Fill routes. A Klein 9B result's stored generation state has the same shape as a Fill result's, so the exact-7680×2160 upscale ride-along and later recomposites work exactly as they do for the other engines. Full parity otherwise: every Wallpaper size, Attempts, batch, Also make and the trio button.
- **A new model pack: "FLUX.2 Klein 9B Wallpaper"** — tick it in Setup or in the app's Models panel. It is Black Forest Labs' fp8 model (about 9.4 GB), the Qwen3 8B text encoder from Comfy-Org's repackaging (about 8.7 GB), and the FLUX.2 VAE (about 336 MB, the same file the Klein 4B pack already installs — it is downloaded once). **The pack is 16 GB cards only**: the model and encoder together leave too little of a 12 GB card for the canvas work, the same call that keeps FLUX Fill's Q6_K quant off 12 GB. Klein 9B is under the **FLUX Non-Commercial License** — the pack carries a licence box that is never ticked for you, and because the official model repo is gated, accept the licence on its Hugging Face page first; if a download is refused there, placing the three files in the ComfyUI models folders by hand works too — PanGen judges a pack by the files on disk.
- **Prompts stay honest, as since 2.1.0.** Your prompt text goes to Klein 9B exactly as written — no preset formatting from another engine can label a Klein run, and the Model picker shows only the Klein 9B model while the engine is picked. History Details names the engine ("FLUX.2 Klein 9B — single-pass extension"), and a job that names the engine without a model resolves to Klein 9B's own default — it can never quietly run a different engine.

### Unchanged
- The Qwen and FLUX Fill routes are untouched: same passes, same prompts, same defaults.
- Which engine makes the prettiest wallpaper is a GPU question: this release is verified in the app's tests and UI, and the A/B on real generations is yours to call.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.1.0 — Krea 2 joins Wallpaper as a fourth engine (originally released as 2.3.0)
**December 19, 2026**

A minor release: a new generation engine is a major feature. It ships as one of the six engine releases grouped under 2.1.0.

### Added
- **A fourth Engine choice in the Wallpaper composer: Krea 2**, beside Qwen (the default, behaviour unchanged), FLUX Fill and FLUX.2 Klein 9B. Krea 2 is Krea AI's foundation model and is natively text-to-image only — it has no official outpainting. The extension route is the community **yijunwang2/krea2-outpaint rank-32 LoRA** on **Krea 2 Turbo**, run through the registered-outpaint mechanism (RealRebelAI's ComfyUI nodes): the photo is registered into the target canvas at the placement box PanGen already chose (Whole photo or Large subject), the model generates everything else in **one 8-step pass** (CFG 1, euler), and afterwards the original is composited back with the same margin, feather and tone treatment as the other engines. The photo's interior stays pixel-real, the identical guarantee to the other routes, and a Krea 2 result's stored generation state has the same shape as a Fill result's, so the exact-7680×2160 upscale ride-along and later recomposites work exactly as they do elsewhere. Full parity otherwise: every Wallpaper size, Attempts, batch, Also make and the trio button.
- **A new model pack: "Krea 2 Wallpaper (community outpaint LoRA)"** — tick it in Setup or in the app's Models panel. It is Krea 2 Turbo in the int8 convrot build (about 13.5 GB), its Qwen3-VL text encoder (about 5.2 GB), the Qwen Image VAE (about 254 MB — this pack's own file; it is not byte-identical to the Qwen pack's VAE, so nothing is shared or skipped), and the outpaint LoRA (about 229 MB), all from Comfy-Org's repackaging and the LoRA author's repo. Downloading the pack also installs the Rebels outpaint node (MIT; the pipeline code vendored inside it is Apache-2.0 and keeps its licence files). **The pack is 16 GB cards only**: the int8 Turbo file alone is 13.49 GB, more than a whole 12 GB card holds. Krea 2 is under the **Krea Community License** — the pack carries a licence box that is never ticked for you.
- **Prompts stay honest, as since 2.1.0.** This route reads the prompt as a description of the whole finished picture; your text is sent exactly as written (the model's note under the Model picker says so), and the Model picker shows only the Krea 2 model while the engine is picked. History Details names the engine ("Krea 2 Turbo — single-pass extension (community outpaint LoRA)"), and a job that names the engine without a model resolves to Krea 2's own default — it can never quietly run a different engine.

### Unchanged, and one honest caveat
- The Qwen, FLUX Fill and Klein 9B routes are untouched: same passes, same prompts, same defaults.
- The caveat: this engine rests on a **young, single-author community adapter**, not an official Krea route. Its graph follows the reference implementation exactly and is verified in the app's tests, but its quality proof is a real generation on your GPU — the A/B against Qwen, Fill and Klein 9B is yours to call.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.1.0 — Full-frame joins Wallpaper as a fifth engine (originally released as 2.4.0)
**December 19, 2026**

A minor release: a new generation engine is a major feature. It ships as one of the six engine releases grouped under 2.1.0.

### Added
- **A fifth Engine choice in the Wallpaper composer: Full-frame**, beside Qwen (the default, behaviour unchanged), FLUX Fill, FLUX.2 Klein 9B and Krea 2. Every other engine masks the scene and composites your original photo back pixel-real; this one does what Gemini does. The photo is placed on the target canvas with the current Placement setting (Whole photo or Large subject) and **Qwen-Image-Edit 2.1 regenerates the entire frame in one pass** from your prompt as a scene instruction — a blank prompt sends a built-in default (extend the scene naturally to fill the frame, keep the person, outfit and photographic style). Generation runs at the Edit route's own size for the frame's shape on your profile, then the result is delivered at the exact target size through the existing Remacri upscale path when the target is bigger (the 7680×2160 ultrawide file is sized on from the finished frame, as with every engine — never claimed as native 7680 generation).
- **The trade is stated where you pick it.** The engine's own caption reads "Redraws the whole picture", and the model's note under the picker says it plainly: this engine redraws the whole picture, including the person — **the photo is repainted, not preserved**, and no original pixels are composited back. History Details labels the engine distinctly ("Qwen Full-frame — whole picture regenerated (Qwen Edit)"), and a Full-frame result stores **no generation state**: its record claims no source placement and no seam treatment, because there was no composite, and a later upscale of a Full-frame result is a plain AI upscale of the generated frame — exactly what the result's own data says.
- **Nothing new to download.** Full-frame runs on the Qwen Edit model you already have: the Qwen 2.1 Outpaint pack on 16 GB, the Qwen 2.1 Edit (12GB) pack on 12 GB — and the missing-pack message names the pack your profile actually uses. Full parity otherwise: every Wallpaper size, both placements, Attempts, batch, Also make and the trio button, presets. Not offered on the 8 GB profile, where the Edit route has no size budget.

### Unchanged
- The Qwen, FLUX Fill, Klein 9B and Krea 2 routes are untouched: same passes, same prompts, same defaults, same pixel-real composite.
- Which engine you reach for is a taste question this release deliberately does not decide: the four compositing engines keep your photo exact; Full-frame trades that away for a single coherent repainted frame, the Gemini bargain. The A/B on real generations is yours to call.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.1.1 — Stage joins stop banding on fine grain (originally released as 2.4.1)
**December 19, 2026**

A patch release: a bug fix, no new engine. The auto-updater offers it to 2.1.0 installs.

### Fixed
- **Vertical bands at Qwen stage joins on fine uniform texture (sand, plain walls).** A staged Qwen extension generates each stage at the same megapixels on a smaller rectangle, then resizes it down into the final frame — so the previous stage's grain lands finer and weaker than the new stage's native grain outside the join. The seam's texture match only ever *added* texture when the generated side was softer than the known side; excess grain was never treated, and on fine grain that step read as a straight band where the stages met (measured on a real beach ultrawide at about 4.6 texture energy inside the known region against 6.0 outside). Stage-join composites now match texture **symmetrically**: when the generated band beside a join carries more fine detail than the known side, it is softened toward it — calibrated on the band itself so it lands on the known side's energy, not under it — over twice the old depth, fading out so the treatment has no edge of its own. In a synthetic full-resolution fine-grain test the join step shrinks from about 5.5 energy units to about 0.2. The same symmetric match applies when a stored previous stage is joined back during an exact-7680 upscale.
- The photo's own boundary is untouched: the 2.0.4 composite treatment, the feather, and the pixel-exact interior behave exactly as before — the symmetric match runs only where a previous generated stage joins the new one.

### Honest limits
- This treats the texture-energy step at the join. It cannot make two stages invent the *same* scene: a pattern the model draws at a different scale, or a faint pattern it amplifies into splotches over a large empty area, is model behaviour no composite can undo — a descriptive whole-scene prompt and another seed remain the tools there, and the other engines are unaffected either way.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.1.0 — MOSS AnyPaint joins Wallpaper as a seventh engine (originally released as 2.6.0)
**December 19, 2026**

A minor release: a new generation engine is a major feature. It ships as one of the six engine releases grouped under 2.1.0.

### Added
- **MOSS AnyPaint**, a seventh Wallpaper engine beside Qwen, FLUX Fill, FLUX.2 Klein 9B, Krea 2, Full-frame and Ideogram 4.6. MOSS-Image-Base (OpenMOSS, 5B, Apache 2.0) with the community **MOSS AnyPaint** rank-32 outpaint adapter (Apache 2.0) and MIT ComfyUI nodes: known pixels are held during sampling via timestep-matched latent constraints, with a 32 px redraw band inside the photo's edges, in one 8-step pass (euler, simple, CFG 1.0, AnyPaint + 8-step DMD2 LoRAs at 1.0). The prompt describes the complete desired output; blank sends a built-in whole-scene default. PanGen still composites your original photo back pixel-real — the final decode can shift pixels, so the guarantee comes from the composite, exactly as labelled.
- **New model pack "MOSS AnyPaint Wallpaper"** (about 16.7 GB, 16 GB profile only): Base int8, Qwen3.5 9B int8 encoder and small FLUX.2 VAE from Comfy-Org's MOSS-Image repack, the AnyPaint adapter and the DMD2 LoRA. **Apache 2.0 throughout — no licence gate, no licence tick.** The MIT nodes install with the pack (restart PanGen once so ComfyUI loads them; the engine refuses plainly until then). Everything else is full parity: sizes, Whole photo / Large subject placement, Attempts, batch + Also make + trio, presets, stored state and upscale treatment like the other single-pass engines, and per-engine defaults that never cross engines.

### Honest limits
- This is an **unofficial community adapter**, not an OpenMOSS route. Its showcase sources are synthetic only, and it reads your photo through a **384 px-capped semantic reference** — fine detail in the invented area is its known weak point. Quality on real photos is unproven until it is A/B'd on a real GPU against the other engines.
- MOSS-Image-Base is a ~1–2 MP class model, so generation is capped near 2.1 MP (aspect preserved) and resized to the target before the composite; the working size is recorded with each result. Ultrawide output from this engine starts softer than Qwen's staged route — the Remacri upscale path is the sharpening step.

---

## 2.1.0 — Ideogram 4.6 dev joins Wallpaper as a sixth engine (originally released as 2.5.0)
**December 19, 2026**

A minor release: a new generation engine is a major feature. It ships as one of the six engine releases grouped under 2.1.0.

### Added
- **A sixth Engine choice in the Wallpaper composer: Ideogram 4.6**, beside Qwen (the default, behaviour unchanged), FLUX Fill, FLUX.2 Klein 9B, Krea 2 and Full-frame. Ideogram 4.6 dev is Ideogram's open-weight precise-editing model (9.3B, released December 9, 2026). The photo is placed on the target canvas with the current Placement setting (Whole photo or Large subject), your prompt goes in as the edit instruction (a blank prompt sends a built-in default: extend the scene, keep the person and everything already in the picture exactly as they are), Ideogram's Magic Prompt expands it into the structured caption the model was trained on, and **one 12-step pass with no CFG** regenerates the frame on ComfyUI's official Ideogram 4.6 edit template (Ideogram 4 Scheduler, mu 1.25, std 2.25, alpha 0.25). Afterwards PanGen composites your original photo back pixel-real, the same guarantee as Qwen, Fill, Klein 9B and Krea 2 — History Details names the engine ("Ideogram 4.6 dev — precise-edit extension") and the stored generation state has the Fill route's shape, so the exact-7680×2160 upscale ride-along works identically. Full parity otherwise: every Wallpaper size, both placements, Attempts, batch, Also make and the trio button, presets.
- **Why not Ideogram's Snapback node?** The official template restores unchanged pixels from the reference image — but in PanGen the reference is the padded canvas, so Snapback would faithfully restore the padding. PanGen's own composite is the honest guarantee here, and it is stronger for the photo region: exact original pixels, not a change-threshold decision.
- **A new model pack: "Ideogram 4.6 Wallpaper"** — tick it in Setup or in the app's Models panel. It is the int8 diffusion backbone (about 9.6 GB) and Magic Prompt LoRA (about 0.84 GB) from Ideogram's gated Comfy repo, the Qwen3-VL 8B int8 text encoder (about 9.35 GB — the same file the Qwen pack installs, downloaded once), and the FLUX.2 VAE (shared with the Klein packs). **The pack is 16 GB cards only**, and there is a speed cost stated plainly: ComfyUI positions the int8 pair (backbone + encoder, about 18.9 GB of weights) for 24 GB cards, so on a 16 GB card PanGen loads the text encoder on the CPU — the Magic Prompt rewrite and caption encoding run there and the start of each generation is slower than the other engines, while the 12 sampling steps run on the GPU. Ideogram 4.6 is under the **Ideogram 4.6 Non-Commercial License** — the pack carries a licence box that is never ticked for you, and because the official repo is gated, accept the terms on its Hugging Face page first; if a download is refused there, placing the files in the ComfyUI models folders by hand works too — PanGen judges a pack by the files on disk.

### Unchanged
- The Qwen, FLUX Fill, Klein 9B, Krea 2 and Full-frame routes are untouched: same passes, same prompts, same defaults.
- Which engine makes the prettiest wallpaper is a GPU question: this release is verified in the app's tests and UI, and the A/B on real generations is yours to call. One honest note: the headline edit-leaderboard score belongs to Ideogram's hosted 4.6 with extra systems that are not in the open weights — the dev model here will differ from that.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

---

## 2.1.2 — Licence-gated packs can actually download (originally released as 2.6.1)
**December 19, 2026**

A patch release: bug fixes and one small addition. The auto-updater offers it to 2.1.0 installs.

### Fixed
- **The Ideogram 4.6 engine failed instantly.** Every Ideogram job died in about three seconds with "Boolean value of Tensor with more than one value is ambiguous" inside the Magic Prompt node. PanGen wired the reference image into the Magic Prompt and Reference Multi Latent nodes as a plain link, but both nodes declare that input as a growable slot list (a ComfyUI Autogrow input): in the API form each image travels as its own slot entry, and a plain link hands the node the raw image where it expects the slot list — which is what raised the error. The graph now feeds the canvas through the proper slots (image1 on Magic Prompt, image0 on Reference Multi Latent, matching the official Ideogram 4.6 edit template) and sets Reference Multi Latent's resolution option explicitly. A graph-contract test now checks every node's inputs against the official template's wiring, so this class of mismatch is caught before it reaches a GPU.
- **The licence-gated packs could never download.** The FLUX.2 Klein 9B backbone and the Ideogram 4.6 backbone + Magic Prompt LoRA live in Hugging Face repos that refuse anonymous downloads, and PanGen's downloader sent no sign-in — so every Resume died instantly at 0 KB with a bare "server said HTTP 401", however many times it was pressed. The in-app licence box was never the problem: it records acceptance locally, but Hugging Face only honours acceptance for a signed-in account. Both download paths (the Models window and Setup) now send the token from the new Settings field, below, and a gated refusal now stops with plain-language steps — accept the terms on the pack's official page while signed in, add a Hugging Face read token in Settings, then Resume; or download the file in a browser and place it where the message says — instead of the raw HTTP error, and it is never retry-looped.
- **A pack could sit at [partial] forever, and Remove could not clear it.** Pack status counted shared files other packs installed (the Qwen encoder, the FLUX.2 VAE) as this pack being present, so the Ideogram pack read [partial] even though none of its own files had ever landed — and removing it changed nothing, because the shared files rightly stayed. A pack now reads as present only when something of its own is on disk: one of its own files, a partial download, or the whole pack. Shared files are still kept on disk for the packs that need them; they just no longer hold another pack at [partial]. And when a removal deletes none of the pack's own files, the result now says so plainly — "nothing of this pack itself was on disk" — instead of implying files were removed.

### Added
- **Hugging Face token in Settings.** One field, labelled for what it is for: the licence-gated model packs. Paste a read token from huggingface.co (Settings → Access Tokens) after accepting the pack's terms on its official page, and the gated packs download in PanGen like any other — in the Models window and in Setup. The token is stored only in this PanGen folder's app-data, is sent only to huggingface.co, and never appears in logs, presets or History. Leave it blank and everything ungated behaves exactly as before.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.0 — Auto-describe: an empty prompt box describes the photo itself (originally released as 2.7.0)

**December 19, 2026**

### Added
- **Auto-describe.** The engines cannot see the photo — they only read the prompt — so an empty prompt box made them invent the scene, and every bad extension (a cloned subject, hallucinated furniture, a background that ignored the real one) traced back to that blank. Now, when a Wallpaper job's prompt box is empty, PanGen first describes the photo itself and uses that whole-picture description — subject, clothing, pose, setting, the real objects at the left and right edges, lighting, photorealistic — as the job's prompt, for whichever engine runs. A prompt you type is used untouched; auto-describe never replaces your words.
- **What the default path now does with an empty prompt box, stated plainly:** default engine (Qwen) + empty prompt box + drop a photo → PanGen describes the photo locally, then runs the staged outpaint with that description in its Scene slot — the same whole-picture words that made the good results good — so the extension follows the real scene instead of a guess from a blank prompt. No prompt craft and no engine shopping needed; that is the path this release is judged on.
- **Fully local.** The description is written by the Qwen3-VL vision model already on disk for the Qwen and Ideogram packs, through ComfyUI's own core Generate Text node — nothing is uploaded, no cloud call is made, and for pack owners there is no new model download. (Florence-2 was weighed and not picked: a new ~1.6 GB download, a third-party node pack, and fixed task tokens that cannot be steered to the whole-picture style.) Decoding is greedy, so the same photo earns the same description every time, and repeat sizes of one photo describe once.
- **Shown, labelled, reusable.** The description is saved as the job's prompt: the result card's meta says "prompt auto-described", History shows it as "Prompt (auto-described): …", and a rerun puts it back in the prompt box to read, edit and rerun like any prompt.
- **It degrades, never fails the job.** On a PC without the Qwen3-VL model (a Fill-only install, say) or a ComfyUI without the text node, the job runs with the old empty-prompt behaviour and the result card says so in plain words; a description that fails mid-run does the same. Settings gains an **Auto-describe empty prompts** toggle (on by default) for anyone who prefers the old behaviour exactly.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.1 — The generated field gets the photo's grain; dotted joins and a Full-frame crash fixed (originally released as 2.7.1)

**December 19, 2026**

A patch release: bug fixes only. The auto-updater offers it to 2.2.0 installs.

### Fixed
- **The generated field's grain did not match the photo's, so the original's rectangle still read through.** On uniform fine textures — the beach dirt-path photo was the case that showed it — the photo's sand is speckled and the generated sand came back smoother, and that texture step across the composite boundary outlined the pasted-back original even when the content was right (the MOSS run was "VERY close" with the grain step as its only flaw; Qwen showed the same step). The composite step now measures the photo's grain signature — per-channel fine-texture energy at two scales, measured robustly so a few strong speckles cannot skew it — and imposes that grain across the whole generated field before the original is composited back: grain is added where the field is too smooth and softened where it is too heavy, on every compositing engine (Qwen staged, FLUX Fill, Klein 9B, Krea 2, MOSS), because they all share the one composite step. The original photo's pixels are never touched — the treatment is masked to zero over the photo and the paste happens after it. On a synthetic speckled-photo/smooth-field case the texture step across the boundary drops from about 4.9 to about 0.7 (6.03 to 0.10 on a wider harness case; the small residue is the photo's sparse strong speckles, which the measurement deliberately does not chase). A smooth, low-grain photo leaves the field exactly as it was, and so does a field whose texture is scene structure — stripes, folds, architecture the model redrew — because structure is not grain and noise injected over it would be pure error; the step reads the field's own coarse/fine balance and only treats a field that is empty or noise-like. Whether it truly disappears on the real photo is for the beach rerun to say — these are synthetic numbers, not the verdict.
- **Dotted vertical lines at the Qwen route's stage joins.** The dots were PanGen's own seam repair, not the model: where a scanline's two sides correspond, the repair rebuilds the strip beside the seam as a flat tone ramp, and on speckled texture its per-scanline rebuild decision flips row to row, so flat rebuilt rows and textured kept rows alternate — a dashed "zipper" strip at every stage join and photo edge (on the real beach file the strips sit exactly at the repair's edges and vanish with the repair off). The repair itself is unchanged — the seam suite pins its behaviour on striped bedding and cut-off content, and an attempt to rebuild it texture-first measurably brought the boundary line back on those patterns, so it was reverted — but the strip no longer reads as flat: the whole-field grain match above runs after the repair and imposes the photo's grain across the strip and the field alike, so rebuilt rows carry grain like everything around them instead of standing out as dashes. On the synthetic staged case no flat, texture-free column remains at either stage join, and the smeared strip at the photo edges is narrowed to the feather's own few pixels — the transition every feathered composite has. The 2.1.1 join fix keeps the final word in its band on stage-join composites: the field step's softening stays out of that band there, so the calibrated band match is never undone.
- **The Full-frame engine crashed in the upscaling phase.** A Full-frame job could finish all its sampler steps and then die while sizing the result to the target frame, with the error "string indices must be integers, not 'str'". The Full-frame route handed the shared upscale renderer the bare model name "remacri" where every other caller passes the resolved model record, and the renderer indexes that record for the model file. It only bites when the native generation is smaller than the final frame — exactly when delivery needs the AI upscale pass — and the route's own tests mocked the renderer, which is how it shipped. The route now passes the proper record, the shared renderer resolves a bare model name itself so no caller can repeat this, and a regression test runs the real renderer through a full Full-frame delivery.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.2 — Ideogram 4.6 gets a GGUF route for 16 GB cards (originally released as 2.7.2)

**December 19, 2026**

The Ideogram 4.6 engine learns a second way to load its backbone. The auto-updater offers it to 2.2.1 installs.

### Added
- **Ideogram 4.6 GGUF (Q6_K by default, Q4_K_M lighter), 16 GB only.** The INT8 build is a 24 GB-card set: on a 16 GB card its Qwen3-VL text encoder lives on the CPU, so an Ideogram job crawls through system RAM before the GPU sees a step (on the reference machine the job sat at 67% CPU and 0% GPU). The new route loads molbal's GGUF build of the same backbone — Q6_K (8.35 GB) by default, Q4_K_M (6.88 GB) when the disk or the download matters more — through the Dynamic VRAM loader in molbal's ComfyUI-GGUF fork, so the backbone and the encoder take turns in VRAM and the job actually runs on the GPU. It is the same engine otherwise: the same edit graph (Magic Prompt still reads the INT8 Qwen3-VL encoder — a GGUF text encoder is silently wrong without a third-party patch, so there is deliberately no GGUF encoder), the same 12 steps, the same composite of the original back. The GGUF files are ungated; the encoder and Magic Prompt LoRA it shares with the INT8 pack stay gated, and the Ideogram 4.6 Non-Commercial License tick covers the route exactly as before — never ticked for you. The INT8 route is unchanged, and neither route ever falls back to the other: pick GGUF with only the INT8 files on disk (or the reverse) and the job refuses, naming the pack to download.
- **The ComfyUI-GGUF node is now molbal's fork (pinned v26-12-09) where Ideogram needs it.** city96's build — the one FLUX Fill has always used — has no Ideogram architecture and no Dynamic VRAM loader, so downloading an Ideogram GGUF pack replaces it with the fork, keeping the city96 folder as a backup beside ComfyUI (never deleted, and outside custom_nodes so the two builds can never load at once). FLUX Fill runs on the fork unchanged: it is a superset of the city96 build, and the Fill graph, its pack and its loader node are pinned by regression tests. If ComfyUI has not loaded the fork when a GGUF job starts, the job refuses plainly and names the fix (download the pack in Models, then close and reopen PanGen) instead of failing mid-run or quietly using another model.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.3 — The beach, fixed on the real file this time

**December 19, 2026**

A patch release: bug fixes only.

**The crossover.** This is the first release under the renumbered scheme (see "How the versions work"). The auto-updater compares versions numerically, and 2.2.3 reads as OLDER than the old numbering's 2.7.2 — so an install still on the old numbering (2.7.2 or below) will NOT be offered this update automatically, and neither will any later one until it crosses over. The crossover is a one-time manual install of this release; from 2.2.3 on, updates are offered normally again (2.2.2 installs on the new numbering are offered 2.2.3 as usual). Nothing else changes: same program, same models, same settings and outputs.

2.2.1's grain fixes passed their synthetic rig and then failed on the real beach dirt-path photo for both compositing routes tried — the dotted stage-join bands still read through the sand on the Qwen route, and the MOSS composite's grain step was fully visible ("horrible still"). This release was therefore proven differently: a regression fixture rebuilt from the REAL photo and the real delivered outputs (the source photo, the failing MOSS file verbatim, and the Full-frame run of the same photo as the staged route's master scene), which had to fail on the old code for the same measured reason the outputs failed visually before any fix was attempted. It did. The numbers below are that fixture's, before and after; the beach rerun on real hardware is still the final verdict.

### Fixed
- **The seam repair's rebuilt scanlines are no longer flat.** The repair rebuilds the strip beside a seam as a tone ramp where a scanline's two sides correspond, and on speckled texture its rebuild decision flips row to row — flat rebuilt rows alternating with textured kept rows, the dashed "zipper" strips measured at 4.3–5.2x the local gradient background on the delivered Qwen file, exactly on the stage joins and photo edges. 2.2.1 covered the strip with grain afterwards, but the alternation lives in the rows' base values, and added grain cannot hide a base that alternates. A rebuilt pixel is now the ramp plus the scanline's own grain: the part of (original − ramp + measured line offset) that is not smooth along the strip. The measured offset takes the line out of that difference first — the line is the part that is the same on every corresponding scanline, which is exactly what the offset measures — and a moving average along the strip takes out the row's own smooth tone deviation, which remains the ramp's business. What is left is the grain itself, present at every repair weight, so rebuilt and kept rows differ only in their smooth base. On the real-file fixture the zipper ratio at the four boundaries drops from 4.13 / 4.55 / 5.17 / 4.35 to 1.60 / 1.44 / 1.72 / 1.77 (the no-composite Full-frame master measures 1.07–1.26 at the same columns; the repair switched off measures 1.20–1.31). On a smooth redraw the difference is ~zero and the rebuilt row is the ramp as before, line in neither — the striped-bedding and cut-off-content seam guards, which a texture-first attempt in 2.2.1 measurably broke (line anomaly 14.3 against a <2.0 guard) and was reverted for, all stay within their guards, and the photo's pixels stay byte-identical.
- **The field grain gate no longer skips soft generated fields.** 2.2.1's whole-field grain match skipped any field whose coarse/fine texture balance read as "scene structure". MOSS's beach field is a soft, upscaled generation: fine sigma 1.48, coarse 2.97, balance 2.0 — over the gate's limit, so it was classified as structure and never treated, and the composite rectangle's grain step (photo sand at fine sigma ~5.9–7.4 against the field's 1.48) stayed fully visible. But blur eats the fine scale first, so a balance alone cannot tell "blurred noise" from "drawn structure"; what separates them is the coarse scale, where a drawn pattern is strong because the scene is strong. The gate now also requires the field's coarse energy to rival the photo's own before it may skip: the real MOSS field sits at 0.21x the photo's coarse sigma and is treated (grain added at sigma 5.74 per channel; the grain step across the rectangle edge at the measured sand bands drops from 3.46 on the delivered file to 0.49), while a faithful redraw of striped bedding sits at 0.67x and stays skipped, exactly as before. A fine-scale share test was tried for the same job and measured out — a structured redraw keeps half the photo's fine energy too, so fine share cannot tell the two apart and is not used.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.4 — The same window, less work

**December 19, 2026**

A patch release: performance only. The instruction for it was "You don't have to change anything just optimize the UI", and that is the whole release: no control moved, no label reworded, no colour changed, no behaviour altered. It is proven the strict way: under Wine QA at 3823×2128 with the same 60-result History seed, the main window and the Models and Settings dialogs of 2.2.4 differ from 2.2.3's in exactly 192 pixels each — the version subtext under the PanGen name reading 2.2.4 instead of 2.2.3, and nothing else (full-frame pixel difference, counted with PIL's ImageChops).

### Faster

- **History restore builds the window, not the wall.** Launch used to construct every restored card — up to 60 cards, hundreds of controls — and stream every thumbnail before the pane settled. It now builds only the launch window (the rows the viewport shows plus one of lookahead) and defers the rest as records. The layout reserves the deferred cards' grid slots from the first frame, so the pane's height and its scrollbar are the full restored length immediately, and scrolling builds the deferred cards a chunk at a time as their slots approach. Measured on the QA seed (60 restored results, mock backend request log): cards constructed at launch 60 → 12; thumbnail requests inside the launch settle 32 and still climbing (on their way to 60) → exactly 12, finished about 2 seconds after the History fetch; one scroll then built exactly one 8-card chunk (12 → 20 requests). Deletes, History removals and clears, the favorites filter and the latest-60 cap all account for deferred records exactly as for built cards, and a record removed while deferred is never built.
- **Picture wells resample once per size.** A well used to re-run its high-quality bicubic resample of the decoded picture on every repaint — every hover flip, scroll step and window move, at full output size on session cards. The resample now happens once into a well-sized bitmap, drawn at the very rectangle the paint uses (an earlier cache geometry resampled at a different origin and shifted one edge column of pixels; the pixel diff above caught it, and the cache was rebuilt to the paint's own rectangle), and repaints blit that bitmap 1:1. Transparent pictures keep the direct draw, so their checkerboard composite is untouched.
- **Tile hover checks coalesce.** Every mouse-move event over a tile used to re-run the window-under-pointer walk. Motion now queues at most one re-check, which reads the pointer's position when it runs — the same hover answer and the same paint, computed once per burst instead of once per event. Enter and leave still answer immediately.
- **The progress stripe ticks at 4 Hz.** The indeterminate bar's animation timer ran at about 17 Hz; it now ticks every 250 ms and steps the stripe four times further per tick, so the stripe travels at the same speed with a quarter of the repaints. Job progress, elapsed and ETA text still update on the existing poll; nothing displayed changes.
- **The results scrollbar repaints its own strip only.** Scrolling used to invalidate the whole results panel per wheel notch; the content repaints itself as it moves, so the panel now repaints only the thin strip its scrollbar thumb is painted in. The left panel shares the same scrollbar control and gets the same reduction.
- **Header dialogs warm up on hover.** History, Models and Settings are constructed when their toolbar button is first hovered, handles forced, so a click only has to show them. History and Models load their data when shown, so an early build displays nothing stale; a warm Models built around a since-changed download job, and a warm Settings whose toggles or token no longer match, are rebuilt rather than handed over.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.5 — Open, drop, generate

**December 19, 2026**

A patch release. Its headline is a fix: the December renumber's crossover install was blocked by Setup itself. The two prompt-box changes it was already carrying follow.

### Fixed
- **The renumber crossover works end to end.** When the versions were renumbered (2.2.3), the accepted cost was that the updater would not offer the new line to an old-numbering install — one manual install would cross over. Nobody had checked the Setup's own downgrade guard: it compared versions numerically, so a folder installed as 2.7.2 read as NEWER than the 2.2.4 Setup, the verdict refused ("Setup will not downgrade it"), and the manual crossover install was blocked outright. Version comparisons are now renumber-aware wherever an installed or running version is judged — the Setup folder verdict and the updater alike translate an old-line version through the published mapping first (the six engine releases count as 2.1.0, 2.4.1 as 2.1.1, 2.6.1 as 2.1.2, 2.7.0 as 2.2.0, 2.7.1 as 2.2.1, 2.7.2 as 2.2.2). A 2.7.2 folder now reads, in plain words, that it is 2.2.2 in the current numbering and will be updated; the updater offers the new line to old-line installs too. A genuinely newer install is still refused as a downgrade, same-version installs still repair, and the AMD beta refusal is untouched.
- **A refused Install button no longer looks live.** The refusal was also invisible: the verdict's reason sat in the folder note at the top of a scrolling window while the disabled Install button painted in the same amber as an enabled one (the primary button's "off" colour was the live colour). The installer's Install now greys like every other disabled button when it cannot run, and the refusal's reason is repeated in a line directly above the Install/Close buttons, where it cannot scroll out of view. (The main window's Generate button keeps its approved look; this changes the installer only.)

### Added
- **Start with an empty prompt (Settings, off by default).** PanGen restores the prompt box's words between launches, which suits writing a prompt once and reusing it — and stands in the way of the other flow: open PanGen, drop a photo, press Generate, and let auto-describe write the prompt. That flow used to start with selecting and deleting yesterday's words, every launch. With the toggle on, the closed session's prompts are not loaded and the box opens empty; the showing task's slot is re-remembered empty, so switching tasks cannot bring the words back either. It is a launch behaviour only: a History rerun still puts its job's prompt back in the box to read, edit and rerun, exactly as before, and with the toggle off the restore is character-for-character what it always was. The choice lives in ui-state beside auto-describe; nothing in the backend reads it.

### Changed
- **An empty prompt box is named for what happens next.** The card used to call an empty box "No prompt yet", which is not true when auto-describe is on: the box is empty, but the job is not prompt-less — the captioner writes the prompt at generation. On Wallpaper with auto-describe on, the card now reads "Empty — auto-describe will write the prompt"; anywhere auto-describe cannot apply (off, or a task it never runs for) it reads plainly "Empty". The "Edit… to write one" line under it is unchanged, and changing the auto-describe toggle in Settings re-lays the card out when the dialog closes, so the name follows the choice. The Settings dialog is a little taller to fit the new toggle.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.15 — Qwen v2 gets a single-pass trial mode

**December 22, 2026**

A patch release: one new trial mode for the Qwen wallpaper engine. Nothing else changes.

### Added
- **Qwen v2 · Single pass (trial).** ausboss's published recipe for the v2 outpaint LoRA is one pass at about 1–2 MP with the whole target frame in view. PanGen's default route has never run it that way: it stages its passes inside the LoRA's training rules, each pass seeing a strip of the frame plus the picture so far, because staging is what tamed extreme frames. This mode runs the recipe literally — the photo on the grey canvas at the full target aspect, ONE pass over the whole frame at the route's usual working size, then the finished frame AI-upscaled to the requested size (the Remacri upscale model, the same delivery upscale Full-frame uses) and the original photo composited back pixel-for-pixel through the same seam repair and grain match as always. Same pack (no new download), same sizes, same 16 GB profile, and the same prompt behaviour: typed words win, an empty box is auto-described into the Scene slot, and a photo that measures plain beside a large extension earns the plain-background sentence under the same condition as the staged route. It sits directly under Qwen v2 · Recommended in the engine list, and History names it as the single-pass route, so a result always says which way it was made. It is a trial, and it is unproven for its purpose: it exists for dark, low-detail photos, where one whole-frame pass can plan a scene the staged passes only ever see in strips, and it has not yet been A/B'd against the staged route on those photos. Its known trade is a softer generated field on detailed photos — about 1–2 MP of generation plus an upscale, against the staged route's native-resolution stages — which is why the default does not move. The finished frame is measured once with the same repetition check the staged route uses and the result is recorded; the trial never re-rolls, because one pass is the thing being tested.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.14 — Cut out a logo stands faint elements back up

**December 21, 2026**

A patch release: the one residual left standing in the first clean-edged run of the finished logo route.

### Fixed
- **Cut out a logo no longer leaves its thinnest elements faint.** The 2.2.13 rerun on the clean backglass art pulled the entire lockup — every line of the title and the full star fields — in the photo's own pixels, and the dark splotch around the edges was gone. What remained was faintness: the script lettering, the title's smaller subsidiary line and the smallest stars read washed, and some small stars read hollow. Those elements are nearly all edge at logo working sizes, and the background removal hands its boundary ring back at partial alpha, so a small element can sit at half alpha across its whole body even though every pixel of it wears the logo's own flat colour; the defringe then lowers the genuinely blended pixels to their measured coverage, which is honest — and honesty, on the thinnest artwork, reads as faint. The recovery from 2.2.11 cannot start on such an element (nothing in it is kept solidly enough to grow from), so a third finishing step now runs after the defringe, in the same swap, judged on the source photo alone like the two before it: a kept pixel at partial alpha whose source colour is one of the logo's own colours — the same support palette the defringe built, a colour the logo wears under solid alpha and not one explainable as a blend of the background and a logo colour — is raised back toward opaque, by an amount scaled to the colour evidence: an exact match stands fully, a looser match stands partly. Only the alpha ever moves; the pixel's colour is the photo's own and is never touched. The halo does not come back with it: a pixel the defringe lowered is one whose colour matched no logo colour, so this step never reaches it; a pixel whose colour is the local background is background, not artwork, and is never raised; and a pixel whose colour sits between the background and a logo colour — genuinely ambiguous — is raised at most halfway, never fully. Fully transparent pixels stay transparent, solid pixels are untouched, an unverified redraw is untouched as before, and the Klein route is unchanged. How many pixels stood back up is counted on the result's record and in History beside the other colour figures, so a rerun shows its work.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.13 — Cut out a logo leaves clean edges

**December 21, 2026**

A patch release: one polish defect, proven on the first fully successful run of the finished logo route.

### Fixed
- **Cut out a logo no longer keeps a rim of the photo's background.** The 2.2.12 rerun on the clean backglass art pulled the entire lockup — every line of the title and the full star fields — in the photo's own pixels, and one flaw rode along: the cutout looked splotchy. The redraw's silhouette runs fat in places, a pixel or two proud of the artwork, so the final alpha claims a thin rim of the photo's own background — and the JPEG-ringed edge pixels just inside it — and the pixel-real swap, doing exactly its job, copies that rim into the saved cutout, where it reads against transparency as dark matte splotches hugging the letters and stars. The rim is not left over from the background removal (that stage already unmixes its key screen from the redraw's edges); the background enters when the swap puts the photo's own pixels under that slightly-too-big silhouette. So the fix sits in the swap's cleanup, judged on the source photo alone, and it works on any logo on any fairly uniform background — nothing about it names a colour. After a verified swap, the cutout's boundary is re-judged pixel by pixel against the background the logo actually sits on, estimated from the photo just outside the cutout near each stretch of edge: a kept pixel that is that background comes out, however confidently the silhouette claimed it; a pixel wearing one of the logo's own colours keeps its full claim — the thin outlines 2.2.11 restored included, and a logo colour that merely approaches its background is kept whole rather than eroded; and a pixel between the two, part artwork and part background, has its coverage worked out from its colour and its colour unmixed, so it stands at the transparency its own colour earns with no background tint riding into whatever the cutout is placed on. A background pocket the fat silhouette enclosed beyond the edge band — the notch between a star's points is the shape that proved it — is still background, and is taken out where it connects back to the outside; a background-coloured element the logo genuinely wears blocks that, and a background region the artwork fully encloses is never touched. The logo's interior is never visited, an unverified redraw is untouched as before, and the Klein route is unchanged. What the cleanup changed is counted on the result's record and in History beside the other colour figures, so a rerun shows its work.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.12 — A sampler error no longer ends a logo cutout

**December 21, 2026**

A patch release: one hard failure, new in 2.2.11, checked first before anything was changed.

### Fixed
- **Cut out a logo survives a hard failure in the sampler.** The first 2.2.11 run of the clean backglass reproduction — the file that had succeeded an hour earlier on 2.2.10 — failed outright at Stage 1 of 2: "ComfyUI generation failed in KSampler: [Errno 22] Invalid argument", 35 seconds in, at 0%. The suspicion fell first on the sizes, because 2.2.11's wider lockup makes the located crop taller than 2.2.10's. It was checked properly before anything moved: the size-preparation code is unchanged between the two releases, and every crop that photo's locate step could plausibly produce — the taller 2.2.11 box, the 2.2.10 box, tighter, wider, even wrong ones — was pushed through the real preparation code, and every one yields a valid shape for the sampler (sides on the model's grid, even latent dimensions, no forbidden size, a normal workload). The prompts are the only stage-1 input 2.2.11 actually changed, and a prompt cannot raise this error: it comes from inside ComfyUI's sampler, before any sampling began — a runtime fault in ComfyUI itself, of a kind its own issue tracker documents, not something anything PanGen sent can produce. What PanGen did get wrong is what happened next. The crop route's safety net — the one full-frame try that rescues a crop that produces no logo — only caught the "no logo" outcome. A hard failure is a different kind of error, and it flew straight past the net and ended the job, even though the fallback existed for exactly this situation. The net now catches hard failures too: if the crop try errors, the job makes its one try on the whole photo, exactly as it always did for a blank crop. The original error is not hidden — it stays on the result's record and in History, and the result's note says the first try failed and with what. If the whole-photo try also fails, the job's message names both errors, so the whole story is on screen. A hard failure on a job with no crop involved behaves exactly as before, its error intact; a cancel still cancels; and a cutout that already finished is never traded away — a later candidate's failure leaves the finished ones standing, as today. The Klein route, the locate step, the prompts and every size are unchanged.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.11 — Cut out a logo keeps the whole title and the fine outlines

**December 21, 2026**

A patch release: the two defects left standing in the first fully successful run of the locate-then-extract route, proven on a clean straight-on copy of the backglass art the same evening 2.2.10 shipped.

### Fixed
- **Cut out a logo now keeps the title's subsidiary line.** 2.2.10's rerun on the clean backglass art produced the first full-lockup success of this whole effort — both wordmark lines and the surrounding stars, correct and pixel-real. One line was still missing: the smaller lettering below the wordmark that completes the game's title, sitting across a gap between other elements of the picture. Both stages shared the blame — the locate definition covered stacked lettering lines and flanking decoration, while the extraction prompt still carried its own older, narrower idea of "the main logo", and a line neither stage asks for cannot be rescued downstream. There is now one lockup definition, stated once and carried word-for-word by both the locate request and Qwen's extraction prompt: the lockup is the main lettering, the title's own subsidiary line(s) that complete it directly above or below — part of the logo even when a gap, or other elements of the picture, sit between that line and the main lettering — and decoration integral to the logo. The same definition draws the other line just as deliberately: a subsidiary line counts only when it reads as part of the same name, set with the main lettering as one designed unit; words that merely sit nearby — a caption, a sign, lettering on an object, a different name — are not part of the logo and are not annexed. The definition is structural only: it names no title, no lettering style, no decoration and no colours, so it holds for the next logo as it does for this one. The scene exclusions are unchanged (the picture's elements stay out; lettering between them that belongs to the title is title), the Klein route is unchanged, and the crop and routing arithmetic do not move.
- **Cut out a logo now restores the fine outlines from the photo.** In the same result, some letters and several of the small stars were missing their outlines. The pixel-real swap restores the photo's colour under the redraw's alpha, but the alpha is the redraw's silhouette, and it runs thin exactly where the logo does: a one-to-two-pixel outline is redrawn a pixel narrower, the background-removal stage hands the silhouette's boundary ring back at partial alpha, and a small element can keep its fill and lose its ring entirely. The photo's own outline pixels were never lost — they sit a pixel or two outside the kept alpha, or under that faint ring. After a verified swap, the cutout's alpha now grows back over them, judged on the source picture alone through the same measured alignment: a pixel is restored only when its source colour matches a colour the logo itself wears under the kept alpha and does not match any colour the picture's own frame border wears. That second test is what keeps the recovery honest — background and scene pixels sitting exactly as close to the alpha as the lost outline stay out, and lettering the colour of its own background cannot grow into that background. Growth is bounded to a few pixels from the kept alpha, restored pixels take the photo's own colour at full alpha like everything else the swap saves, and the result's record counts how many pixels came back. An unverified redraw is untouched, as before.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.10 — Cut out a logo takes the whole lockup

**December 21, 2026**

A patch release: one defect in the locate step 2.2.9 added, proven on a real photo an hour after 2.2.9 shipped.

### Fixed
- **Cut out a logo now asks for — and crops for — the complete lockup.** The rerun on the Harlem Globetrotters backglass photo showed 2.2.9's locate-then-extract working: HARLEM came back with its correct lettering, pixel-real, on transparency. But the wordmark is a two-line lockup, and GLOBETROTTERS — the second line, sitting directly beneath HARLEM — was not in the result: the vision model's box had snapped to the dominant top line. The locate request now asks for the complete logo lockup by name: every line of the lettering as one unit, from the topmost element to the bottommost, never just the largest line. It also settles what belongs to a logo's own artwork: decorative elements that sit immediately around or flanking the lettering — stars are the common case, and "keep only logo and stars" was the second user's own instruction on the runs that failed — are part of the lockup and go inside the box by default, no extra instructions needed; the scene around the logo (players, objects, score displays, the surrounding picture) stays outside it. And because a box can still land tight, the crop's vertical margin grows from 15% of the box to a full box height above and below (sideways unchanged): on the Globetrotters photo the second line is about two-thirds the first line's height and sits immediately beneath it, so one full line height of margin puts the neighbouring line inside the extraction area with room to spare, while the crop stays within three times the box's height. A box that already holds the whole lockup simply gets a line's worth of scene around it, which the extraction ignores as it always has; the routing decisions — what counts as a usable box, and when the job runs full-frame instead — are made on the box before any margin and do not move. The Klein route is unchanged.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.9 — Cut out a logo finds the logo first

**December 21, 2026**

A patch release: one defect, proven on a real photo the day 2.2.8 shipped.

### Fixed
- **Cut out a logo now locates the logo before extracting it (Qwen route).** The failure was never the cutout — it was the aim. Asked to isolate a logo in place on a busy full-scene photo (a pinball backglass listing picture: the wordmark small at the top of a packed backglass, wall, frame and caption around it), Qwen's stage 1 painted the plain key screen and no logo on it twice on a 12 GB machine, and on a 16 GB machine hallucinated a zoomed fragment — giant letterforms that exist nowhere in the photo. 2.2.8's pixel-real swap works exactly as designed, but it can only rescue an isolation that is genuinely in place; a zoomed hallucination has no valid alignment. So the route no longer asks the editor to find the logo and isolate it in the same pass. Before stage 1, the Qwen3-VL already on disk (the model Auto-describe uses, through the same core Generate Text nodes, greedy as ever) locates the main logo and returns its bounding box; any extra instructions typed for the job ride into that request, so "keep only logo and stars" locates the logo and stars as one unit. PanGen crops the located region with a clear margin on all sides (15% of the box per side), upscales a small crop to the edit's working size as the editor's input, and runs the whole existing pipeline on the crop — Qwen's in-place stage 1, the blank-screen check and its retry chain, stage 2's cleanup, and the pixel-real colour swap, whose source is now the crop of the original photo with the alignment verified in crop space. The crop rectangle and scale are PanGen's own numbers, not estimates, and the result's record carries the locate box, the crop rectangle and the input scale (locate_status, locate_box_px, locate_crop_px, locate_input_scale, locate_raw) beside the colour fields, so a bad locate is diagnosable from a real run. Locating is advice, never a gate: a vision model that is not installed, a call that fails, a reply with no readable box, a box that cannot be the logo (a sliver), or a box that is effectively the whole frame — a dominant-logo photo, which the full-frame route already serves — all run the full-frame route exactly as before, and if the crop route itself produces no logo, the job makes one full-frame attempt before failing, with a failure message that spells out the whole chain. The Klein route is unchanged: its stage 1 is a centred redraw with no spatial correspondence to the photo, so there is nothing to crop to. The Edit panel's Qwen logo caption says the logo is found first now, and keeps the pixel-real promise inside the new sentence.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.8 — Cut out a logo keeps the photo's own pixels

**December 21, 2026**

A patch release: three defects, all reported the same day.

### Fixed
- **A cut-out logo's lettering is the photo's own pixels now (Qwen route).** Both logo routes used to trust the model's redraw of the logo, and redrawn lettering is where these models are weakest — on a pinball backglass test the Klein route "finished" with the wordmark redrawn as gibberish. The Wallpaper side of PanGen never accepted that trade (the original photo is composited back pixel-real); Cut out a logo works the same way now on the Qwen route, whose stage 1 isolates the logo in place. The model still decides what is logo and what is background — stage 2's chroma, BiRefNet and flood cleanup is unchanged — but the colour in the saved PNG comes from the original photo. Before saving, the isolation is verified against the photo: the cutout's opaque pixels are compared with the photo underneath them, allowing a small shift (up to 8px, measured and corrected), and the photo's pixels are swapped in only when the redraw agrees with the photo closely (and, for a non-zero shift, clearly better than no shift). A verified result's record names the original as its colour source, with the measured shift and agreement beside it, and its note drops the proofread warning for the lettering. Anything that cannot be verified — the model moved the logo, or redrew it in different colours — keeps the redrawn pixels, and the record and the note say so plainly, proofread warning included; nothing is ever composited misaligned in silence. The Klein route is unchanged: it redraws the logo centred by design, so there is no place in the photo for its pixels to line up with, and its results keep the redrawn pixels and the proofread warning.
- **Cut out a logo detects a blank stage 1 and retries.** On a full-scene pinball backglass photo, the chosen engine painted the plain key screen and no logo on it — twice, two seeds in a row — and stage 2 then keyed out the only colour present, so the job failed with "The background removal left nothing visible", blaming the one stage that had done its job. Every stage-1 picture is now measured before stage 2, with the pipeline's own screen test: if under half a percent of the picture is anything but the key colour, there is no logo on it. A blank retries with the other engine (Qwen ↔ Klein, each with its own extraction wording; skipped silently when that pack is not installed, never a failure of its own), then once more with the first engine on a fresh seed, and the status line says a retry is happening and why while it does. The result's record names the engine that actually produced the logo, so a History rerun asks for that engine. If every try comes back blank, the job fails with the truth: the engines tried drew nothing but the screen, the last blank picture is kept in the output folder, and the message suggests the other Model or a tighter crop of the logo. Stage 2's own empty-result guard stays, as the last line of defence for pictures that did hold something.
- **Applying a saved prompt refreshes the prompt card at once.** Save a prompt, click Apply, and the words landed in the prompt box — but the prompt card kept showing the old prompt until Edit… and Done were clicked. The card's name and preview are computed in the panel's layout pass, and Apply's path ran no layout at all; every other path that changes the prompt reaches one. Apply now lays the panel out as its last step. It stays words-only, as it has been since 2.0.1 — no setting moves — and it is still not gated by the empty-prompt session choice.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.7 — One photo gets the trio, and the panel loses its lectures

**December 20, 2026**

A patch release: five small left-panel changes, all asked for the same morning.

### Added
- **Also make works on one photo.** The "Also make for each photo" section — the **iPhone + iPad + Ultrawide** button and the extra-frame checkboxes under it — only appeared when a batch queue was loaded, so the trio was invisible in the one-photo-at-a-time flow it was wanted for. It now appears whenever the Wallpaper task has a photo to work on: a queue, or the one loaded photo (headed "ALSO MAKE FOR THIS PHOTO"). The trio button works as it always has — iPhone becomes the size, iPad and Ultrawide are ticked — and a single Extend run with extra frames ticked now sends those frames as their own jobs, one per frame, off the same frame list the batch path uses, so one photo comes back in all three sizes from one Generate. Batch behaviour is unchanged, and a run with nothing ticked sends exactly the one job it always sent.
- **"Show explanations" in Settings** (on by default, so nothing changes until it is turned off). Off, the panel's whole **Technical Detail** block — Route, Size and steps, Model, Backend — and the note paragraphs under **Advanced** (the auto-steps list, the fixed Edit steps, the guidance note) are simply not placed, and the panel reflows over where they stood. Every control stays: the Steps and FLUX Fill guidance fields, both Advanced checkboxes with their full label text, the Auto button, and every line that reports live state. The words are not deleted either — turning the choice back on restores the block exactly as it was.

### Changed
- **The "Use background prompt" button is now "Default prompt".** All it has ever done is put the built-in default prompt into the box; it is labelled for what it does now, the same honesty 2.2.5 brought to the empty box's name. The prompt it loads is unchanged.

### Fixed
- **An empty prompt stays empty for the whole session.** 2.2.5's "Start with an empty prompt" only held at launch: switching size or task later ran the paths that prefill an empty Wallpaper box with the default prompt, and the words were back. For anyone with the choice on, the prefill no longer fires in-session at all — the box stays as empty as it opened until words are typed, pasted, or restored on purpose. With the choice off, the prefill behaves exactly as it always has.
- **The prompt card's buttons sit centred again.** The Saved and Edit… buttons (Saved and Done on the Painted area prompt card — the same card) could drift low against the card's text under larger font metrics, growing downward from where they were placed. They now keep their placed bounds — centred in the card — on any system.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.

## 2.2.6 — The tiles stay on their own tab

**December 20, 2026**

A patch release: one layout defect, reported the same morning with a screenshot — Edit tab, Paint an area, an area painted, and the model selector tiles sitting on top of the panel's lower controls, the MOSS AnyPaint tile across the Generate button, the Options labels showing through garbled underneath.

### Fixed
- **The Wallpaper engine tiles no longer paint over other tabs.** The left panel's layout pass places each control with a cursor and, at the end, hides whatever the pass did not place — but only for the controls in its sweep list. The engine label and its seven tiles are placed only on Wallpaper (and Auto-extend), and they were not in the list, so on every other task they kept their Wallpaper position and visibility and painted over whatever the current task laid out in that band: Edit's Attempts/Seed/Resolution/Model fields and the Generate button, in every Edit mode and in Create. Generation itself was never affected; the panel simply showed two layouts at once. The sweep list is now complete — the engine label and tiles, and the image row's buttons (Pick photos / Choose folder / Paste image / Clear image), which had the same hole the other way (the image section places them; Create never calls it) — so a control a task does not place is hidden on that task, every time. A new test pins the whole class against the shipped source in both directions: every direct child of the panel is swept or explicitly accounted for, and everything the pass places is swept. States that already rendered correctly (Wallpaper, Upscale) are pixel-for-pixel unchanged apart from the version number, proven by full-frame diff under Wine QA; the states that showed the tiles differ by exactly the tiles' removal.

© Panhead Industries. All rights reserved, and several lefts too. No pans were harmed. Third-party models and software remain their owners', under their own licences.
