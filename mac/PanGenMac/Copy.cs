using PanGenMac.Core;

namespace PanGenMac;

public static class Copy
{
    public const string DropTitle = "Drop an image or a whole folder here";
    public static string Subtitle => $"{PanGenVersion.Version}  ·  Local image studio  ·  nothing is uploaded";

    public static string About => $"""
        PanGen for Mac — Version {PanGenVersion.Version}

        {PanGenVersion.Untested}. This {PanGenVersion.Version} build itself has not been tested on real Mac hardware — an earlier beta may have run on a Mac, but this build's launch, Gatekeeper behaviour, engine start, model load, 16 GB memory fit, speed and seam quality are unproven until a real Mac says otherwise. The logs exist so the first real run can report exactly what happened.

        New in 2.0: the D2 top-toolbar layout shared with Windows — Wallpaper / Edit / Create / Upscale tabs, a dense controls row with an honest Best quality switch, and a full-width results grid, newest first. The latest finished images restore into the grid on relaunch, favorites stick, and clicking a result opens an inspector with Open, Reveal in Finder, Favorite, Upscale 2x (Lanczos) and Delete. Drop photos anywhere on the window, paste them with Cmd+V, and press Space to peek at the selected result.

        A panhead2016 production, from the highly serious research division of Panhead Industries. Local, private, and slightly over-engineered: your photos never leave this Mac, the cloud gets no snacks, and the skillet never leaves the logo.

        Built late at night, as is tradition. The skillet has seen things. The skillet has been asked about sentience and has declined to comment, which the research division considers a strong result. No GPUs were consulted about their feelings; on a Mac the memory is unified, so at least everyone is tired together.

        © Panhead Industries. All rights reserved, and several lefts too.

        No account, no telemetry. PanGen checks GitHub once on launch for a newer Mac beta only (mac-v* pre-releases — never the Windows release; turn it off in Settings), and otherwise the only network traffic is the downloads you press in Models (the pinned mlx-serve engine and the models you choose), straight from GitHub and Hugging Face. An update ZIP is verified by exact size and SHA-256 before PanGen.app is replaced in place; models, output, History and settings are never touched by an update.

        The serious bit — third-party models and software stay their owners', under their own licences. panhead2016 does not own them, Panhead Industries does not own them, and the skillet has been formally advised not to claim otherwise:

        • Qwen-Image 2.1 and the ausboss Outpaint LoRA v2 — Qwen Research License, non-commercial use only (research or evaluation). Downloaded separately after you accept it; never bundled. The 4-bit pack's card says Apache-2.0, but the pack's own LICENSE and the official Qwen repository say Qwen Research, and PanGen follows the actual licence.
        • FLUX.2 Klein 4B (Runpod MLX 4-bit pack) — Apache-2.0.
        • mlx-serve {PanGenVersion.EngineVersion} — MIT, with third-party Apache-2.0, BSD-3-Clause and MIT components; its LICENSE, LICENSE-APACHE-2.0 and NOTICE files are kept with the downloaded engine.
        • .NET, Avalonia, SkiaSharp and HarfBuzz — under their own open-source licences (MIT and friends), shipped inside the app.

        PanGen's own code carries no invented licence file in this beta.
        """;

