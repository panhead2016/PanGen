using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using LocalGenerator;

// PanGen 1.6 Qwen Edit: backend-owned rows read, never mirrored;
// dynamic versus explicit picks; legacy files exact; payloads,
// tokens, rerun, packs and Help.  No GPU claim anywhere.
static class QwenEditTests
{
    private static JsonObject Wire(JsonObject o) =>
        (JsonObject)JsonNode.Parse(o.ToJsonString())!;

    private static JsonObject Row(string key, bool? installed,
        bool edit = false, bool logo = false) => new()
    {
        ["key"] = key,
        ["label"] = key == "qwen_edit" ? "Qwen" : "Klein (fast)",
        ["installed"] = installed,
        ["pack_label"] = key == "qwen_edit" ? "Qwen 2.1 Edit (12GB)"
            : "FLUX.2 Klein 4B Edit + Create",
        ["note"] = key == "qwen_edit" ? "Smarter, slower." : "Fast.",
        ["default_edit"] = edit, ["default_logo"] = logo,
    };

    public static void Run(Action<bool, string> Check)
    {
        var rows12 = new List<JsonObject>
            { Row("qwen_edit", true, logo: true), Row("klein_edit", true, edit: true) };
        var rows16 = new List<JsonObject>
            { Row("qwen_edit", true, true, true), Row("klein_edit", false) };
        var missing = new List<JsonObject>
            { Row("qwen_edit", false), Row("klein_edit", true, true, true) };

        var dynamic = new NativeSettings();
        Check(dynamic.EditModel == null && dynamic.LogoModel == null
              && dynamic.ToJson().ContainsKey("edit_model")
              && dynamic.ToJson()["edit_model"] == null,
              "1.6 settings: null edit/logo picks are real dynamic values");
        var explicitQwen = dynamic.With(Wire(new JsonObject
            { ["edit_model"] = "qwen_edit", ["logo_model"] = "klein_edit" }));
        Check(explicitQwen.EditModel == "qwen_edit"
              && explicitQwen.LogoModel == "klein_edit"
              && explicitQwen.With(Wire(new JsonObject
                    { ["edit_model"] = null })).EditModel == null
              && explicitQwen.With(Wire(new JsonObject
                    { ["edit_model"] = "qwen_outpaint" })).EditModel == null,
              "explicit picks separate; present null dynamic; wallpaper key never an edit model");
        Check(NativeEditModel.Effective(null, rows12, "edit") == "klein_edit"
              && NativeEditModel.Effective(null, rows12, "logo") == "qwen_edit"
              && NativeEditModel.Effective(null, rows16, "edit") == "qwen_edit"
              && NativeEditModel.Effective("qwen_edit", missing, "edit") == "qwen_edit"
              && NativeEditModel.Effective(null, missing, "logo") == "klein_edit",
              "defaults from backend rows; explicit missing Qwen stays Qwen");
        var concrete = NativeEditModel.Concrete(
            new NativeSettings { Action = "logo" }, rows12);
        Check(concrete.LogoModel == "qwen_edit"
              && concrete.EditModel == null,
              "snapshot pins only the relevant logo pick");
        // Stale rows say Klein; the refreshed backend route says
        // Qwen.  The routed key is what the job/queue token writes.
        var routed = NativeEditModel.Concrete(
            new NativeSettings { Action = "edit" }, missing, "edit", "qwen_edit");
        var routedLogo = NativeEditModel.Concrete(
            new NativeSettings { Action = "logo" }, missing, "logo", "qwen_edit");
        var autoEdit = NativeEditModel.Concrete(
            new NativeSettings { Action = "auto" }, missing, "edit", "qwen_edit");
        Check(routed.EditModel == "qwen_edit" && routed.LogoModel == null
              && routedLogo.LogoModel == "qwen_edit" && routedLogo.EditModel == null
              && autoEdit.EditModel == "qwen_edit"
              && NativePayload.BatchOutputs("edit", null, routed)
                    .SequenceEqual(new[] { "qwen-edit" }),
              "refreshed route key wins over stale rows, job and batch token");
        Check(new[] { "extend", "create", "mask_edit", "upscale", "background" }
                  .All(a => NativeEditModel.Concrete(
                      new NativeSettings { Action = a }, rows16, a, "qwen_edit")
                      is { EditModel: null, LogoModel: null })
              && NativeEditModel.Concrete(new NativeSettings { Action = "auto" },
                    rows16, "extend", null) is { EditModel: null, LogoModel: null }
              && NativeEditModel.Concrete(new NativeSettings { Action = "auto" },
                    rows16).EditModel == "qwen_edit"
              && NativeEditModel.Concrete(new NativeSettings
                    { Action = "extend", EditModel = "klein_edit" }, rows16)
                    .EditModel == "klein_edit",
              "unrelated preset/queue freezes no dynamic pick; explicit stays");
        Check(NativeEditModel.PendingPicker(0, false)!.Value.Label.Contains("Loading")
              && NativeEditModel.PendingPicker(0, true)!.Value.Note.Contains("not known yet")
              && !NativeEditModel.PendingPicker(0, true)!.Value.Note.Contains("8GB")
              && NativeEditModel.PendingPicker(2, true) == null,
              "startup picker neutral loading/backend error, no bogus profile");
        Check(Logic.GpuProfileNote("GPU", 0, "12gb").Contains("12 GB profile selected")
              && !Logic.GpuProfileNote("GPU", 0, "12gb").Contains("8 GB profile is selected")
              && Logic.GpuProfileNote("GPU", 16376, "12gb").Contains("Detected: GPU"),
              "Setup detection line follows a hand-picked profile");

        // Legacy: saved prompts/queues Klein exact; UI state absent
        // is simply With on a fresh window, still dynamic.
        var oldEdit = NativeEditModel.Legacy(new JsonObject { ["action"] = "edit" },
            new NativeSettings().With(new JsonObject { ["action"] = "edit" }));
        var oldLogo = NativeEditModel.Legacy(new JsonObject { ["action"] = "logo" },
            new NativeSettings().With(new JsonObject { ["action"] = "logo" }));
        var oldAuto = NativeEditModel.Legacy(new JsonObject { ["action"] = "auto" },
            new NativeSettings());
        Check(oldEdit.EditModel == "klein_edit" && oldLogo.LogoModel == "klein_edit"
              && oldAuto.EditModel == "klein_edit"
              && new NativeSettings().With(new JsonObject
                    { ["action"] = "edit" }).EditModel == null,
              "old saved prompt/queue Klein exact; old UI state dynamic");

        var settings = new NativeSettings
        {
            Action = "edit", Resolution = "safe", Model = "qwen_outpaint",
            EditModel = "qwen_edit", LogoModel = "klein_edit",
        };
        var route = Wire(NativePayload.RouteBody(settings, "remove it",
            true, false, false, (1920, 1080)));
        var job = Wire(NativePayload.CommonBody(settings, "remove it"));
        Check(NativeJson.Str(route, "edit_model") == "qwen_edit"
              && NativeJson.Str(route, "logo_model") == "klein_edit"
              && NativeJson.Str(route, "resolution") == "safe"
              && NativeJson.Str(job, "edit_model") == "qwen_edit"
              && NativeJson.Str(job, "model") == "qwen_outpaint",
              "route and job carry separate picks plus resolution, wallpaper model apart");

        Check(NativePayload.BatchOutputs("edit", null, settings)
                  .SequenceEqual(new[] { "qwen-edit" })
              && NativePayload.BatchOutputs("edit", null,
                    new NativeSettings { EditModel = "klein_edit" })
                  .SequenceEqual(new[] { "original" })
              && NativePayload.ToolOutputToken(new NativeSettings
                    { Action = "logo", LogoModel = "qwen_edit" }) == "logo-qwen-trimmed"
              && NativePayload.ToolOutputToken(new NativeSettings
                    { Action = "logo", LogoModel = "qwen_edit", TrimLogo = false })
                    == "logo-qwen-untrimmed"
              && NativePayload.ToolOutputToken(new NativeSettings
                    { Action = "logo", LogoModel = "klein_edit" }) == "logo-trimmed",
              "batch tokens: Qwen own, Klein legacy exact");

        // Size detail is the backend plan, budget and all.
        var planned = new JsonObject
        {
            ["route"] = "edit", ["edit_model_key"] = "qwen_edit",
            ["edit_plan"] = new JsonObject
            {
                ["model_key"] = "qwen_edit", ["resolution"] = 1504,
                ["megapixels"] = 2.26, ["grid"] = 32, ["steps"] = 25,
                ["native_estimate"] = new JsonArray(2016, 1120),
            },
        };
        string detail = NativeText.SizeDetail(Wire(planned),
            new NativeSettings { Action = "edit", Steps = 60 },
            NativeUiInfo.Mirrored("16gb"), new JsonArray(), (1920, 1080), 0);
        Check(detail.Contains("Qwen native about 2016x1120 (1504 budget, 2.26 MP, 32px grid)")
              && detail.Contains("25 steps")
              && detail.Contains("Steps override ignored: Qwen is fixed at 25."),
              "size detail reads backend edit_plan; fixed steps named");

        // Guidance: Qwen installed / Klein missing works for Edit and
        // logo; Create still needs Klein; missing Qwen names its pack.
        Check(NativeModelGuidance.For("edit", "edit", true, false,
                  new JsonArray(), rows16, "qwen_edit") == null
              && NativeModelGuidance.For("logo", "logo", true, false,
                  new JsonArray(), rows16, "qwen_edit") == null
              && NativeModelGuidance.For("create", "create", true, false,
                  new JsonArray(), rows16, "qwen_edit") != null
              && NativeModelGuidance.For("edit", "edit", true, true,
                  new JsonArray(), missing, "qwen_edit")!.Text
                    .Contains("will not quietly use another model"),
              "guidance backend-row authoritative; Create still Klein");

        // Rerun exact, old Klein, wallpaper model_key ignored.
        JsonObject Entry(string routeKind, JsonObject extra)
        {
            var e = new JsonObject
            {
                ["route"] = routeKind, ["output"] = routeKind == "logo" ? "logo" : "original",
                ["prompt"] = routeKind == "logo" ? "" : "remove it",
                ["seed"] = 7, ["mode"] = "standard",
                ["model_key"] = "qwen_outpaint",
                ["settings"] = new JsonObject
                {
                    ["action"] = routeKind, ["output"] = "original",
                    ["trim_logo"] = true,
                },
            };
            foreach (var (k, v) in extra) e[k] = v?.DeepClone();
            return Wire(e);
        }
        var newEdit = NativeRerun.Normalize(Entry("edit",
            new JsonObject { ["edit_model_key"] = "qwen_edit" })).Rerun!;
        var oldEntry = NativeRerun.Normalize(Entry("edit", new JsonObject())).Rerun!;
        var newLogo = NativeRerun.Normalize(Entry("logo",
            new JsonObject { ["logo_model_key"] = "qwen_edit" })).Rerun!;
        Check(newEdit.Settings.EditModel == "qwen_edit"
              && newEdit.Settings.Model == null
              && oldEntry.Settings.EditModel == "klein_edit"
              && newLogo.Settings.LogoModel == "qwen_edit",
              "rerun exact actual model; old Klein; model_key never edit/logo");
        Check(NativeEditModel.IntermediateLabel(new JsonObject
                  { ["logo_model_key"] = "qwen_edit" }) == "Qwen intermediate (opaque)"
              && NativeEditModel.IntermediateLabel(new JsonObject())
                    == "Klein intermediate (opaque)",
              "intermediate named for actual model, old entries Klein");

        // Setup pack, catalog, estimate, detection, install mode.
        string comfy = Path.Combine(Path.GetTempPath(), "pangen16", "ComfyUI");
        var editPack = Catalog.ModelsFor(new[] { Pack.QwenEdit }, comfy);
        var both = Catalog.ModelsFor(new[] { Pack.Qwen, Pack.QwenEdit }, comfy);
        Check(editPack.Count == 3
              && editPack.All(i => !i.Destination.Contains("loras"))
              && both.Count == 5
              && both.Select(i => i.Destination).Distinct().Count() == 5
              && Logic.PackBytes(Pack.QwenEdit) == 17_290_000_000L
              && Logic.EstimateBytes(new[] { Pack.Qwen, Pack.QwenEdit }, false)
                    == Logic.PackBytes(Pack.Qwen)
              && !Logic.DefaultPacks("12gb").Contains(Pack.QwenEdit)
              && !Logic.IsWallpaper(Pack.QwenEdit),
              "12GB pack trio only, unticked, deduped catalog and estimate");
        var trio = editPack.Select(i => i.Destination).ToHashSet();
        Check(UpdateModels.Detected(comfy, p => trio.Contains(p), "12gb")
                  .Contains(Pack.QwenEdit)
              && !UpdateModels.Detected(comfy, p => trio.Contains(p), "12gb")
                  .Contains(Pack.Qwen)
              && UpdateModels.Detected(comfy, p => trio.Contains(p), "16gb")
                  .Contains(Pack.Qwen)
              && Logic.InstallMode(false, false, true) == "qwen_edit"
              && Logic.InstallMode(false, true, true) == "logo_general",
              "update detection profile-aware; edit-only mode never wallpaper");

        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "windows", "NativeDialogs.cs"))
               && Directory.GetParent(root) != null)
            root = Directory.GetParent(root)!.FullName;
        string help = File.ReadAllText(Path.Combine(root, "windows", "NativeDialogs.cs"));
        string app = File.ReadAllText(Path.Combine(root, "windows", "NativeApp.cs"));
        string installer = File.ReadAllText(Path.Combine(root, "windows", "Installer.cs"));
        Check(help.Contains("one clear instruction, name what to keep")
              && help.Contains("exact words in quotes")
              && help.Contains("regenerates the whole frame")
              && help.Contains("8 GB gets Klein only") && help.Contains("AMD 12 GB gets Klein only")
              && app.Contains("EditModel(); Prompt")
              && app.Contains("_routeErrorKind")
              && installer.Contains("Qwen 2.1 Edit (12GB) — Nvidia 12 GB only, optional, unticked")
              && installer.Contains("cfg[\"qwen_edit\"]")
              && app.Contains("freshRows")
              && app.Contains("PendingPicker")
              && Logic.Version == "1.7-beta.1",
              "Help, visible picker, Setup pack and version 1.6");
    }
}
