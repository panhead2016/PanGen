# PanGen 2.2.15

Version 2.2.15.

One local workspace to **edit, create, extend, paint an area, AI-upscale,
remove a background, and batch-generate** images on your own PC through
ComfyUI (background cutouts run on CPU). No subscription, no daily cap, and
your photos never leave this PC.

It is **not literally Gemini**. These are smaller local models:
**Qwen-Image 2.1** for smarter instruction edits and text-to-image creation (16 GB, plus an optional
12 GB pack) or **FLUX.2 Klein 4B** for fast edits and creation,
**Qwen 2.1 Outpaint** for whole-scene wallpaper extension on 16 GB, and
**FLUX.1 Fill** as the strip-by-strip / 8 GB extension pipeline and the
painted-mask editor, **RealESRGAN / Remacri** for AI upscale, and
**BiRefNet-general-lite** for AI background removal. Their limits are
labelled in the app instead of hidden. Wallpaper generation itself has
seven engines to pick from — Qwen, FLUX.1 Fill (single-pass),
**FLUX.2 Klein 9B** (single-pass, 16 GB, its own model pack below),
**Krea 2** (single-pass, 16 GB, a community outpaint LoRA on Krea 2
Turbo, its own model pack below) and **Full-frame** (Qwen Edit
regenerates the whole picture in one pass, Gemini-style — the one
engine that does not composite your original back; it runs on the
Qwen Edit model you already have, no extra pack) and **Ideogram 4.6
dev** (precise-edit extension, 16 GB, its own gated model pack
below; the INT8 build's text encoder runs on CPU on 16 GB — the
2.2.2 GGUF builds, Q6_K or the lighter Q4_K_M, run it through the
ComfyUI-GGUF fork's Dynamic VRAM loader instead, so the backbone
and encoder take turns in VRAM) and **MOSS
AnyPaint** (community outpaint adapter on MOSS-Image-Base, known
pixels held during sampling, 16 GB, its own Apache 2.0 pack below;
unofficial, reads the source through a 384 px reference).

## How to use

New here? This is the short version. The rest of this README is the
detail behind it.