    public static string Help => $"""
        Help & limits — PanGen for Mac {PanGenVersion.Version}

        {PanGenVersion.Untested}. This {PanGenVersion.Version} build itself has not been tested on real Mac hardware. It needs Apple Silicon and macOS 26.2 or later (the mlx-serve engine's requirement), is designed for 16 GB unified memory, and downloads its engine and models on first run. If something fails, the error on screen is the real error, and Models has Open logs / Copy diagnostics — those logs are what to send back.

        THE LAYOUT
        Task tabs across the top: Wallpaper, Edit, Create, Upscale. History, Models, Settings and More (Help & limits, About) sit on the right. Prompt, attempts, seed, prompt route and the exact-7680 option live under More options. Below the controls is the results grid, newest first, with a Favorites filter and the output folder controls. There is no search bar; favorites and newest-first are the organisation, and that is plenty.

        Results restore on relaunch: the latest 60 finished images that still exist come back as tiles. While a job runs, a progress tile sits at the front of the grid; finished images land at the front with a NEW badge for the session, plus a toast saying where they were saved. Click a tile for the inspector (bigger preview, dimensions, task, prompt, Open, Reveal in Finder, Favorite, Upscale 2x Lanczos, Delete); right-click a tile for the same actions; Space toggles the inspector for the selected tile. Favorites are remembered in favorites.json in PanGen's app-data folder. Drop an image or a whole folder anywhere on the window, or paste with Cmd+V.

        BEST QUALITY
        One checkbox, grouped with Generate, and it means something different per task — the label says which. Wallpaper: on is Standard, about 1 MP a stage; off is Safe, about 0.6 MP a stage and less memory. Edit/Create: on is Qwen best; off is Klein fast. If Best quality is on and the Qwen pack is not downloaded, PanGen refuses plainly and points at Models — it never silently substitutes Klein. If it is off and Klein is missing, same deal in the other direction. Upscale has no Best quality switch, because Lanczos is Lanczos.

        MAKE WALLPAPER
        The whole photo goes on a plain background (flat gray; vertical frames use the plain-background vertical method) and Qwen-Image 2.1 with the ausboss outpaint LoRA generates the scene onward. The photo is never cropped, there are no blur/colour fills and no cutout-on-backdrop, and the original photo is composited back over its exact rectangle with the full seam treatment (tone fit, gain map, boundary correction and line repair, subject-protected feather, texture match). If the redraw does not correspond to the photo, PanGen refuses the blend and hard-pastes the real photo instead of wrecking it.

        Sizes, honestly: the engine conditions Qwen references at about 1024x1024, so each stage generates at about 1 MP (Best quality on) or about 0.6 MP (off), then the frame is sized up to the final file with Lanczos and the real photo composited back. The screen always says native and final sizes. There is no 1.75 MP toggle. 7680x2160, when offered, is sized up — not native generation, not an AI upscale. Shape outputs (Square/Landscape/Portrait) are final = native.

        Staging is automatic: extreme frames are extended in stages inside the model's training range (at least 45% known, at most the picture's own size a side), and a stage is a full pass. Minutes a pass is normal on 16 GB; no speed is promised. A portrait stretched to ultrawide is the hardest case, and no local model promises a perfect result every time.

        Training prompt is the default. Blank, or the untouched prefill, sends the LoRA's trigger alone. Your own words go verbatim after "Scene:" — a description of the whole picture fits the training captions best. Original prompt is the older wording with the edge-completion paragraph, kept as a manual fallback.

        Engine deviations from Windows: mlx-serve has no sampler, scheduler or denoise settings (fixed FlowMatchEuler; edit starts from noise with clean reference conditioning), references are about 1 MP instead of same-canvas, and the weights are 4-bit. The same seed will not reproduce a Windows image. If a Standard pass runs out of memory, that photo is retried once in Safe and labelled with the size actually generated.

        EDIT IMAGE / CREATE IMAGE
        Best quality on: Qwen-Image 2.1 does the edit or the text-to-image — no ausboss LoRA (that LoRA is wallpaper-only), your prompt sent verbatim, 25 steps. Best quality off: FLUX.2 Klein 4B, 4 steps, fast, optional download. Either way there is no mask painting, no inpainting and no background-removal endpoint in this engine, so PanGen does not pretend otherwise: the whole frame is regenerated, untouched areas are not pixel-preserved, and sizes stay around 1 MP native (Klein caps at 1536 a side). Qwen Edit/Create in this build is untested on a real Mac, like everything else here.

        UPSCALE
        Plain high-quality Lanczos resize, labelled as exactly that, including the inspector's Upscale 2x button. mlx-serve has no AI upscale endpoint (no Remacri), and PanGen does not fake one. This is the biggest Mac-vs-Windows gap and it is not hidden.

        NOT IN THIS BETA (MAC VS WINDOWS, PLAINLY)
        No AI upscale (Lanczos only). No masks, no Fill, no Paint. No Cut out a logo, no Remove background. ZIP only — no DMG, no notarization, so Gatekeeper will have opinions on first launch (the in-app updater removes the quarantine flag from its own digest-verified bundle only). Stages generate at about 1 MP and weights are 4-bit.

        BATCH, OUTPUT, HISTORY
        Drop a folder and photos run one at a time in queue order. One bad photo is named and skipped; the batch continues, and Retry failed re-runs just the failures. Pause waits between photos (the pass already generating finishes). The queue restores after quitting — paths only, originals are never copied. Cancel keeps finished files. Everything out is PNG, with a .json sidecar saying what actually ran. History can rerun a job's settings (add the original photo again — History never copies it) and delete entries, with or without the file.

        The output folder button over the results grid (and Settings) shows where new images go. Changing it never moves or deletes old images. If a saved custom folder goes missing (a disconnected drive), PanGen refuses to recreate it or write anywhere else until you change it or reset. History remembers which folder each result is really in; the original photo is never copied anywhere, only its name.

        DOWNLOADS
        Engine about 98 MB. Qwen 11.21 GB — yes, that big — plus the 159 MB outpaint LoRA, behind the Qwen Research License checkbox. Qwen covers Wallpaper and Best-quality Edit/Create. Klein 4.62 GB, optional, for fast Edit/Create. Downloads run in 64 MiB segments over up to 12 connections (a single stream is throttled hard), resume from the bytes on disk — including a partial an older single-stream beta started, which is kept as the prefix and never fetched again — show real speed and ETA, and are checksum-verified before anything is installed. Models live in Application Support and are not re-downloaded on relaunch.

        PROGRESS
        Real steps from the engine only, no invented percentages. When a job fails, is cancelled or stops, the bar stops with it and the real message stays on screen.

        Closing PanGen stops the engine process it started.
        """;
}
