using PanGenMac.Core;

namespace PanGenMac;

public static class Copy
{
    public const string DropTitle = "Drop an image or a whole folder here";
    public static string Subtitle => $"{PanGenVersion.Version}  ·  Local image studio  ·  nothing is uploaded";

    public static string About => $"""
        PanGen for Mac — Version {PanGenVersion.Version}

        {PanGenVersion.Untested}. This {PanGenVersion.Version} build itself has not been tested on real Mac hardware — an earlier beta may have run on a Mac, but this build's launch, Gatekeeper behaviour, engine start, model load, 16 GB memory fit, speed and seam quality are unproven until a real Mac says otherwise. The logs exist so the first real run can report exactly what happened.

        New in 2.0-beta.3: the final Windows 2.0 face, ported properly — a left control panel with the results on the right, cast iron and amber, no purple. Every result tile carries its own buttons (Upscale, Before/after when there is a before, Open folder, Save a copy, Use as next input, plus a ··· menu with the rest), clicking a picture opens it full-size with its details underneath, and a green Complete! banner plus the steak-sizzle sound (Settings can turn the sound off) announce a finished job over Results. There is no inspector and no right-click menu, and no separate quality switch — the Model dropdown in Options is the only model choice, same as Windows. The latest finished images restore into the grid on relaunch and favorites stick. Drop photos anywhere on the window, or paste them with Cmd+V.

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
        Task tabs across the top: Wallpaper, Edit, Create, Upscale. The Output folder button sits on the right of the toolbar, with History, Models, Settings and More (Help & limits, About). Everything you set lives in the left panel — your image, the size, the prompt, and Options (Attempts, Seed, Model, and per-task extras) — with Generate at the bottom of the panel. Results fill the right, newest first, with a Favorites filter. There is no search bar; favorites and newest-first are the organisation, and that is plenty.

        Results restore on relaunch: the latest 60 finished images that still exist come back as tiles. While a job runs, a progress tile sits at the front of the grid; finished images land at the front with a NEW badge for the session, a green Complete! banner over Results, and the steak sizzle (turn it off in Settings). Every tile carries its own buttons — Upscale, Before/after (when there is a before), Open folder, Save a copy, Use as next input — and a ··· menu with Make another size, Edit this, Favorite, Set as wallpaper, Copy image, Details and Delete. Click a tile's picture (or press Space) for the full-size view with the details underneath. There is no inspector and no right-click menu; the tile is the controls. Favorites are remembered in favorites.json in PanGen's app-data folder. Drop an image or a whole folder anywhere on the window, or paste with Cmd+V.

        THE MODEL DROPDOWN
        Options holds one Model dropdown, and it is the only model choice — there is no separate quality switch to disagree with it. Wallpaper always runs Qwen v2, and the dropdown says so; its Standard/Safe canvas choice sits beside it as Canvas, because that is a size, not a model. Edit/Create: Qwen is best, Klein (fast) is the quick one. If the model you picked is not downloaded, PanGen refuses plainly and points at Models — it never silently substitutes the other one. Upscale has no model at all, because Lanczos is Lanczos.

        MAKE WALLPAPER
        The whole photo goes on a plain background (flat gray; vertical frames use the plain-background vertical method) and Qwen-Image 2.1 with the ausboss outpaint LoRA generates the scene onward. The photo is never cropped, there are no blur/colour fills and no cutout-on-backdrop, and the original photo is composited back over its exact rectangle with the full seam treatment (tone fit, gain map, boundary correction and line repair, subject-protected feather, texture match). If the redraw does not correspond to the photo, PanGen refuses the blend and hard-pastes the real photo instead of wrecking it.

        Sizes, honestly: the engine conditions Qwen references at about 1024x1024, so each stage generates at about 1 MP (Canvas: Standard) or about 0.6 MP (Canvas: Safe), then the frame is sized up to the final file with Lanczos and the real photo composited back. The screen always says native and final sizes. There is no 1.75 MP toggle. 7680x2160, when offered, is sized up — not native generation, not an AI upscale. Shape outputs (Square/Landscape/Portrait) are final = native.

        Staging is automatic: extreme frames are extended in stages inside the model's training range (at least 45% known, at most the picture's own size a side), and a stage is a full pass. Minutes a pass is normal on 16 GB; no speed is promised. A portrait stretched to ultrawide is the hardest case, and no local model promises a perfect result every time.

        Training prompt is the default. Blank, or the untouched prefill, sends the LoRA's trigger alone. Your own words go verbatim after "Scene:" — a description of the whole picture fits the training captions best. Original prompt is the older wording with the edge-completion paragraph, kept as a manual fallback.

        Engine deviations from Windows: mlx-serve has no sampler, scheduler or denoise settings (fixed FlowMatchEuler; edit starts from noise with clean reference conditioning), references are about 1 MP instead of same-canvas, and the weights are 4-bit. The same seed will not reproduce a Windows image. If a Standard pass runs out of memory, that photo is retried once in Safe and labelled with the size actually generated.

        EDIT IMAGE / CREATE IMAGE
        Model on Qwen: Qwen-Image 2.1 does the edit or the text-to-image — no ausboss LoRA (that LoRA is wallpaper-only), your prompt sent verbatim, 25 steps. Model on Klein (fast): FLUX.2 Klein 4B, 4 steps, fast, optional download. Either way there is no mask painting, no inpainting and no background-removal endpoint in this engine, so PanGen does not pretend otherwise: the whole frame is regenerated, untouched areas are not pixel-preserved, and sizes stay around 1 MP native (Klein caps at 1536 a side). Qwen Edit/Create in this build is untested on a real Mac, like everything else here.

        UPSCALE
        Plain high-quality Lanczos resize, labelled as exactly that, including each tile's Upscale button (2x, 3x or 4x). mlx-serve has no AI upscale endpoint (no Remacri), and PanGen does not fake one. This is the biggest Mac-vs-Windows gap and it is not hidden.

        NOT IN THIS BETA (MAC VS WINDOWS, PLAINLY)
        No AI upscale (Lanczos only). No masks, no Fill, no Paint. No Cut out a logo, no Remove background. ZIP only — no DMG, no notarization, so Gatekeeper will have opinions on first launch (the in-app updater removes the quarantine flag from its own digest-verified bundle only). Stages generate at about 1 MP and weights are 4-bit.

        BATCH, OUTPUT, HISTORY
        Drop a folder and photos run one at a time in queue order. One bad photo is named and skipped; the batch continues, and Retry failed re-runs just the failures. Pause waits between photos (the pass already generating finishes). The queue restores after quitting — paths only, originals are never copied. Cancel keeps finished files. Everything out is PNG, with a .json sidecar saying what actually ran. History can rerun a job's settings (add the original photo again — History never copies it) and delete entries, with or without the file.

        The Output folder button in the toolbar (and Settings) shows where new images go. Changing it never moves or deletes old images. If a saved custom folder goes missing (a disconnected drive), PanGen refuses to recreate it or write anywhere else until you change it or reset. History remembers which folder each result is really in; the original photo is never copied anywhere, only its name.

        DOWNLOADS
        Engine about 98 MB. Qwen 11.21 GB — yes, that big — plus the 159 MB outpaint LoRA, behind the Qwen Research License checkbox. Qwen covers Wallpaper and Qwen Edit/Create. Klein 4.62 GB, optional, for fast Edit/Create. Downloads run in 64 MiB segments over up to 12 connections (a single stream is throttled hard), resume from the bytes on disk — including a partial an older single-stream beta started, which is kept as the prefix and never fetched again — show real speed and ETA, and are checksum-verified before anything is installed. Models live in Application Support and are not re-downloaded on relaunch.

        PROGRESS
        Real steps from the engine only, no invented percentages. When a job fails, is cancelled or stops, the bar stops with it and the real message stays on screen.

        Closing PanGen stops the engine process it started.
        """;
}
