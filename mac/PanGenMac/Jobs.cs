using PanGenMac.Core;

namespace PanGenMac;

public sealed record JobSettings(
    string Task, string PresetKey, string Mode, string PromptRoute, string Prompt,
    long Seed, int Attempts, bool Exact7680, Size2 CreateSize, int ResizeScale);

public sealed record JobOutcome(List<string> Saved, List<string> Failures, bool Cancelled);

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
        var cancelled = false;
        try
        {
            if (s.Task == "create")
            {
                for (var a = 0; a < s.Attempts; a++)
                {
                    ct.ThrowIfCancellationRequested();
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
        return new JobOutcome(saved, failures, cancelled);
    }

    private async Task<string> WallpaperWithFallback(string file, JobSettings s, long seed, string folder, CancellationToken ct)
    {
        try
        {
            return await WallpaperOne(file, s, s.Mode, seed, folder, null, ct);
        }
        catch (EngineException ex) when (ex.Memory && s.Mode == "standard")
        {
            // Whole candidate once more in Safe, same route, prompt and seed,
            // labelled with the resolution actually generated. Never an
            // identical canvas, never a silent route/model switch.
            Say($"The engine ran out of memory ({ex.Message}) Retrying this photo once at the Safe ~0.6 MP size…");
            Log.Write($"OOM fallback to Safe for {Path.GetFileName(file)}: {ex.Message}");
            return await WallpaperOne(file, s, "safe", seed, folder, "standard", ct);
        }
    }

    private async Task<string> WallpaperOne(string file, JobSettings s, string mode, long seed,
        string folder, string? oomFrom, CancellationToken ct)
    {
        var preset = Presets.ByKey(s.PresetKey);
        var frame = Presets.Canvas(preset, mode);
        var finalSize = Presets.FinalSize(preset, mode, s.Exact7680);
        var (photo, flattened) = Codec.Decode(file);
        var plan = Geometry.Plan(photo.Size, frame, preset.Anchor);
        var promptSent = Prompts.ForRoute(s.PromptRoute, s.Prompt);
        var name = Path.GetFileName(file);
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

        var routeToken = s.PromptRoute == Prompts.TrainingRoute ? "qwen-training-prompt" : "qwen-current";
        var baseName = Naming.BaseName(Naming.SanitisedStem(file), $"{preset.Key}-{routeToken}-{mode}", DateTime.Now, seed);
        var unique = Naming.Unique(folder, baseName, _reserved, _history.KnowsFile);
        var pngName = unique + ".png";
        AtomicFile.WriteBytes(Path.Combine(folder, pngName), Codec.EncodePng(finalFrame!));
        var note = $"The generated area was made at {frame} native (about 1 MP a stage, because the engine conditions " +
                   $"Qwen references at about 1024x1024), then sized to {finalSize} with Lanczos and the original photo composited back. " +
                   (s.Exact7680 && preset.Key == "ultrawide" ? "7680x2160 here is sized up, not native generation and not an AI upscale. " : "") +
                   "The photo was never cropped.";
        var sidecar = new Dictionary<string, object?>
        {
            ["app_version"] = PanGenVersion.Version, ["version"] = PanGenVersion.Version,
            ["untested"] = PanGenVersion.Untested + " when this build was made",
            ["file"] = pngName, ["kind"] = "extend", ["output"] = preset.Key, ["preset"] = preset.Key,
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
            ["source_name"] = name, ["output_dir"] = folder,
            ["oom_fallback_from"] = oomFrom,
        };
        AtomicFile.WriteJson(Path.Combine(folder, pngName + ".json"), sidecar);
        Record(sidecar, s, "wallpaper");
        Log.Write($"Saved {pngName} ({finalSize}, native {frame}, {plan.Stages.Count} stage(s), seed {seed})");
        return pngName;
    }

    private async Task<string> EditOne(string file, JobSettings s, long seed, string folder, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.Prompt))
            throw new InvalidOperationException("Edit image needs an instruction in the prompt box.");
        var (photo, flattened) = Codec.Decode(file);
        var size = Geometry.KleinEditSize(photo.Size);
        await engine.EnsureStarted(Say, ct);
        var modelId = await engine.EnsureModel(AppPaths.KleinDir, "FLUX.2 Klein 4B 4-bit", Say, ct);
        var name = Path.GetFileName(file);
        var prefix = $"{name} — Klein edit at {size}";
        var request = new Dictionary<string, object?>
        {
            ["model"] = modelId, ["prompt"] = s.Prompt.Trim(), ["mode"] = "edit",
            ["image"] = Convert.ToBase64String(Codec.EncodePng(photo.ResizeLanczos(size))),
            ["size"] = $"{size.W}x{size.H}", ["steps"] = 4, ["seed"] = seed, ["guidance_scale"] = 1.0,
        };
        var result = await engine.Generate(request, size, (st, step, total) => Step(prefix, st, step, total), ct);
        Tracker?.PassCompleted(); ProgressChanged?.Invoke();
        return SaveSimple(result, file, "klein-edit", s, seed, folder, new Dictionary<string, object?>
        {
            ["kind"] = "edit", ["model"] = "Runpod/FLUX.2-klein-4B-mflux-4bit",
            ["model_label"] = "FLUX.2 Klein 4B 4-bit", ["steps"] = 4,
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
        Geometry.ValidateKleinCanvas(s.CreateSize);
        await engine.EnsureStarted(Say, ct);
        var modelId = await engine.EnsureModel(AppPaths.KleinDir, "FLUX.2 Klein 4B 4-bit", Say, ct);
        var prefix = $"Klein create at {s.CreateSize}";
        var request = new Dictionary<string, object?>
        {
            ["model"] = modelId, ["prompt"] = s.Prompt.Trim(),
            ["size"] = $"{s.CreateSize.W}x{s.CreateSize.H}", ["steps"] = 4, ["seed"] = seed, ["guidance_scale"] = 1.0,
        };
        var result = await engine.Generate(request, s.CreateSize, (st, step, total) => Step(prefix, st, step, total), ct);
        Tracker?.PassCompleted(); ProgressChanged?.Invoke();
        return SaveSimple(result, "created", "klein-create", s, seed, folder, new Dictionary<string, object?>
        {
            ["kind"] = "create", ["model"] = "Runpod/FLUX.2-klein-4B-mflux-4bit",
            ["model_label"] = "FLUX.2 Klein 4B 4-bit", ["steps"] = 4,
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
                    ["exact_7680"] = s.Exact7680,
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
