using PanGenMac.Core;

namespace PanGenMac;

public sealed record JobSettings(
    string Task, string PresetKey, string Mode, string PromptRoute, string Prompt,
    long Seed, int Attempts, bool Exact7680, Size2 CreateSize, int ResizeScale,
    string Model)
{
    /// The Model dropdown is the only model choice (2.0: no Best quality
    /// toggle). "qwen" is Qwen best; "klein" is Klein fast. Wallpaper
    /// always runs Qwen; its Standard/Safe canvas is Mode, not a model.
    public bool Qwen => Model != "klein";
}

/// Edit/Create request shape, factored out so tests can pin it without an
/// engine. The Qwen choice routes to Qwen-Image 2.1 WITHOUT the ausboss LoRA
/// (no lora_paths/lora_scales at all), prompt verbatim trimmed, 25 steps,
/// guidance 1.0; edit sends mode "edit" with the image, create sends no
/// image and no mode. The Klein choice is the existing Klein request
/// exactly (4 steps). The caller owns model choice and size.
public static class EditCreateRequests
{
    public static Dictionary<string, object?> Build(bool bestQuality, string modelId,
        string prompt, long seed, Size2 size, string? imageBase64)
    {
        var request = new Dictionary<string, object?>
        {
            ["model"] = modelId,
            ["prompt"] = prompt.Trim(),
            ["size"] = $"{size.W}x{size.H}",
            ["steps"] = bestQuality ? 25 : 4,
            ["seed"] = seed,
            ["guidance_scale"] = 1.0,
        };
        if (imageBase64 is not null)
        {
            request["mode"] = "edit";
            request["image"] = imageBase64;
            if (bestQuality) request["ref_resolution"] = 1024;
        }
        return request;
    }
}

/// Saved file names, plain failure messages, and the input files that
/// failed (so the UI can offer retry-failed without parsing messages).
public sealed record JobOutcome(List<string> Saved, List<string> Failures, bool Cancelled,
    List<string>? FailedFiles = null);

/// Generation orchestration: staged Qwen outpaint with the original
/// composited back, Klein edit/create, plain Lanczos resize. One photo at a
/// time; one bad photo never kills the batch; finished files are recorded
/// immediately.
public sealed class Jobs(Engine engine)
{
    private readonly HashSet<string> _reserved = new();
    private readonly HistoryStore _history = new();

    public Action<string>? Status;
    public ProgressTracker? Tracker { get; private set; }
    public Action? ProgressChanged;

    /// Pause gate: while true, the batch waits between photos/attempts
    /// (a pass already generating finishes; cancel still works at once).
    public volatile bool Paused;

