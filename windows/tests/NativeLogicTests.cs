using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using LocalGenerator;

// NativeLogic.cs on Linux: the WinForms-free half of the native window.
// Same Check style as Program.cs.  The field names asserted here are the
// Python backend's exact vocabulary (see tests/test_wallpaper_app.py for
// the other side of the same contract), so a rename on either side fails
// a test instead of silently sending a key nobody reads.
static class NativeLogicTests
{
    private static string Keys(JsonObject o) => string.Join(",", o.Select(x => x.Key));
    private static string Size(JsonNode? n) => NativeJson.SizeText(n);
    // What actually crosses HTTP or comes back off disk: parsed JSON, not
    // the in-memory nodes a literal builds.  (The mirrored ui-info tables
    // below are deliberately NOT put through this -- the app reads those
    // in memory, exactly as Mirrored built them.)
    private static JsonObject Wire(JsonObject o) => (JsonObject)JsonNode.Parse(o.ToJsonString())!;
    private static JsonArray Wire(JsonArray a) => (JsonArray)JsonNode.Parse(a.ToJsonString())!;
    private static bool Same(NativeSettings a, NativeSettings b) =>
        a.Action == b.Action && a.Output == b.Output && a.Resolution == b.Resolution
        && a.Model == b.Model && a.Attempts == b.Attempts && a.Seed == b.Seed
        && a.Steps == b.Steps && a.Guidance == b.Guidance && a.Transparent == b.Transparent
        && a.Ultrawide7680 == b.Ultrawide7680 && a.AutoFallback == b.AutoFallback
        && a.AlsoMake.SequenceEqual(b.AlsoMake) && a.MaskFeather == b.MaskFeather
        && a.UpscaleScale == b.UpscaleScale && a.UpscaleWidth == b.UpscaleWidth
        && a.UpscaleModel == b.UpscaleModel && a.BackgroundMethod == b.BackgroundMethod
        && a.TrimLogo == b.TrimLogo
        && a.EditModel == b.EditModel && a.LogoModel == b.LogoModel
        && a.CreateModel == b.CreateModel
        && a.Placement == b.Placement && a.PlacementOffset == b.PlacementOffset
        && a.Engine == b.Engine;