**You need:** a Windows PC with an Nvidia GPU (8, 12 or 16 GB+ of VRAM;
16 GB gets the full Qwen route). 32 GB of system RAM is strongly
recommended, especially on 8/12 GB. AMD and Mac builds exist only as
pre-releases on the [Releases page](https://github.com/panhead2016/PanGen/releases)
and are not the stable download.

1. **Download.** On the
   [Releases page](https://github.com/panhead2016/PanGen/releases),
   download `PanGen-Setup-<version>.exe` from the latest full release
   (not a pre-release). A ZIP of the same version is there too if you
   would rather unzip it into a folder yourself.
2. **Run Setup.** It is not code-signed, so Windows SmartScreen may warn
   the first time: **More info**, then **Run anyway**. Setup walks three
   steps with progress dots: **1 Where it lives** (an existing install is
   found by itself and your models & history stay; or pick a folder),
   **2 Graphics card** (auto-detected, plain names), **3 Models** (sizes
   shown, only what you need ticked), then clean install progress (the log hides
   behind **Show logs**, and opens by itself if something fails) and a
   big **Launch PanGen** button.
3. **Check the card and models.** Setup detects your card's VRAM
   and ticks the model packs that fit it. Models download separately
   from the program, only the ones you leave ticked, so the first run
   can take a while on a slow connection; partial downloads resume if
   you cancel or close it. You can add more packs later in **Models**
   inside the app, or by running Setup again. FLUX.1 Fill (Paint an
   area) is unticked by default because it is big and licence-gated —
   tick it only if you want painted-mask edits. The **All models**
   button ticks every pack at once (all FLUX.1 quantizations included);
   licence boxes still need your own tick, and packs already installed
   start ticked when you run Setup again.
4. **Open PanGen.** It is its own program window. Behind the scenes it
   starts ComfyUI (minimised) and a small local backend, so the first
   launch and first generation are slower while models load. Closing
   the window stops both again and frees your VRAM.
5. **Pick a job in the top toolbar, then press Generate.** Wallpaper,
   Edit, Create and Upscale are plain-text tabs across the top (no tab
   icons); **Output folder** (amber outline), History, Models,
   Settings and Help & limits are on the right. Controls live in a
   fixed left panel, results on the right. Every size and option is
   visible in labelled sections — no More drawers; the panel scrolls
   to the technical detail below Generate. The **Model** dropdown in
   **Options** is the only model choice, and **Generate** sits
   directly under it: Wallpaper offers every model your card profile
   has (on 16 GB, Qwen v2 · Recommended by default, Qwen v2 · Original, the Qwen v1
   test and the FLUX.1 Fill Q6_K/Q8_0/Q3_K_S quantizations; FLUX.1
   Fill below 16 GB), and Edit, Cut out a logo and Create each offer
   Qwen or Klein (fast), remembered separately (Klein only on 8 GB).
   Paint an area is FLUX.1 Fill only and says so; Remove background
   and Upscale keep their own pills. A missing model refuses plainly
   — nothing is quietly substituted.
   - **Wallpaper** — drop in a photo, choose iPhone, iPad, Ultrawide,
     Mac or an Other sizes chip, and PanGen generates the scene outward. Your
     photo is never cropped, and the original is composited back.
   - **Edit** — Change something, **Cut out a logo** (transparent logo
     in one go), Paint an area, or Remove background.
   - **Create** — type words, pick a size card or chip.
   - **Upscale** — drop in an image and pick the 2x, 4x, 7680 wide or
     Custom width pill, then the RealESRGAN or Remacri pill.
     Every finished image also has an **Upscale** button right on its
     tile, not just ultrawides.
6. **Drop things in.** The drop area says **"Drop an image or a whole
   folder here"** — or drag over the whole window and drop anywhere.
   Ctrl+V pastes a photo too (text still wins inside a text box).
7. **Find your pictures.** Results are big cards in a grid; a
   progress tile appears the moment you press Generate (batch shows
   queued tiles and a count), and a finished image pops in top-left
   with a **NEW** badge, a green **Complete!** banner above Results
   (View, or it fades by itself), a taskbar flash and a little sizzle
   (Settings toggles animations and sound; sound is on by default).
   Every tile carries its own buttons — Upscale, Before/after where
   there is a before, Open folder, Save a copy, Use as next input,
   and **···** for Make another size, Edit this, Favorite, Set as
   wallpaper, Copy image, Details and Delete. There is no inspector
   and no right-click menu. Click the picture (or press Spacebar) for
   the full-size view with its details underneath. Favorites filters
   the grid (search lives in History). PNGs save to the folder behind
   **Output folder** in the toolbar. The
   latest 60 come back on reopen, newest first; **History** keeps
   every run, also newest first.
8. **Updates.** PanGen checks GitHub once per launch and pops up only
   when a newer release is out; **Update now** downloads that release's
   Setup, verifies it, and updates the same folder, keeping your
   models, output and History. **Help & limits → About** has a manual
   **Check for updates**.

**Licences, briefly:** some model packs are non-commercial only — Qwen
(Qwen Research License), FLUX.1 Fill, FLUX.2 Klein 9B (FLUX
Non-Commercial License), Krea 2 (Krea Community License) and the
Remacri upscale model.
Setup shows the terms before those download; see
[Licences](#licences) below. No licence is granted for PanGen's own
code.

**Something wrong?** Out of VRAM: switch to Safe and close other GPU
apps. A model is missing: download the exact pack the error names in
**Models**. ComfyUI will not start: update your Nvidia driver and try
again. More in [Troubleshooting](#troubleshooting) below.

— panhead2016 / Panhead Industries

## The program

Run **`PanGen-Setup-2.0.4.exe`** to install or add models, then start
**`PanGen.exe`**. It is **its own native Windows app** — a real
program window, with no browser, no web page, and no browser engine
inside it. Behind the scenes it starts ComfyUI (minimised, so its log is
there if it ever fails to start) and a small invisible local backend on
127.0.0.1, waits for them behind a splash screen, then opens the app
window; starting the exe again just brings the open window to the front.
**Closing the window stops PanGen's own backend and ComfyUI too** and
frees the VRAM — no .bat to run. If a generation, batch or model download
is running it asks first (default No); queues and partial downloads resume.
The tradeoff is a slower launch each time: ComfyUI cold-starts and the first
generation reloads its model. **Stop PanGen.bat** remains only as a rescue
if something is left behind by a crash. The backend serves JSON and image files to this program only;
there is no page at its address to open.

Setup finds an existing install by itself (1.5.1): an install beside
Setup first, then the folder Setup registered last time — a custom
folder on C: is remembered, no browsing — then the AppData defaults.
The folder note names the installed version when Setup recorded one,
refuses to downgrade a newer install or overwrite an AMD beta folder,
and a folder you pick by hand always wins. An AMD 1.6-beta.1 pre-release
exists; stable 1.6 was Qwen Edit, 1.6.1 fixed the upscale, 1.6.2 restores the results pane and adds a plain-background repetition check, 1.6.3 fixes that check's missed band shape, 1.6.4 changes the plain-background method itself, 1.6.5 adds Qwen Create, the existing AMD 1.7-beta.1 stays as-is, and
stable Setup and update mode both refuse an AMD beta folder (amd-* profile
or a beta version registered for that exact folder).

PanGen was called Local Generator before 2026-12-14. Point
**PanGen-Setup-2.0.4.exe** at the same folder (an old AppData install is also
detected and reused in place): `install.json`, ComfyUI, models,
downloads, output and `app-data/` (history, saved prompts, batch queue)
all stay where they are and finished models are skipped at exact size.
Setup replaces only its own old launchers — the old exe, Start/Stop
helpers, desktop and Start Menu shortcuts and the old Apps entry — so
there is one **PanGen** to open. If the old window is still open, Setup
says to close it first rather than failing part-way; with the window
closed, Setup stops this folder's old backend itself. Nothing is moved and no model or picture is deleted.

**Output folder (1.2):** **Output folder ›** in the Results header
expands to show where new images go,
with **Change…** (native folder picker), **Open**, and **Reset to default**.
The default is still `output/` inside the install. The choice is per install,
stored in `app-data/output-folder.json`, and survives restarts and same-folder
updates. Changing it never moves, copies, or deletes old images: new results
record their actual folder in History and their sidecar, old History rows keep
resolving to the legacy `output/` folder, and thumbnails, Rerun, Delete, Show
in folder, result cards, and batch ZIP all use each result's recorded folder.
A missing or unwritable chosen folder is reported plainly and PanGen writes
nowhere else until you change it or reset. The uninstaller never deletes a
custom output folder.

**Updates (1.5):** once per launch, after the main window is open and
usable, PanGen makes one unauthenticated request to the public
[panhead2016/PanGen](https://github.com/panhead2016/PanGen) latest-release
endpoint and pops up only if a newer release is out — never in Setup or
the uninstaller, never blocking opening, and silent on startup when
offline, rate-limited, or already current. The popup shows the versions,
the release title and a short cut of the notes, with **Update now**,
**Later** (ask again next launch), **Skip this version** (only that one;
a still-newer release asks again) and the full notes on GitHub. Update now
refuses while a generation, batch or model download is running, downloads
exactly `PanGen-Setup-<version>.exe` from that repo's own release address
(every redirect hop judged), and runs it only after its exact size and
SHA-256 match GitHub's API — no digest, no run. Setup's update mode
(`--update "<folder>"`) waits for PanGen to close, replaces the program in
that same folder only, detects the model packs already there and touches
none of them, and reopens PanGen. ComfyUI, models and partial downloads,
output, the chosen output folder, History, saved prompts, batch queue and
`install.json` are kept; a ZIP install updates the same way and gains no
shortcuts or registry entry it did not have. **Help & limits → About** has
**Check for updates** (always answers, ignores Skip) and the startup tick;
both settings live in `app-data/update-settings.json`. Privacy: the check
is one ordinary GitHub request — IP address and PanGen's version in the
User-Agent, no token, no identifiers, no telemetry. Setup is unsigned, so
SmartScreen may warn the first time a downloaded Setup runs. 1.5 is the
first version with the updater, so 1.4 will not pop up for 1.5; from 1.5
onward it will.

Setup has model toggles, including **"FLUX.2 Klein 4B Edit + Create"**,
**"Qwen 2.1 Outpaint"**, and **"FLUX.1 Fill Q6_K/Q8_0/Q3_K_S"**. The models
download separately from the program, only the ones you turn on, and
running Setup again (or **Models** in the app) can add more. **FLUX.1 Fill
is left unticked by default on every profile**, because it is big and
licence-gated — but it is the only model here that can do **masked/brush
edits** (Qwen and Klein cannot), so tick Q6_K on 16 GB or Q3_K_S on 8/12 GB
if you want Paint area. The programs are not code-signed, so Windows
SmartScreen may warn the first time: More info, then Run anyway.

Big downloads in Setup and **Models** are segmented: each large file is
split into 64 MiB pieces fetched over up to 12 connections in total, with
live speed and ETA in Setup, because Hugging Face/GitHub can feed one
connection far below a gigabit line. A partial from the older installer is
kept as-is and only the remainder is segmented; cancel or crash keeps every
finished piece (a `.lgdownload.json` state file plus `.lgparts/` beside the
model, both removed when the file completes), the model file itself never
contains holes, and finished files still skip only at exact size. If a
server refuses range requests the download falls back to one stream. The
older .ps1 scripts refuse to touch a file with a segmented partial rather
than risk it — finish that file in Setup or Models.

Profiles:

- **16 GB+:** ticked by default are Qwen 2.1 Outpaint, Klein, AI Upscale
  and AI Background Removal. Qwen is the recommended Extend default when
  installed. FLUX Q6_K (unticked, see above) is the Extend fallback and
  the masked-edit model; Q8_0 may crawl or spill to system RAM (in a real
  16 GB test it was still on pass 1 of 16 after 300 seconds).
- **12 GB** (RTX 3060 12GB): same edit-focused defaults as 8 GB — Klein,
  AI Upscale and AI Background Removal ticked, FLUX Fill unticked, and
  **Qwen 2.1 Edit (12GB)** optional and unticked (17.29 GB, Edit, Cut out a logo and Create only at about 1 MP, slow, 32 GB RAM tested and 16 GB untested,
  not yet run in PanGen on a real GPU; no Qwen wallpaper). Fill stays Q3_K_S: Q6_K is 9.86 GB before VAE/activations and
  would spill on 12 GB. The headroom goes into size instead — Create
  1248 square / 1632x912 landscape, Extend iPhone 896x1952, iPad
  1152x1536, ultrawide 2496x704, Mac 1632x1056, 16:9 1760x992 native
  (Safe = the 8 GB sizes), mask cap 1.25 MP, CPU text encoders, tiled
  VAE, no ComfyUI --lowvram. Klein Edit stays about 1 MP; Qwen Edit is a 992 budget (Safe 768).
  Untested on a real 3060 until the other user runs it.
- **8 GB:** the edit-focused route — Klein, AI Upscale and AI Background
  Removal ticked, FLUX Q3_K_S unticked, and Qwen not offered at all, so
  a logo-editing install never downloads a wallpaper model or a Hugging
  Face licence step it does not need; tick Q3_K_S to add Extend and
  masked edits. Klein's text encoder runs on CPU and edits generate at
  about 1 MP; Extend then uses Q3_K_S with CPU text encoders, tiled VAE,
  and smaller native sizes. **32 GB system RAM is strongly recommended**;
  16 GB may swap and crawl.

## Pick the job first

Four tasks organise the top toolbar: **Wallpaper**, **Edit**,
**Create**, and **Upscale** plain-text tabs, with **Output folder**,
History, Models, Settings and Help & limits on the right. Controls
sit in a fixed-width left panel in labelled sections (Your image,
Size, prompt, Options, Generate), big result cards fill
the right, and a status bar along the bottom shows Ready, the output
folder and the GPU profile. Every size the task offers is a card or a
chip, all visible; the background prompt is a collapsed Default /
Training prompt row with Saved and Edit… (Edit expands it in place);
Attempts, Seed, Resolution and the real Model picker are in Options,
and steps, guidance, checks and Auto are in the open below Generate —
the panel scrolls, nothing hides in a drawer. Hover and press change colour
only — nothing moves. Edit contains four modes
in a 2x2 grid: Change something, **Cut out a logo** (transparent PNG,
one go), Paint an area, and Remove background (transparent PNG).
Create starts from a prompt and does not use an image. Upscale shows
only its target and model. Drop, paste, or pick an image or folder.
Results accumulate newest first, with a before/after slider where it
applies — drag the divider, double-click or press **+** to zoom (up to
5x), then drag to pan. **Upscale**, **Before/after** (only where a
before exists), **Open folder**, **Save a copy**, **Use as next input**
and **···** stay on every tile; ··· holds Make another size, Edit this,
Favorite, Set as wallpaper, Copy image, any logo intermediate or
best-effort transparent save, Details and Delete. Clicking the picture
opens it full-size with details underneath; there, the mouse wheel
zooms in on the picture (from the full-resolution file, up to 8x fit),
drag pans while zoomed, and double-click switches between fit and
100%. No inspector, no right-click menu. The whole program is cast
iron and amber.

PNG, JPG, WebP, BMP, GIF and TIFF sources all preview as the actual
picture — in the image area, batch queue, Paint area, and before/after.
Windows has no built-in WebP decoder for the app to use, so the invisible
local backend decodes a WebP for display (transparency kept, exact
oriented size where alignment matters, first frame for an animated WebP,
nothing cached). That decode only shows the pixels already there; it adds
no resolution or detail, generation always uses your original
full-resolution file, and every output stays PNG. A corrupt WebP, or one
over 256 MB / 100 megapixels, says so plainly instead of previewing.

Routing is deterministic, and the short summary shows exactly what
will run before you press Generate. The task and selected size outrank
prompt wording; wording is only consulted in Auto with an image and no
fixed size selected.

| Input | Task / size | What runs |
|---|---|---|
| No image | Auto or Create | **Create** (Qwen text-to-image on 16 GB when installed, else Klein; Klein default on 12/8 GB). Auto size = Square |
| Image | Auto, Auto/Original size, ordinary instruction | **Edit**, original size exact |
| Image | Auto + a fixed frame | **Extend** to that frame |
| Image | Auto + explicit extension wording ("ultrawide wallpaper", "extend the background", "outpaint to 3840x2160") | **Extend**; the named frame, or iPhone if none is named |
| Image | **Edit** | **Edit**, always original size exact; a fixed size is called out as ignored |
| Image | **Wallpaper** | **Extend** to the fixed frame, or the frame named in the prompt / iPhone on Auto |
| Image | **Create** | **Create**; the image is ignored, and the note says so |
| Image | Square / Landscape / Portrait in Auto | A clear error: those are Create shapes |
| One image | **Paint an area** + a painted mask | **Masked edit** (FLUX.1 Fill), original size exact, original pixel-exact outside the feathered mask |
| Image or batch | **Upscale** | **AI upscale**; one 32:9 frame defaults to exact 7680x2160, with 2x / full 4x / custom width, no prompt |
| Image or batch | **Remove background** | **AI cutout or solid flood fill**, transparent PNG, no prompt |
| Image or batch | **Cut out a logo** | **The picked model (Qwen, 40 fixed steps, or Klein (fast), 4) isolates the main logo, then background removal**, one press; prompt optional, transparent PNG (empty margins trimmed by default), opaque intermediate kept and named for its model. On the Qwen route PanGen first locates the logo with the on-disk Qwen3-VL and works on the crop around it (falling back to the whole photo whenever no usable box comes back, and once more if the crop produces no logo), and the saved lettering is the photo's own pixels whenever the isolation verifies against the photo |

The tools are explicit modes, never guessed from prompt wording, and the
route note validates an upscale target before you press Generate.

Output sizes: Auto, Original size, iPhone 1320x2860, iPad 1320x1760,
Ultrawide 3754x1056, Mac 3024x1964, **3840x2160**, 2560x1440, 1920x1080,
Square, Landscape, and Portrait. The **Model** row under Output size always
shows what will run before Generate: the wallpaper Qwen/FLUX picker for
Extend, the separate Qwen / Klein (fast) pickers for Change something, Cut out a logo, an Auto edit and Create (each remembered separately), FLUX.1 Fill for Paint an area (Qwen and Klein cannot
do a painted mask here), or the fixed model named for Upscale and
Remove background. Advanced holds Standard/Safe
resolution, candidates, seed, steps, FLUX guidance, best-effort
transparency, the ultrawide 7680 sizing checkbox, OOM fallback, and batch
also-make frames. Blank steps means auto: **Qwen wallpaper 25 a stage,
FLUX Fill 28, Qwen Edit and Qwen Create fixed at 25, Qwen Cut out a logo fixed at 40, Klein
fixed at 4** (distilled; a steps override only applies to Extend).

**Create models (1.6.5):** Qwen Create is the base Qwen-Image 2.1
text-to-image model at the official template recipe — 25 steps, CFG 1,
euler/simple, no outpaint LoRA, no reference image, no prompt enhancer —
with your prompt sent exactly as typed. On 16 GB it is the Create default
when the Qwen pack is installed (native about 2.36 MP at Standard, about
0.98 MP at Safe; a fixed frame is Lanczos-sized to the exact final PNG,
disclosed in the route note and sidecar) and needs no new download. On
12 GB Klein stays the Create default and Qwen is an explicit pick once the
optional pack is in, at about 0.98 MP (Safe about 0.59 MP), slow and
untested in PanGen on a real 3060. On 8 GB Create is Klein only. An
explicit Qwen pick that is not installed refuses plainly and names the
pack; PanGen never quietly substitutes Klein. History Rerun restores the
exact Create model that ran. Qwen Create quality/speed on a real GPU is
unproven until tested; no claim of perfect.

## Batch: a whole folder of photos

Drop many photos, drop a whole folder, or use **Pick photos / Choose
folder**. A queue appears in the same workspace — no separate tab — sorted
by name, with thumbnails, remove, move up/down, add more, and clear. One
prompt, task, and output size applies to all of them. Candidates means
candidates per image, and an Extend batch can also make extra fixed frames
per photo (for example iPhone + Ultrawide + Mac) from Advanced. The
**iPhone + iPad + Ultrawide** button in that same area does the whole
setup in one click — Size to iPhone, iPad and Ultrawide ticked, Mac
unticked, exactly as the composer then shows — and starts the run. Edit
batches stay original-size, because an edit prompt and a background
prompt are different things. **Cut out a logo, Upscale and Remove background apply to the
whole queue** too (done is recorded per tool setting, so a 2x RealESRGAN
run does not mark a 4x Remacri run done); **Paint area is one image at a
time**, because a painted area does not transfer between photos.

Memory is handled properly: the app works through the queue a photo at a
time and reads/encodes **exactly one photo when its turn comes**, so the
backend never holds the whole batch in memory. Jobs run sequentially on the GPU
through the same single-image pipelines.

You get overall batch progress (image x of the total, percent from finished jobs
plus the current job's real fraction, elapsed, and an ETA from the
finished-photo average), the current image's real sampler-step progress,
**Cancel current** and **Cancel all**, incremental results, and a clear
per-photo failure in both the queue and the results when one photo fails —
the batch carries on. Outputs are saved as they finish, named with the
sanitised source name, timestamp, and seed, never overwriting an existing
file or an original, with a JSON sidecar each. Each batch has **Download
all ZIP** (that batch's PNGs plus sidecars, zipped to a temp file on disk)
and **Open output folder**.

The queue **survives closing the window or a crash**. The queue, its
order, per-photo and per-frame completion, failures, result files, and
your prompt/settings are saved on disk in **`app-data/`** in the install
folder, alongside history and saved prompts — ordinary files you can see,
back up, or delete, not anything hidden inside another program.
Reopening restores the queue, **Generate skips everything already done**
(including single finished frames of a partial photo), **Retry failed**
runs only failed/partial photos, and **Reset queue** is the explicit way
to run everything again. A resumed batch's ZIP still includes the earlier
files. When a batch finishes or stops, the app says so in its window. No
sound.

Honest batch limits:

- **The queue runs from the window**, so keep it open while it works.
  Closing asks first while a batch is running; if you close anyway the
  backend stops too, finished photos stay done, and the one photo in
  progress runs again on resume. After a crash, a photo that finished but
  was never recorded can still be generated once more.
- The saved queue lives in **`app-data/`** in the install folder.
  **Clear batch** deletes it. If it cannot be written (a full or
  read-only disk, for example), the app says plainly that the queue could
  not be saved and the batch is session-only; everything finished is
  still in the output folder either way.
- "Done" is recorded per photo and output size, not per prompt. Change the
  prompt on a half-done queue and finished photos are still skipped —
  **Reset queue** if you want the new prompt applied to everything.
- A big batch is easy on memory, but every photo is still real GPU work.
  Qwen is minutes a stage -- extreme frames stage automatically, so a
  portrait-to-ultrawide batch can cost two or three passes a photo --
  FLUX Fill strip-by-strip much longer, and also-make frames and extra
  candidates multiply that. Plan an overnight run accordingly.
- **Choose folder** is the reliable way in if dropping a folder does not
  take.
- There is no multiple-prompt batch. With no image, Candidates already
  covers several takes on one prompt.

## Edit (Qwen or Klein)

A visible **Model** picker after the edit modes and before the prompt,
remembered separately for Change something and Cut out a logo. **Qwen** is the
base Qwen-Image 2.1 instruction editor in ComfyUI's official core graph —
the exact INT8 trio (7.26 + 9.35 + 0.68 = 17.29 GB), no outpaint LoRA, no
prompt enhancer, your instruction sent exactly as typed, CFG 1, Euler/simple,
**25 fixed steps** (40 for Cut out a logo), a 32px grid and a pixel-budget
resolution: 16 GB Standard 1536 (about 2.36 MP), Safe 992; 12 GB Standard
992, Safe 768. A computed 1024px side is stepped around, extreme shapes
under a 128px short side are refused, and an out-of-VRAM Standard run
retries once in Safe with the same seed and model. On 16 GB it uses the same Qwen
pack as wallpapers — **zero new downloads when that pack is installed** — and the
dynamic default when installed. On 12 GB Change something still defaults to
Klein, while Cut out a logo defaults to Qwen once the optional pack is in.
8 GB is Klein only (Qwen's text encoder alone is 9.35 GB). A missing
explicit Qwen is a plain Models error, never a silent Klein. **Qwen Edit
has not been run in PanGen on a real GPU yet.** A reused ComfyUI too old
for `QwenImage21Cache` (v0.37+) is named plainly before anything runs.

**Klein (fast)** is ComfyUI's official Klein 4B distilled image-edit graph: the reference is
scaled inside the graph to about **1 MP on a 16px grid** (Safe 0.6 MP),
ReferenceLatent conditioning, CFG 1, euler, **4 steps**, normal VAE decode.
An out-of-VRAM run retries once at 0.6 MP. The final file is Lanczos-sized
back to the **exact original dimensions**; the UI pills and sidecar record
the native size ComfyUI actually returned, not an estimate. Extreme shapes
whose short side would fall below 128px at 1 MP are refused clearly.

This is not inpainting. **Either model regenerates the whole frame** from your
image as a reference, so untouched areas are not pixel-preserved and exact
text, spelling, colours, faces, and fine detail can drift. Proofread logos
letter by letter and judge at zoom. There are deliberately no strength,
denoise, negative-prompt, or CFG controls: the official graph does not
support them meaningfully. Output is opaque; transparent input is
flattened onto white and labelled, and the optional transparent download
is a best-effort flood fill from a plain solid background only.

Prompt tips: one clear instruction, name what to keep, and put exact
words in quotes. The wallpaper steps override is ignored for Edit. Qwen's
documented ratios stop at 16:9/9:16; PanGen deliberately does not add an
invented aspect cap (ultrawide screenshots, panoramas and wide logos are
real Edit work, the pixel budget stays fixed, and an out-of-VRAM run
retries once in Safe), but shapes far beyond 16:9 are unverified and can
drift or fail — judge one before batching them. Only the 128px short-side
floor refuses a shape.

## Create

Klein text-to-image, 4 steps, CFG 1. A fixed frame is an exact final file
Lanczos-sized from the disclosed native generation — not native generation
at that size and not an AI upscale. Shapes save at their native size. AI
text can misspell; make several candidates for a logo, spell the exact
text out in the prompt, and check every letter. Raster PNG, never vector.

| Fixed frame | Final | 16 GB native std / Safe | 8 GB native std / Safe |
|---|---|---|---|
| iPhone | 1320x2860 | 960x2080 / 704x1520 | 704x1520 / 544x1184 |
| iPad | 1320x1760 | 1232x1648 / 864x1152 | 864x1152 / 672x896 |
| Ultrawide | 3754x1056 | 2560x720 / 1536x432 | 1536x432 / 1152x320 |
| Mac | 3024x1964 | 1744x1136 / 1232x800 | 1232x800 / 960x624 |
| 3840 / 2560 / 1920 | 3840x2160 / 2560x1440 / 1920x1080 | 1920x1088 / 1280x720 | 1280x720 / 1024x576 |

12 GB Create native std / Safe: iPhone 832x1808 / 704x1520, iPad
1072x1424 / 864x1152, ultrawide 2272x640 / 1536x432, Mac 1552x1008 /
1232x800, 16:9 frames 1632x912 / 1280x720.

Shapes, native = final: 16 GB Square 1440x1440, Landscape 1920x1088,
Portrait 1088x1568; 12 GB Square 1248x1248, Landscape 1632x912, Portrait
1008x1472; 8 GB Square 1024x1024, Landscape 1280x720, Portrait
832x1216. Safe sizes are shown in the app before you generate.

## Extend

The specialised outpaint pipeline, not Klein:

- The **whole photo** goes in, uncropped, fitted as large as possible.
  iPhone/iPad are centred and bottom-anchored for the clock; ultrawide,
  Mac, and the 16:9 frames are centre-anchored.
- Only the space outside the photo is generated, and the **real photo is
  composited back** over its exact rectangle afterwards. With Qwen the
  generated frame is tone-matched locally, its texture brought up to the
  photo's, and the photo pasted through a wide subject-protected feather
  (pixel-exact beyond it), so the photo's rectangle does not show.
  Anything the crop cut off -- fingers, hair, clothing, furniture,
  buildings, landscape, on any edge -- is asked for completed naturally
  on Qwen v2 · Original and FLUX; Qwen v2 · Recommended and the v1 test
  deliberately omit PanGen's extra instruction. The seam repair never erases that
  continuation. This is automatic, single and batch.
- For Qwen v2 · Recommended (the default), either leave the default alone or
  describe the whole picture in your own words. For Qwen v2 · Original,
  describe the background, for example "wooden dock, calm lake, green
  trees, overcast sky"; PanGen adds its edge-completion instruction.
- Qwen extends the whole scene on a flat `#808080` pad, 32px grid, about
  1.75 MP a stage (Safe about 1 MP), 25 steps a stage, CFG 1, no latent
  noise mask. **Staging is automatic and has no setting:** ausboss's v2
  LoRA was trained keeping 45-93% of the frame and says to extend at most
  about the picture's own size on one side, then run it again on the
  result. A photo already inside those rules is one pass, exactly as
  before. One outside them -- a 1440x1799 portrait covers only 22.6% of
  the ultrawide canvas -- is reached through the fewest nested stages
  that obey both rules (that one: two stages of about 47.5%), same prompt
  and sampler each time, known content and then the real photo composited
  back after every stage so a later stage cannot re-stretch what an
  earlier one finished. The status line says the coverage and stage count
  before it starts; expect about a pass a stage. The v2 Qwen sizes below are
  the final stage (v1 always uses the Safe column), and the sidecar records every stage behind it.
- **Three explicit Qwen routes on 16 GB.** **Qwen v2 · Recommended — staged whole-scene** (ausboss's prompt format) is the default after
  real-GPU hard tests and changes only the words:
  a blank or untouched PanGen background default sends ausboss's trigger
  alone, while your own prompt is outer-trimmed and otherwise sent
  verbatim after `Scene:` (a description of the whole picture best matches
  the training captions), with no PanGen edge-completion instruction or
  silent punctuation. **Qwen v2 · Original — staged whole-scene
  (v7)** is the manual fallback and keeps the exact development-v7/1.0
  Current prompt, geometry, stages, seam and workflow. **Qwen v1 · Big zoom-out (test) — older LoRA for very
  large extensions** uses the older 924-pair LoRA and ausboss's prompt
  format in one pass on the Safe canvas (about 1 MP; ultrawide 1920x544)
  for both Standard and Safe, so its generated area is softer and lower
  native resolution. The original photo is composited back through the
  same seam on every route. No route is silently substituted, and an
  out-of-memory Safe retry stays on the route you picked (v1, already on
  its Safe canvas, is not retried identically). If Qwen v2 · Recommended is
  unavailable, an installed FLUX model is the default; v1 becomes
  default only if it is the only usable wallpaper route. Required files
  are checked per route, so a missing v1 LoRA does not make v2 missing.
  A 1.0 window remembered on Current moves once to Qwen v2 · Recommended;
  later explicit model choices stay put, and History Rerun restores the
  exact internal route recorded for an old result. Progress, filenames,
  sidecars and History name the actual route, files, prompt sent, passes
  and native size.
- FLUX Fill expands one side at a time, 192px per pass, limited context,
  feathering 24, 28 steps, guidance 30. Slow on purpose, and large
  extensions can still band or repeat foreground objects.
- Portrait-to-ultrawide is the hardest case. **No local model can promise
  perfection**; judge every candidate at zoom.

Native generation is never dressed up as the final size:

| Frame | Final | Qwen std / Safe | FLUX 16 GB std / Safe | FLUX 8 GB std / Safe |
|---|---|---|---|---|
| iPhone | 1320x2860 | 896x1952 / 672x1472 | 1328x2864 / 960x2080 | 768x1664 / 576x1248 |
| iPad | 1320x1760 | 1152x1536 / 864x1152 | 1328x1760 / 1008x1344 | 960x1280 / 768x1024 |
| Ultrawide | 3754x1056 | 2496x704 / 1920x544 | 3760x1056 / 2560x720 | 2048x576 / 1536x432 |
| Mac | 3024x1964 | 1632x1056 / 1248x800 | 3024x1968 / 1760x1152 | 1360x880 / 1056x688 |
| 3840x2160 | 3840x2160 | 1760x992 / 1312x736 | 3840x2160 / 1920x1088 | 1456x816 / 1136x640 |
| 2560x1440 | 2560x1440 | 1760x992 / 1312x736 | 2560x1440 / 1792x1008 | 1456x816 / 1136x640 |
| 1920x1080 | 1920x1080 | 1760x992 / 1312x736 | 1920x1088 / 1280x720 | 1456x816 / 1136x640 |

FLUX 12 GB std / Safe: iPhone 896x1952 / 768x1664, iPad 1152x1536 /
960x1280, ultrawide 2496x704 / 2048x576, Mac 1632x1056 / 1360x880,
16:9 frames 1760x992 / 1456x816 (Q3_K_S, tiled VAE, CPU encoders).

FLUX canvases are multiples of 16, so full resolution rounds **up** and
trims only generated padding. A large FLUX total canvas is built from
limited context windows, so it means many passes rather than one huge
pass — and it can still be very slow or run out of VRAM, in which case the
default fallback retries once in Safe and labels it. **7680x2160 is never
generated directly**; the checkbox is a Lanczos final sizing with the real
photo composited back. Use the Upscale tool for a real AI upscale: a single
3754x1056 (or other smaller 32:9) frame already defaults there to exact
7680x2160, no Custom-width step.

## Cut out a logo, Paint area, Upscale, Remove background

**Cut out a logo (1.3).** Edit, then **Cut out a logo**: drop a
screenshot or photo of an existing logo, leave **Extra instructions
(optional)** blank if you like, and press Generate once. Stage 1 is the
picked model — Qwen (same position, same size, fidelity first, 40 steps)
or the official FLUX.2 Klein reference edit (centred, 4 steps) — with a
built-in extraction prompt (anything typed is added verbatim as extra
instructions), isolating only the complete main logo on one plain flat key
colour. The key colour is not blindly green — PanGen measures how much
saturated green, blue and magenta the source already contains (the same
thresholds the key-screen cleanup uses) and asks for whichever is least
present, so a green logo never gets a green screen. Stage 1 is sized back to the exact original
size; that opaque, untrimmed picture is kept beside the result as a
fallback, named for the model that made it on the card. Stage 2 removes
the background with the same shared cutout as Remove background: a
confident green/blue/magenta key screen is cleaned up properly first
(counters, glow and outline included); otherwise BiRefNet runs on CPU if
installed; if BiRefNet is missing, or installed but errors, the
solid-background flood fill runs instead and is labelled a fallback in
the result and sidecar — the route note says which before you press
Generate, and a missing pack never becomes a late failure. **Trim empty
transparent margins** is on by default: fully transparent margins come
off with 8px of transparent padding kept around every visible pixel,
clamped to the canvas; untick it to keep the original canvas. Candidates,
seed, resolution, cancel, batches (one image at a time), History with its
own **Cut out a logo** filter, Rerun (one candidate at that result's
recorded seed, like every rerun), Delete (final PNG, sidecar, history row
and intermediate together), batch ZIP and the chosen output folder all
work as usual, and the card shows the transparent result on a
checkerboard. Auto never routes here — an ordinary edit that mentions a
logo stays an ordinary edit. The honest caveat: either model redraws the whole
frame rather than cutting your pixels out, so this is not pixel-exact and
exact text, spelling, colours and fine detail can drift. Proofread the
result letter by letter at zoom. Raster PNG, never vector.

**Paint area (masked edit).** Brush, ellipse, and eraser over the image,
brush size, a feather slider (0-16px, default 4), undo, invert, and clear.
FLUX.1 Fill only — there is no verified Klein mask graph, so a Klein-only
install gets a clear error naming the FLUX Fill pack, never a silent
whole-frame Klein edit; if the Extend chooser sits on Qwen, the best
installed FLUX Fill is picked for you. Source and mask are pre-sized
identical on a 16px grid, capped at about **1.5 MP on 16 GB / 1.25 MP on
12 GB / 1.0 MP on 8 GB** (Safe 0.9 / 0.75 / 0.6 MP), the mask grows about 8 generation pixels and
is Gaussian-feathered, and the graph is this app's own FLUX Fill graph with
`LoadImageMask` (red channel), `DifferentialDiffusion`,
`InpaintModelConditioning` with `noise_mask=True`, guidance 30, 28 steps,
euler, CFG 1, tiled VAE on 8/12 GB. The **same feathered mask** composites
your original back, pixel-exact outside the transition, alpha included, at
the exact original size. Describe **what should be in the painted area**
("empty dock boards, calm lake behind"), not an instruction like "remove
the person". Candidates, seed, steps override, real sampler progress,
cancel, history, sidecar, and the compare slider all work. Text and faces
inside the mask can still come out wrong, and a huge mask with little
context is the hard case.

**Upscale.** ComfyUI core `UpscaleModelLoader` + `ImageUpscaleWithModel`,
plus an area `ImageScale` to the exact target under 4x. **Since 1.6.1, a
wallpaper PanGen made keeps full-resolution data** in local
`app-data/result-data` (native frame, any previous stage, and a copy of your
original photo; never leaving this PC), and upscaling that exact file renders
each layer from its real source — the subject is never stretched from the
shrunken copy in the finished file. A layer needing over 4x gets disclosed
cascaded model passes; very large passes are tiled; the final cap is **64 MP**
and large targets need substantial RAM. Renamed/copied/moved exact files still
match by ID, size and pixel hash; copies whose pixels changed (edits, resizes, JPEGs, most screenshots/clipboard),
pre-1.6.1 and foreign pictures use the finished pixels only, and the route
note says which. **One smaller 32:9 frame defaults to 7680x2160 exact**; 2x,
full 4x and custom width stay, batches default to 2x and each photo is checked
alone. **RealESRGAN x4plus** by default, **4x foolhardy Remacri** explicit and
non-commercial. Beyond the seam feather the original is pixel-exact direct
rendering; the feather is a blend and detail beyond the original is invented.
Transparency is Lanczos-sized and reattached, so semi-transparent edges can
halo slightly. Models shows the wallpaper-data total (several MB per Qwen
wallpaper, FLUX can be more; 2,000 can be many GB, potentially tens) and can
clear it. The output folder holds PNGs only; JSON sidecars live in app-data
(a batch ZIP includes them inside the ZIP), and PanGen's own old sidecars are
moved once with verified copies — foreign JSON is never touched.

**Remove background.** Two methods. **AI cutout:** BiRefNet-general-lite
ONNX on CPU in the app itself (no ComfyUI node, no VRAM), the author's
recipe — 1024x1024 squish, ImageNet normalisation, logits-or-matte by
range, matte sized back and multiplied into any existing alpha, original
RGB untouched. The session is cached, so a batch loads the 224 MB model
once. Hair on a large photo is softer than the photo, because the matte is
1024x1024. **Solid-background flood fill:** the first choice for a logo on
one flat colour, no model needed, only background connected to an edge
goes. A confident green, blue or magenta screen is spotted automatically
whichever method is picked and keyed properly instead — counters and
narrow gaps included, glow and colour spill cleaned off the edges without
eating a black outline or dulling the artwork; ordinary photos are not
hijacked, and artwork the same colour as the screen goes with it. Either
way: transparent PNG at the original size, checkerboard behind
the compare slider, history and sidecar as usual. One ONNX inference cannot
be interrupted halfway; Cancel lands before anything is saved.

Upscale and background removal have **no sampler steps**, so their progress
is phase and elapsed time with no invented percent or ETA. A batch bar
still moves for real, by finished photos.

## History, saved prompts, models, and wallpaper

Three quiet buttons above the workspace: **History**, **Saved prompts**,
**Models**.

**History** is recorded by the app itself the moment a result file lands
(not by the window), in `app-data/history.json` in the install folder —
latest 5,000, with file, your prompt and the exact prompt sent, prompt
route, output, actual model key/label/files, passes, PanGen version, seed,
timestamp, source name, and settings. Old entries still load. Cached
thumbnails are 160px or 900px in `app-data/thumbs/` (PNG when transparency
must be preserved, JPEG when opaque), never 5,000 full PNG decodes.
**Rerun / tweak** fills the prompt and settings back in (that result's
seed, one candidate), **Use as input** loads the result itself, and
**Wallpaper** sets it. Since 1.6.1 a wallpaper original **is** copied into
local app-data (never leaving this PC) so its upscale and Rerun can use the
real photo; other tools copy no original, so tweaking those means adding the
photo again. Clearing History is not a disk clear-out.
**Delete**, on a result card or in History, asks once and then removes the
history entry and the actual output PNG (with its sidecar, thumbnail and
transparent companion or Cut out a logo stage-1 intermediate); **Delete all**, in the
Results header, does the same for every result in the current output folder at
once — one confirmation naming the file count and the folder — and a file that
will not delete (locked, in use) keeps its card and History entry and is named
in the outcome line; **Remove record only** and **Clear history list**
keep the PNGs. Only safe output-folder PNG names can be deleted this way —
never inputs, models or anything outside `output/`.
Removing a record or clearing the list never deletes an output PNG. A
missing JSON file reads as empty; a corrupt one is first preserved beside
it as a content-hashed `.corrupt-*.bak` backup that later writes do not
overwrite. Output PNGs, sidecars and JSON writes are atomic, and new
sidecars/History entries carry PanGen 2.0.4; old entries keep their recorded version.

**Results pane restore (1.6.2):** opening PanGen puts the latest 60 finished
images back into the main results pane as working cards, built by the same
builder as session cards — transparent and batch results, recorded state and
custom output folders, Delete, 7680 upscale where it applies, and
before/after from the stored original for a wallpaper whose data is still
there. A heading note says what was restored; missing files are skipped (their
records stay), duplicates are never shown twice, deleted or removed cards are
not resurrected, one corrupt record cannot take the rest down, and loading is
asynchronous after the window is usable. History still has all 5,000 records.

**Plain backgrounds (1.6.2 check, widened in 1.6.3, method changed in
1.6.4, Qwen v2 wallpapers):** when the background beside every large
extension measures plain, the training prompt describes that plain
background from the first attempt, and a plain frame already inside the
45-93% training kept range (no side over 1.25x the photo) is generated in
one stage instead of compounding an invented band across stages.
Structured scenes keep the staged route exactly. The finished frame is
then measured as a backstop, and only a large generated side beside
a near-plain photo strip, soft, with repeated soft bands flags — counted
same-kind, as a strong pink-lavender-pink oscillation, as an edge-truncated
plateau repeated inside, or as one strong band with a perpendicular pane
shadow (1.6.2 counted only same-kind pairs and missed that shape on a real
retest). A flagged frame earns at
most two extra whole-candidate generative retries at deterministic seeds, the
least-banded is kept, progress discloses the retry, and `repetition_qc`
(including the plain measurement) is recorded in the sidecar and History.
Custom and Original words
are never rewritten, and the v1 test and FLUX are untouched. A check error
never fails a finished generation. Honest limits: this is not a general
vertical fix — vertical single-sided top extension remains harder (ausboss v2
had only 68 training pairs, direction counts undisclosed); soft sunset/cloud
strata may retry, grainy photos may not flag, and one band, anatomy or
busy-scene weirdness can be missed. A flagged photo can take up to three times
as long. The 1.6.4 method change is GPU-unproven until the plain
studio retest; no claim of perfect.

**Saved prompts** (`app-data/presets.json`) keep a name, the prompt, and
the full current settings. Saving the same name replaces it; Apply and
Delete are one click.

**Models** lists every pack file by file — Qwen 2.1 Outpaint (about
17.6 GB, five files including both LoRAs, 16 GB only), Qwen 2.1 Edit
(12GB) (the 17.29 GB base trio only, optional and unticked), FLUX.1 Fill Q6_K / Q8_0 / Q3_K_S plus the shared FLUX
text encoders and VAE, FLUX.2 Klein 4B Edit + Create (about 12.5 GB),
FLUX.2 Klein 9B Wallpaper (about 18.4 GB, 16 GB only — the fp8 model
from its official gated repo, so accept the FLUX Non-Commercial
License on that page first; the Qwen3 8B encoder and the FLUX.2 VAE
come from Comfy-Org's repackaging, and the VAE is the same file the
Klein 4B pack installs), Krea 2 Wallpaper (community outpaint LoRA)
(about 19.2 GB, 16 GB only — Krea 2 Turbo int8, its Qwen3-VL
encoder, its own Qwen Image VAE file, and the krea2-outpaint LoRA;
downloading it also installs the RealRebelAI outpaint node it runs
on),
**AI Upscale** (RealESRGAN + Remacri, about 134 MB, ComfyUI
`models/upscale_models/`), and **AI Background Removal**
(BiRefNet-general-lite, about 224 MB, ComfyUI
`models/background_removal/` so one catalog owns it, even though inference
runs in the app) —
with installed/partial/missing per file, sizes on disk, and licences.
Download uses the installer's exact URLs and destinations, up to 4 files
at once sharing 12 segmented connections, with **real byte progress** from
exact server sizes: partials (including Setup's segmented pieces, same
on-disk format) resume by HTTP Range, finished files skip only at
exact size, a too-big local file is reported and never deleted on a guess,
transient network failures retry from the byte on disk, and cancel keeps
partials. One pack at a time, so shared files never race. "Installed" in
the list means present and plausibly complete, so **Verify exact size /
resume** stays available for a large partial. Qwen, FLUX Fill, and AI
Upscale (because Remacri is non-commercial) need their licence box ticked
before anything downloads. A pack can also declare `pip_packages`:
AI Background Removal pip-installs the CPU `onnxruntime` into the app's
Python if it is missing (plain package names only, already-importable
packages left alone, a pip failure stops before the model download with
the real error). If the ComfyUI-GGUF node is
missing, a FLUX Fill download installs it first (the same zip and pip step
as Setup, guarded against zip path escapes and half-installed folders) and
then tells you to close and reopen PanGen (closing stops ComfyUI); a pip failure stops before the
15 GB, with the real error. **Remove pack** makes you type `REMOVE` (and
the backend requires explicit `confirm: true`), deletes only that pack's
catalog files under ComfyUI `models/`, keeps shared files another
installed pack still needs and names them, and never touches `output/` or
`app-data/`. The catalog is one dict (`MODEL_PACKS`), which is how the
upscale and background-removal packs arrived: one entry each, not new UI. This download is
one of the only times the app contacts the network, and only when you
press it; the other is the update check below.

**Set as wallpaper** uses Windows `SystemParametersInfoW`. That API is
unreliable with PNG, so a high-quality JPEG copy goes in
`app-data/current-wallpaper.jpg` (Windows transcodes wallpapers itself
anyway) and the original PNG is untouched. Your current Windows fit
setting and per-monitor setup are left alone — for an ultrawide across
stacked monitors, check Settings > Personalization > Background if the
crop looks wrong. Off Windows it is a clear no, not a crash.

## Progress, cancel, and the 0%-then-100% fix

Progress is real: candidates x passes x ComfyUI websocket sampler steps,
with percent, sampler step x/y, elapsed, and an ETA from measured step
intervals after a few real sampler steps (so one-pass Qwen gets an ETA
during the pass), falling back to finished-pass averages. If the live step
feed is unavailable, the app says so with the error and the bar moves per
pass. Cancel interrupts ComfyUI and keeps finished candidates.

The old "0% then 100%" Qwen run had a specific root cause: the websocket's
5-second **connect** timeout stayed on the socket for the whole
generation. Model loading outlasted it, the buffered reader timed out, and
it never delivered a later step. The handshake keeps its timeout;
generation now blocks properly. A fake-websocket regression test delays a
step message well past a 0.2-second connect timeout and asserts it arrives.

## Backend safeguards

Model chooser state now uses the same catalog minimum sizes and segmented
download state as Models, including shared files and Klein: a filename or
partial download is not "installed". Models also reports present bytes and
disk free/total, and a pack cannot be removed while generation or a model
download is running. ComfyUI cancel/timeout removes a pending prompt from
the queue or interrupts a running one; a completed job with no image fails
plainly at once. The generous limits are two hours for one pass and 45
minutes with no sampler/node/queue activity (a pending prompt is not
called inactive), so legitimate slow work is not killed lightly. Sampler
progress ignores other nodes' counters when the graph is known. Seed 0 is
real, manual seeds are range-checked, corrupt images and ComfyUI errors are
plain messages, 16-bit grayscale is scaled by value, extreme painted-mask
canvases are guarded, solid-background flood fill votes on the whole border
instead of trusting a subject in one corner, and background cancellation is
checked before saving. The loopback backend rejects foreign browser origins
and non-loopback hosts, serves only strict non-hidden output PNGs (no
traversal or symlinks), and `/health` reports version 2.0.3, build hash,
profile and startup/current config fingerprints.

## Licences

- FLUX.2 Klein 4B: Apache 2.0.
- Qwen 2.1 Outpaint: **Qwen Research License — non-commercial use only.**
- FLUX.1 Fill: FLUX.1-dev Non-Commercial License; the GGUF conversion does
  not remove those terms, and Setup asks you to accept them first:
  https://huggingface.co/black-forest-labs/FLUX.1-Fill-dev
- FLUX.2 Klein 9B: **FLUX Non-Commercial License — non-commercial use
  only.** The model repo is gated; accept the licence on its page
  first, and Setup asks the same before it downloads:
  https://huggingface.co/black-forest-labs/FLUX.2-klein-9B
  (the Qwen3 8B encoder and FLUX.2 VAE files are Comfy-Org
  repackagings of the same release.)
- Krea 2: **Krea Community License.** Setup asks you to accept the
  terms before the pack downloads:
  https://huggingface.co/krea/Krea-2-Turbo
  (the outpaint LoRA and its pipeline code are Apache-2.0,
  https://huggingface.co/yijunwang2/krea2-outpaint ; the ComfyUI
  nodes are MIT, https://github.com/RealRebelAI/ComfyUI-Rebels-Krea2-Outpaint .)
- RealESRGAN x4plus: BSD-3-Clause. 4x foolhardy Remacri:
  **CC BY-NC-SA 4.0 — non-commercial use only**, which is why the one AI
  Upscale pack has a licence box and RealESRGAN is the default.
- BiRefNet-general-lite: MIT.

## Troubleshooting

- **Out of VRAM:** use Safe, close games and other GPU apps, lower
  candidates to 1, and close and reopen PanGen after an OOM. On 8 GB, watch system
  RAM too; heavy disk swapping means close everything else.
- **A model is missing:** open **Models** in the app and download the pack
  there, or run `PanGen-Setup-2.0.4.exe` again and turn on the exact
  toggle the error names. Either way partials resume and finished files
  are skipped at exact size. If a newly downloaded model does not appear
  in the chooser, close and reopen PanGen; a newly installed
  ComfyUI-GGUF node always needs that.
- **Could not reach ComfyUI:** start PanGen again and wait for
  ComfyUI to finish loading. Update the Nvidia driver if ComfyUI will not
  start at all.
- **Edit drifted or misspelled something:** that is the model regenerating
  the frame. Try another seed, a plainer instruction, or more candidates,
  and proofread text letter by letter.
- **Paint area says no FLUX Fill:** Klein and Qwen cannot do a painted
  mask here. Download the exact FLUX.1 Fill pack the error names in Models.
  A bad seam usually wants a slightly bigger mask, more feather, another
  seed, or a prompt describing the area's contents rather than an
  instruction.
- **Upscale refused the size:** over 4x, over 64 MP final, or over 160 MP
  native. Pick 4x or a smaller width, or upscale the result again.
- **Cutout edges look soft or wrong:** the AI matte is 1024x1024. A logo on
  one flat colour is usually cleaner with the solid-background flood fill.
  If `onnxruntime` is missing, download AI Background Removal in Models and
  it pip-installs the CPU package.
- **Seam or invented objects in Extend:** another seed, a shorter
  background-only prompt, Qwen instead of FLUX strips on 16 GB, or Safe
  versus Standard. Judge at zoom.
- **Batch stopped or the window closed:** reopen PanGen. The
  saved queue restores itself with your prompt and settings, finished
  photos are skipped, and **Retry failed** reruns only the failures. If
  the app said the queue could not be saved to `app-data/`, everything
  finished is still in the output folder with sidecars; add the folder
  again and remove the done photos.
- **Updates and old backends:** closing PanGen stops everything, Setup
  stops this folder's old backend, and the launcher checks the backend
  build and restarts a stale one it can prove is PanGen's. Only if a
  process on PanGen's port cannot be proven to be PanGen's will it say so
  and leave it alone — **Stop PanGen.bat** is the rescue then. Models and
  output are kept.

## What was tested

Unit tests on a Linux VM cover no-crop geometry and exact original-photo
composites for every preset, expansion strips, Qwen's core-node graph,
32px grid and staged geometry (table, sweep, one-stage regression, and a
fake ComfyUI that erases known content between stages), the official
Klein edit graph node for node, routing table and
errors, create native/final mapping, edit/create workers against a fake
ComfyUI (exact final sizes, actual native size, OOM retry, transparency),
missing-model toggle names, real step ETA, the websocket timeout
regression, batch filename sanitising/uniqueness, and zip safety (only
listed output PNGs plus sidecars; traversal refused), history/presets
(missing and corrupt files, field whitelist, cap, dedupe, deletion never
touching outputs, cached thumbnails, a worker recording history
server-side), the model manager against a fake ComfyUI folder and a local
Range-capable HTTP server (catalog versus installer URLs, installed/
partial/missing, licence and profile gates, resume from a partial,
exact-size skip with no GET, too-big refusal, parallel pack progress and
hardlink, typed-confirmation removal keeping shared files and outputs,
ComfyUI-GGUF zip install), the Windows wallpaper guard off Windows,
the history/presets/models/wallpaper endpoints over real HTTP, the masked
edit graph node for node with mask caps, grow/feather, and a pixel-exact
composite outside the transition, upscale graph/target math/caps and
alpha reattach, BiRefNet preprocessing and matte handling against a fake
ONNX session (logits and already-sigmoid), the guarded pip step, tool
workers against fakes (indeterminate progress with no percent, history,
sidecars, no invented seed), and tool routing/settings-whitelist checks.
The local backend is smoke-tested over real HTTP, including that its root
address answers JSON rather than a page and that `/ui-info` gives the
native window the profile, model chooser, preset sizes and create plans.

PanGen tests also cover all three Qwen route contracts and workflow JSON, portrait/landscape/square geometry across presets, partial/shared model state, ComfyUI queue/timeout fakes, 5,000-row/corrupt History, HTTP origin/output/thumbnail guards, seeds, flood fill, mask guards, atomic writes and 16-bit grayscale. Cut out a logo tests cover key-colour choice, the optional prompt, explicit-only routing, key cleanup with counters, fake BiRefNet, missing/erroring BiRefNet flood fallback, trim keeping every visible pixel, cancel between stages, attempts/seeds/OOM retry, validation before Klein, batch failure isolation, custom folder/History/ZIP/Delete, intermediate naming, and presets/settings. Qwen v2's quality evidence is the real-GPU 1.0 hard tests that promoted it; Updater tests cover numeric version comparison (1.10 over 1.9), draft/prerelease/malformed releases, missing Setup or digest, redirect hosts, size and SHA-256 refusal, skip/settings, notes excerpts and the update command line against an in-process fake — no test release was published. 1.5 itself (including a real update handoff, Cut out a logo on a real 12 GB 3060) and the v1 route still need their own real Windows/GPU check.

Not yet verified on Windows: the native window itself (built on Linux,
never run on a real PC yet) — its layout at real display scaling, the
compare slider's and mask editor's feel, drag and drop and paste, batch
queue save/restore from `app-data/` including a 50-photo queue, single
instance and window focus, the splash starting ComfyUI and the backend
from cold — an actual multi-GB Hugging Face download and pip install of
ComfyUI-GGUF requirements, `SystemParametersInfoW` setting a real desktop
wallpaper, a FLUX Fill masked edit or an
UpscaleModelLoader pass on a GPU, and the real BiRefNet ONNX model through
onnxruntime (preprocessing, matte, and workers are tested with a fake
session; model load, speed, and cutout quality are not).

**GPU reality check, 2026-12-14:** Q8_0 was still on pass 1 of 16 after 300
seconds on a 16 GB card. FLUX strips then banded badly on a
portrait-to-ultrawide dock photo, while Qwen 2.1 Outpaint did the same
photo in one coherent whole-scene pass — so Qwen is the 16 GB default
whenever installed. The Klein edit graph, new desktop frames, batch queue,
and websocket fix are unit/smoke-tested, **not yet GPU-verified** in this
app; the first real run of each is the test. Same for Paint area, Upscale,
and Remove background, added 2026-12-14 from verified primary sources.

## Sources

- ComfyUI: https://github.com/Comfy-Org/ComfyUI
- FLUX.2 Klein: https://docs.comfy.org/tutorials/flux/flux-2-klein ,
  https://huggingface.co/black-forest-labs/FLUX.2-klein-4B
- Qwen outpaint: https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA ,
  https://docs.comfy.org/tutorials/image/qwen/qwen-image-2-1
- FLUX.1 Fill: https://docs.comfy.org/tutorials/flux/flux-1-fill-dev ,
  https://huggingface.co/black-forest-labs/FLUX.1-Fill-dev ,
  https://github.com/city96/ComfyUI-GGUF
- RealESRGAN: https://github.com/xinntao/Real-ESRGAN ; Remacri:
  https://huggingface.co/FacehugmanIII/4x_foolhardy_Remacri
- BiRefNet-general-lite ONNX: https://github.com/danielgatis/rembg