    private async Task WaitIfPaused(CancellationToken ct)
    {
        while (Paused)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(200, ct);
        }
    }

    private void Say(string s) { Tracker?.SetPhase(s); Status?.Invoke(s); ProgressChanged?.Invoke(); }

    private void Step(string prefix, string stage, int step, int total)
    {
        Tracker?.ReportStep($"{prefix} — {stage}", step, total);
        Status?.Invoke(total > 0 ? $"{prefix} — {stage}, step {step} of {total}" : $"{prefix} — {stage}");
        ProgressChanged?.Invoke();
    }

    public int PlannedPasses(IReadOnlyList<string> files, JobSettings s)
    {
        if (s.Task == "create") return s.Attempts;
        if (s.Task != "wallpaper") return Math.Max(1, files.Count) * (s.Task == "resize" ? 1 : s.Attempts);
        var preset = Presets.ByKey(s.PresetKey);
        var frame = Presets.Canvas(preset, s.Mode);
        // Dimensions only, no pixel decode: a plain-background one-stage
        // exception (decided from pixels in WallpaperOne) can make the real
        // pass count lower than planned here. Over-counting passes only
        // makes the progress denominator conservative; decoding every photo
        // just to plan progress is not worth it.
        var total = 0;
        foreach (var f in files)
        {
            var dims = Codec.TryDimensions(f);
            total += dims is { } d ? Geometry.Plan(d, frame, preset.Anchor).Stages.Count : 1;
        }
        return Math.Max(1, total * s.Attempts);
    }

    public async Task<JobOutcome> Run(IReadOnlyList<string> files, JobSettings s, string outputFolder, CancellationToken ct)
    {
        Tracker = new ProgressTracker(PlannedPasses(files, s));
        var saved = new List<string>();
        var failures = new List<string>();
        var failedFiles = new List<string>();
        var cancelled = false;
        try
        {
            if (s.Task == "create")
            {
                for (var a = 0; a < s.Attempts; a++)
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitIfPaused(ct);
                    try { saved.Add(await CreateOne(s, Seeds.Offset(s.Seed, a), outputFolder, ct)); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { failures.Add($"Create image attempt {a + 1}: {ex.Message}"); Log.Write("FAIL " + failures[^1]); }
                }
            }
            else
            {
                for (var k = 0; k < files.Count; k++)
                {
                    ct.ThrowIfCancellationRequested();
                    var file = files[k];
                    var name = Path.GetFileName(file);
                    var attempts = s.Task == "resize" ? 1 : s.Attempts;
                    for (var a = 0; a < attempts; a++)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPaused(ct);
                        var seed = Seeds.Offset(Seeds.Offset(s.Seed, k), a);
                        try
                        {
                            saved.Add(s.Task switch
                            {
                                "wallpaper" => await WallpaperWithFallback(file, s, seed, outputFolder, ct),
                                "edit" => await EditOne(file, s, seed, outputFolder, ct),
                                "resize" => ResizeOne(file, s, outputFolder),
                                _ => throw new InvalidOperationException($"Unknown task {s.Task}"),
                            });
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            failures.Add($"{name} ({(s.Task == "wallpaper" ? s.PresetKey : s.Task)}): {ex.Message}");
                            if (!failedFiles.Contains(file)) failedFiles.Add(file);
                            Log.Write("FAIL " + failures[^1]);
                            if (ex is EngineException { GpuLost: true }) { engine.Stop(); }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        return new JobOutcome(saved, failures, cancelled, failedFiles);
    }

    private async Task<string> WallpaperWithFallback(string file, JobSettings s, long seed, string folder, CancellationToken ct)
    {
        try
        {
            return await WallpaperOne(file, s, s.Mode, seed, folder, null, ct);
        }
        catch (EngineException ex) when (ex.Memory && !ex.LoadRefusal && s.Mode == "standard")
        {
            // Canvas/activation OOM only (a load refusal never reaches
            // here: smaller canvas, same refusal). Whole candidate once
            // more in Safe, same route, prompt and seed,
            // labelled with the resolution actually generated. Never an
            // identical canvas, never a silent route/model switch.
            Say($"The engine ran out of memory ({ex.Message}) Retrying this photo once at the Safe ~0.6 MP size…");
            Log.Write($"OOM fallback to Safe for {Path.GetFileName(file)}: {ex.Message}");
            return await WallpaperOne(file, s, "safe", seed, folder, "standard", ct);
        }
    }

    private sealed record WallpaperCandidate(RgbImage Final, RgbImage Photo,
        Placement FinalPlacement, Dictionary<string, object?> Sidecar, long Seed, int Stages);

    /// One wallpaper candidate, with the silent repetition-QC retry: a
    /// flagged frame (plain photo, soft generated side, repeated bands)
    /// earns exactly one more whole-candidate attempt at a stepped seed
    /// and the least-banded frame is kept. Never surfaced in UI/status;
    /// recorded in the sidecar and log only. A retry that fails keeps
    /// the first frame. (Windows allows two retries; Mac beta does one.)
    private async Task<string> WallpaperOne(string file, JobSettings s, string mode, long seed,
        string folder, string? oomFrom, CancellationToken ct)
    {
        var first = await WallpaperCandidateOnce(file, s, mode, seed, oomFrom, ct);
        var firstReading = RepetitionQc.Assess(first.Final, first.Photo, first.FinalPlacement);
        var winner = first;
        var winnerReading = firstReading;
        var attempts = 1;
        if (firstReading.Flagged)
        {
            Log.Write($"Repetition QC flagged {Path.GetFileName(file)} " +
                      $"(score {firstReading.Score}); one silent retry.");
            Tracker?.AddPasses(first.Stages);
            try
            {
                var retrySeed = Seeds.Offset(seed, RepetitionQc.SeedStep);
                var second = await WallpaperCandidateOnce(file, s, mode, retrySeed, oomFrom, ct);
                attempts = 2;
                var secondReading = RepetitionQc.Assess(second.Final, second.Photo,
                    second.FinalPlacement);
                Log.Write($"Repetition QC retry for {Path.GetFileName(file)}: " +
                          $"score {secondReading.Score} vs {firstReading.Score}; " +
                          (secondReading.Score < firstReading.Score
                              ? "keeping the retry." : "keeping the first frame."));
                if (secondReading.Score < firstReading.Score)
                {
                    winner = second;
                    winnerReading = secondReading;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Write($"Repetition QC retry failed for {Path.GetFileName(file)} " +
                          $"({ex.Message}); keeping the first frame.");
            }
        }
        winner.Sidecar["repetition_qc"] = winnerReading.ToSidecar(attempts, attempts > 1);
        return SaveWallpaper(winner, file, s, mode, folder);
    }

    private string SaveWallpaper(WallpaperCandidate candidate, string file, JobSettings s,
        string mode, string folder)
    {
        var preset = Presets.ByKey(s.PresetKey);
        var routeToken = s.PromptRoute == Prompts.TrainingRoute ? "qwen-training-prompt" : "qwen-current";
        var baseName = Naming.BaseName(Naming.SanitisedStem(file), $"{preset.Key}-{routeToken}-{mode}", DateTime.Now, candidate.Seed);
        var unique = Naming.Unique(folder, baseName, _reserved, _history.KnowsFile);
        var pngName = unique + ".png";
        candidate.Sidecar["file"] = pngName;
        candidate.Sidecar["output_dir"] = folder;
        AtomicFile.WriteBytes(Path.Combine(folder, pngName), Codec.EncodePng(candidate.Final));
        AtomicFile.WriteJson(Path.Combine(folder, pngName + ".json"), candidate.Sidecar);
        Record(candidate.Sidecar, s, "wallpaper");
        Log.Write($"Saved {pngName} ({candidate.Final.Size}, seed {candidate.Seed})");
        return pngName;
    }

    private async Task<WallpaperCandidate> WallpaperCandidateOnce(string file, JobSettings s, string mode, long seed,
        string? oomFrom, CancellationToken ct)
    {
        var preset = Presets.ByKey(s.PresetKey);
        var frame = Presets.Canvas(preset, mode);
        var finalSize = Presets.FinalSize(preset, mode, s.Exact7680);
        var (photo, flattened) = Codec.Decode(file);
        // Plain-background method (Windows 1.6.4): measure the strips beside
        // every large extension at THIS canvas, so the OOM Safe fallback
        // re-measures and preserves the method at the Safe size. Plain +
        // training route + blank/untouched prompt adds the plain Scene
        // sentence; plain inside the kept range with no side over 1.25x
        // runs in one stage instead of compounding an invented band.
        var plain = PlainBackground.Measure(photo, frame, preset.Anchor);
        var plan = plain.OneStageException
            ? Geometry.Plan(photo.Size, frame, preset.Anchor, stagesOverride: 1)
            : Geometry.Plan(photo.Size, frame, preset.Anchor);
        var (promptSent, plainSceneAdded) = PlainBackground.PromptFor(s.PromptRoute, s.Prompt, plain);
        var name = Path.GetFileName(file);
        if (plain.Plain)
            Say($"{name}: the background beside the extension measured plain" +
                (plain.OneStageException ? ", so this runs in one stage instead of staging a plain frame" : "") +
                (plainSceneAdded ? ", with a plain-background scene description" : "") + ".");
        Say(plan.Stages.Count > 1
            ? $"{name}: the photo covers {plan.KeptFraction * 100:0.0}% of this frame, too extreme for one Qwen pass, " +
              $"so it is being extended in {plan.Stages.Count} stages inside the model's training range. That takes longer, about {plan.Stages.Count}x a single pass."
            : $"{name}: the photo covers {plan.KeptFraction * 100:0.0}% of this frame, so Qwen can extend it in one stage.");
        await engine.EnsureStarted(Say, ct);
        var modelId = await engine.EnsureModel(AppPaths.QwenDir, "Qwen-Image 2.1 4-bit", Say, ct);

        var known = photo;
        var stageRecords = new List<Dictionary<string, object?>>();
        RgbImage? finalFrame = null;
        Dictionary<string, object?>? lastTreatment = null;
        Placement finalPhotoPlacement = default;

        foreach (var stage in plan.Stages)
        {
            ct.ThrowIfCancellationRequested();
            Geometry.ValidateQwenEditCanvas(stage.CanvasSize);
            var canvas = new RgbImage(stage.CanvasSize.W, stage.CanvasSize.H, 128); // flat #808080
            canvas.Paste(known.ResizeLanczos(stage.KnownPlacement.Size), stage.KnownPlacement.X, stage.KnownPlacement.Y);
            var stageSeed = Seeds.Offset(seed, stage.Index * 1009L);
            var prefix = $"{name}, stage {stage.Index + 1} of {plan.Stages.Count} ({stage.CanvasSize} native)";
            Say($"{prefix} — generating. Minutes a pass is normal on 16 GB; the steps below are the engine's real steps.");
            var request = new Dictionary<string, object?>
            {
                ["model"] = modelId,
                ["prompt"] = promptSent,
                ["mode"] = "edit",
                ["image"] = Convert.ToBase64String(Codec.EncodePng(canvas)),
                ["size"] = $"{stage.CanvasSize.W}x{stage.CanvasSize.H}",
                ["steps"] = 25,
                ["seed"] = stageSeed,
                ["guidance_scale"] = 1.0,
                ["ref_resolution"] = 1024,
                ["lora_paths"] = new[] { AppPaths.LoraPath },
                ["lora_scales"] = new[] { 1.0 },
            };
            var generated = await engine.Generate(request, stage.CanvasSize,
                (stageName, step, total) => Step(prefix, stageName, step, total), ct);
            var isFinal = stage.Index == plan.Stages.Count - 1;
            var targetSize = isFinal ? finalSize : stage.CanvasSize;
            var work = generated.Size == targetSize ? generated : generated.ResizeLanczos(targetSize);
            var repair = Geometry.BoundaryRepairPx(stage.CanvasSize, targetSize);
            Say($"{prefix} — compositing the real photo back (seam treatment, no sampler steps)…");

            Dictionary<string, object?>? knownTreatment = null;
            if (stage.Index > 0)
            {
                // Previous stage back first through the same v4 seam, then the
                // original high-resolution photo over that.
                var knownRect = isFinal
                    ? Geometry.AlignedPlacement(stage.KnownRect, frame, finalSize)
                    : stage.KnownPlacement;
                (work, knownTreatment) = Seam.CompositePhotoBack(work, known.ResizeLanczos(knownRect.Size),
                    knownRect, true, repair, stageSeed);
            }
            var photoRect = isFinal
                ? Geometry.AlignedPlacement(plan.Placement, frame, finalSize)
                : stage.OriginalPlacement;
            (work, lastTreatment) = Seam.CompositePhotoBack(work, photo.ResizeLanczos(photoRect.Size),
                photoRect, true, repair, stageSeed);
            ct.ThrowIfCancellationRequested();
            stageRecords.Add(new Dictionary<string, object?>
            {
                ["index"] = stage.Index,
                ["canvas"] = stage.CanvasSize.ToString(),
                ["known_rect"] = Rect(stage.KnownRect), ["rect"] = Rect(stage.Rect),
                ["known_placement"] = Rect(stage.KnownPlacement),
                ["original_placement"] = Rect(stage.OriginalPlacement),
                ["kept_fraction"] = Math.Round(stage.KeptFraction, 4),
                ["rect_kept_fraction"] = Math.Round(stage.RectKeptFraction, 4),
                ["side_extensions"] = new Dictionary<string, object?>
                    { ["left"] = stage.ExtLeft, ["right"] = stage.ExtRight, ["top"] = stage.ExtTop, ["bottom"] = stage.ExtBottom },
                ["seed"] = stageSeed, ["steps"] = 25,
                ["known_seam_treatment"] = knownTreatment,
                ["seam_treatment"] = lastTreatment,
            });
            known = work;
            if (isFinal) { finalFrame = work; finalPhotoPlacement = photoRect; }
            Tracker?.PassCompleted();
            ProgressChanged?.Invoke();
        }

        var note = $"The generated area was made at {frame} native (about 1 MP a stage, because the engine conditions " +
                   $"Qwen references at about 1024x1024), then sized to {finalSize} with Lanczos and the original photo composited back. " +
                   (s.Exact7680 && preset.Key == "ultrawide" ? "7680x2160 here is sized up, not native generation and not an AI upscale. " : "") +
                   "The photo was never cropped.";
        var sidecar = new Dictionary<string, object?>
        {
            ["app_version"] = PanGenVersion.Version, ["version"] = PanGenVersion.Version,
            ["untested"] = PanGenVersion.Untested + " when this build was made",
            ["kind"] = "extend", ["output"] = preset.Key, ["preset"] = preset.Key,
            ["mode"] = mode, ["canvas_mode"] = mode,
            ["model"] = "ddalcu/Qwen-Image-2.1-MLX-Serve-4bit + ausboss outpaint v2 LoRA",
            ["model_label"] = "Qwen-Image 2.1 4-bit + ausboss Outpaint LoRA v2",
            ["model_key"] = "qwen-2.1-mlx-4bit-ausboss-v2",
            ["model_files"] = new[] { "ddalcu/Qwen-Image-2.1-MLX-Serve-4bit", Catalog.Ausboss.Path },
            ["engine"] = $"mlx-serve {PanGenVersion.EngineVersion} (loopback, one resident model, low-memory)",
            ["engine_deviations"] = "mlx-serve has no sampler/scheduler/denoise fields: fixed FlowMatchEuler, " +
                "exponential dynamic shift, edit starts the target from noise with clean reference conditioning. " +
                "Reference conditioning is about 1 MP (ref_resolution 1024), not ComfyUI same-canvas. " +
                "The same seed will not reproduce a Windows ComfyUI image.",
            ["qwen_variant"] = "mlx-4bit", ["prompt_route"] = s.PromptRoute,
            ["prompt"] = s.Prompt, ["prompt_sent"] = promptSent,
            ["plain_background"] = plain.ToSidecar(),
            ["plain_background_scene_added"] = plainSceneAdded,
            ["seed"] = seed, ["steps"] = 25, ["guidance_scale"] = 1.0, ["ref_resolution"] = 1024,
            ["lora_scale"] = 1.0, ["actual_reference_size"] = null,
            ["native_generation_resolution"] = frame.ToString(),
            ["final_file_resolution"] = finalSize.ToString(),
            ["native_source_placement"] = Rect(plan.Placement),
            ["source_placement"] = Rect(finalPhotoPlacement),
            ["seam_treatment"] = lastTreatment,
            ["passes"] = plan.Stages.Count, ["outpaint_passes"] = plan.Stages.Count,
            ["qwen_kept_fraction"] = Math.Round(plan.KeptFraction, 4),
            ["qwen_stages"] = stageRecords,
            ["native_7680_generation"] = false,
            ["native_resolution_note"] = note,
            ["outpaint_method"] = "whole photo on flat #808080, staged generative outpaint (>=45% known, at most 1.0x a side), original composited back; never cropped, no fills or cutouts",
            ["licence"] = "Qwen Research License (non-commercial use only)",
            ["input_transparency_flattened_on_white"] = flattened,
            ["source_name"] = name, ["output_dir"] = null, // set in SaveWallpaper
            ["oom_fallback_from"] = oomFrom,
        };
        return new WallpaperCandidate(finalFrame!, photo, finalPhotoPlacement, sidecar,
            seed, plan.Stages.Count);
    }

    private async Task<string> EditOne(string file, JobSettings s, long seed, string folder, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.Prompt))
            throw new InvalidOperationException("Edit image needs an instruction in the prompt box.");
        var (photo, flattened) = Codec.Decode(file);
        var size = s.Qwen ? Geometry.QwenEditSize(photo.Size) : Geometry.KleinEditSize(photo.Size);
        await engine.EnsureStarted(Say, ct);
        var modelId = s.Qwen
            ? await engine.EnsureModel(AppPaths.QwenDir, "Qwen-Image 2.1 4-bit", Say, ct)
            : await engine.EnsureModel(AppPaths.KleinDir, "FLUX.2 Klein 4B 4-bit", Say, ct);
        var name = Path.GetFileName(file);
        var prefix = $"{name} — {(s.Qwen ? "Qwen" : "Klein")} edit at {size}";
        var request = EditCreateRequests.Build(s.Qwen, modelId, s.Prompt, seed, size,
            Convert.ToBase64String(Codec.EncodePng(photo.ResizeLanczos(size))));
        var result = await engine.Generate(request, size, (st, step, total) => Step(prefix, st, step, total), ct);
        Tracker?.PassCompleted(); ProgressChanged?.Invoke();
        return SaveSimple(result, file, s.Qwen ? "qwen-edit" : "klein-edit", s, seed, folder,
            s.Qwen ? new Dictionary<string, object?>
            {
                ["kind"] = "edit", ["model"] = "ddalcu/Qwen-Image-2.1-MLX-Serve-4bit (no LoRA)",
                ["model_label"] = "Qwen-Image 2.1 4-bit (no LoRA)",
                ["model_key"] = "qwen-2.1-mlx-4bit-no-lora", ["best_quality"] = true,
                ["steps"] = 25, ["guidance_scale"] = 1.0, ["ref_resolution"] = 1024,
                ["native_generation_resolution"] = size.ToString(), ["final_file_resolution"] = size.ToString(),
                ["native_resolution_note"] = "Qwen edit without the ausboss LoRA, at most 1536 a side and about 1 MP " +
                    "(the engine conditions Qwen references at about 1024). No mask painting exists in this engine; " +
                    "the whole frame is regenerated from the instruction, so untouched areas are not pixel-preserved. " +
                    PanGenVersion.Untested + " when this build was made.",
                ["licence"] = "Qwen Research License (non-commercial use only)",
                ["input_transparency_flattened_on_white"] = flattened,
            } : new Dictionary<string, object?>
            {
                ["kind"] = "edit", ["model"] = "Runpod/FLUX.2-klein-4B-mflux-4bit",
                ["model_label"] = "FLUX.2 Klein 4B 4-bit", ["best_quality"] = false, ["steps"] = 4,
                ["native_generation_resolution"] = size.ToString(), ["final_file_resolution"] = size.ToString(),
                ["native_resolution_note"] = "Klein edit, at most 1536 a side and about 1 MP. No mask painting exists in this engine; " +
                    "the whole frame is regenerated from the instruction, so untouched areas are not pixel-preserved. " +
                    "The engine's reference handling can shave a tiny /32 cover crop in conditioning.",
                ["licence"] = "Apache-2.0", ["input_transparency_flattened_on_white"] = flattened,
            }, "edit");
    }

    private async Task<string> CreateOne(JobSettings s, long seed, string folder, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.Prompt))
            throw new InvalidOperationException("Create image needs a prompt.");
        // Create size as given; validated against the chosen model's engine
        // limits (mlx-serve silently clamps/floors, so PanGen refuses first).
        if (s.Qwen) Geometry.ValidateQwenEditCanvas(s.CreateSize);
        else Geometry.ValidateKleinCanvas(s.CreateSize);
        await engine.EnsureStarted(Say, ct);
        var modelId = s.Qwen
            ? await engine.EnsureModel(AppPaths.QwenDir, "Qwen-Image 2.1 4-bit", Say, ct)
            : await engine.EnsureModel(AppPaths.KleinDir, "FLUX.2 Klein 4B 4-bit", Say, ct);
        var prefix = $"{(s.Qwen ? "Qwen" : "Klein")} create at {s.CreateSize}";
        var request = EditCreateRequests.Build(s.Qwen, modelId, s.Prompt, seed, s.CreateSize, null);
        var result = await engine.Generate(request, s.CreateSize, (st, step, total) => Step(prefix, st, step, total), ct);
        Tracker?.PassCompleted(); ProgressChanged?.Invoke();
        return SaveSimple(result, "created", s.Qwen ? "qwen-create" : "klein-create", s, seed, folder,
            s.Qwen ? new Dictionary<string, object?>
            {
                ["kind"] = "create", ["model"] = "ddalcu/Qwen-Image-2.1-MLX-Serve-4bit (no LoRA)",
                ["model_label"] = "Qwen-Image 2.1 4-bit (no LoRA)",
                ["model_key"] = "qwen-2.1-mlx-4bit-no-lora", ["best_quality"] = true,
                ["steps"] = 25, ["guidance_scale"] = 1.0,
                ["native_generation_resolution"] = s.CreateSize.ToString(),
                ["final_file_resolution"] = s.CreateSize.ToString(),
                ["native_resolution_note"] = "Qwen text-to-image without the ausboss LoRA, at the size chosen. " +
                    PanGenVersion.Untested + " when this build was made.",
                ["licence"] = "Qwen Research License (non-commercial use only)", ["source_name"] = null,
            } : new Dictionary<string, object?>
            {
                ["kind"] = "create", ["model"] = "Runpod/FLUX.2-klein-4B-mflux-4bit",
                ["model_label"] = "FLUX.2 Klein 4B 4-bit", ["best_quality"] = false, ["steps"] = 4,
                ["native_generation_resolution"] = s.CreateSize.ToString(),
                ["final_file_resolution"] = s.CreateSize.ToString(),
                ["native_resolution_note"] = "Klein text-to-image, at most 1536 a side.",
                ["licence"] = "Apache-2.0", ["source_name"] = null,
            }, "create");
    }

    private string ResizeOne(string file, JobSettings s, string folder)
    {
        var (photo, flattened) = Codec.Decode(file);
        var size = new Size2(photo.W * s.ResizeScale, photo.H * s.ResizeScale);
        if (size.W > 16384 || size.H > 16384 || size.Area > 200_000_000)
            throw new InvalidOperationException($"{Path.GetFileName(file)} at {s.ResizeScale}x would be {size}, past PanGen's resize limit.");
        Say($"{Path.GetFileName(file)} — Lanczos resize to {size} (plain high-quality resize, not AI upscale)…");
        var result = photo.ResizeLanczos(size);
        Tracker?.PassCompleted(); ProgressChanged?.Invoke();
        return SaveSimple(result, file, $"lanczos-{s.ResizeScale}x", s, s.Seed, folder, new Dictionary<string, object?>
        {
            ["kind"] = "resize", ["model"] = null, ["model_label"] = "Lanczos resize (not AI)",
            ["native_generation_resolution"] = photo.Size.ToString(),
            ["final_file_resolution"] = size.ToString(),
            ["native_resolution_note"] = "Plain Lanczos-3 resize. mlx-serve has no AI upscale endpoint, and PanGen does not fake one.",
            ["input_transparency_flattened_on_white"] = flattened,
        }, "resize");
    }

    private string SaveSimple(RgbImage img, string source, string tokens, JobSettings s, long seed,
        string folder, Dictionary<string, object?> extra, string task)
    {
        var baseName = Naming.BaseName(Naming.SanitisedStem(source), tokens, DateTime.Now, seed);
        var pngName = Naming.Unique(folder, baseName, _reserved, _history.KnowsFile) + ".png";
        AtomicFile.WriteBytes(Path.Combine(folder, pngName), Codec.EncodePng(img));
        var sidecar = new Dictionary<string, object?>
        {
            ["app_version"] = PanGenVersion.Version, ["version"] = PanGenVersion.Version,
            ["untested"] = PanGenVersion.Untested + " when this build was made",
            ["file"] = pngName, ["output"] = task, ["mode"] = s.Mode,
            ["engine"] = task == "resize" ? "none (app-side Lanczos)" : $"mlx-serve {PanGenVersion.EngineVersion}",
            ["prompt"] = s.Prompt, ["prompt_sent"] = task == "resize" ? null : s.Prompt.Trim(),
            ["seed"] = seed, ["source_name"] = Path.GetFileName(source), ["output_dir"] = folder,
            ["native_7680_generation"] = false,
        };
        foreach (var kv in extra) sidecar[kv.Key] = kv.Value;
        AtomicFile.WriteJson(Path.Combine(folder, pngName + ".json"), sidecar);
        Record(sidecar, s, task);
        Log.Write($"Saved {pngName}");
        return pngName;
    }

    private void Record(Dictionary<string, object?> sidecar, JobSettings s, string task)
    {
        try
        {
            _history.Add(new Dictionary<string, object?>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["file"] = sidecar["file"], ["prompt"] = sidecar.GetValueOrDefault("prompt"),
                ["prompt_sent"] = sidecar.GetValueOrDefault("prompt_sent"),
                ["prompt_route"] = sidecar.GetValueOrDefault("prompt_route"),
                ["route"] = task, ["output"] = sidecar.GetValueOrDefault("output"),
                ["model"] = sidecar.GetValueOrDefault("model"),
                ["model_label"] = sidecar.GetValueOrDefault("model_label"),
                ["passes"] = sidecar.GetValueOrDefault("passes"),
                ["version"] = PanGenVersion.Version, ["seed"] = sidecar.GetValueOrDefault("seed"),
                ["mode"] = sidecar.GetValueOrDefault("mode"),
                ["timestamp"] = DateTimeOffset.Now.ToString("o"),
                ["source_name"] = sidecar.GetValueOrDefault("source_name"),
                ["settings"] = HistoryStore.WhitelistSettings(new Dictionary<string, object?>
                {
                    ["task"] = task, ["output"] = s.PresetKey, ["mode"] = s.Mode,
                    ["prompt_route"] = s.PromptRoute, ["attempts"] = s.Attempts,
                    ["size"] = s.CreateSize.ToString(), ["scale"] = s.ResizeScale,
                    ["exact_7680"] = s.Exact7680, ["best_quality"] = s.Qwen,
                }),
                ["native_generation_resolution"] = sidecar.GetValueOrDefault("native_generation_resolution"),
                ["final_file_resolution"] = sidecar.GetValueOrDefault("final_file_resolution"),
                ["output_dir"] = sidecar["output_dir"],
            });
        }
        catch (Exception ex) { Log.Write($"History recording failed (the image is still saved): {ex.Message}"); }
    }

    private static Dictionary<string, object?> Rect(Placement p) => new()
        { ["x"] = p.X, ["y"] = p.Y, ["width"] = p.Width, ["height"] = p.Height };
}