    public static void Run(Action<bool, string> Check)
    {
        // ---- settings: defaults, the one JSON shape, overlay ----------
        var fresh = new NativeSettings();
        Check(fresh.Action == "auto" && fresh.Output == "auto" && fresh.Resolution == "standard"
              && fresh.Model == null && fresh.Attempts == 1 && fresh.Seed == null
              && fresh.Steps == null && fresh.Guidance == 30 && !fresh.Transparent
              && !fresh.Ultrawide7680 && fresh.AutoFallback && fresh.AlsoMake.Count == 0
              && fresh.MaskFeather == 4 && fresh.UpscaleScale == "2" && fresh.UpscaleWidth == null
              && fresh.UpscaleModel == "realesrgan" && fresh.BackgroundMethod == "ai"
              && fresh.TrimLogo
              && fresh.Placement == "whole" && fresh.PlacementOffset == 0.5
              && fresh.Engine == "qwen",
              "native settings defaults (blank seed/steps, RealESRGAN, AI cutout, logo margins trimmed, whole-photo placement, Qwen engine)");
        Check(Keys(fresh.ToJson()) == "action,output,resolution,model,attempts,seed,steps,"
              + "guidance,transparent,ultrawide_7680,auto_fallback,alsomake,mask_feather,"
              + "upscale_scale,upscale_width,upscale_model,background_method,trim_logo,edit_model,logo_model,create_model,placement,placement_offset,engine",
              "settings JSON keys are exactly Python SETTINGS_KEYS, trim_logo, placement and engine included");

        var full = new NativeSettings
        {
            Action = "extend", Output = "ultrawide", Resolution = "safe", Model = "q6_k",
            Attempts = 3, Seed = 1234567890123L, Steps = 12, Guidance = 25.5,
            Transparent = true, Ultrawide7680 = true, AutoFallback = false,
            AlsoMake = new List<string> { "iphone", "3840" }, MaskFeather = 6,
            UpscaleScale = "custom", UpscaleWidth = 7680, UpscaleModel = "remacri",
            BackgroundMethod = "solid", TrimLogo = false,
            EditModel = "qwen_edit", LogoModel = "klein_edit", CreateModel = "qwen_edit",
            Placement = "large", PlacementOffset = 0.25, Engine = "flux_fill",
        };
        Check(Same(new NativeSettings().With(Wire(full.ToJson())), full),
              "settings round-trip through JSON, every field (64-bit seed included)");
        var cloned = full.Clone();
        cloned.AlsoMake.Add("mac");
        Check(full.AlsoMake.Count == 2 && Same(full, full.Clone()), "clone copies also-make, never shares it");

        var overlaid = full.With(Wire(new JsonObject
        {
            ["output"] = "iphone", ["attempts"] = 99, ["mask_feather"] = 99,
            ["alsomake"] = new JsonArray("ipad", "square", "../secret", "mac"),
            ["upscale_scale"] = 4, ["unknown_key"] = "ignored", ["image_base64"] = "SECRET",
        }));
        Check(overlaid.Output == "iphone" && overlaid.Action == "extend" && overlaid.Model == "q6_k"
              && overlaid.Attempts == 6 && overlaid.MaskFeather == 16
              && overlaid.AlsoMake.SequenceEqual(new[] { "ipad", "mac" })
              && overlaid.UpscaleScale == "4",
              "overlay: missing keys keep, attempts clamp to 6, feather to 16, also-make fixed frames only, int scale");
        var cleared = full.With(Wire(new JsonObject { ["seed"] = null, ["steps"] = null, ["model"] = null }));
        Check(cleared.Seed == null && cleared.Steps == null && cleared.Model == null
              && cleared.Output == "ultrawide",
              "overlay: explicit null seed/steps/model means a blank box, not keep-the-old-one");
        var guarded = full.With(Wire(new JsonObject
        {
            ["attempts"] = 0, ["guidance"] = 0, ["mask_feather"] = -3, ["upscale_width"] = 0,
        }));
        Check(guarded.Attempts == 3 && guarded.Guidance == 25.5 && guarded.MaskFeather == 0
              && guarded.UpscaleWidth == 7680 && Same(full.With(null), full),
              "overlay: nonsense attempts/guidance/width ignored, feather floors at 0, null is a copy");

        Check(new NativeSettings().With(Wire(new JsonObject
                  { ["action"] = "background", ["background_method"] = "solid" })).TrimLogo
              && !new NativeSettings().With(Wire(new JsonObject
                  { ["trim_logo"] = false })).TrimLogo,
              "an old settings file with no trim_logo loads trimmed; a recorded untick survives");

        // ---- placement (2.0.4): settings, payload, geometry -----------
        Check(new NativeSettings().With(Wire(new JsonObject
                  { ["placement"] = "huge", ["placement_offset"] = 7.5 })).Placement == "whole"
              && new NativeSettings().With(Wire(new JsonObject
                  { ["placement_offset"] = 7.5 })).PlacementOffset == 1.0
              && new NativeSettings().With(Wire(new JsonObject
                  { ["placement_offset"] = -2.0 })).PlacementOffset == 0.0,
              "placement overlay: an unknown mode reads as whole, the offset clamps to 0..1");
        var placedBody = Wire(NativePayload.CommonBody(
            new NativeSettings { Placement = "large", PlacementOffset = 0.25 }, "x"));
        Check(NativeJson.Str(placedBody, "placement") == "large"
              && NativeJson.Double(placedBody, "placement_offset") == 0.25
              && NativeJson.Str(NativeJson.Obj(placedBody, "settings")!, "placement") == "large",
              "the job body carries placement + offset at the top and in the settings copy");

        // ---- engine (2.1.0): settings, payload, picker filtering ----
        Check(new NativeSettings().With(Wire(new JsonObject
                  { ["engine"] = "flux_fill" })).Engine == "flux_fill"
              && new NativeSettings().With(Wire(new JsonObject
                  { ["engine"] = "bogus" })).Engine == "qwen",
              "engine overlay: flux_fill sticks, an unknown engine reads as qwen");
        var engineBody = Wire(NativePayload.CommonBody(
            new NativeSettings { Engine = "flux_fill" }, "x"));
        Check(NativeJson.Str(engineBody, "engine") == "flux_fill"
              && NativeJson.Str(NativeJson.Obj(engineBody, "settings")!, "engine") == "flux_fill",
              "the job body carries the engine at the top and in the settings copy");
        var engineRows = new[]
        {
            new JsonObject { ["key"] = "qwen_v2_training_prompt", ["engine"] = "qwen" },
            new JsonObject { ["key"] = "qwen_outpaint", ["engine"] = "qwen" },
            new JsonObject { ["key"] = "q6_k", ["engine"] = "flux" },
            new JsonObject { ["key"] = "q3_k_s", ["engine"] = "flux" },
            new JsonObject { ["key"] = "legacy_no_engine" },
        };
        Check(NativeModels.ForEngine(engineRows, "qwen").Select(
                  m => NativeJson.Str(m, "key")).SequenceEqual(
                  new[] { "qwen_v2_training_prompt", "qwen_outpaint" })
              && NativeModels.ForEngine(engineRows, "flux_fill").Select(
                  m => NativeJson.Str(m, "key")).SequenceEqual(
                  new[] { "q6_k", "q3_k_s", "legacy_no_engine" })
              && NativeModels.EngineOf(engineRows[0]) == "qwen"
              && NativeModels.EngineOf(engineRows[2]) == "flux_fill",
              "the model picker shows one engine's rows only; a row with no engine field is FLUX, as the backend has it");

        // ---- engine (2.1.0): FLUX.2 Klein 9B joins the same rails ----
        Check(new NativeSettings().With(Wire(new JsonObject
                  { ["engine"] = "klein9b" })).Engine == "klein9b",
              "engine overlay: klein9b sticks like the other engines");
        var kleinRow = new JsonObject { ["key"] = "klein_9b", ["engine"] = "klein9b" };
        Check(NativeModels.EngineOf(kleinRow) == "klein9b"
              && NativeModels.ForEngine(engineRows.Concat(new[] { kleinRow }), "klein9b")
                     .Select(m => NativeJson.Str(m, "key")).SequenceEqual(new[] { "klein_9b" })
              && NativeModels.ForEngine(engineRows.Concat(new[] { kleinRow }), "flux_fill")
                     .Select(m => NativeJson.Str(m, "key")).SequenceEqual(
                         new[] { "q6_k", "q3_k_s", "legacy_no_engine" }),
              "the Klein 9B row belongs to the Klein 9B engine only -- never under FLUX Fill");

        // ---- engine (2.1.0): Krea 2 joins the same rails ----
        Check(new NativeSettings().With(Wire(new JsonObject
                  { ["engine"] = "krea2" })).Engine == "krea2",
              "engine overlay: krea2 sticks like the other engines");
        var kreaRow = new JsonObject { ["key"] = "krea2_turbo", ["engine"] = "krea2" };
        Check(NativeModels.EngineOf(kreaRow) == "krea2"
              && NativeModels.ForEngine(engineRows.Concat(new[] { kleinRow, kreaRow }), "krea2")
                     .Select(m => NativeJson.Str(m, "key")).SequenceEqual(new[] { "krea2_turbo" })
              && NativeModels.ForEngine(engineRows.Concat(new[] { kleinRow, kreaRow }), "klein9b")
                     .Select(m => NativeJson.Str(m, "key")).SequenceEqual(new[] { "klein_9b" }),
              "the Krea 2 row belongs to the Krea 2 engine only -- never under another engine");

        // ---- engine (2.1.0): Full-frame joins the same rails ----
        Check(new NativeSettings().With(Wire(new JsonObject
                  { ["engine"] = "full_frame" })).Engine == "full_frame",
              "engine overlay: full_frame sticks like the other engines");
        var fullFrameRow = new JsonObject { ["key"] = "qwen_full_frame", ["engine"] = "full_frame" };
        Check(NativeModels.EngineOf(fullFrameRow) == "full_frame"
              && NativeModels.ForEngine(engineRows.Concat(new[] { kleinRow, kreaRow, fullFrameRow }), "full_frame")
                     .Select(m => NativeJson.Str(m, "key")).SequenceEqual(new[] { "qwen_full_frame" })
              && NativeModels.ForEngine(engineRows.Concat(new[] { kleinRow, kreaRow, fullFrameRow }), "qwen")
                     .Select(m => NativeJson.Str(m, "key")).SequenceEqual(
                         new[] { "qwen_v2_training_prompt", "qwen_outpaint" }),
              "the Full-frame row belongs to the Full-frame engine only -- the Qwen engine keeps its staged models");
        var iphone = NativePlacement.FrameSize("iphone")!.Value;
        var (placed, visible, fellBack) = NativePlacement.FitLarge((1920, 1080), iphone, 0.5);
        Check(!fellBack && Math.Abs(placed.Height / (double)iphone.H - 0.65) < 0.01
              && visible.Width == iphone.W && placed.X < 0 && placed.Right > iphone.W
              && placed.Bottom == iphone.H,
              "large subject: a 16:9 photo fills 65% of the iPhone height, overflows both sides, bottom-anchored");
        var (atLeft, _, _) = NativePlacement.FitLarge((1920, 1080), iphone, 0.0);
        var (atRight, _, _) = NativePlacement.FitLarge((1920, 1080), iphone, 1.0);
        var (clamped, _, _) = NativePlacement.FitLarge((1920, 1080), iphone, 7.5);
        Check(atLeft.X == 0 && atRight.Right == iphone.W && clamped.X == atRight.X,
              "large subject: offset 0 keeps the left, 1 keeps the right, out-of-range clamps to the end");
        var (portraitPlaced, portraitVisible, portraitFell) =
            NativePlacement.FitLarge((1080, 1920), iphone, 0.5);
        Check(portraitFell && portraitPlaced == portraitVisible
              && portraitPlaced == NativePlacement.FitWhole((1080, 1920), iphone, true),
              "large subject: a portrait photo that already fills the frame falls back to whole");
        var (wholePlaced, wholeVisible, wholeFell) = NativePlacement.Resolve(
            (1920, 1080), iphone, true, "whole", 0.5);
        Check(!wholeFell && wholePlaced == wholeVisible
              && wholePlaced == NativePlacement.FitWhole((1920, 1080), iphone, true)
              && NativePlacement.IsVertical("iphone") && NativePlacement.IsVertical("ipad")
              && !NativePlacement.IsVertical("ultrawide") && !NativePlacement.IsVertical("mac"),
              "whole placement is the fit-whole rect; only iPhone/iPad are vertical");

        // ---- payloads the backend is sent ------------------------------
        var settings = new NativeSettings
        {
            Action = "extend", Output = "iphone", Model = "qwen_outpaint",
            Attempts = 2, Seed = 100, AlsoMake = new List<string> { "mac" },
        };
        var route = Wire(NativePayload.RouteBody(settings, "quiet lake", true, false, true, null));
        Check(Keys(route) == "has_image,action,output,prompt,has_mask,batch,resolution,edit_model,logo_model,create_model,mask_feather,"
              + "upscale_scale,upscale_width,upscale_model,background_method,input_size"
              && NativeJson.Bool(route, "has_image") == true && NativeJson.Bool(route, "batch") == true
              && NativeJson.Str(route, "action") == "extend" && route["input_size"] == null,
              "POST /route body: exact keys, tool params along, batch has no one input size");
        Check(Size(Wire(NativePayload.RouteBody(settings, "", true, true, false, (1080, 1440)))["input_size"]) == "1080x1440",
              "POST /route input size is a [w,h] pair");

        var common = Wire(NativePayload.CommonBody(settings, "quiet lake"));
        Check(!common.ContainsKey("steps") && common.ContainsKey("seed")
              && NativeJson.Long(common, "seed") == 100
              && Keys(NativeJson.Obj(common, "settings")!) == Keys(settings.ToJson()),
              "blank steps are omitted entirely (auto), never sent as null; settings ride along");
        settings.Steps = 12;
        Check(NativeJson.Int(Wire(NativePayload.CommonBody(settings, "x")), "steps") == 12,
              "a steps override is sent");
        settings.Steps = null;
        settings.Model = "";
        Check(Wire(NativePayload.CommonBody(settings, "x"))["model"] == null, "empty model picker means backend default");
        settings.Model = "qwen_outpaint";

        var single = Wire(NativePayload.JobBody(settings, "empty dock boards", "mask_edit", false,
            "original", "aW1hZ2U=", "bWFzaw==", "dock.jpg", (800, 600)));
        Check(NativeJson.Str(single, "image_base64") == "aW1hZ2U="
              && NativeJson.Str(single, "mask_base64") == "bWFzaw=="
              && NativeJson.Str(single, "source_name") == "dock.jpg"
              && Size(single["input_size"]) == "800x600" && !single.ContainsKey("steps")
              && !single.ContainsKey("images_base64"),
              "single /unified job: one bare-base64 image, its mask, source name and size");
        var batchJob = Wire(NativePayload.JobBody(settings, "quiet lake", "extend", true,
            "iphone", "aW1hZ2U=", "bWFzaw==", "dock.jpg", (1080, 1440)));
        Check(!batchJob.ContainsKey("mask_base64") && NativeJson.Bool(batchJob, "batch") == true
              && NativeJson.Str(batchJob, "output") == "iphone",
              "batch job omits the mask key entirely: a painted area never transfers to a queue");
        // NativeApp passes seed + queueIndex; this pins what JobBody does
        // with that override (the WinForms runner itself cannot run here).
        var offset = Wire(NativePayload.JobBody(settings, "quiet lake", "extend", true, "iphone",
            "aW1hZ2U=", null, "dock.jpg", (1080, 1440),
            seedOverride: settings.Seed + 3, seedOverridden: true));
        Check(NativeJson.Long(offset, "seed") == 103
              && NativeJson.Long(NativeJson.Obj(offset, "settings"), "seed") == 100
              && NativeJson.Long(batchJob, "seed") == 100,
              "fixed seed offset per photo on the job, saved settings keep the base seed");
        Check(Wire(NativePayload.JobBody(settings, "x", "edit", true, "original", "aQ==", null,
                  "a.jpg", null, seedOverride: null, seedOverridden: true))["seed"] == null,
              "an explicit seed override of null clears the job seed");

        // ---- tool tokens, batch outputs, what is still owed ------------
        var tool = new NativeSettings { Action = "upscale" };
        Check(NativePayload.ToolOutputToken(tool) == "upscale-2-realesrgan", "upscale token names scale and model");
        tool.UpscaleScale = "custom"; tool.UpscaleWidth = 7680; tool.UpscaleModel = "remacri";
        Check(NativePayload.ToolOutputToken(tool) == "upscale-custom-7680-remacri", "custom upscale token names the width");
        tool.UpscaleWidth = null;
        Check(NativePayload.ToolOutputToken(tool) == "upscale-custom-?-remacri", "custom token without a width says so");
        tool.Action = "background"; tool.BackgroundMethod = "solid";
        Check(NativePayload.ToolOutputToken(tool) == "background-solid"
              && NativePayload.ToolOutputToken(new NativeSettings { Action = "mask_edit" }) == "mask_edit"
              && NativePayload.ToolOutputToken(new NativeSettings { Action = "edit" }) == "original",
              "background/mask/non-tool tokens");

        // ---- ultrawide upscale default (panhead2016, 2026-12-14) ------------
        Check(NativeUpscale.DefaultScale((3754, 1056), 0) == NativeUpscale.Ultrawide7680
              && NativeUpscale.DefaultScale((3760, 1056), 0) == NativeUpscale.Ultrawide7680
              && NativeUpscale.DefaultScale((2496, 704), 0) == NativeUpscale.Ultrawide7680
              && NativeUpscale.DefaultScale((5120, 1440), 0) == NativeUpscale.Ultrawide7680,
              "one 32:9 frame defaults to exact 7680x2160, no Custom step");
        Check(NativeUpscale.DefaultScale((1320, 2860), 0) == "2"
              && NativeUpscale.DefaultScale((1320, 1760), 0) == "2"
              && NativeUpscale.DefaultScale((3440, 1440), 0) == "2"
              && NativeUpscale.DefaultScale((1280, 360), 0) == "2"
              && NativeUpscale.DefaultScale((7680, 2160), 0) == "2"
              && NativeUpscale.DefaultScale(null, 0) == "2"
              && NativeUpscale.DefaultScale((3754, 1056), 12) == "2",
              "iPhone/iPad/21:9/too-small/already-there and every batch stay 2x");
        var choice = new UpscaleChoiceState();
        Check(choice.DefaultFor("single:1", (3754, 1056), 0) == NativeUpscale.Ultrawide7680
              && choice.DefaultFor("single:1", (3754, 1056), 0) == null,
              "default offered once per input, never again on relayout or route refresh");
        choice.MarkExplicit("single:1");   // panhead2016 picks the full 4x instead
        Check(choice.DefaultFor("single:1", (3754, 1056), 0) == null
              && choice.DefaultFor("single:2", (1320, 2860), 0) == "2"
              && choice.DefaultFor("batch:1", null, 9) == "2"
              && choice.DefaultFor("batch:1", null, 10) == null,
              "manual pick respected for that input; next input and new batch default afresh, appends do not reset");
        var pending = new UpscaleChoiceState();
        pending.MarkExplicit("none");      // preset/history before the photo
        Check(pending.DefaultFor("single:1", (3754, 1056), 0) == null
              && pending.DefaultFor("single:2", (3754, 1056), 0) == NativeUpscale.Ultrawide7680,
              "an explicit choice made with no image binds to the next input only");
        tool.Action = "upscale"; tool.UpscaleScale = NativeUpscale.Ultrawide7680; tool.UpscaleModel = "remacri";
        Check(NativePayload.ToolOutputToken(tool) == "upscale-ultrawide7680-remacri",
              "exact-7680 queue token is its own done state, not 2x or custom");

        settings.AlsoMake = new List<string> { "iphone", "mac", "square", "3840" };
        Check(NativePayload.BatchOutputs("extend", "iphone", settings)
                  .SequenceEqual(new[] { "iphone", "mac", "3840" }),
              "extend batch owes the preset plus also-make, preset not repeated, shapes dropped");
        // The one-click trio (2.0.3): the settings the button
        // writes onto the controls owe exactly iPhone + iPad +
        // Ultrawide per photo -- Mac is not among them.
        var trio = new NativeSettings
        {
            Action = "extend",
            Output = NativePayload.TrioPrimary,
            AlsoMake = NativePayload.TrioAlsoMake
                .Where(k => k != NativePayload.TrioPrimary).ToList(),
        };
        Check(NativePayload.TrioPrimary == "iphone"
              && NativePayload.TrioAlsoMake.SequenceEqual(new[] { "ipad", "ultrawide" })
              && NativePayload.BatchOutputs("extend", NativePayload.TrioPrimary, trio)
                  .SequenceEqual(new[] { "iphone", "ipad", "ultrawide" }),
              "the trio button's settings owe exactly iPhone, iPad and Ultrawide, never Mac");
        Check(NativePayload.BatchOutputs("edit", null, settings).SequenceEqual(new[] { "original" }),
              "edit batch stays original-size whatever also-make says");
        var auto = new NativeSettings { UpscaleScale = "4" };
        Check(NativePayload.BatchOutputs("upscale", null, auto).SequenceEqual(new[] { "upscale-4-realesrgan" })
              && NativePayload.BatchOutputs("background", null, auto).SequenceEqual(new[] { "background-ai" })
              && auto.Action == "auto",
              "tool batch token comes from the server route, settings untouched");
        Check(NativePayload.BatchJobOutput("edit", "original") == "original"
              && NativePayload.BatchJobOutput("extend", "mac") == "mac"
              && NativePayload.BatchJobOutput("upscale", "upscale-4-realesrgan") == "auto",
              "batch job output value per route");

        // ---- Cut out a logo payloads -------------------------------------
        // One press: a blank prompt, trim_logo, and no
        // background_method anywhere -- which background removal runs
        // after Klein is the backend's call, not a hidden picker.
        var logoSettings = new NativeSettings
        {
            Action = "logo", Output = "original", Resolution = "safe",
            Attempts = 3, Seed = 4242, BackgroundMethod = "solid",
            Transparent = true, Ultrawide7680 = true,
            AlsoMake = new List<string> { "iphone", "mac" }, TrimLogo = true,
        };
        var logoRoute = Wire(NativePayload.RouteBody(logoSettings, "", true, false, false, (1920, 1080)));
        Check(NativeJson.Str(logoRoute, "action") == "logo"
              && NativeJson.Str(logoRoute, "prompt") == ""
              && NativeJson.Str(logoRoute, "output") == "original"
              && NativeJson.Bool(logoRoute, "trim_logo") == true
              && !logoRoute.ContainsKey("background_method")
              && Size(logoRoute["input_size"]) == "1920x1080",
              "logo /route: blank prompt is a real run, trim_logo sent, no background_method");
        var logoJob = Wire(NativePayload.JobBody(logoSettings, "", "logo", false,
            "original", "aW1hZ2U=", null, "table.png", (1920, 1080)));
        var logoNested = NativeJson.Obj(logoJob, "settings")!;
        Check(NativeJson.Str(logoJob, "action") == "logo"
              && NativeJson.Str(logoJob, "prompt") == ""
              && NativeJson.Str(logoJob, "image_base64") == "aW1hZ2U="
              && NativeJson.Bool(logoJob, "trim_logo") == true
              && NativeJson.Int(logoJob, "attempts") == 3
              && NativeJson.Long(logoJob, "seed") == 4242
              && NativeJson.Str(logoJob, "resolution") == "safe"
              && NativeJson.Bool(logoJob, "batch") == false
              && !logoJob.ContainsKey("background_method")
              && !logoNested.ContainsKey("background_method")
              && NativeJson.Str(logoNested, "action") == "logo"
              && NativeJson.Bool(logoNested, "trim_logo") == true,
              "logo job: image, blank prompt, trim, attempts, seed, resolution; no background_method in body or settings");
        Check(NativeJson.Bool(logoJob, "transparent") == false
              && NativeJson.Bool(logoJob, "ultrawide_7680") == false
              && NativeJson.Bool(logoNested, "transparent") == false
              && NativeJson.Arr(logoNested, "alsomake")!.Count == 0
              && logoSettings.Transparent && logoSettings.Ultrawide7680
              && logoSettings.AlsoMake.Count == 2,
              "the companion, 7680 resize and also-make never ride a logo job; the window's own ticks stay");
        logoSettings.TrimLogo = false;
        var logoBatchJob = Wire(NativePayload.JobBody(logoSettings, "keep the chrome rim", "logo", true,
            NativePayload.BatchJobOutput("logo", "logo-untrimmed"),
            "aW1hZ2U=", "bWFzaw==", "table.png", (1920, 1080),
            seedOverride: 4245, seedOverridden: true));
        Check(NativeJson.Str(logoBatchJob, "prompt") == "keep the chrome rim"
              && NativeJson.Bool(logoBatchJob, "trim_logo") == false
              && NativeJson.Bool(logoBatchJob, "batch") == true
              && NativeJson.Str(logoBatchJob, "output") == "original"
              && NativeJson.Long(logoBatchJob, "seed") == 4245
              && !logoBatchJob.ContainsKey("mask_base64"),
              "logo batch job: typed instructions, untick, original frame, offset seed, no mask");
        Check(NativePayload.BatchOutputs("logo", null, logoSettings)
                  .SequenceEqual(new[] { "logo-untrimmed" })
              && NativePayload.BatchOutputs("logo", null,
                     new NativeSettings { Action = "logo", AlsoMake = new List<string> { "mac" } })
                  .SequenceEqual(new[] { "logo-trimmed" })
              && NativePayload.ToolOutputToken(new NativeSettings { Action = "logo" }) == "logo-trimmed",
              "a logo queue owes one file per photo, and the trim tick is its own done state");
        Check(Wire(NativePayload.RouteBody(settings, "quiet lake", true, false, false, null))
                  .ContainsKey("background_method")
              && !Wire(NativePayload.CommonBody(settings, "quiet lake")).ContainsKey("trim_logo"),
              "every other action sends exactly what it always sent");

        var item = new NativeBatchItem
        {
            Status = "failed", CompletedOutputs = new List<string> { "iphone" },
            CurrentJobId = "job1", CurrentOutput = "mac",
        };
        Check(NativeBatchStore.Todo(item, new[] { "iphone", "mac", "3840" })
                  .SequenceEqual(new[] { "mac", "3840" }),
              "todo skips finished frames; a failed or in-progress frame stays owed");
        item.OutputResults = new Dictionary<string, List<string>>
        {
            ["iphone"] = new() { "a.png" }, ["mac"] = new() { "b.png" }, ["3840"] = new(),
        };
        NativeBatchStore.ConfirmRecorded(item);
        Check(item.CompletedOutputs.SequenceEqual(new[] { "iphone", "mac" })
              && item.CurrentJobId == null && item.CurrentOutput == null
              && NativeBatchStore.Todo(item, new[] { "iphone", "mac", "3840" })
                     .SequenceEqual(new[] { "3840" }),
              "a recorded result is never generated again; an empty record confirms nothing");

        // ---- saved queue: serialization and the atomic store -----------
        var state = new NativeBatchState
        {
            Prompt = "quiet lake", Settings = full.ToJson(),
            Items = new List<NativeBatchItem>
            {
                new()
                {
                    Id = "one", Rel = "trip/dock.jpg", Name = "dock.jpg",
                    StoredFile = Path.Combine("files", "one.jpg"), Status = "partial",
                    Detail = "1 of 2 frames", Errors = new List<string> { "mac: boom" },
                    OutputsDone = 1, CompletedOutputs = new List<string> { "iphone" },
                    ResultFiles = new List<string> { "dock-iphone.png" },
                    OutputResults = new Dictionary<string, List<string>>
                        { ["iphone"] = new() { "dock-iphone.png" } },
                    CurrentJobId = "job1", CurrentOutput = "mac",
                },
                new() { Id = "gone", Name = "gone.jpg", StoredFile = Path.Combine("files", "gone.jpg") },
            },
        };
        var back = NativeBatchStore.Deserialize(NativeBatchStore.Serialize(state))!;
        Check(back.Version == 1 && back.Prompt == "quiet lake" && back.Items.Count == 2
              && NativeJson.Str(back.Settings, "output") == "ultrawide"
              && back.Items[0].Rel == "trip/dock.jpg" && back.Items[0].Status == "partial"
              && back.Items[0].Errors.SequenceEqual(new[] { "mac: boom" })
              && back.Items[0].OutputResults["iphone"].SequenceEqual(new[] { "dock-iphone.png" })
              && back.Items[0].CurrentJobId == "job1" && back.Items[0].CurrentOutput == "mac",
              "batch state round-trips prompt, settings, results, errors and the in-progress job");
        Check(NativeBatchStore.Deserialize("not json") == null
              && NativeBatchStore.Deserialize("") == null, "corrupt saved queue reads as nothing, not a crash");

        var root = Path.Combine(Path.GetTempPath(), "lg-native-" + Guid.NewGuid().ToString("N"));
        try
        {
            Check(NativeBatchStore.Load(root) == null, "no saved queue, nothing offered");
            Directory.CreateDirectory(Path.Combine(NativeBatchStore.Dir(root), "files"));
            File.WriteAllBytes(Path.Combine(NativeBatchStore.Dir(root), "files", "one.jpg"), new byte[] { 1, 2, 3 });
            NativeBatchStore.Save(root, state);
            Check(NativeBatchStore.StatePath(root)
                      == Path.Combine(root, "app-data", "native-batch", "state.json")
                  && File.Exists(NativeBatchStore.StatePath(root)) && state.SavedAt != ""
                  && !Directory.GetFiles(NativeBatchStore.Dir(root), "*.tmp").Any(),
                  "state saved under app-data/native-batch, stamped, no temp file left behind");
            var loaded = NativeBatchStore.Load(root)!;
            Check(loaded.Items.Count == 1 && loaded.Items[0].Id == "one" && loaded.Prompt == "quiet lake",
                  "load keeps only photos whose copied source still exists");
            state.Prompt = "empty shoreline";
            NativeBatchStore.Save(root, state);
            Check(NativeBatchStore.Load(root)!.Prompt == "empty shoreline"
                  && !Directory.GetFiles(NativeBatchStore.Dir(root), "*.tmp").Any(),
                  "saving again replaces the state whole (temp file plus move), still no temp left");
            File.WriteAllText(NativeBatchStore.StatePath(root), "{ half written");
            Check(NativeBatchStore.Load(root) == null, "a half-written state file offers nothing");
            NativeBatchStore.Save(root, new NativeBatchState
            {
                Items = new List<NativeBatchItem>
                    { new() { Id = "gone", StoredFile = Path.Combine("files", "gone.jpg") } },
            });
            Check(NativeBatchStore.Load(root) == null, "a queue whose copies are all gone is not offered");
            NativeBatchStore.Clear(root);
            Check(!Directory.Exists(NativeBatchStore.Dir(root)) && NativeBatchStore.Load(root) == null,
                  "clear deletes the saved queue and its copies");
        }
        finally { try { Directory.Delete(root, recursive: true); } catch { } }

        // ---- progress text: real steps, never an invented percent -----
        var sampling = NativeText.Progress(Wire(new JsonObject
        {
            ["status"] = "running", ["message"] = "Sampling",
            ["progress"] = new JsonObject
            {
                ["percent"] = 3.1, ["candidate"] = 1, ["candidates"] = 2,
                ["pass_current"] = 1, ["passes_total"] = 4, ["passes_completed"] = 0,
                ["passes_overall"] = 8, ["step"] = 7, ["steps"] = 28,
                ["step_progress"] = true, ["phase"] = "generating",
                ["elapsed_seconds"] = 65, ["eta_seconds"] = null,
                ["progress_feed"] = "live", ["progress_error"] = null,
                ["indeterminate"] = false,
            },
        }));
        Check(sampling.Headline == "3.1%" && sampling.Percent == 3.1 && !sampling.Indeterminate
              && sampling.Detail.Contains("Elapsed 1m 05s")
              && sampling.Detail.Contains("ETA after a few real sampler steps")
              && sampling.Detail.Contains("Candidate 1 of 2")
              && sampling.Detail.Contains("Pass 1 of 4 (0 of 8 passes overall)")
              && sampling.Detail.Contains("Sampler step 7 of 28"),
              "determinate progress: percent, candidate, pass, real sampler step, no ETA yet");

        JsonObject Job(JsonObject progress, string status = "running") => Wire(
            new JsonObject { ["status"] = status, ["message"] = "Working", ["progress"] = progress });
        var toolProgress = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = null, ["candidate"] = 1, ["candidates"] = 1,
            ["pass_current"] = 1, ["passes_total"] = 1, ["step"] = null, ["steps"] = null,
            ["phase"] = "upscaling", ["elapsed_seconds"] = 45, ["eta_seconds"] = null,
            ["indeterminate"] = true,
        }));
        Check(toolProgress.Headline == "Working…" && toolProgress.Percent == null
              && toolProgress.Indeterminate && !toolProgress.Headline.Contains('%')
              && !toolProgress.Detail.Contains('%')
              && toolProgress.Detail.Contains("No sampler steps to count")
              && toolProgress.Detail.Contains("Phase upscaling")
              && toolProgress.Detail.Contains("Elapsed 45s")
              && !toolProgress.Detail.Contains("Pass "),
              "indeterminate tool progress shows phase and elapsed, no percent anywhere");
        var noFeed = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = 25.0, ["candidate"] = 1, ["candidates"] = 1,
            ["pass_current"] = 2, ["passes_total"] = 4, ["passes_completed"] = 1,
            ["passes_overall"] = 4, ["step"] = null, ["steps"] = 28,
            ["elapsed_seconds"] = 120, ["eta_seconds"] = 180,
            ["progress_feed"] = "unavailable", ["progress_error"] = "socket closed",
            ["indeterminate"] = false,
        }));
        Check(noFeed.Detail.Contains("About 3m 00s left")
              && noFeed.Detail.Contains("Live step feed unavailable: socket closed")
              && noFeed.Detail.Contains("the bar moves per pass instead")
              && !noFeed.Detail.Contains("Waiting for sampler steps")
              && !noFeed.Detail.Contains("passes overall"),
              "dead step feed is named, pass-level bar, measured ETA kept");
        var waiting = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = 0.0, ["candidate"] = 1, ["candidates"] = 1,
            ["pass_current"] = 1, ["passes_total"] = 1, ["step"] = null, ["steps"] = 25,
            ["elapsed_seconds"] = 5, ["eta_seconds"] = null,
            ["progress_feed"] = "live", ["indeterminate"] = false,
        }));
        Check(waiting.Headline == "0%" && waiting.Detail.Contains("Waiting for sampler steps (25 per pass)"),
              "model loading waits for real steps instead of moving");
        var planning = NativeText.Progress(Job(new JsonObject
            { ["percent"] = null, ["elapsed_seconds"] = 0, ["indeterminate"] = false }));
        var bare = NativeText.Progress(new JsonObject { ["status"] = "running", ["message"] = "Starting..." });
        Check(planning.Headline == "Planning…" && planning.Indeterminate && planning.Percent == null
              && bare.Headline == "Working…" && bare.Detail == "Starting..." && bare.Indeterminate,
              "no plan and no snapshot yet are indeterminate, not 0%");
        var logoStage = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = 25.0, ["candidate"] = 2, ["candidates"] = 3,
            ["pass_current"] = 1, ["passes_total"] = 2, ["passes_completed"] = 2,
            ["passes_overall"] = 6, ["stage_current"] = 1, ["stage_total"] = 2,
            ["step"] = 2, ["steps"] = 4, ["phase"] = "generating",
            ["elapsed_seconds"] = 30, ["eta_seconds"] = null,
            ["progress_feed"] = "live", ["indeterminate"] = false,
        }));
        var logoCutout = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = null, ["candidate"] = 2, ["candidates"] = 3,
            ["stage_current"] = 2, ["stage_total"] = 2,
            ["phase"] = "removing the background", ["elapsed_seconds"] = 45,
            ["eta_seconds"] = null, ["indeterminate"] = true,
        }));
        Check(logoStage.Detail.Contains("Candidate 2 of 3")
              && logoStage.Detail.Contains("Stage 1 of 2")
              && logoStage.Detail.Contains("Sampler step 2 of 4")
              && logoCutout.Detail.Contains("Stage 2 of 2")
              && logoCutout.Detail.Contains("Candidate 2 of 3")
              && logoCutout.Detail.Contains("Phase removing the background")
              && !logoCutout.Headline.Contains('%'),
              "two stages a candidate, from the tracker's own fields; the cutout stage invents no percent");
        var logoRemoving = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = 50.0, ["candidate"] = 1, ["candidates"] = 1,
            ["pass_current"] = 2, ["passes_total"] = 2, ["passes_completed"] = 1,
            ["passes_overall"] = 2, ["stage_current"] = 2, ["stage_total"] = 2,
            ["step"] = null, ["steps"] = 4, ["phase"] = "removing background",
            ["elapsed_seconds"] = 40, ["eta_seconds"] = 40,
            ["progress_feed"] = "live", ["indeterminate"] = false,
        }));
        Check(logoRemoving.Detail.Contains("Stage 2 of 2")
              && logoRemoving.Detail.Contains("Phase removing background")
              && !logoRemoving.Detail.Contains("Waiting for sampler steps"),
              "the real stage-2 snapshot never waits for sampler steps that are not coming");
        var done = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = 100.0, ["candidate"] = 1, ["candidates"] = 1,
            ["elapsed_seconds"] = 3720, ["eta_seconds"] = 0, ["indeterminate"] = false,
        }, "done"));
        Check(done.Headline == "100%" && done.Detail.Contains("Finished")
              && done.Detail.Contains("Elapsed 1h 2m"), "finished job text");
        // 1.4: a terminal job never animates, counts down or waits.
        var failedTool = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = null, ["candidate"] = 1, ["candidates"] = 1,
            ["phase"] = "upscaling", ["elapsed_seconds"] = 45,
            ["eta_seconds"] = null, ["indeterminate"] = true,
        }, "error"));
        var failedSampler = NativeText.Progress(Job(new JsonObject
        {
            ["percent"] = 42.5, ["candidate"] = 1, ["candidates"] = 1,
            ["pass_current"] = 1, ["passes_total"] = 1, ["step"] = 2, ["steps"] = 4,
            ["phase"] = "generating", ["elapsed_seconds"] = 37,
            ["eta_seconds"] = 51, ["indeterminate"] = false,
        }, "error"));
        var cancelledBare = NativeText.Progress(new JsonObject
            { ["status"] = "cancelled", ["message"] = "Cancelled." });
        var stopped = NativeText.Progress(Job(new JsonObject
            { ["percent"] = null, ["elapsed_seconds"] = 9, ["indeterminate"] = true }, "stopped"));
        Check(failedTool.Headline == "Failed" && !failedTool.Indeterminate
              && failedTool.Percent == null && failedTool.Detail.Contains("Stopped")
              && !failedTool.Detail.Contains("left") && !failedTool.Detail.Contains("Working")
              && failedSampler.Headline == "Failed" && failedSampler.Percent == 42.5
              && !failedSampler.Indeterminate && !failedSampler.Detail.Contains("left")
              && !failedSampler.Detail.Contains("Waiting")
              && cancelledBare.Headline == "Cancelled" && !cancelledBare.Indeterminate
              && stopped.Headline == "Stopped" && !stopped.Indeterminate
              && !done.Indeterminate,
              "failed, cancelled, stopped and done progress are terminal: no stripe, ETA or waiting");
        Check(NativeText.Duration(null) == "—" && NativeText.Duration(-5) == "0s"
              && NativeText.Duration(125) == "2m 05s"
              && NativeText.Bytes(null) == "—" && NativeText.Bytes(1_500_000_000) == "1.50 GB"
              && NativeText.Bytes(67_040_989) == "67 MB" && NativeText.Bytes(1499) == "1 KB",
              "duration and byte formatting");

        // ---- catalog and natural ordering ------------------------------
        Check(NativeCatalog.Outputs.Select(o => o.Key).SequenceEqual(new[]
                  { "auto", "original", "iphone", "ipad", "ultrawide", "mac",
                    "3840", "2560", "1920", "square", "landscape", "portrait" })
              && NativeCatalog.OutputLabel("mac") == "Mac 3024x1964"
              && NativeCatalog.OutputLabel("ultrawide") == "Ultrawide 3754x1056"
              && NativeCatalog.OutputLabel("mystery") == "mystery"
              && NativeCatalog.ToolActions.SequenceEqual(new[] { "mask_edit", "upscale", "background", "logo" }),
              "output picker order and labels, tool actions");
        Check(NativeCatalog.IsImageFile(@"C:\photos\Dock.JPG") && NativeCatalog.IsImageFile("a.tiff")
              && !NativeCatalog.IsImageFile("a.png.json") && !NativeCatalog.IsImageFile("notes.txt"),
              "image files by extension, sidecars are not photos");
        var names = new List<string> { "photo10.jpg", "Photo2.jpg", "photo1.jpg", "a1b10.png",
                                       "a1b2.png", "photo.jpg", "photo02a.jpg" };
        names.Sort(NativeCatalog.NaturalCompare);
        Check(names.SequenceEqual(new[] { "a1b2.png", "a1b10.png", "photo.jpg", "photo1.jpg",
                                          "Photo2.jpg", "photo02a.jpg", "photo10.jpg" })
              && NativeCatalog.NaturalCompare("photo02", "photo2") == 0
              && NativeCatalog.NaturalCompare("b", "A") > 0,
              "natural sort: 2 before 10, case-insensitive, leading zeros equal");

        // ---- /ui-info parsing and the mirrored fallback ----------------
        var serverInfo = NativeUiInfo.FromJson(new JsonObject
        {
            ["ok"] = true, ["profile"] = "8gb", ["profile_note"] = "8GB note",
            ["warnings"] = new JsonArray("Klein missing", "", "  "),
            ["preset_info"] = new JsonObject { ["iphone"] = new JsonObject() },
            ["create_plans"] = new JsonObject { ["iphone"] = new JsonObject() },
        })!;
        Check(serverInfo.FromServer && serverInfo.Profile == "8gb"
              && serverInfo.ProfileNote == "8GB note"
              && serverInfo.Warnings.SequenceEqual(new[] { "Klein missing" })
              && serverInfo.Presets.ContainsKey("iphone"),
              "/ui-info parsed, blank warnings dropped");
        Check(NativeUiInfo.FromJson(null) == null
              && NativeUiInfo.FromJson(new JsonObject { ["profile"] = "16gb" }) == null
              && NativeUiInfo.FromJson(new JsonObject
                 {
                     ["preset_info"] = new JsonObject(),
                 }) == null,
              "an older backend without preset sizes falls back instead of guessing");

        var gb16 = NativeUiInfo.Mirrored("16gb");
        var gb8 = NativeUiInfo.Mirrored("8gb");
        // key|label|anchor|final|flux16 standard|safe|flux8 standard|safe|qwen standard|safe
        // (Python _ui_preset_info, verified against the backend 2026-12-14;
        // /ui-info is the live truth, this table is only the old-backend fallback.)
        var presetRows = new[]
        {
            "iphone|iPhone|bottom|1320x2860|1328x2864|960x2080|768x1664|576x1248|896x1952|672x1472",
            "ipad|iPad|bottom|1320x1760|1328x1760|1008x1344|960x1280|768x1024|1152x1536|864x1152",
            "ultrawide|Ultrawide|center|3754x1056|3760x1056|2560x720|2048x576|1536x432|2496x704|1920x544",
            "mac|Mac|center|3024x1964|3024x1968|1760x1152|1360x880|1056x688|1632x1056|1248x800",
            "3840|3840x2160|center|3840x2160|3840x2160|1920x1088|1456x816|1136x640|1760x992|1312x736",
            "2560|2560x1440|center|2560x1440|2560x1440|1792x1008|1456x816|1136x640|1760x992|1312x736",
            "1920|1920x1080|center|1920x1080|1920x1088|1280x720|1456x816|1136x640|1760x992|1312x736",
        };
        var failures = new List<string>();
        foreach (var row in presetRows)
        {
            var c = row.Split('|');
            foreach (var (info, fluxStandard, fluxSafe, modeKey) in new[]
                     { (gb16, c[4], c[5], "full"), (gb8, c[6], c[7], "standard") })
            {
                var preset = NativeJson.Obj(info.Presets, c[0]);
                if (preset == null) { failures.Add(info.Profile + " " + c[0] + " missing"); continue; }
                var flux = NativeJson.Obj(preset, "flux");
                if (NativeJson.Str(preset, "label") != c[1] || NativeJson.Str(preset, "anchor") != c[2]
                    || Size(preset["final"]) != c[3]
                    || NativeJson.Str(NativeJson.Obj(flux, "standard"), "key") != modeKey
                    || Size(NativeJson.Obj(flux, "standard")?["generation"]) != fluxStandard
                    || NativeJson.Str(NativeJson.Obj(flux, "safe"), "key") != "safe"
                    || Size(NativeJson.Obj(flux, "safe")?["generation"]) != fluxSafe)
                    failures.Add(info.Profile + " " + c[0]);
            }
            var qwen = NativeJson.Obj(NativeJson.Obj(gb16.Presets, c[0]), "qwen");
            if (Size(qwen?["standard"]) != c[8] || Size(qwen?["safe"]) != c[9]
                || NativeJson.Obj(gb8.Presets, c[0])?["qwen"] != null)
                failures.Add("qwen " + c[0]);
        }
        Check(failures.Count == 0 && gb16.Presets.Count == 7 && gb8.Presets.Count == 7,
              "mirrored presets equal Python for both profiles, Qwen 16GB only "
              + string.Join("; ", failures));

        // key|kind|16 standard native|final|safe native|final|8 standard native|final|safe native|final
        var planRows = new[]
        {
            "iphone|fixed|960x2080|1320x2860|704x1520|1320x2860|704x1520|1320x2860|544x1184|1320x2860",
            "ipad|fixed|1232x1648|1320x1760|864x1152|1320x1760|864x1152|1320x1760|672x896|1320x1760",
            "ultrawide|fixed|2560x720|3754x1056|1536x432|3754x1056|1536x432|3754x1056|1152x320|3754x1056",
            "mac|fixed|1744x1136|3024x1964|1232x800|3024x1964|1232x800|3024x1964|960x624|3024x1964",
            "3840|fixed|1920x1088|3840x2160|1280x720|3840x2160|1280x720|3840x2160|1024x576|3840x2160",
            "2560|fixed|1920x1088|2560x1440|1280x720|2560x1440|1280x720|2560x1440|1024x576|2560x1440",
            "1920|fixed|1920x1088|1920x1080|1280x720|1920x1080|1280x720|1920x1080|1024x576|1920x1080",
            "square|shape|1440x1440|1440x1440|1024x1024|1024x1024|1024x1024|1024x1024|768x768|768x768",
            "landscape|shape|1920x1088|1920x1088|1280x720|1280x720|1280x720|1280x720|1024x576|1024x576",
            "portrait|shape|1088x1568|1088x1568|832x1216|832x1216|832x1216|832x1216|640x928|640x928",
        };
        failures.Clear();
        foreach (var row in planRows)
        {
            var c = row.Split('|');
            foreach (var (info, first) in new[] { (gb16, 2), (gb8, 6) })
                foreach (var (resolution, at) in new[] { ("standard", first), ("safe", first + 2) })
                {
                    var plan = NativeJson.Obj(NativeJson.Obj(info.CreatePlans, c[0]), resolution);
                    if (NativeJson.Str(plan, "kind") != c[1] || Size(plan?["native"]) != c[at]
                        || Size(plan?["final"]) != c[at + 1])
                        failures.Add(info.Profile + " " + c[0] + " " + resolution);
                }
        }
        Check(failures.Count == 0 && gb16.CreatePlans.Count == 10 && gb8.CreatePlans.Count == 10
              && !gb16.FromServer && gb16.ProfileNote!.Contains("Direct 7680x2160 generation is never claimed")
              && gb8.ProfileNote!.Contains("NOT full-res generation"),
              "mirrored create plans equal Python for both profiles " + string.Join("; ", failures));
        Check(NativeUiInfo.Mirrored("anything-else").Profile == "8gb", "unknown profile mirrors safe 8GB, never 16GB");
        var gb12 = NativeUiInfo.Mirrored("12gb");
        Check(gb12.Profile == "12gb" && gb12.Presets.Count == 7
              && Size(NativeJson.Obj(NativeJson.Obj(NativeJson.Obj(gb12.Presets, "iphone"), "flux"), "standard")?["generation"]) == "896x1952"
              && Size(NativeJson.Obj(NativeJson.Obj(NativeJson.Obj(gb12.Presets, "ultrawide"), "flux"), "standard")?["generation"]) == "2496x704"
              && NativeJson.Obj(gb12.Presets, "iphone")?["qwen"] == null
              && Size(NativeJson.Obj(NativeJson.Obj(gb12.CreatePlans, "3840"), "standard")?["native"]) == "1632x912"
              && Size(NativeJson.Obj(NativeJson.Obj(gb12.CreatePlans, "square"), "standard")?["native"]) == "1248x1248"
              && gb12.ProfileNote!.Contains("no Qwen wallpaper"),
              "mirrored 12GB tables: bigger than 8GB, optional Qwen Edit, no Qwen wallpaper");

        // ---- size detail: native generation versus final file ---------
        var models = Wire(new JsonArray(
            new JsonObject { ["key"] = "qwen_outpaint", ["engine"] = "qwen",
                             ["label"] = "Qwen 2.1 Outpaint", ["installed"] = true },
            new JsonObject { ["key"] = "q6_k", ["engine"] = "flux",
                             ["label"] = "FLUX.1 Fill Q6_K", ["installed"] = true },
            new JsonObject { ["key"] = "q3_k_s", ["engine"] = "flux",
                             ["label"] = "FLUX.1 Fill Q3_K_S", ["installed"] = false }));
        JsonObject Route(string kind, string? preset = null, string? output = null) => new()
            { ["route"] = kind, ["preset"] = preset, ["output"] = output };
        string Detail(JsonObject? r, NativeSettings s, NativeUiInfo? info = null,
                      JsonArray? chooser = null, (int, int)? input = null, int batch = 0) =>
            NativeText.SizeDetail(r, s, info ?? gb16, chooser ?? models, input, batch);

        var extend = new NativeSettings { Action = "extend", Model = "qwen_outpaint" };
        Check(Detail(Route("extend", "iphone"), extend)
                  == "Qwen 2.1 Outpaint · native generation 896x1952 · final file 1320x2860 · 25 steps a stage (auto)",
              "Qwen extend detail: final native, exact final, 25 auto steps a stage");
        extend.Model = "q6_k"; extend.Resolution = "safe"; extend.Steps = 12;
        Check(Detail(Route("extend", "iphone"), extend)
                  == "FLUX.1 Fill Q6_K · native generation 960x2080 · final file 1320x2860 · 12 steps (override)",
              "FLUX Safe extend detail with a steps override");
        extend.Resolution = "standard"; extend.Steps = null; extend.Ultrawide7680 = true;
        Check(Detail(Route("extend", "ultrawide"), extend)
                  .Contains("native generation 3760x1056 · final file 7680x2160 "
                            + "(Lanczos resize, NOT native 7680 generation) · 28 steps (auto)"),
              "7680 is a resize, never claimed as native generation");
        extend.Ultrawide7680 = false; extend.Transparent = true;
        extend.AlsoMake = new List<string> { "iphone", "mac", "3840" };
        var batchDetail = Detail(Route("extend", "iphone"), extend, batch: 50);
        Check(batchDetail.Contains("Transparent version does not apply to Extend.")
              && batchDetail.Contains("Also making mac, 3840 per photo (3 frames x 50 photos)."),
              "extend batch detail names the extra frames and the transparency limit");
        extend.Transparent = false;
        Check(Detail(Route("extend", "iphone"), extend, chooser: new JsonArray())
                  .Contains("No wallpaper model is installed, so Extend cannot run yet."),
              "extend with no model says so instead of inventing sizes");
        var gb8Settings = new NativeSettings { Action = "extend", Model = "q3_k_s" };
        Check(Detail(Route("extend", "iphone"), gb8Settings, gb8)
                  .Contains("native generation 768x1664 · final file 1320x2860"),
              "8GB extend detail is honest about the smaller native frame");

        var create = new NativeSettings { Action = "create" };
        Check(Detail(Route("create", output: "3840"), create)
                  == "Native generation 1920x1088 · final file 3840x2160 "
                     + "(Lanczos sizing, not an AI upscale) · 4 steps",
              "fixed create detail: disclosed native, Lanczos final");
        create.Steps = 20;
        Check(Detail(Route("create", output: "square"), create)
                  == "Native generation 1440x1440 · final file 1440x1440 · 4 steps "
                     + "Steps override ignored: Klein is fixed at 4.",
              "shape create is native-sized and Klein steps stay 4");
        var edit = new NativeSettings { Action = "edit" };
        Check(Detail(Route("edit"), edit, input: (1080, 1440))
                  == "Native about 864x1152 (1 MP, 16px grid) · final file 1080x1440 exact · 4 steps",
              "edit detail matches Python edit_native_estimate");
        edit.Resolution = "safe";
        Check(Detail(Route("edit"), edit, input: (1080, 1440), batch: 3)
                  .Contains("Native about 672x896 (0.6 MP, 16px grid) · final file each original size exact"),
              "Safe edit batch detail");

        var mask = new NativeSettings { Action = "mask_edit", Model = "qwen_outpaint", MaskFeather = 6 };
        Check(Detail(Route("mask_edit"), mask, input: (4000, 3000))
                  == "FLUX.1 Fill Q6_K · native 1408x1056 (16px grid) · final file 4000x3000 exact "
                     + "· 28 steps (auto) · mask grown 8px, feather 6px",
              "mask detail: Qwen chooser still picks installed FLUX Fill, Python capped native size");
        Check(Detail(Route("mask_edit"), mask, chooser: new JsonArray(models[0]!.DeepClone()),
                     input: (800, 600))
                  .Contains("No FLUX.1 Fill model is installed, so Paint area cannot run yet"),
              "mask edit without Fill names the missing pack");
        var upscale = new NativeSettings { Action = "upscale", UpscaleModel = "remacri", Steps = 9 };
        var upscaleDetail = Detail(Route("upscale"), upscale, input: (800, 600));
        Check(upscaleDetail.Contains("4x foolhardy Remacri (non-commercial)")
              && upscaleDetail.Contains("deterministic, 1 result")
              && upscaleDetail.Contains("no sampler steps, so phase and elapsed only")
              && upscaleDetail.Contains("Steps do not apply to this tool."),
              "upscale detail: licence, deterministic, no steps");
        Check(Detail(Route("upscale"), new NativeSettings { Action = "upscale" }, batch: 4)
                  .Contains("each photo validated on its turn; one over the caps fails alone"),
              "batch upscale validates per photo");
        Check(Detail(Route("background"), new NativeSettings
                  { Action = "background", BackgroundMethod = "solid" }, input: (800, 600))
                  == "No model · final file 800x600 exact"
              && Detail(Route("background"), new NativeSettings { Action = "background" },
                        input: (800, 600))
                  .Contains("BiRefNet matte 1024x1024 on CPU · final file 800x600 exact"),
              "background detail for both methods");
        var justLogo = new NativeSettings { Action = "logo" };
        Check(Detail(Route("logo"), justLogo, input: (1920, 1080))
                  == "FLUX.2 Klein native about 1328x752 (1 MP, 16px grid) · 4 steps, then background removal · transparent PNG, empty margins trimmed (final size on the result) · opaque Klein intermediate kept",
              "logo detail: Klein canvas, both stages, and no invented trimmed size");
        justLogo.TrimLogo = false; justLogo.Resolution = "safe"; justLogo.Steps = 20;
        Check(Detail(Route("logo"), justLogo, input: (1920, 1080))
                  .Contains("transparent PNG 1920x1080 exact, margins kept")
              && Detail(Route("logo"), justLogo, input: (1920, 1080))
                  .Contains("Steps override ignored: Klein is fixed at 4.")
              && Detail(Route("logo"), new NativeSettings { Action = "logo", TrimLogo = false }, batch: 5)
                  .Contains("transparent PNG each original size exact"),
              "untrimmed logo keeps the exact frame, batch included; Klein steps stay 4");
        Check(Detail(null, edit) == "" && Detail(Route("mystery"), edit) == "",
              "no route, no size line");

        Check(NativeText.ResultMeta(Wire(new JsonObject
              {
                  ["kind"] = "extend", ["native_generation_resolution"] = new JsonArray(896, 1952),
                  ["final_file_resolution"] = new JsonArray(1320, 2860),
                  ["model"] = "Qwen 2.1", ["mode"] = "full", ["seed"] = 7,
                  ["oom_fallback_from"] = "1.75 MP",
              })) == "extend  ·  Native 896x1952  ·  Final 1320x2860  ·  Qwen 2.1  ·  full  ·  seed 7  ·  OOM Safe fallback",
              "result meta keeps native and final apart and names an OOM fallback");
        Check(NativeText.ResultMeta(Wire(new JsonObject
              {
                  ["kind"] = "logo", ["output"] = "logo",
                  ["native_generation_resolution"] = new JsonArray(1328, 752),
                  ["final_file_resolution"] = new JsonArray(1500, 500),
                  ["model"] = "FLUX.2 Klein", ["seed"] = 4242L, ["trim_logo"] = true,
                  ["intermediate_file"] = "table-logo-klein.png",
              })).Contains("Final 1500x500")
              && NativeText.ResultMeta(Wire(new JsonObject
                  { ["kind"] = "logo", ["trim_logo"] = true,
                    ["intermediate_file"] = "k.png" }))
                  .Contains("transparent PNG, empty margins trimmed  ·  Klein intermediate kept")
              && NativeText.ResultMeta(Wire(new JsonObject
                  { ["kind"] = "logo", ["trim_logo"] = false }))
                  .Contains("margins kept"),
              "logo card meta: the trimmed final size, the tick, and the kept intermediate");
        // WebP display decode: content magic, exact-size and thumbnail bodies.
        var webp = new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 1, 2, 3, 4,
                                (byte)'W', (byte)'E', (byte)'B', (byte)'P', 9 };
        Check(NativeWebP.IsWebP(webp)
              && !NativeWebP.IsWebP(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' })
              && !NativeWebP.IsWebP(webp.Take(11).ToArray())
              && !NativeWebP.IsWebP(Array.Empty<byte>()),
              "WebP judged by RIFF/WEBP magic, not the file name");
        var exact = NativeWebP.DecodeBody(webp);
        var thumbBody = NativeWebP.DecodeBody(webp, 128, 96);
        Check(Keys(exact) == "image_base64"
              && Convert.FromBase64String(NativeJson.Str(exact, "image_base64")!).SequenceEqual(webp)
              && Keys(thumbBody) == "image_base64,max_width,max_height"
              && NativeJson.Int(Wire(thumbBody), "max_width") == 128
              && NativeJson.Int(Wire(thumbBody), "max_height") == 96
              && Keys(NativeWebP.DecodeBody(webp, 128)) == "image_base64",
              "/decode-webp body: original bytes, bounds only as a pair");
        Check(NativeJson.Size(new JsonArray(1)) == null && NativeJson.SizeText(null) == "?"
              && NativeJson.Int(new JsonObject { ["x"] = 2.9 }, "x") == 2
              && NativeJson.Str(null, "x") == null,
              "JSON readers tolerate missing and misshapen fields");

        // ---- task-first window: old actions, nothing removed ----------
        // panhead2016's four tasks over the backend's unchanged actions
        // (decide_route).  Saved prompts, history and restored queues
        // still carry the old names, so every one must land somewhere
        // sensible and round-trip back to itself.
        var oldActions = new[]
        {
            // action|task|edit mode
            "extend|wallpaper|whole", "edit|edit|whole",
            "logo|edit|logo", "mask_edit|edit|mask_edit", "background|edit|background",
            "create|create|whole", "upscale|upscale|whole",
            "auto|auto|whole",
        };
        Check(oldActions.All(row =>
              {
                  var c = row.Split('|');
                  return NativeTasks.TaskForAction(c[0]) == c[1]
                      && NativeTasks.EditModeForAction(c[0]) == c[2]
                      && NativeTasks.ActionFor(c[1], c[2]) == c[0];
              }),
              "every action, logo included, maps to a task and mode and round-trips back to itself");
        Check(NativeTasks.TaskForAction(null) == "auto" && NativeTasks.TaskForAction("") == "auto"
              && NativeTasks.TaskForAction("  ") == "auto"
              && NativeTasks.TaskForAction("wallpaper") == "auto"
              && NativeTasks.TaskForAction("mystery") == "auto"
              && NativeTasks.EditModeForAction(null) == "whole"
              && NativeTasks.EditModeForAction("mystery") == "whole"
              && NativeTasks.TaskForAction(" Extend ") == "wallpaper"
              && NativeTasks.EditModeForAction("MASK_EDIT") == "mask_edit"
              && NativeTasks.EditModeForAction(" Logo ") == "logo",
              "blank or unknown actions read as Auto, whole image; case and spaces tolerated");
        Check(NativeTasks.ActionFor("wallpaper") == "extend"
              && NativeTasks.ActionFor("edit") == "edit"
              && NativeTasks.ActionFor("edit", "whole") == "edit"
              && NativeTasks.ActionFor("edit", "logo") == "logo"
              && NativeTasks.ActionFor("edit", "mask_edit") == "mask_edit"
              && NativeTasks.ActionFor("edit", "background") == "background"
              && NativeTasks.ActionFor("edit", "mystery") == "edit"
              && NativeTasks.ActionFor("create") == "create"
              && NativeTasks.ActionFor("upscale") == "upscale"
              && NativeTasks.ActionFor("auto") == "auto"
              && NativeTasks.ActionFor("mystery") == "auto"
              && NativeTasks.ActionFor("wallpaper", "background") == "extend"
              && NativeTasks.ActionFor("auto", "mask_edit") == "auto"
              && NativeTasks.ActionFor("auto", "logo") == "auto"
              && NativeTasks.ActionFor("wallpaper", "logo") == "extend",
              "task to backend action; an edit mode only speaks inside Edit image, and Auto never routes to logo");
        Check(NativeTasks.PrimaryTasks.SequenceEqual(new[] { "wallpaper", "edit", "create", "upscale" })
              && NativeTasks.EditModes.SequenceEqual(new[] { "whole", "logo", "mask_edit", "background" })
              && NativeTasks.PrimaryTasks.Select(NativeTasks.TaskLabel).SequenceEqual(
                     new[] { "Wallpaper", "Edit", "Create", "Upscale" })
              && NativeTasks.TaskLabel("auto") == "Auto" && NativeTasks.TaskLabel("mystery") == "Auto"
              && NativeTasks.EditModes.Select(NativeTasks.EditModeLabel).SequenceEqual(
                     new[] { "Change something", "Cut out a logo", "Paint an area", "Remove background" }),
              "four main tasks in screen order, Auto in Advanced, Cut out a logo second in Edit, plain labels");

        // The wallpaper prompt: exact text, empty box only.
        Check(NativeTasks.BackgroundPrompt
              == "the same scene and background continuing naturally in every direction, matching the exact location, architecture, landscape, furniture, surfaces, colors, lighting, shadows, perspective, focus, depth of field, and photographic grain, realistic geometry and scale, plain uncluttered continuation, no unrelated objects, text, logos, or repeated elements",
              "background prompt is the exact approved text");
        Check(NativeTasks.PrefillWallpaperPrompt(null) == NativeTasks.BackgroundPrompt
              && NativeTasks.PrefillWallpaperPrompt("") == NativeTasks.BackgroundPrompt
              && NativeTasks.PrefillWallpaperPrompt("   ") == NativeTasks.BackgroundPrompt
              && NativeTasks.PrefillWallpaperPrompt("\t\r\n ") == NativeTasks.BackgroundPrompt,
              "wallpaper prompt prefills a blank or whitespace-only box");
        Check(NativeTasks.PrefillWallpaperPrompt("quiet lake at dusk") == "quiet lake at dusk"
              && NativeTasks.PrefillWallpaperPrompt("  my own words  ") == "  my own words  "
              && NativeTasks.PrefillWallpaperPrompt("x") == "x"
              && NativeTasks.PrefillWallpaperPrompt(NativeTasks.BackgroundPrompt + " edited")
                     == NativeTasks.BackgroundPrompt + " edited",
              "a typed or restored prompt is never overwritten, spaces and edits included");
        Check(NativeTasks.PrefillWallpaperPrompt(NativeTasks.OldBackgroundPrompt)
                    == NativeTasks.BackgroundPrompt
              && NativeTasks.PrefillWallpaperPrompt(NativeTasks.OldBackgroundPrompt + " edited")
                    == NativeTasks.OldBackgroundPrompt + " edited",
              "exact pre-v6 prefill upgrades, an edited copy does not");

        // What each task shows.  Upscale and Remove background take no
        // prompt, Create takes no image, Edit and Upscale pick no size.
        Check(NativeTasks.ShowsPrompt("wallpaper") && NativeTasks.ShowsPrompt("edit")
              && NativeTasks.ShowsPrompt("edit", "whole") && NativeTasks.ShowsPrompt("edit", "logo")
              && NativeTasks.ShowsPrompt("edit", "mask_edit")
              && !NativeTasks.ShowsPrompt("edit", "background")
              && NativeTasks.ShowsPrompt("create") && !NativeTasks.ShowsPrompt("upscale")
              && NativeTasks.ShowsPrompt("auto") && NativeTasks.ShowsPrompt("auto", "background")
              && NativeTasks.ShowsPrompt("mystery"),
              "prompt box: hidden for Upscale and Remove background only, Auto keeps it");
        Check(NativeTasks.RequiresPrompt("edit") && NativeTasks.RequiresPrompt("create")
              && NativeTasks.RequiresPrompt("mask_edit")
              && !NativeTasks.RequiresPrompt("logo") && !NativeTasks.RequiresPrompt("extend")
              && !NativeTasks.RequiresPrompt("upscale") && !NativeTasks.RequiresPrompt("background")
              && !NativeTasks.RequiresPrompt(null),
              "a blank box runs Cut out a logo and background-only Extend; edit/create/mask still ask");
        Check(NativeTasks.PromptKey("wallpaper") == "wallpaper"
              && NativeTasks.PromptKey("edit", "whole") == "edit"
              && NativeTasks.PromptKey("edit", "logo") == "edit:logo"
              && NativeTasks.PromptKey("edit", "mask_edit") == "edit:mask_edit"
              && NativeTasks.PromptKey("edit", "background") == "edit:background"
              && NativeTasks.PromptKey("create", "logo") == "create"
              && NativeTasks.PromptKeys.Distinct().Count() == NativeTasks.PromptKeys.Length
              && NativeTasks.PromptKeys.Contains("edit:logo"),
              "one prompt slot per task and Edit mode; Whole image keeps the old edit key");
        Check(NativeTasks.ShowsImage("wallpaper") && NativeTasks.ShowsImage("edit")
              && !NativeTasks.ShowsImage("create") && NativeTasks.ShowsImage("upscale")
              && NativeTasks.ShowsImage("auto")
              && NativeTasks.RequiresImage("wallpaper") && NativeTasks.RequiresImage("edit")
              && NativeTasks.RequiresImage("upscale") && !NativeTasks.RequiresImage("create")
              && !NativeTasks.RequiresImage("auto"),
              "image area: Create shows none (backend ignores it), Auto shows but never requires");
        Check(NativeTasks.ShowsSizes("wallpaper") && NativeTasks.ShowsSizes("create")
              && NativeTasks.ShowsSizes("auto") && !NativeTasks.ShowsSizes("edit")
              && !NativeTasks.ShowsSizes("upscale"),
              "size picker: wallpaper, create and Advanced Auto only");

        // Size groups, as decide_route allows them: Extend refuses
        // Original and the shapes, Create refuses Original, Auto keeps
        // the whole catalog.  No output is lost anywhere.
        Check(NativeTasks.WallpaperPrimarySizes.SequenceEqual(new[] { "iphone", "ipad", "ultrawide", "mac" })
              && NativeTasks.WallpaperMoreSizes.SequenceEqual(new[] { "3840", "2560", "1920", "auto" })
              && NativeTasks.CreatePrimarySizes.SequenceEqual(
                     new[] { "square", "landscape", "portrait", "iphone", "ipad", "ultrawide", "mac" })
              && NativeTasks.CreateMoreSizes.SequenceEqual(new[] { "3840", "2560", "1920", "auto" })
              && NativeTasks.AutoSizes.SequenceEqual(NativeCatalog.Outputs.Select(o => o.Key)),
              "size buttons and More sizes, Auto keeps the full old catalog in picker order");
        Check(NativeCatalog.FixedOutputs.All(k => NativeTasks.SizesFor("wallpaper").Contains(k))
              && NativeCatalog.FixedOutputs.All(k => NativeTasks.SizesFor("create").Contains(k))
              && NativeCatalog.ShapeOutputs.All(k => NativeTasks.SizesFor("create").Contains(k))
              && !NativeTasks.SizesFor("wallpaper").Contains("original")
              && !NativeCatalog.ShapeOutputs.Any(k => NativeTasks.SizesFor("wallpaper").Contains(k))
              && !NativeTasks.SizesFor("create").Contains("original")
              && NativeTasks.SizesFor("auto").Contains("original")
              && NativeTasks.OutputFor("edit", null) == "original",
              "every frame and shape preserved; Original lives in Edit and Auto, never offered where refused");
        Check(new[] { "wallpaper", "create", "auto" }.All(t =>
                  NativeTasks.SizesFor(t).Distinct().Count() == NativeTasks.SizesFor(t).Length
                  && !NativeTasks.PrimarySizesFor(t).Intersect(NativeTasks.MoreSizesFor(t)).Any())
              && NativeTasks.SizesFor("edit").Length == 0 && NativeTasks.SizesFor("upscale").Length == 0
              && NativeTasks.PrimarySizesFor("auto").Length == 0
              && NativeTasks.MoreSizesFor("auto").SequenceEqual(NativeTasks.AutoSizes),
              "buttons and combo never repeat a size; Edit and Upscale offer none");
        Check(NativeTasks.IsPrimarySize("wallpaper", "ultrawide")
              && !NativeTasks.IsPrimarySize("wallpaper", "3840")
              && !NativeTasks.IsPrimarySize("wallpaper", "auto")
              && NativeTasks.IsPrimarySize("create", "square")
              && NativeTasks.IsPrimarySize("create", "mac")
              && !NativeTasks.IsPrimarySize("create", "1920")
              && !NativeTasks.IsPrimarySize("auto", "iphone")
              && !NativeTasks.IsPrimarySize("edit", "original")
              && !NativeTasks.IsPrimarySize("wallpaper", null),
              "primary size means a button, not the More sizes combo");

        // Old settings landing on a task: a size the task offers is
        // kept, a refused or ignored one maps to the honest default.
        Check(NativeTasks.SizesFor("wallpaper").All(k => NativeTasks.OutputFor("wallpaper", k) == k)
              && NativeTasks.SizesFor("create").All(k => NativeTasks.OutputFor("create", k) == k)
              && NativeTasks.AutoSizes.All(k => NativeTasks.OutputFor("auto", k) == k),
              "a valid saved size is kept as-is, Auto-on-Extend and Auto-on-Create included");
        Check(new[] { "original", "square", "landscape", "portrait", "upscale", "background", "logo", "mystery", "", null }
                  .All(k => NativeTasks.OutputFor("wallpaper", k) == "iphone")
              && new[] { "original", "upscale", "background", "mystery", "", null }
                  .All(k => NativeTasks.OutputFor("create", k) == "square")
              && new[] { "ultrawide", "square", "auto", "original", "background", "logo", "mystery", null }
                  .All(k => NativeTasks.OutputFor("edit", k) == "original")
              && new[] { "ultrawide", "original", "auto", "upscale", "mystery", null }
                  .All(k => NativeTasks.OutputFor("upscale", k) == "auto")
              && new[] { "upscale", "background", "mystery", "", null }
                  .All(k => NativeTasks.OutputFor("auto", k) == "auto")
              && NativeTasks.OutputFor("wallpaper", " Ultrawide ") == "ultrawide",
              "refused, ignored, route-token and unknown sizes map to iPhone/Square/Original/Auto");

        // The restore paths end to end, through the real settings shape:
        // a wallpaper preset, a background history tweak carrying the
        // route token, a mask queue, an Auto preset on Original.
        NativeSettings Restored(string action, string output) => new NativeSettings().With(Wire(
            new JsonObject { ["action"] = action, ["output"] = output }));
        var restoredWallpaper = Restored("extend", "ultrawide");
        var restoredCutout = Restored("background", "background");
        var restoredMask = Restored("mask_edit", "3840");
        var restoredAuto = Restored("auto", "original");
        Check(NativeTasks.TaskForAction(restoredWallpaper.Action) == "wallpaper"
              && NativeTasks.OutputFor("wallpaper", restoredWallpaper.Output) == "ultrawide"
              && NativeTasks.TaskForAction(restoredCutout.Action) == "edit"
              && NativeTasks.EditModeForAction(restoredCutout.Action) == "background"
              && NativeTasks.OutputFor("edit", restoredCutout.Output) == "original"
              && !NativeTasks.ShowsPrompt("edit", NativeTasks.EditModeForAction(restoredCutout.Action))
              && NativeTasks.EditModeForAction(restoredMask.Action) == "mask_edit"
              && NativeTasks.OutputFor("edit", restoredMask.Output) == "original"
              && NativeTasks.TaskForAction(restoredAuto.Action) == "auto"
              && NativeTasks.OutputFor("auto", restoredAuto.Output) == "original",
              "restored preset, history and queue settings land on the right task, mode and size");

        // ---- scrolling and deleting (panhead2016, 2026-12-14) ----------------
        // "You can't scroll on the right side where the history is":
        // the range and the wheel arithmetic the panels now share.
        Check(LayoutLogic.ClampScroll(-50, 3000, 800) == 0
              && LayoutLogic.ClampScroll(9999, 3000, 800) == 2200
              && LayoutLogic.ClampScroll(400, 500, 800) == 0,
              "scroll positions clamp to the real range; short content has one position");
        Check(LayoutLogic.WheelScrollY(1000, 120, 3, 30, 4000, 800) == 910
              && LayoutLogic.WheelScrollY(1000, -120, 3, 30, 4000, 800) == 1090
              && LayoutLogic.WheelScrollY(2200, 720, 3, 30, 3000, 800) == 1660
              && LayoutLogic.WheelScrollY(10, 1200, 3, 30, 3000, 800) == 0
              && LayoutLogic.WheelScrollY(2190, -1200, 3, 30, 3000, 800) == 2200,
              "a notch is the user's lines at the real DPI, six notches 540px at 144, ends stop");
        Check(LayoutLogic.WheelScrollY(1000, 30, 3, 30, 4000, 800) == 978
              && LayoutLogic.WheelScrollY(1000, 1, 3, 30, 4000, 800) == 999
              && LayoutLogic.WheelScrollY(1000, -120, -1, 30, 4000, 800) == 1720
              && LayoutLogic.WheelScrollY(1000, 0, 3, 30, 4000, 800) == 1000,
              "touchpad fractions stay proportional, page-at-a-time honoured, no delta no move");

        // "a 'delete' button ... delete it from history, and then also
        // delete the actual file from the output": the exact contract,
        // and a batch that cannot point at the missing file afterwards.
        Check(Keys(NativeDelete.Body("a.png", null)) == "file"
              && Keys(NativeDelete.Body("a.png", "")) == "file"
              && Keys(NativeDelete.Body("a.png", "h1")) == "file,id"
              && NativeJson.Str(Wire(NativeDelete.Body("a.png", "h1")), "id") == "h1",
              "/delete-result body: file always, history id only when really known");
        Check(NativeDelete.ConfirmText("logo.png", false).Contains("logo.png")
              && NativeDelete.ConfirmText("logo.png", false).Contains("history entry")
              && NativeDelete.ConfirmText("logo.png", false).Contains("actual output file")
              && !NativeDelete.ConfirmText("logo.png", false).Contains("current input")
              && NativeDelete.ConfirmText("logo.png", true).Contains("input will be cleared"),
              "one confirmation names the file, both deletions, and the input when it is one");
        var deletedItem = new NativeBatchItem
        {
            Status = "done", Detail = "Done \u00b7 1 frame(s) saved", OutputsDone = 1,
            CompletedOutputs = new() { "iphone" },
            ResultFiles = new() { "gone.png" },
            OutputResults = new() { ["iphone"] = new() { "gone.png" } },
        };
        var keptItem = new NativeBatchItem
        {
            Status = "done", Detail = "Done \u00b7 2 frame(s) saved", OutputsDone = 2,
            CompletedOutputs = new() { "iphone", "mac" },
            ResultFiles = new() { "gone.png", "kept.png" },
            OutputResults = new()
            {
                ["iphone"] = new() { "gone.png" }, ["mac"] = new() { "kept.png" },
            },
        };
        var queuedItem = new NativeBatchItem { Status = "queued", Detail = "Queued" };
        var scrubbed = new List<NativeBatchItem> { deletedItem, keptItem, queuedItem };
        Check(NativeDelete.ScrubBatch(scrubbed, "gone.png") == 4
              && NativeDelete.ScrubBatch(scrubbed, "gone.png") == 0
              && deletedItem.ResultFiles.Count == 0
              && deletedItem.OutputResults["iphone"].Count == 0
              && keptItem.ResultFiles.SequenceEqual(new[] { "kept.png" })
              && queuedItem.Detail == "Queued",
              "delete scrubs every ZIP and recorded-result reference, once, and nothing else");
        Check(deletedItem.Status == "done" && deletedItem.OutputsDone == 1
              && deletedItem.CompletedOutputs.SequenceEqual(new[] { "iphone" })
              && NativeBatchStore.Todo(deletedItem, new[] { "iphone" }).Count == 0
              && deletedItem.Detail == "Done \u00b7 output deleted"
              && keptItem.Detail == "Done \u00b7 2 frame(s) saved",
              "a deleted done photo stays done on resume, never quietly regenerated");
        var savedAfterDelete = NativeBatchStore.Serialize(
            new NativeBatchState { Items = scrubbed });
        Check(!savedAfterDelete.Contains("gone.png") && savedAfterDelete.Contains("kept.png")
              && NativeBatchStore.Deserialize(savedAfterDelete)!.Items
                     .SelectMany(i => i.ResultFiles).SequenceEqual(new[] { "kept.png" }),
              "the saved queue on disk carries no missing file into resume or the ZIP");

        Check(NativeDelete.DeletedNames(Wire(new JsonObject
                  {
                      ["transparent_files"] = new JsonArray("a-transparent.png"),
                      ["intermediate_files"] = new JsonArray("a-klein.png", "a.png"),
                  }), "a.png").SequenceEqual(new[] { "a.png", "a-transparent.png", "a-klein.png" })
              && NativeDelete.DeletedNames(Wire(new JsonObject
                  { ["intermediate_file"] = "logo-klein.png" }), "logo.png")
                  .SequenceEqual(new[] { "logo.png", "logo-klein.png" })
              && NativeDelete.DeletedNames(new JsonObject(), "a.png")
                  .SequenceEqual(new[] { "a.png" })
              && NativeDelete.DeletedNames(null, "a.png").SequenceEqual(new[] { "a.png" })
              && NativeDelete.ConfirmText("logo.png", false, hasIntermediate: true)
                  .Contains("opaque stage-1 intermediate is deleted with it")
              && !NativeDelete.ConfirmText("logo.png", false).Contains("intermediate"),
              "a delete scrubs transparent and intermediate companions alike, and says so first");

        // Delete all (2.0.3): one confirmation for the whole folder,
        // naming the count, the folder and the undo warning; the
        // answer's deleted names and removed ids read back exactly;
        // the outcome line reports kept files with a reason.
        Check(NativeDelete.AllConfirmText(44, 40, @"C:\PanGen\output")
                  .Contains("Delete all 44 files in C:\\PanGen\\output?")
              && NativeDelete.AllConfirmText(44, 40, @"C:\PanGen\output")
                  .Contains("clears Results")
              && NativeDelete.AllConfirmText(44, 40, @"C:\PanGen\output")
                  .Contains("It cannot be undone.")
              && NativeDelete.AllConfirmText(0, 3, @"C:\PanGen\output")
                  .Contains("No result files are left")
              && NativeDelete.AllConfirmText(0, 3, @"C:\PanGen\output")
                  .Contains("3 History entries still point there"),
              "delete all confirmation names the count, the folder, and the undo warning");
        Check(NativeDelete.AllDeletedNames(Wire(new JsonObject
                  {
                      ["deleted_files"] = new JsonArray("a.png", "a-transparent.png", "a.png"),
                  })).SequenceEqual(new[] { "a.png", "a-transparent.png" })
              && NativeDelete.AllDeletedNames(new JsonObject()).Count == 0
              && NativeDelete.AllRemovedIds(Wire(new JsonObject
                  {
                      ["removed_ids"] = new JsonArray("id1", "id2"),
                  })).SequenceEqual(new[] { "id1", "id2" })
              && NativeDelete.AllRemovedIds(null).Count == 0,
              "delete all reads back the deleted names and removed history ids, deduped");
        Check(NativeDelete.AllOutcomeText(44, @"C:\PanGen\output", 0, null)
                  == "Deleted 44 files from C:\\PanGen\\output and cleared Results."
              && NativeDelete.AllOutcomeText(43, @"C:\PanGen\output", 1,
                      "locked.png: That file is in use.")
                  .Contains("Deleted 43 files")
              && NativeDelete.AllOutcomeText(43, @"C:\PanGen\output", 1,
                      "locked.png: That file is in use.")
                  .Contains("1 couldn't be deleted")
              && NativeDelete.AllOutcomeText(43, @"C:\PanGen\output", 1,
                      "locked.png: That file is in use.")
                  .Contains("locked.png: That file is in use.")
              && NativeDelete.AllOutcomeText(40, @"C:\PanGen\output", 4, null)
                  .Contains("their results and History entries were kept"),
              "delete all outcome line reports deleted and kept, with the first reason");

        // ---- transparent previews (panhead2016, 2026-12-14) ------------------
        // An upscaled transparent RAD logo showed magenta/cyan/gray
        // bars: the thumbnail dropped alpha in the backend, and the
        // window only ever checkerboarded kind == "background".  The
        // window now judges the decoded bitmap itself.
        var opaqueBgra = new byte[] { 255, 0, 255, 255, 0, 255, 255, 255 };
        Check(!NativeAlpha.BgraHasTransparency(opaqueBgra, 2, 1, 8)
              && !NativeAlpha.BgraRowHasTransparency(opaqueBgra, 2),
              "opaque pixels are opaque whatever their colours: no checkerboard for a photo");
        Check(NativeAlpha.BgraHasTransparency(
                  new byte[] { 0, 0, 220, 255, 99, 99, 99, 0 }, 2, 1, 8)
              && NativeAlpha.BgraHasTransparency(new byte[] { 0, 0, 220, 254 }, 1, 1, 4)
              && NativeAlpha.BgraHasTransparency(new byte[] { 0, 0, 220, 128 }, 1, 1, 4),
              "clear and semi-transparent alpha both count, garbage RGB under it included");
        var padded = new byte[]
        {
            1, 2, 3, 255, 0, 0, 0, 0,       // one opaque pixel, transparent-looking padding
            1, 2, 3, 255, 0, 0, 0, 0,
        };
        Check(!NativeAlpha.BgraHasTransparency(padded, 1, 2, 8)
              && NativeAlpha.BgraHasTransparency(
                     padded.Concat(new byte[] { 1, 2, 3, 0, 0, 0, 0, 0 }).ToArray(), 1, 3, 8)
              && !NativeAlpha.BgraHasTransparency(padded, 0, 2, 8),
              "stride padding is never a pixel; a later row still counts");
        Check(!NativeAlpha.BgraRowHasTransparency(ReadOnlySpan<byte>.Empty, 4)
              && !NativeAlpha.BgraHasTransparency(Array.Empty<byte>(), 4, 4, 16),
              "an empty picture has no transparency to show");

        // ---- missing models: the job that needs one, never startup -----
        JsonObject Model(string key, string toggle, bool? installed, string engine = "flux") => new()
        {
            ["key"] = key, ["installer_toggle"] = toggle,
            ["label"] = toggle + " — detail", ["engine"] = engine,
            ["installed"] = installed,
        };
        var timModels = Wire(new JsonArray
        {
            Model("q3_k_s", "FLUX.1 Fill Q3_K_S", false),
            Model("q6_k", "FLUX.1 Fill Q6_K", false),
        });
        var bigModels = Wire(new JsonArray
        {
            Model("qwen_outpaint", "Qwen 2.1 Outpaint", false, "qwen"),
            Model("q6_k", "FLUX.1 Fill Q6_K", false),
            Model("q8_0", "FLUX.1 Fill Q8_0", false),
            Model("q3_k_s", "FLUX.1 Fill Q3_K_S", false),
        });
        Check(new[] { "extend", "mask_edit", "edit", "create", "upscale", "background", "logo" }
                  .All(k => NativeModelGuidance.For(k, k, engaged: false, false, timModels) == null)
              && NativeModelGuidance.For(null, "extend", engaged: false, false, timModels) == null,
              "a fresh window nags about no model, default wallpaper task included");
        Check(NativeModelGuidance.For("upscale", "upscale", true, false, timModels) == null
              && NativeModelGuidance.For("background", "background", true, false, timModels) == null
              && NativeModelGuidance.For("upscale", "extend", true, false, timModels) == null,
              "the other install's Upscale and Remove background never hear about wallpaper or Klein models");
        var timWallpaper = NativeModelGuidance.For("extend", "extend", true, true, timModels)!;
        Check(timWallpaper.Toggle == "FLUX.1 Fill Q3_K_S"
              && timWallpaper.Text.Contains("\"FLUX.1 Fill Q3_K_S\" in Models")
              && !timWallpaper.Text.Contains("Q6_K"),
              "12GB wallpaper guidance names the light Fill only, never the quant that spills");
        var bigWallpaper = NativeModelGuidance.For(null, "extend", true, true, bigModels)!;
        Check(bigWallpaper.Text.Contains("\"Qwen 2.1 Outpaint\" or \"FLUX.1 Fill Q6_K\""),
              "16GB wallpaper guidance offers Qwen or the first Fill, from the model data");
        var qwenOnly = Wire(new JsonArray
        {
            Model("qwen_outpaint", "Qwen 2.1 Outpaint", true, "qwen"),
            Model("q6_k", "FLUX.1 Fill Q6_K", false),
        });
        Check(NativeModelGuidance.For("extend", "extend", true, true, qwenOnly) == null
              && NativeModelGuidance.For("mask_edit", "mask_edit", true, true, qwenOnly)!.Toggle
                     == "FLUX.1 Fill Q6_K"
              && NativeModelGuidance.For(null, "mask_edit", true, true, timModels)!.Text
                     .Contains("Klein cannot do a painted mask")
              && !NativeModelGuidance.For(null, "mask_edit", true, true, timModels)!.Text.Contains("Qwen"),
              "Qwen satisfies wallpaper but not a painted mask; a refused mask route still explains");
        Check(NativeModelGuidance.For("edit", "edit", true, false, timModels)!.Toggle
                  == NativeModelGuidance.KleinToggle
              && NativeModelGuidance.For("create", "create", true, false, timModels) != null
              && NativeModelGuidance.For("edit", "edit", true, true, timModels) == null
              && NativeModelGuidance.For("edit", "edit", true, null, timModels) == null,
              "Edit and Create name Klein only when it is known missing");
        Check(NativeModelGuidance.For("logo", "logo", true, false, timModels)!.Text
                  .Contains("so Cut out a logo cannot run yet")
              && NativeModelGuidance.For(null, "logo", true, false, timModels) != null
              && NativeModelGuidance.For("logo", "logo", true, true, timModels) == null
              && NativeModelGuidance.For("logo", "logo", true, null, timModels) == null,
              "Cut out a logo names missing Klein in its own sentence, refused route included");
        var unknownModels = Wire(new JsonArray { Model("q3_k_s", "FLUX.1 Fill Q3_K_S", null) });
        Check(NativeModelGuidance.For("extend", "extend", true, true, unknownModels) == null
              && NativeModelGuidance.For("mask_edit", "mask_edit", true, true, unknownModels) == null
              && NativeModelGuidance.For("extend", "extend", true, true, new JsonArray()) == null
              && NativeModelGuidance.For("extend", "extend", true, true, null) == null,
              "unknown model state never nags and never locks panhead2016 out on a guess");
        Check(NativeModelGuidance.For("extend", "auto", true, true, timModels) != null
              && NativeModelGuidance.For("edit", "auto", true, false, timModels) != null
              && NativeModelGuidance.For(null, "auto", true, false, timModels) == null,
              "Auto is judged by the route the backend chose; a refused Auto guesses nothing");
        Check(NativeModelGuidance.Append("Make wallpaper", timWallpaper)
                  == "Make wallpaper\r\n\r\n" + timWallpaper.Text
              && NativeModelGuidance.Append(
                     "\"FLUX.1 Fill Q3_K_S\" is not installed (file missing).", timWallpaper)
                     == "\"FLUX.1 Fill Q3_K_S\" is not installed (file missing)."
              && NativeModelGuidance.Append("plain", null) == "plain",
              "guidance joins the route note once; a backend error naming the toggle stands alone");
        JsonObject Packs(bool available, bool klein) => Wire(new JsonObject
        {
            ["available"] = available,
            ["packs"] = new JsonArray
            {
                new JsonObject { ["key"] = "flux2_klein_4b", ["installed"] = klein },
            },
        });
        Check(NativeModelGuidance.KleinInstalled(Packs(true, true), false) == true
              && NativeModelGuidance.KleinInstalled(Packs(true, false), true) == false
              && NativeModelGuidance.KleinInstalled(Packs(false, false), true) == true
              && NativeModelGuidance.KleinInstalled(null, false) == false
              && NativeModelGuidance.KleinInstalled(null, null) == null,
              "Klein from files on disk wins over a stale install flag; the flag is the fallback");

        // ---- ultrawide7680 stays an upscale scale ----------------------
        // Confirmed stale backend, not a preset bug (panhead2016,
        // 2026-12-14: stopping and starting fixed it).  These pin the
        // shapes anyway: the token can only ever travel as
        // upscale_scale, and output is always a real catalog value.
        var exactUpscale = new NativeSettings
        {
            Action = "upscale", Output = NativeTasks.OutputFor("upscale", "ultrawide"),
            UpscaleScale = NativeUpscale.DefaultScale((3754, 1056), 0),
        };
        var exactRoute = Wire(NativePayload.RouteBody(exactUpscale, "", true, false, false, (3754, 1056)));
        var exactJob = Wire(NativePayload.JobBody(exactUpscale, "", "upscale", false, exactUpscale.Output,
            "aQ==", null, "dock.png", (3754, 1056)));
        Check(exactUpscale.UpscaleScale == "ultrawide7680" && exactUpscale.Output == "auto"
              && NativeJson.Str(exactRoute, "upscale_scale") == "ultrawide7680"
              && NativeJson.Str(exactRoute, "output") == "auto"
              && NativeJson.Str(exactJob, "upscale_scale") == "ultrawide7680"
              && NativeJson.Str(exactJob, "output") == "auto"
              && NativeJson.Str(NativeJson.Obj(exactJob, "settings"), "upscale_scale") == "ultrawide7680",
              "3754x1056 default: ultrawide7680 as upscale_scale in route, job and settings, output auto");
        var exactToken = NativePayload.BatchOutputs("upscale", null, exactUpscale).Single();
        var exactBatchJob = Wire(NativePayload.JobBody(exactUpscale, "", "upscale", true,
            NativePayload.BatchJobOutput("upscale", exactToken), "aQ==", null, "dock.png", (3754, 1056)));
        Check(exactToken == "upscale-ultrawide7680-realesrgan"
              && NativeJson.Str(exactBatchJob, "output") == "auto"
              && NativeJson.Str(exactBatchJob, "upscale_scale") == "ultrawide7680",
              "batch queue token stays local; the job still sends output auto and the exact scale");
        var restoredExact = new NativeSettings().With(Wire(exactUpscale.ToJson()));
        var queuedExact = NativeBatchStore.Deserialize(NativeBatchStore.Serialize(
            new NativeBatchState { Settings = exactUpscale.ToJson(), Items = new() { new NativeBatchItem() } }))!;
        Check(restoredExact.UpscaleScale == "ultrawide7680" && restoredExact.Action == "upscale"
              && new NativeSettings().With(queuedExact.Settings).UpscaleScale == "ultrawide7680"
              && NativeTasks.OutputFor("upscale", "upscale") == "auto"
              && NativeTasks.OutputFor("upscale", "ultrawide7680") == "auto"
              && NativeTasks.OutputFor("auto", "ultrawide7680") == "auto"
              && NativeTasks.OutputFor("auto", "ultrawide") == "ultrawide",
              "history, preset and queue restore keep the scale; no route token becomes an output");

        // ---- backend handshake ------------------------------------------
        Check(NativeBackendBuild.Sha256Hex(System.Text.Encoding.ASCII.GetBytes("abc"))
                  == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
              "backend_build is plain lowercase SHA-256 hex, as hashlib writes it");
        Check(NativeBackendBuild.Decide("abc123", "ABC123", 3) == NativeBackendAction.Current
              && NativeBackendBuild.Decide("abc123", "def456", 0) == NativeBackendAction.Restart
              && NativeBackendBuild.Decide("abc123", null, null) == NativeBackendAction.Restart
              && NativeBackendBuild.Decide("abc123", "", 0) == NativeBackendAction.Restart,
              "matching backend kept jobs and all; missing or different build restarts when idle");
        Check(NativeBackendBuild.Decide("abc123", "def456", 1) == NativeBackendAction.WaitForJobs
              && NativeBackendBuild.Decide("abc123", null, 2) == NativeBackendAction.WaitForJobs
              && NativeBackendBuild.Decide("abc123", "def456", null) == NativeBackendAction.Restart,
              "known work is waited for; only a pre-handshake backend has no work to report");

        // ---- whose process is it -----------------------------------------
        const string installRoot = @"C:\Users\Sample User\PanGen";
        const string ownPython = @"C:\Users\Sample User\PanGen\python_embeded\python.exe";
        NativeProcessIdentity Proc(int pid, string? name, string? exe, string? cmd) =>
            new(pid, name, exe, cmd);
        var backend = Proc(10, "python", ownPython,
            "\"" + ownPython + "\" -s \"C:\\Users\\Sample User\\PanGen\\app\\wallpaper_app.py\"");
        Check(NativeProcessOwnership.IsBackend(backend, installRoot)
              && NativeProcessOwnership.IsBackend(
                     backend with { ExePath = @"D:\Python312\python.exe" }, installRoot)
              && !NativeProcessOwnership.IsBackend(backend with
                 {
                     CommandLine = "\"" + ownPython + "\" -s \"C:\\Other\\PanGen\\app\\wallpaper_app.py\"",
                 }, installRoot)
              && !NativeProcessOwnership.IsBackend(backend with
                 {
                     CommandLine = "\"" + ownPython
                         + "\" -s \"C:\\Users\\Sample User\\PanGen\\app\\..\\..\\Other\\app\\wallpaper_app.py\"",
                 }, installRoot),
              "backend proof is this folder's exact script, spaces and dot-dot included");
        Check(!NativeProcessOwnership.IsBackend(backend with { CommandLine = null }, installRoot)
              && !NativeProcessOwnership.IsBackend(backend with { Name = "notepad" }, installRoot)
              && !NativeProcessOwnership.IsBackend(backend with { Name = null }, installRoot)
              && NativeProcessOwnership.IsBackend(
                     Proc(77, "python.exe", null, null), installRoot, trackedPid: 77)
              && !NativeProcessOwnership.IsBackend(
                     Proc(78, "python", null, null), installRoot, trackedPid: 77),
              "no command line proves nothing; the tracked PID this launch started does");
        var comfy = Proc(11, "python", ownPython,
            "\"" + ownPython + "\" -s \"C:\\Users\\Sample User\\PanGen\\ComfyUI_windows_portable\\ComfyUI\\main.py\""
            + " --listen 127.0.0.1 --port 8188");
        var oldComfy = Proc(12, "python", ownPython,
            "\"" + ownPython + "\" -s main.py --listen 127.0.0.1 --port 8188");
        Check(NativeProcessOwnership.IsComfy(comfy, installRoot)
              && NativeProcessOwnership.IsComfy(oldComfy, installRoot)
              && !NativeProcessOwnership.IsComfy(oldComfy with
                 {
                     ExePath = @"D:\ComfyUI\python_embeded\python.exe",
                     CommandLine = @"""D:\ComfyUI\python_embeded\python.exe"" -s main.py --listen 127.0.0.1 --port 8188",
                 }, installRoot)
              && !NativeProcessOwnership.IsComfy(
                     comfy with { CommandLine = comfy.CommandLine!.Replace("8188", "8199") }, installRoot)
              && !NativeProcessOwnership.IsComfy(backend, installRoot)
              && !NativeProcessOwnership.IsBackend(comfy, installRoot),
              "ComfyUI proof: this folder's main.py on 8188, or its own Python by the old relative launch");
        Check(NativeProcessOwnership.NormalizeWindowsPath(@"\\?\c:/PanGen/./app/../output/")
                  == @"c:\PanGen\output"
              && NativeProcessOwnership.NormalizeWindowsPath(@"\\server\share\PanGen\app")
                  == @"\\server\share\PanGen\app"
              && NativeProcessOwnership.NormalizeWindowsPath(@"app\wallpaper_app.py") == null
              && NativeProcessOwnership.NormalizeWindowsPath(@"C:PanGen") == null
              && NativeProcessOwnership.IsUnder(installRoot + @"\app", installRoot)
              && !NativeProcessOwnership.IsUnder(installRoot + "2\\app", installRoot),
              "Windows paths settle lexically; a sibling folder with a longer name is not under the root");
        // ---- the Explorer window showing the output folder --------------
        // panhead2016, 2026-12-15: Explorer opened in the background.  The
        // native window opens it now and brings forward the window
        // the shell says is showing exactly this folder.
        const string outputFolder = @"C:\Users\Sample User\PanGen\output";
        Check(NativeExplorerFolder.SameFolder(
                  "file:///C:/Users/Sample%20User/PanGen/output", outputFolder)
              && NativeExplorerFolder.SameFolder(
                     "file:///c:/users/sample%20user/pangen/output/", outputFolder)
              && NativeExplorerFolder.SameFolder(outputFolder, outputFolder + "\\")
              && NativeExplorerFolder.SameFolder(
                     "file://server/share/PanGen/output", @"\\server\share\PanGen\output"),
              "an Explorer file: URL meets the plain path, spaces, case and trailing slash included");
        Check(!NativeExplorerFolder.SameFolder(
                   "file:///C:/Users/Sample%20User/PanGen/output2", outputFolder)
              && !NativeExplorerFolder.SameFolder(
                     "file:///C:/Users/Sample%20User/PanGen", outputFolder)
              && !NativeExplorerFolder.SameFolder(
                     "file:///C:/Users/Sample%20User/PanGen/output/old", outputFolder)
              && !NativeExplorerFolder.SameFolder("", outputFolder)
              && !NativeExplorerFolder.SameFolder(null, outputFolder)
              && !NativeExplorerFolder.SameFolder("about:blank", outputFolder),
              "never a sibling, a parent, a child, or a window showing no folder");
        Check(NativeExplorerFolder.PickWindow(new long[] { 11, 22 }, new long[] { 11 }) == 22
              && NativeExplorerFolder.PickWindow(new long[] { 11 }, new long[] { 11 }) == 11
              && NativeExplorerFolder.PickWindow(new long[] { 22 }, Array.Empty<long>()) == 22
              && NativeExplorerFolder.PickWindow(Array.Empty<long>(), new long[] { 11 }) == null,
              "the tab this click opened wins over an older inactive one; none found is none");

        // ---- History rerun ------------------------------------------------
        // panhead2016, 2026-12-15: "Rerun just doesnt work."  Entries below are
        // record_history's exact shape, the old Logo/General ones included.
        NativeHistoryRerun Rerun(JsonObject e) => NativeRerun.Normalize(Wire(e)).Rerun!;
        string? RerunError(JsonObject e) => NativeRerun.Normalize(Wire(e)).Error;

        var qwenRerun = Rerun(new JsonObject
        {
            ["file"] = "extend-ultrawide-20261215-004000.png",
            ["prompt"] = NativeTasks.OldBackgroundPrompt,
            ["prompt_sent"] = "the backend's dressed-up copy, never the user's",
            ["route"] = "extend", ["output"] = "ultrawide",
            ["model"] = "Qwen 2.1 Outpaint LoRA v2", ["model_key"] = "qwen_outpaint",
            ["seed"] = 2060537807L, ["source_name"] = "ella.jpg",
            ["settings"] = new JsonObject
            {
                ["action"] = "extend", ["output"] = "ultrawide", ["resolution"] = "standard",
                ["model"] = "qwen_outpaint", ["attempts"] = 3, ["seed"] = 2060537805L,
                ["steps"] = null, ["guidance"] = 30, ["alsomake"] = new JsonArray("iphone", "mac"),
                ["ultrawide_7680"] = false, ["auto_fallback"] = true,
            },
        });
        Check(qwenRerun.Route == "extend" && qwenRerun.Settings.Output == "ultrawide"
              && qwenRerun.Settings.Model == "qwen_outpaint" && qwenRerun.Settings.Seed == 2060537807L
              && qwenRerun.Settings.Attempts == 1 && qwenRerun.Settings.AlsoMake.Count == 0
              && qwenRerun.Settings.Steps == null && qwenRerun.Prompt == NativeTasks.BackgroundPrompt
              && qwenRerun.SourceName == "ella.jpg" && qwenRerun.NeedsImage && !qwenRerun.NeedsMask
              && NativeRerun.Summary(qwenRerun, "Qwen 2.1 Outpaint LoRA v2")
                    == "Wallpaper · Ultrawide · Qwen 2.1 Outpaint LoRA v2 · seed 2060537807",
              "Qwen ultrawide: this file's own seed, 1 candidate, no also-make, exact old prefill becomes the current one, seed in the banner line");
        var qwenJob = Wire(NativePayload.JobBody(qwenRerun.Settings, qwenRerun.Prompt, qwenRerun.Route, false,
            qwenRerun.Settings.Output, "aW1hZ2U=", null, qwenRerun.SourceName, (1200, 1600)));
        Check(NativeJson.Str(qwenJob, "action") == "extend"
              && NativeJson.Str(qwenJob, "output") == "ultrawide"
              && NativeJson.Str(qwenJob, "model") == "qwen_outpaint"
              && NativeJson.Long(qwenJob, "seed") == 2060537807L
              && NativeJson.Int(qwenJob, "attempts") == 1 && !qwenJob.ContainsKey("steps")
              && NativeJson.Str(qwenJob, "prompt") == NativeTasks.BackgroundPrompt
              && NativeJson.Long(NativeJson.Obj(qwenJob, "settings"), "seed") == 2060537807L
              && NativeJson.Arr(NativeJson.Obj(qwenJob, "settings"), "alsomake")!.Count == 0,
              "Generate after the photo is added sends the restored settings and seed, nested copy included");
        Check(Rerun(new JsonObject
              {
                  ["route"] = "extend", ["output"] = "iphone", ["seed"] = 7,
                  ["prompt"] = NativeTasks.OldBackgroundPrompt + " at dusk",
              }).Prompt == NativeTasks.OldBackgroundPrompt + " at dusk",
              "an edited old prefill is the user's own text and comes back whole");

        var created = Rerun(new JsonObject
        {
            ["route"] = "create", ["output"] = "landscape", ["seed"] = 99,
            ["prompt"] = "a pinball backglass, no text",
            ["settings"] = new JsonObject
            {
                ["action"] = "create", ["output"] = "landscape", ["resolution"] = "safe",
                ["attempts"] = 4, ["seed"] = 99, ["steps"] = 4, ["transparent"] = true,
            },
        });
        Check(created.Route == "create" && !created.NeedsImage
              && created.Settings.Output == "landscape" && created.Settings.Resolution == "safe"
              && created.Settings.Steps == null && created.Settings.Attempts == 1
              && created.Settings.Transparent && created.Settings.Seed == 99,
              "Create: no photo wanted, Klein's recorded 4 steps blanked instead of refused by the 10-to-60 box");
        var edited = Rerun(new JsonObject
        {
            ["route"] = "edit", ["output"] = "original", ["seed"] = 5, ["source_name"] = "logo.png",
            ["prompt"] = "make the letters chrome",
            ["settings"] = new JsonObject { ["action"] = "edit", ["output"] = "iphone", ["steps"] = 4 },
        });
        Check(edited.Route == "edit" && edited.Settings.Output == "original"
              && edited.Settings.Steps == null && edited.NeedsImage && edited.SourceName == "logo.png",
              "Edit is the original size whatever frame the settings copy still held");
        var masked = Rerun(new JsonObject
        {
            ["route"] = "mask_edit", ["output"] = "original", ["seed"] = 12,
            ["model_key"] = "q6_k", ["prompt"] = "empty wooden dock boards",
            ["settings"] = new JsonObject
            {
                ["action"] = "mask_edit", ["steps"] = 28, ["guidance"] = 30, ["mask_feather"] = 6,
            },
        });
        Check(masked.NeedsMask && masked.NeedsImage && masked.Settings.Output == "original"
              && masked.Settings.Steps == 28 && masked.Settings.MaskFeather == 6
              && masked.Settings.Model == "q6_k",
              "Paint an area: a real steps override and the feather survive, the mask itself never did");
        var upscaled = Rerun(new JsonObject
        {
            ["route"] = "upscale", ["output"] = "upscale", ["seed"] = null, ["prompt"] = "",
            ["settings"] = new JsonObject
            {
                ["action"] = "upscale", ["output"] = "ultrawide", ["seed"] = 123,
                ["upscale_scale"] = "ultrawide7680", ["upscale_model"] = "remacri",
            },
        });
        Check(upscaled.Settings.Output == "auto" && upscaled.Settings.Seed == null
              && upscaled.Settings.UpscaleScale == "ultrawide7680" && upscaled.Prompt == ""
              && NativeRerun.Summary(upscaled, "Remacri 4x") == "Upscale · 7680x2160 exact · Remacri 4x",
              "Upscale: the route token is not a size, a tool's null seed clears the settings copy, exact 7680 kept");
        var cutout = Rerun(new JsonObject
        {
            ["route"] = "background", ["output"] = "background", ["seed"] = null, ["prompt"] = "",
            ["settings"] = new JsonObject { ["action"] = "background", ["background_method"] = "solid" },
        });
        Check(cutout.Settings.Output == "original" && cutout.Settings.BackgroundMethod == "solid"
              && cutout.NeedsImage,
              "Remove background: original size, the method that ran");

        // Cut out a logo, recorded as the backend records it: the
        // logo action and trim tick in settings, the "logo" output
        // token, an intermediate, and a blank box that was the run.
        var logoRerun = Rerun(new JsonObject
        {
            ["route"] = "logo", ["output"] = "logo", ["seed"] = 4242L,
            ["prompt"] = "", ["prompt_sent"] = "the backend's dressed-up logo instruction",
            ["source_name"] = "table.png", ["file"] = "table-logo-4242.png",
            ["intermediate_file"] = "table-logo-klein-4242.png", ["trim_logo"] = false,
            ["settings"] = new JsonObject
            {
                ["action"] = "logo", ["output"] = "original", ["resolution"] = "safe",
                ["attempts"] = 3, ["seed"] = 4240L, ["steps"] = 4, ["trim_logo"] = false,
            },
        });
        Check(logoRerun.Route == "logo"
              && NativeTasks.TaskForAction(logoRerun.Route) == "edit"
              && NativeTasks.EditModeForAction(logoRerun.Route) == "logo"
              && logoRerun.Settings.Output == "original" && logoRerun.Prompt == ""
              && !logoRerun.Settings.TrimLogo && logoRerun.Settings.Seed == 4242L
              && logoRerun.Settings.Resolution == "safe" && logoRerun.Settings.Steps == null
              && logoRerun.NeedsImage && !logoRerun.NeedsMask
              && logoRerun.SourceName == "table.png",
              "Cut out a logo rerun: Edit mode, blank instructions kept blank, untick, this file's seed, Safe");
        Check(logoRerun.Settings.Attempts == 1
              && NativeRerun.Summary(logoRerun, "FLUX.2 Klein + background removal")
                    == "Cut out a logo · transparent PNG, margins kept · FLUX.2 Klein + background removal · seed 4242"
              && NativeRerun.PromptLine(logoRerun) == "No extra instructions."
              && NativeRerun.BannerText("Photo added (table.png) — press Generate.",
                    logoRerun, NativeRerun.Summary(logoRerun, "FLUX.2 Klein + background removal"))
                  .Contains("press Generate"),
              "one candidate like every rerun; the banner names the mode, trim, models, seed and blank box");
        var logoRerunJob = Wire(NativePayload.JobBody(logoRerun.Settings, logoRerun.Prompt,
            logoRerun.Route, false, logoRerun.Settings.Output, "aW1hZ2U=", null,
            logoRerun.SourceName, (1920, 1080)));
        Check(NativeJson.Str(logoRerunJob, "action") == "logo"
              && NativeJson.Str(logoRerunJob, "prompt") == ""
              && NativeJson.Bool(logoRerunJob, "trim_logo") == false
              && NativeJson.Long(logoRerunJob, "seed") == 4242L
              && !logoRerunJob.ContainsKey("background_method"),
              "Generate after a logo rerun sends the restored mode, blank box, tick and seed");
        var typedLogo = Rerun(new JsonObject
        {
            ["route"] = "logo", ["output"] = "logo", ["seed"] = 9,
            ["prompt"] = "keep the chrome rim", ["trim_logo"] = true,
            ["settings"] = new JsonObject { ["action"] = "logo", ["trim_logo"] = false },
        });
        Check(typedLogo.Prompt == "keep the chrome rim" && typedLogo.Settings.TrimLogo
              && NativeRerun.PromptLine(typedLogo) == "Extra instructions: keep the chrome rim"
              && RerunError(new JsonObject
                  {
                      ["route"] = "logo", ["output"] = "logo", ["prompt"] = "",
                      ["settings"] = new JsonObject { ["action"] = "logo", ["trim_logo"] = true },
                  }) is { } logoNoSeed && logoNoSeed.Contains("seed field would be empty"),
              "typed instructions come back whole, what ran outranks the settings tick, a seed is still required");

        var logo = Rerun(new JsonObject
        {
            ["route"] = "logo", ["output"] = "wide", ["seed"] = 31,
            ["prompt"] = "BLOODSPORT",
            ["prompt_sent"] = "a retro pinball logo reading BLOODSPORT, chrome letters, plain white background",
            ["settings"] = new JsonObject { ["resolution"] = "full", ["attempts"] = 4, ["steps"] = 4 },
        });
        Check(logo.Route == "create" && logo.Settings.Output == "landscape"
              && logo.Settings.Resolution == "standard" && logo.Settings.Steps == null
              && logo.Settings.Attempts == 1 && logo.Prompt.StartsWith("a retro pinball logo"),
              "legacy Logo: Create, wide is Landscape, full is Standard, 4 steps blanked, the prompt actually sent");
        Check(Rerun(new JsonObject
              {
                  ["route"] = "logo", ["output"] = "tall", ["seed"] = 2, ["prompt"] = "RAD",
              }).Settings.Output == "portrait"
              && Rerun(new JsonObject
              {
                  ["route"] = "general", ["output"] = "phone", ["seed"] = 3,
                  ["prompt"] = "a lighthouse at night", ["prompt_sent"] = "a lighthouse at night, photorealistic",
              }) is { Route: "create", Prompt: "a lighthouse at night" } general
              && general.Settings.Output == "iphone",
              "tall is Portrait, General's phone is iPhone, and only a logo takes the sent prompt");
        var fluxFull = Rerun(new JsonObject
        {
            ["route"] = "extend", ["output"] = "3840", ["seed"] = 8, ["model_key"] = "q6_k",
            ["prompt"] = "the same dock continuing",
            ["settings"] = new JsonObject { ["resolution"] = "full", ["steps"] = 28 },
        });
        Check(fluxFull.Settings.Resolution == "standard" && fluxFull.Settings.Steps == 28,
              "a 16GB FLUX entry recorded as full lands on Standard, not on whatever the picker held");

        var bareRerun = Rerun(new JsonObject
        {
            ["route"] = "extend", ["output"] = "mac", ["model_key"] = "q6_k", ["seed"] = 42,
            ["prompt"] = "the same lake continuing", ["source_name"] = "dock.jpg",
            ["file"] = "mac-full-42.png",
        });
        Check(bareRerun.Settings.Output == "mac" && bareRerun.Settings.Model == "q6_k"
              && bareRerun.Settings.Seed == 42 && bareRerun.Settings.Resolution == "standard"
              && bareRerun.Settings.Guidance == 30 && bareRerun.Settings.Attempts == 1
              && bareRerun.File == "mac-full-42.png",
              "no settings at all: the top-level output, model and seed are the rerun, the rest plain defaults");
        var outranked = Rerun(new JsonObject
        {
            ["route"] = "extend", ["output"] = "ultrawide", ["model_key"] = "qwen_outpaint",
            ["seed"] = 77, ["prompt"] = "the same room continuing",
            ["settings"] = new JsonObject
            {
                ["action"] = "auto", ["output"] = "auto", ["model"] = "q3_k_s", ["seed"] = 1,
            },
        });
        Check(outranked.Route == "extend" && outranked.Settings.Output == "ultrawide"
              && outranked.Settings.Model == "qwen_outpaint" && outranked.Settings.Seed == 77,
              "what actually ran outranks an Auto settings copy");

        Check(RerunError(new JsonObject { ["route"] = "inpaint_v9", ["prompt"] = "x" })
                    is { } unknown && unknown.Contains("inpaint_v9") && unknown.Contains("Nothing was changed")
              && RerunError(new JsonObject { ["prompt"] = "x" }) != null
              && NativeRerun.Normalize(null).Rerun == null,
              "an unknown or missing route is one plain error, never a guessed job");
        Check(RerunError(new JsonObject { ["route"] = "edit", ["output"] = "original" }) != null
              && RerunError(new JsonObject { ["route"] = "extend", ["prompt"] = "x" }) != null
              && RerunError(new JsonObject
                  { ["route"] = "extend", ["output"] = "square", ["prompt"] = "x" }) != null
              && RerunError(new JsonObject
                  {
                      ["route"] = "upscale", ["output"] = "upscale",
                      ["settings"] = new JsonObject { ["upscale_scale"] = "custom" },
                  }) != null
              && RerunError(new JsonObject
                  {
                      ["route"] = "create", ["output"] = "square", ["prompt"] = "x",
                      ["settings"] = new JsonObject { ["resolution"] = "banana" },
                  }) != null,
              "a missing prompt, size or custom width, and names nobody knows, refuse whole instead of half-applying");

        // The full history row, every field record_history writes and
        // every one of the 18 settings keys, with values no default
        // would produce -- so a field silently dropped on the way to
        // the controls fails here.  Only attempts and also-make may
        // differ, deliberately: a rerun is this one result.
        var fullRow = Rerun(new JsonObject
        {
            ["id"] = "abc123", ["file"] = "ultrawide-standard-2060537807.png",
            ["prompt"] = "the same dock and lake continuing, soft daylight",
            ["prompt_sent"] = "the backend's dressed-up copy",
            ["route"] = "extend", ["output"] = "ultrawide",
            ["model"] = "Qwen 2.1 Outpaint LoRA v2", ["model_key"] = "qwen_outpaint",
            ["seed"] = 2060537807L, ["mode"] = "safe",
            ["timestamp"] = "2026-12-15T00:40:00-06:00", ["source_name"] = "ella.jpg",
            ["native_generation_resolution"] = new JsonArray(2496, 704),
            ["final_file_resolution"] = new JsonArray(3754, 1056),
            ["transparent_file"] = null, ["exists"] = true,
            ["settings"] = new JsonObject
            {
                ["action"] = "extend", ["output"] = "ultrawide", ["resolution"] = "safe",
                ["model"] = "qwen_outpaint", ["attempts"] = 3, ["seed"] = 2060537807L,
                ["steps"] = 28, ["guidance"] = 25, ["transparent"] = true,
                ["ultrawide_7680"] = true, ["auto_fallback"] = false,
                ["alsomake"] = new JsonArray("iphone"), ["mask_feather"] = 6,
                ["upscale_scale"] = "custom", ["upscale_width"] = 4000,
                ["upscale_model"] = "remacri", ["background_method"] = "solid",
                ["trim_logo"] = false,
            },
        });
        Check(fullRow.Prompt == "the same dock and lake continuing, soft daylight"
              && fullRow.SourceName == "ella.jpg"
              && fullRow.File == "ultrawide-standard-2060537807.png"
              && fullRow.Settings.Action == "extend" && fullRow.Settings.Output == "ultrawide"
              && fullRow.Settings.Resolution == "safe" && fullRow.Settings.Model == "qwen_outpaint"
              && fullRow.Settings.Steps == 28 && fullRow.Settings.Guidance == 25
              && fullRow.Settings.Transparent && fullRow.Settings.Ultrawide7680
              && !fullRow.Settings.AutoFallback && fullRow.Settings.MaskFeather == 6
              && fullRow.Settings.UpscaleScale == "custom" && fullRow.Settings.UpscaleWidth == 4000
              && fullRow.Settings.UpscaleModel == "remacri"
              && fullRow.Settings.BackgroundMethod == "solid" && !fullRow.Settings.TrimLogo
              && fullRow.Settings.Attempts == 1 && fullRow.Settings.AlsoMake.Count == 0,
              "the full history row restores every field and setting, one candidate and no also-make aside");
        Check(fullRow.SeedText == "2060537807" && fullRow.SeedText.Length > 0
              && RerunError(new JsonObject
                  {
                      ["route"] = "extend", ["output"] = "ultrawide", ["seed"] = null,
                      ["prompt"] = "the same dock continuing",
                      ["settings"] = new JsonObject { ["seed"] = null },
                  }) is { } noSeed && noSeed.Contains("seed field would be empty")
              && RerunError(new JsonObject
                  { ["route"] = "create", ["output"] = "square", ["prompt"] = "x" }) != null
              && upscaled.SeedText == "",
              "the seed field can never be empty on a generated rerun; only a deterministic tool has no seed");
        // The Generate controls as panhead2016 reads them: which prompt is
        // in the box, the Generate button by name at every stage, and
        // a result message once the job has actually run.
        string fullSummary = NativeRerun.Summary(fullRow, "Qwen 2.1 Outpaint LoRA v2");
        Check(NativeRerun.BannerText("Photo added (ella.jpg) — press Generate.",
                    fullRow, fullSummary)
                == "Photo added (ella.jpg) — press Generate.\r\n"
                   + "Wallpaper · Ultrawide · Qwen 2.1 Outpaint LoRA v2 · seed 2060537807. "
                   + "Prompt: the same dock and lake continuing, soft daylight"
              && NativeRerun.PromptLine(upscaled) == "No prompt needed.",
              "photo added names the Generate button, the seed and the prompt in the box");
        Check(NativeRerun.FinishedText(fullRow, fullSummary, "done",
                    new[] { "ultrawide-standard-2060537807-2.png" }, "Done.")
                    .StartsWith("Rerun finished — ultrawide-standard-2060537807-2.png is on the right.")
              && NativeRerun.FinishedText(fullRow, fullSummary, "done",
                    Array.Empty<string>(), "Done.").Contains("no output file")
              && NativeRerun.FinishedText(fullRow, fullSummary, "cancelled",
                    Array.Empty<string>(), "Cancelled.").Contains("press Generate to run it again")
              && NativeRerun.FinishedText(fullRow, fullSummary, "error",
                    Array.Empty<string>(), "ComfyUI is not answering.")
                    .Contains("Rerun failed: ComfyUI is not answering."),
              "a finished, empty, cancelled or failed rerun each says so, file and next step included");
        Check(NativeRerun.BatchWarning(5, 3, 2)
                == "Rerun this one result? That clears the current batch queue and its saved copy: "
                   + "3 queued or unfinished photos will not run (5 photos total, 2 already done). "
                   + "Finished PNGs stay in the output folder."
              && NativeRerun.BatchWarning(1, 1, 0).Contains("1 queued or unfinished photo will not run"),
              "the batch warning counts the queued photos that will not run");


        // ---- PanGen 1.1: model variants, state, filters, counts ------
        var variants = Wire(new JsonArray(
            new JsonObject { ["key"] = "qwen_v2_training_prompt", ["engine"] = "qwen",
                ["label"] = "Qwen v2 · Recommended — staged whole-scene", ["installed"] = true, ["default"] = true,
                ["qwen_variant"] = "training", ["size_table"] = "qwen", ["auto_steps"] = 25 },
            new JsonObject { ["key"] = "qwen_outpaint", ["engine"] = "qwen",
                ["label"] = "Qwen v2 · Original — staged whole-scene (v7)", ["installed"] = true,
                ["qwen_variant"] = "current", ["size_table"] = "qwen", ["auto_steps"] = 25 },
            new JsonObject { ["key"] = "qwen_v1_zoom_out", ["engine"] = "qwen",
                ["label"] = "Qwen v1 · Big zoom-out (test) — older LoRA", ["installed"] = true,
                ["qwen_variant"] = "v1_zoom_out", ["size_table"] = "qwen_v1", ["auto_steps"] = 25 },
            new JsonObject { ["key"] = "q6_k", ["engine"] = "flux",
                ["label"] = "FLUX.1 Fill Q6_K", ["installed"] = true, ["auto_steps"] = 28 }));
        Check(variants.OfType<JsonObject>().Select(NativeModels.ShortLabel).SequenceEqual(new[]
                { "Qwen v2 · Recommended", "Qwen v2 · Original",
                  "Qwen v1 · Big zoom-out (test)", "FLUX.1 Fill Q6_K" })
              && NativeModels.SizeTable(variants[2] as JsonObject) == "qwen_v1"
              && NativeModels.SizeTable(variants[0] as JsonObject) == "qwen"
              && NativeModels.SizeTable(variants[3] as JsonObject) == null,
              "model order and prefixes kept; v1 has its own size table");
        Check(NativeModels.PickKey(variants.OfType<JsonObject>(), "qwen_v2_training_prompt", null)
                  == "qwen_v2_training_prompt"
              && NativeModels.ShortLabel(variants[0] as JsonObject) == "Qwen v2 · Recommended",
              "2.0.1 rename is display-only: a pick saved by key under the old label still selects the same route");
        string VariantDetail(string key, string res = "standard") => NativeText.SizeDetail(
            new JsonObject { ["route"] = "extend", ["preset"] = "ultrawide" },
            new NativeSettings { Action = "extend", Model = key, Resolution = res },
            gb16, variants, null, 0);
        Check(VariantDetail("qwen_outpaint").Contains("native generation 2496x704")
              && VariantDetail("qwen_v1_zoom_out").Contains("native generation 1920x544")
              && VariantDetail("qwen_v1_zoom_out", "safe").Contains("native generation 1920x544")
              && VariantDetail("qwen_v1_zoom_out").Contains("roughly 1 MP safe canvas")
              && NativeJson.Obj(gb12.Presets, "ultrawide")?["qwen_v1"] == null,
              "route-aware size detail: v1 safe canvas in both modes, never on 12GB");
        Check(NativeModels.AutoSteps(new JsonObject { ["engine"] = "qwen", ["auto_steps"] = 30 }) == 30
              && NativeModels.AutoSteps(new JsonObject { ["engine"] = "qwen" }) == 25
              && NativeModels.AutoSteps(new JsonObject { ["engine"] = "flux" }) == 28,
              "auto steps from the backend, sane fallback");

        var uiState = new NativeUiState
        {
            Settings = NativeUiStateStore.Seedless(new NativeSettings
                { Action = "logo", Seed = 123, Model = "qwen_v1_zoom_out", TrimLogo = false }),
            Prompts = new Dictionary<string, string>
                { ["edit"] = "clean the logo", ["edit:logo"] = "keep the chrome rim",
                  ["wallpaper"] = "same lake", ["bogus"] = "x" },
            X = 10, Y = 20, Width = 1400, Height = 900, Maximized = true,
        };
        var uiBack = NativeUiStateStore.Deserialize(NativeUiStateStore.Serialize(uiState))!;
        Check(NativeJson.Long(uiBack.Settings, "seed") == null
              && NativeJson.Str(uiBack.Settings, "action") == "logo"
              && NativeJson.Bool(uiBack.Settings, "trim_logo") == false
              && uiBack.Prompts["edit"] == "clean the logo"
              && uiBack.Prompts["edit:logo"] == "keep the chrome rim"
              && !uiBack.Prompts.ContainsKey("bogus")
              && uiBack.Width == 1400 && uiBack.Maximized
              && NativeUiStateStore.Deserialize("nope") == null
              && NativeUiStateStore.Deserialize("{\"Version\":99}") == null,
              "UI state remembers the logo mode, its tick, per-mode prompts and window, never the seed; corrupt is fresh");

        // Quality-toggle removal: an old file's bool is ignored and
        // dropped on the next save, and the recorded picks win even
        // when they disagree with it -- the dropdown was what really
        // ran at close (it could be changed after the toggle), and a
        // null dynamic default stays dynamic.  No effective model
        // changes in either direction.
        var toggleOff = NativeUiStateStore.Deserialize(
            "{\"Version\":1,\"BestQuality\":false,\"Settings\":{\"action\":\"edit\","
            + "\"model\":\"qwen_outpaint\",\"edit_model\":\"qwen_edit\","
            + "\"logo_model\":\"klein_edit\",\"create_model\":null}}")!;
        var toggleOn = NativeUiStateStore.Deserialize(
            "{\"Version\":1,\"BestQuality\":true,\"Settings\":{\"action\":\"extend\","
            + "\"model\":\"q6_k\",\"edit_model\":\"klein_edit\","
            + "\"logo_model\":\"qwen_edit\",\"create_model\":\"klein_edit\"}}")!;
        var toggleOnly = NativeUiStateStore.Deserialize(
            "{\"Version\":1,\"BestQuality\":false,\"Settings\":{\"action\":\"edit\","
            + "\"model\":null,\"edit_model\":null,\"logo_model\":null,\"create_model\":null}}")!;
        Check(NativeJson.Str(toggleOff.Settings, "model") == "qwen_outpaint"
              && NativeJson.Str(toggleOff.Settings, "edit_model") == "qwen_edit"
              && NativeJson.Str(toggleOff.Settings, "logo_model") == "klein_edit"
              && NativeJson.Str(toggleOff.Settings, "create_model") == null
              && NativeJson.Str(toggleOn.Settings, "model") == "q6_k"
              && NativeJson.Str(toggleOn.Settings, "edit_model") == "klein_edit"
              && NativeJson.Str(toggleOn.Settings, "logo_model") == "qwen_edit"
              && NativeJson.Str(toggleOn.Settings, "create_model") == "klein_edit"
              && NativeJson.Str(toggleOnly.Settings, "edit_model") == null
              && !NativeUiStateStore.Serialize(toggleOff).Contains("BestQuality")
              && !NativeUiStateStore.Serialize(toggleOn).Contains("BestQuality"),
              "old quality bool ignored and dropped; saved dropdown picks and dynamic defaults are the migration");

        var variantRows = variants.OfType<JsonObject>().ToList();
        string? migratedPick = NativeModels.InitialPreferred(variantRows,
            "qwen_outpaint", "qwen_v2_training_prompt", false, out bool markerSet);
        string? explicitPick = NativeModels.InitialPreferred(variantRows,
            "qwen_outpaint", "qwen_v2_training_prompt", true, out bool markerKept);
        string? otherPick = NativeModels.InitialPreferred(variantRows,
            "q6_k", "qwen_v2_training_prompt", false, out _);
        string? freshPick = NativeModels.InitialPreferred(variantRows,
            null, "qwen_v2_training_prompt", true, out _);
        var oldState = NativeUiStateStore.Deserialize(
            "{\"Version\":1,\"Settings\":{\"model\":\"qwen_outpaint\"}}")!;
        var markedState = NativeUiStateStore.Deserialize(NativeUiStateStore.Serialize(
            new NativeUiState { TrainingPromptDefaultMigrated = true,
                Settings = new JsonObject { ["model"] = "qwen_outpaint" } }))!;
        Check(migratedPick == "qwen_v2_training_prompt" && markerSet
              && explicitPick == "qwen_outpaint" && markerKept
              && otherPick == "q6_k" && freshPick == "qwen_v2_training_prompt"
              && !oldState.TrainingPromptDefaultMigrated
              && markedState.TrainingPromptDefaultMigrated,
              "1.1 migration: 1.0 Current moves once; fresh defaults; explicit and other choices stay");
        JsonObject OldHistory(string key, string label) => new()
        {
            ["route"] = "extend", ["output"] = "ultrawide", ["prompt"] = "quiet lake",
            ["seed"] = 42L, ["version"] = "1.0", ["model"] = label, ["model_key"] = key,
            ["settings"] = new JsonObject { ["action"] = "extend",
                ["output"] = "ultrawide", ["model"] = key },
        };
        var oldCurrent = NativeRerun.Normalize(OldHistory(
            "qwen_outpaint", "Qwen v2 · Current — staged whole-scene (v7)"));
        var oldTraining = NativeRerun.Normalize(OldHistory(
            "qwen_v2_training_prompt", "Qwen v2 · Training-prompt test"));
        Check(oldCurrent.Rerun?.Settings.Model == "qwen_outpaint"
              && oldTraining.Rerun?.Settings.Model == "qwen_v2_training_prompt"
              && NativeJson.Str(NativePayload.JobBody(
                    new NativeSettings { Action = "auto", Model = freshPick },
                    "extend this photo", "auto", true, "ultrawide", "x", null,
                    "photo.jpg", (100, 200)), "model") == "qwen_v2_training_prompt",
              "old History routes restore exactly; Auto batch sends the displayed Qwen v2");

        var historyRows = new[]
        {
            new JsonObject { ["route"] = "extend", ["prompt"] = "quiet lake dock",
                ["source_name"] = "ella.jpg", ["seed"] = 42L, ["output"] = "ultrawide" },
            new JsonObject { ["route"] = "edit", ["prompt"] = "pinball logo",
                ["source_name"] = "table.png", ["seed"] = 7L },
        };
        Check(NativeHistoryFilter.Apply(historyRows, "lake 42", null).Count == 1
              && NativeHistoryFilter.Apply(historyRows, "logo", "extend").Count == 0
              && NativeHistoryFilter.Apply(historyRows, "", "edit").Count == 1
              && NativeHistoryFilter.RouteLabel("mask_edit") == "Painted edit",
              "history search covers prompt and seed; route filter is exact");
        var counts = NativeBatchCounts.For(new List<NativeBatchItem>
        {
            new() { Status = "done" }, new() { Status = "failed" },
            new() { Status = "queued" }, new() { Status = "cancelled" },
        });
        Check(counts.Total == 4 && counts.Done == 1 && counts.Failed == 1 && counts.Waiting == 2
              && counts.Title == "Queue · 4 photos · 1 done · 1 failed · 2 waiting",
              "truthful batch counts");
        Check(NativeResultCard.PictureLogicalHeight(700, (3754, 1056)) < 220
              && NativeResultCard.PictureLogicalHeight(700, (1320, 2860)) == 380
              && NativeResultCard.PictureLogicalHeight(700, null) == 258
              && NativeResultCard.CardsToTrim(2000) == 1940
              && NativeResultCard.CardsToTrim(60) == 0,
              "aspect-aware cards, latest 60 live");
        Check(NativeResultCard.RestoreWindowCards(2128, 833, 3) == 12
              && NativeResultCard.RestoreWindowCards(1666, 833, 3) == 9
              && NativeResultCard.RestoreWindowCards(0, 833, 4) == 8
              && NativeResultCard.RestoreWindowCards(500, 833, 1) == 8
              && NativeResultCard.RestoreWindowCards(100000, 833, 5) == 60
              && NativeResultCard.RestoreWindowCards(-5, 0, 0) == 8,
              "restore window: visible rows plus one, floored at 8, capped at the pane's 60");
        Check(NativeCompareZoom.Label(1, 1000, 7680) == "Fit"
              && NativeCompareZoom.Label(NativeCompareZoom.Native(1000, 7680), 1000, 7680) == "100%"
              && NativeCompareZoom.Max(1000, 7680) > 15
              && NativeNotes.ForRoute("Make wallpaper needs one image", false) == NativeNoteKind.Neutral
              && NativeNotes.ForRoute("backend dead", false) == NativeNoteKind.Error
              && NativeNotes.ForRoute(null, true) == NativeNoteKind.Error
              && NativeJobResume.Classify(404, "Unknown job") == NativeJobLookup.Unknown
              && NativeJobResume.Classify(0, "timed out") == NativeJobLookup.Transient
              && NativeJobResume.Classify(500, "boom") == NativeJobLookup.Transient,
              "Fit is not 100%; neutral next steps; transient is not unknown");
        // The full-size viewer's zoom (2.0.3): fit is the floor,
        // 8x the cap, the wheel steps 1.2 a notch, the point under
        // the cursor stays under it, pan clamps at the edges, and
        // the double-click toggle goes fit -> 100% -> fit.
        Check(NativeViewerZoom.Clamp(0.5) == 1
              && NativeViewerZoom.Clamp(3) == 3
              && NativeViewerZoom.Clamp(40) == NativeViewerZoom.Max
              && NativeViewerZoom.Max == 8
              && Math.Abs(NativeViewerZoom.Wheel(1, 120) - 1.2) < 1e-9
              && Math.Abs(NativeViewerZoom.Wheel(2, -120) - 2 / 1.2) < 1e-9
              && NativeViewerZoom.Wheel(1, 120 * 40) == NativeViewerZoom.Max
              && NativeViewerZoom.Wheel(1, -120) == 1,
              "viewer zoom clamps to fit..8x and the wheel steps a smooth 1.2 a notch");
        var zoomed = NativeViewerZoom.ZoomAt(1, 2, 100, 50, 0, 0, 400, 300, 1600, 900);
        Check(Math.Abs((400 - 100 - zoomed.Tx) / 2 - (400 - 100)) < 1e-9
              && Math.Abs((300 - 50 - zoomed.Ty) / 2 - (300 - 50)) < 1e-9
              && zoomed.Tx == -300 && zoomed.Ty == -250,
              "zooming keeps the image point under the cursor exactly under it");
        Check(NativeViewerZoom.ZoomAt(3, 1, 100, 50, -500, -400, 400, 300, 1600, 900) == (0.0, 0.0)
              && NativeViewerZoom.ClampPan(-99999, 50, 1600, 900, 2) == (-1600.0, 0.0)
              && NativeViewerZoom.ClampPan(0, 0, 1600, 900, 1) == (0.0, 0.0),
              "back at fit the pan is zero; pan never shows past the picture's edges");
        Check(NativeViewerZoom.Toggle(1, 2.35) == 2.35
              && NativeViewerZoom.Toggle(2.35, 2.35) == 1
              && NativeViewerZoom.Toggle(1, 0.4) == 1
              && NativeViewerZoom.Toggle(1, 30) == NativeViewerZoom.Max,
              "double-click toggles fit <-> 100%, clamped like any other zoom");
        Check(NativeText.Progress(new JsonObject
              {
                  ["status"] = "running",
                  ["progress"] = new JsonObject
                  {
                      ["percent"] = 40.0, ["elapsed_seconds"] = 30.0,
                      ["candidate"] = 1, ["candidates"] = 1,
                      ["stage_current"] = 2, ["stage_total"] = 3,
                      ["step"] = 10, ["steps"] = 25,
                  },
              }).Detail.Contains("Stage 2 of 3"),
              "backend stage_total is shown, not guessed");

        var pickRows = new[]
        {
            new JsonObject { ["key"]="qwen_v2_training_prompt",["engine"]="qwen",["installed"]=false,["default"]=true },
            new JsonObject { ["key"]="qwen_v1_zoom_out",["engine"]="qwen",["installed"]=true },
            new JsonObject { ["key"]="q6_k",["engine"]="flux",["installed"]=true },
        };
        Check(NativeModels.PickKey(pickRows, "qwen_v2_training_prompt", null) == "q6_k"
              && NativeModels.PickKey(pickRows, "qwen_v1_zoom_out", "q6_k") == "qwen_v1_zoom_out"
              && NativeModels.PickKey(pickRows.Take(2), "qwen_v2_training_prompt", null) == "qwen_v1_zoom_out"
              && NativeSeeds.Offset(NativeSeeds.Max, 2) == 1,
              "refresh default: FLUX before a test, test only alone; seeds wrap");
        var oomRerun = NativeRerun.Normalize(new JsonObject
        {
            ["route"]="extend",["output"]="ultrawide",["prompt"]="quiet lake",
            ["seed"]=42L,["mode"]="safe",["model_key"]="qwen_outpaint",
            ["settings"]=new JsonObject { ["resolution"]="standard",["output"]="ultrawide" },
        });
        Check(oomRerun.Rerun?.Settings.Resolution == "safe",
              "rerun restores the actual OOM Safe mode, not the settings copy");
        var legacy = new JsonObject { ["route"]="logo",["prompt"]="pinball",
            ["final_file_resolution"]=new JsonArray(3754,1056) };
        Check(NativeHistoryFilter.Matches(legacy, "3754x1056", "create"),
              "Created includes legacy logo/general; search covers dimensions");
        var newLogo = Wire(new JsonObject
        {
            ["route"] = "logo", ["output"] = "logo", ["prompt"] = "",
            ["source_name"] = "table.png", ["file"] = "table-logo-4242.png",
            ["intermediate_file"] = "table-logo-klein-4242.png", ["seed"] = 4242L,
            ["final_file_resolution"] = new JsonArray(1500, 500),
            ["settings"] = new JsonObject { ["action"] = "logo", ["trim_logo"] = true },
        });
        Check(NativeHistoryFilter.IsJustLogo(newLogo) && !NativeHistoryFilter.IsJustLogo(legacy)
              && NativeHistoryFilter.EntryLabel(newLogo) == "Cut out a logo"
              && NativeHistoryFilter.EntryLabel(legacy) == "Created"
              && NativeHistoryFilter.Matches(newLogo, "", "logo")
              && !NativeHistoryFilter.Matches(newLogo, "", "create")
              && !NativeHistoryFilter.Matches(legacy, "", "logo")
              && NativeHistoryFilter.Matches(legacy, "", "create"),
              "one route name, two jobs: the logo filter is the new mode, Created keeps the legacy screen");
        Check(NativeHistoryFilter.Matches(newLogo, "transparent 4242", null)
              && NativeHistoryFilter.Matches(newLogo, "klein-4242", null)
              && NativeHistoryFilter.Matches(newLogo, "1500x500", "logo")
              && NativeHistoryFilter.PromptText(newLogo) == "(no extra instructions)"
              && NativeHistoryFilter.PromptText(new JsonObject { ["route"] = "extend", ["prompt"] = "" })
                    == "(background only)"
              && NativeHistoryFilter.PromptText(new JsonObject { ["route"] = "upscale", ["prompt"] = "" })
                    == "(no prompt needed)",
              "logo search covers transparency, intermediate and trimmed size; blank prompts named by job");
        Check(NativeHistoryFilter.IsJustLogo(new JsonObject
                  { ["route"] = "logo", ["settings"] = new JsonObject { ["trim_logo"] = false } })
              && NativeHistoryFilter.IsJustLogo(new JsonObject
                  { ["route"] = "logo", ["output"] = "logo" })
              && !NativeHistoryFilter.IsJustLogo(new JsonObject
                  { ["route"] = "logo", ["output"] = "wide",
                    ["settings"] = new JsonObject { ["resolution"] = "full" } })
              && !NativeHistoryFilter.IsJustLogo(null),
              "any recorded logo mark identifies the mode; a legacy shape never does");
    }
}
