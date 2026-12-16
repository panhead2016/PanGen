using PanGenMac.Core;

namespace PanGenMac;

public static class Copy
{
    public const string DropTitle = "Drop an image or a whole folder here";
    public static string Subtitle => $"{PanGenVersion.Version}  ·  Local image studio  ·  nothing is uploaded";

    public static string About => $"""
        PanGen for Mac — Version {PanGenVersion.Version}

        {PanGenVersion.Untested}. This beta was cross-built on Linux and has never run on a Mac. Launch, Gatekeeper, engine start, model load, 16 GB memory fit, speed and seam quality are all unproven until a real Mac says otherwise. The logs exist so the first real run can report exactly what happened.

        A panhead2016 production, from the highly serious research division of Panhead Industries. Local, private, and slightly over-engineered: your photos never leave this Mac, the cloud gets no snacks, and the skillet never leaves the logo.

        Built late at night, as is tradition. The skillet has seen things. The skillet has been asked about sentience and has declined to comment, which the research division considers a strong result. No GPUs were consulted about their feelings; on a Mac the memory is unified, so at least everyone is tired together.

        © Panhead Industries. All rights reserved, and several lefts too.

        No account, no telemetry, no updater in this beta: PanGen never checks for updates and never phones home. The only network traffic is the downloads you press in Setup (the pinned mlx-serve engine and the models you choose), straight from GitHub and Hugging Face.

        The serious bit — third-party models and software stay their owners', under their own licences. panhead2016 does not own them, Panhead Industries does not own them, and the skillet has been formally advised not to claim otherwise:

        • Qwen-Image 2.1 and the ausboss Outpaint LoRA v2 — Qwen Research License, non-commercial use only (research or evaluation). Downloaded separately after you accept it; never bundled. The 4-bit pack's card says Apache-2.0, but the pack's own LICENSE and the official Qwen repository say Qwen Research, and PanGen follows the actual licence.
        • FLUX.2 Klein 4B (Runpod MLX 4-bit pack) — Apache-2.0.
        • mlx-serve {PanGenVersion.EngineVersion} — MIT, with third-party Apache-2.0, BSD-3-Clause and MIT components; its LICENSE, LICENSE-APACHE-2.0 and NOTICE files are kept with the downloaded engine.
        • .NET, Avalonia, SkiaSharp and HarfBuzz — under their own open-source licences (MIT and friends), shipped inside the app.

        PanGen's own code carries no invented licence file in this beta.
        """;

    public static string Help => $"""
        Help & limits — PanGen for Mac {PanGenVersion.Version}

        {PanGenVersion.Untested}. Nobody has run this build on a Mac yet. It needs Apple Silicon and macOS 26.2 or later (the mlx-serve engine's requirement), is designed for 16 GB unified memory, and downloads its engine and models on first run. If something fails, the error on screen is the real error, and Setup has an Open logs / Copy diagnostics button — those logs are what to send back.

        MAKE WALLPAPER
        The whole photo goes on flat gray and Qwen-Image 2.1 with the ausboss outpaint LoRA generates the scene onward. The photo is never cropped, there are no blur/colour fills and no cutout-on-backdrop, and the original photo is composited back over its exact rectangle with the full seam treatment (tone fit, gain map, boundary correction and line repair, subject-protected feather, texture match). If the redraw does not correspond to the photo, PanGen refuses the blend and hard-pastes the real photo instead of wrecking it.

        Sizes, honestly: the engine conditions Qwen references at about 1024x1024, so each stage generates at about 1 MP (Standard) or about 0.6 MP (Safe), then the frame is sized up to the final file with Lanczos and the real photo composited back. The screen always says native and final sizes. There is no 1.75 MP toggle in this beta. 7680x2160, when offered, is sized up — not native generation, not an AI upscale. Shape outputs (Square/Landscape/Portrait) are final = native.

        Staging is automatic: extreme frames are extended in stages inside the model's training range (at least 45% known, at most the picture's own size a side), and a stage is a full pass. Minutes a pass is normal on 16 GB; no speed is promised. A portrait stretched to ultrawide is the hardest case, and no local model promises a perfect result every time.

        Training prompt is the default. Blank, or the untouched prefill, sends the LoRA's trigger alone. Your own words go verbatim after "Scene:" — a description of the whole picture fits the training captions best. Original prompt is the older wording with the edge-completion paragraph, kept as a manual fallback.

        Engine deviations from Windows: mlx-serve has no sampler, scheduler or denoise settings (fixed FlowMatchEuler; edit starts from noise with clean reference conditioning), references are about 1 MP instead of same-canvas, and the weights are 4-bit. The same seed will not reproduce a Windows image. If a Standard pass runs out of memory, that photo is retried once in Safe and labelled with the size actually generated.

        EDIT IMAGE / CREATE IMAGE
        FLUX.2 Klein 4B, optional download. Edit is instruction-only: this engine has no mask painting, no inpainting and no background-removal endpoint, so PanGen does not pretend otherwise. The whole frame is regenerated, so untouched areas are not pixel-preserved, and sizes cap at 1536 a side / about 1 MP. If Klein is not downloaded, the task says so instead of crashing.

        RESIZE
        Plain high-quality Lanczos resize, labelled as exactly that. mlx-serve has no AI upscale endpoint (no Remacri), and PanGen does not fake one.

        NOT IN THIS BETA
        Mask/Fill repair, AI upscale, logo cutout cleanup, an updater, and queue restore after quitting (the queue lives in memory; finished files are already saved). No DMG either — ZIP only.

        BATCH, OUTPUT, HISTORY
        Drop a folder and photos run one at a time in queue order. One bad photo is named and skipped; the batch continues. Cancel keeps finished files. Originals are never touched. Everything out is PNG, with a .json sidecar saying what actually ran.

        The output folder strip at the top shows where new images go. Changing it never moves or deletes old images. If a saved custom folder goes missing (a disconnected drive), PanGen refuses to recreate it or write anywhere else until you change it or reset. History remembers which folder each result is really in; the original photo is never copied anywhere, only its name.

        DOWNLOADS
        Engine about 98 MB. Qwen 11.21 GB — yes, that big — plus the 159 MB outpaint LoRA, behind the Qwen Research License checkbox. Klein 4.62 GB, optional. Downloads resume from the bytes on disk, show real speed, and are checksum-verified before anything is installed. This beta downloads on one connection, so the big model takes a while. Models live in Application Support and are not re-downloaded on relaunch.

        PROGRESS
        Real steps from the engine only, no invented percentages. When a job fails, is cancelled or stops, the bar stops with it and the real message stays on screen.

        Closing PanGen stops the engine process it started.
        """;
}
