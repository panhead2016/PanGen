using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using LocalGenerator;

// PanGen Qwen Edit / Create: backend-owned rows read, never
// mirrored; dynamic versus explicit picks, each task its own;
// legacy files exact; payloads, tokens, rerun, packs and Help.
// No GPU claim anywhere.
static class QwenEditTests
{
    private static JsonObject Wire(JsonObject o) =>
        (JsonObject)JsonNode.Parse(o.ToJsonString())!;

    private static JsonObject Row(string key, bool? installed,
        bool edit = false, bool logo = false, bool create = false) => new()
    {
        ["key"] = key,
        ["label"] = key == "qwen_edit" ? "Qwen" : "Klein (fast)",
        ["installed"] = installed,
        ["pack_label"] = key == "qwen_edit" ? "Qwen 2.1 Edit (12GB)"
            : "FLUX.2 Klein 4B Edit + Create",
        ["note"] = key == "qwen_edit" ? "Smarter, slower." : "Fast.",
        ["create_note"] = key == "qwen_edit" ? "Smarter create, slower."
            : "Fast create.",
        ["default_edit"] = edit, ["default_logo"] = logo,
        ["default_create"] = create,
    };

    public static void Run(Action<bool, string> Check)
    {
        // 12GB: Klein Create/Edit default, Qwen logo default and an
        // explicit Create option.  16GB with Qwen installed: Qwen
        // defaults everywhere.  Qwen missing: Klein defaults
        // everywhere.  8GB: the Klein row alone.
        var rows12 = new List<JsonObject>
            { Row("qwen_edit", true, logo: true),
              Row("klein_edit", true, edit: true, create: true) };
        var rows16 = new List<JsonObject>
            { Row("qwen_edit", true, true, true, true), Row("klein_edit", false) };
        var missing = new List<JsonObject>
            { Row("qwen_edit", false), Row("klein_edit", true, true, true, true) };
        var rows8 = new List<JsonObject>
            { Row("klein_edit", true, true, true, true) };

        var dynamic = new NativeSettings();
        Check(dynamic.EditModel == null && dynamic.LogoModel == null
              && dynamic.CreateModel == null
              && dynamic.ToJson().ContainsKey("edit_model")
              && dynamic.ToJson()["edit_model"] == null
              && dynamic.ToJson().ContainsKey("create_model")
              && dynamic.ToJson()["create_model"] == null,
              "settings: null edit/logo/create picks are real dynamic values");
        var explicitQwen = dynamic.With(Wire(new JsonObject
            { ["edit_model"] = "qwen_edit", ["logo_model"] = "klein_edit",
              ["create_model"] = "qwen_edit" }));
        Check(explicitQwen.EditModel == "qwen_edit"
              && explicitQwen.LogoModel == "klein_edit"
              && explicitQwen.CreateModel == "qwen_edit"
              && explicitQwen.With(Wire(new JsonObject
                    { ["edit_model"] = null })).EditModel == null
              && explicitQwen.With(Wire(new JsonObject
                    { ["edit_model"] = "qwen_outpaint" })).EditModel == null
              && explicitQwen.With(Wire(new JsonObject
                    { ["create_model"] = null })).CreateModel == null
              && explicitQwen.With(Wire(new JsonObject
                    { ["create_model"] = "klein_edit" })) is
                    { CreateModel: "klein_edit", EditModel: "qwen_edit",
                      LogoModel: "klein_edit" }
              && explicitQwen.With(Wire(new JsonObject
                    { ["create_model"] = "qwen_outpaint" })).CreateModel == null
              && NativeJson.Str(Wire(explicitQwen.ToJson()), "create_model")
                    == "qwen_edit",
              "explicit picks separate, create included; present null dynamic; wallpaper key never a pick");
        Check(NativeEditModel.DefaultKey(rows12, "create") == "klein_edit"
              && NativeEditModel.DefaultKey(rows16, "create") == "qwen_edit"
              && NativeEditModel.DefaultKey(missing, "create") == "klein_edit"
              && NativeEditModel.DefaultKey(rows8, "create") == "klein_edit"
              && NativeEditModel.Effective(null, rows12, "edit") == "klein_edit"
              && NativeEditModel.Effective(null, rows12, "logo") == "qwen_edit"
              && NativeEditModel.Effective(null, rows12, "create") == "klein_edit"
              && NativeEditModel.Effective(null, rows16, "edit") == "qwen_edit"
              && NativeEditModel.Effective(null, rows16, "logo") == "qwen_edit"
              && NativeEditModel.Effective(null, rows16, "create") == "qwen_edit"
              && NativeEditModel.Effective("qwen_edit", missing, "edit") == "qwen_edit"
              && NativeEditModel.Effective("qwen_edit", missing, "create") == "qwen_edit"
              && NativeEditModel.Effective("qwen_edit", rows8, "create") == "qwen_edit"
              && NativeEditModel.Effective(null, missing, "logo") == "klein_edit",
              "defaults from backend rows, create included, edit/logo unchanged; explicit missing Qwen stays Qwen");
        var concrete = NativeEditModel.Concrete(
            new NativeSettings { Action = "logo" }, rows12);
        var concreteCreate = NativeEditModel.Concrete(
            new NativeSettings { Action = "create" }, rows16);
        var concreteCreate12 = NativeEditModel.Concrete(
            new NativeSettings { Action = "create" }, rows12);
        Check(concrete.LogoModel == "qwen_edit"
              && concrete.EditModel == null && concrete.CreateModel == null
              && concreteCreate.CreateModel == "qwen_edit"
              && concreteCreate.EditModel == null
              && concreteCreate.LogoModel == null
              && concreteCreate12.CreateModel == "klein_edit",
              "snapshot pins only the relevant pick: logo, or create at its own default");
        // Stale rows say Klein; the refreshed backend route says
        // Qwen.  The routed key is what the job/queue token writes.
        var routed = NativeEditModel.Concrete(
            new NativeSettings { Action = "edit" }, missing, "edit", "qwen_edit");
        var routedLogo = NativeEditModel.Concrete(
            new NativeSettings { Action = "logo" }, missing, "logo", "qwen_edit");
        var autoEdit = NativeEditModel.Concrete(
            new NativeSettings { Action = "auto" }, missing, "edit", "qwen_edit");
        var routedCreate = NativeEditModel.Concrete(
            new NativeSettings { Action = "create" }, missing, "create",
            null, "qwen_edit");
        var autoCreate = NativeEditModel.Concrete(
            new NativeSettings { Action = "auto" }, missing, "create",
            "klein_edit", "qwen_edit");
        Check(routed.EditModel == "qwen_edit" && routed.LogoModel == null
              && routed.CreateModel == null
              && routedLogo.LogoModel == "qwen_edit" && routedLogo.EditModel == null
              && routedLogo.CreateModel == null
              && autoEdit.EditModel == "qwen_edit" && autoEdit.CreateModel == null
              && routedCreate.CreateModel == "qwen_edit"
              && routedCreate.EditModel == null && routedCreate.LogoModel == null
              && autoCreate.CreateModel == "qwen_edit"
              && autoCreate.EditModel == null
              && NativePayload.BatchOutputs("edit", null, routed)
                    .SequenceEqual(new[] { "qwen-edit" }),
              "refreshed route key wins over stale rows, create_model_key for create only");
        Check(new[] { "extend", "mask_edit", "upscale", "background" }
                  .All(a => NativeEditModel.Concrete(
                      new NativeSettings { Action = a }, rows16, a,
                      "qwen_edit", "qwen_edit")
                      is { EditModel: null, LogoModel: null, CreateModel: null })
              && NativeEditModel.Concrete(new NativeSettings { Action = "auto" },
                    rows16, "extend", null, "qwen_edit")
                    is { EditModel: null, LogoModel: null, CreateModel: null }
              && NativeEditModel.Concrete(new NativeSettings { Action = "auto" },
                    rows16) is { EditModel: "qwen_edit", CreateModel: null }
              && NativeEditModel.Concrete(new NativeSettings
                    { Action = "extend", EditModel = "klein_edit",
                      CreateModel = "qwen_edit" }, rows16)
                    is { EditModel: "klein_edit", CreateModel: "qwen_edit" }
              && NativeEditModel.Concrete(new NativeSettings
                    { Action = "edit" }, rows16, "edit", "qwen_edit", "qwen_edit")
                    .CreateModel == null
              && NativeEditModel.Concrete(new NativeSettings
                    { Action = "create", CreateModel = "klein_edit" },
                    rows16, "edit", "qwen_edit", "qwen_edit")
                    .CreateModel == "klein_edit",
              "unrelated preset/queue freezes no dynamic pick; create pinned only for create work");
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
        var oldCreate = NativeEditModel.Legacy(new JsonObject { ["action"] = "create" },
            new NativeSettings().With(new JsonObject { ["action"] = "create" }));
        var newCreate = NativeEditModel.Legacy(
            new JsonObject { ["action"] = "create", ["create_model"] = "qwen_edit" },
            new NativeSettings().With(new JsonObject
                { ["action"] = "create", ["create_model"] = "qwen_edit" }));
        Check(oldEdit.EditModel == "klein_edit" && oldLogo.LogoModel == "klein_edit"
              && oldAuto.EditModel == "klein_edit"
              && oldAuto.CreateModel == "klein_edit"
              && oldCreate.CreateModel == "klein_edit"
              && newCreate.CreateModel == "qwen_edit"
              && new NativeSettings().With(new JsonObject
                    { ["action"] = "edit" }).EditModel == null
              && new NativeSettings().With(new JsonObject
                    { ["action"] = "create" }).CreateModel == null,
              "old saved prompt/queue Klein exact, create included; old UI state dynamic");

        var settings = new NativeSettings
        {
            Action = "edit", Resolution = "safe", Model = "qwen_outpaint",
            EditModel = "qwen_edit", LogoModel = "klein_edit",
            CreateModel = "qwen_edit",
        };
        var route = Wire(NativePayload.RouteBody(settings, "remove it",
            true, false, false, (1920, 1080)));
        var job = Wire(NativePayload.CommonBody(settings, "remove it"));
        Check(NativeJson.Str(route, "edit_model") == "qwen_edit"
              && NativeJson.Str(route, "logo_model") == "klein_edit"
              && NativeJson.Str(route, "create_model") == "qwen_edit"
              && NativeJson.Str(route, "resolution") == "safe"
              && NativeJson.Str(job, "edit_model") == "qwen_edit"
              && NativeJson.Str(job, "create_model") == "qwen_edit"
              && NativeJson.Str(NativeJson.Obj(job, "settings"), "create_model")
                    == "qwen_edit"
              && NativeJson.Str(job, "model") == "qwen_outpaint",
              "route and job carry separate picks, create included, wallpaper model apart");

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
        var plannedCreate = new JsonObject
        {
            ["route"] = "create", ["output"] = "3840",
            ["create_model_key"] = "qwen_edit",
            ["create_model_label"] = "Qwen",
            ["create_plan"] = new JsonObject
            {
                ["model_key"] = "qwen_edit", ["kind"] = "fixed",
                ["native"] = new JsonArray(1920, 1088),
                ["final"] = new JsonArray(3840, 2160), ["steps"] = 25,
            },
        };
        string createDetail = NativeText.SizeDetail(Wire(plannedCreate),
            new NativeSettings { Action = "create", Steps = 60,
                CreateModel = "qwen_edit" },
            NativeUiInfo.Mirrored("16gb"), new JsonArray(), null, 0);
        Check(createDetail.Contains(
                  "Native generation 1920x1088 · final file 3840x2160 "
                  + "(Lanczos sizing, not an AI upscale) · 25 steps")
              && createDetail.Contains("Steps override ignored: Qwen is fixed at 25.")
              && !createDetail.Contains("Klein is fixed at 4"),
              "size detail reads backend create_plan; Qwen steps named, not Klein's");

        // Guidance: Qwen installed / Klein missing works for Edit,
        // logo and Create alike; a missing picked model names its
        // pack and is never swapped for the other one.
        Check(NativeModelGuidance.For("edit", "edit", true, false,
                  new JsonArray(), rows16, "qwen_edit") == null
              && NativeModelGuidance.For("logo", "logo", true, false,
                  new JsonArray(), rows16, "qwen_edit") == null
              && NativeModelGuidance.For("create", "create", true, false,
                  new JsonArray(), rows16, "qwen_edit") == null
              && NativeModelGuidance.For("create", "create", true, false,
                  new JsonArray(), rows12, "klein_edit") == null
              && NativeModelGuidance.For("edit", "edit", true, true,
                  new JsonArray(), missing, "qwen_edit")!.Text
                    .Contains("will not quietly use another model")
              && NativeModelGuidance.For("create", "create", true, true,
                  new JsonArray(), missing, "qwen_edit")!.Text
                    .Contains("so Create cannot run with it yet")
              && NativeModelGuidance.For("create", "create", true, true,
                  new JsonArray(), missing, "qwen_edit")!.Text
                    .Contains("will not quietly use another model"),
              "guidance backend-row authoritative; Qwen Create needs no Klein");

        // Rerun exact, old Klein, wallpaper model_key ignored.
        JsonObject Entry(string routeKind, JsonObject extra,
            JsonObject? settingsExtra = null)
        {
            var saved = new JsonObject
            {
                ["action"] = routeKind,
                ["output"] = routeKind == "create" ? "square" : "original",
                ["trim_logo"] = true,
            };
            if (settingsExtra != null)
                foreach (var (k, v) in settingsExtra) saved[k] = v?.DeepClone();
            var e = new JsonObject
            {
                ["route"] = routeKind,
                ["output"] = routeKind == "logo" ? "logo"
                    : routeKind == "create" ? "square" : "original",
                ["prompt"] = routeKind == "logo" ? ""
                    : routeKind == "create" ? "an empty dock at dusk" : "remove it",
                ["seed"] = 7, ["mode"] = "standard",
                ["model_key"] = "qwen_outpaint",
                ["settings"] = saved,
            };
            foreach (var (k, v) in extra) e[k] = v?.DeepClone();
            return Wire(e);
        }
        var newEdit = NativeRerun.Normalize(Entry("edit",
            new JsonObject { ["edit_model_key"] = "qwen_edit" })).Rerun!;
        var oldEntry = NativeRerun.Normalize(Entry("edit", new JsonObject())).Rerun!;
        var newLogo = NativeRerun.Normalize(Entry("logo",
            new JsonObject { ["logo_model_key"] = "qwen_edit" })).Rerun!;
        var newCreateRerun = NativeRerun.Normalize(Entry("create",
            new JsonObject { ["create_model_key"] = "qwen_edit" },
            new JsonObject { ["create_model"] = "qwen_edit" })).Rerun!;
        var settingsCreateRerun = NativeRerun.Normalize(Entry("create",
            new JsonObject(),
            new JsonObject { ["create_model"] = "klein_edit" })).Rerun!;
        var oldCreateRerun = NativeRerun.Normalize(
            Entry("create", new JsonObject())).Rerun!;
        Check(newEdit.Settings.EditModel == "qwen_edit"
              && newEdit.Settings.Model == null
              && oldEntry.Settings.EditModel == "klein_edit"
              && newLogo.Settings.LogoModel == "qwen_edit"
              && newCreateRerun.Settings.CreateModel == "qwen_edit"
              && newCreateRerun.Settings.Model == null
              && settingsCreateRerun.Settings.CreateModel == "klein_edit"
              && oldCreateRerun.Settings.CreateModel == "klein_edit"
              && NativeJson.Str(Wire(newCreateRerun.Settings.ToJson()),
                    "create_model") == "qwen_edit",
              "rerun exact actual model, create settings included; old Klein; model_key never edit/logo/create");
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
              && help.Contains("8GB gets Klein only")
              && help.Contains("AMD 12 GB gets Klein only")
              && app.Contains("Options();")
              && app.Contains("_createModelPick")
              && app.Contains("create_note")
              && app.Contains("create_model_key")
              && app.Contains("create_model_label")
              && app.Contains("_editModelLabel")
              && !app.Contains("fixed for Create")
              && app.Contains("_routeErrorKind")
              && installer.Contains("Qwen 2.1 Edit (12GB) — Nvidia 12 GB only, optional, unticked")
              && installer.Contains("cfg[\"qwen_edit\"]")
              && app.Contains("freshRows")
              && app.Contains("PendingPicker")
              && Logic.Version == "2.0-beta.1",
              "Help, visible picker, Setup pack and version 1.6");
    }
}
