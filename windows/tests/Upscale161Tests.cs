using System;
using System.IO;
using System.Text.Json.Nodes;
using LocalGenerator;

// 1.6.1 structured upscale plan, identity payloads and honest wording.
public static class Upscale161Tests
{
    public static void Run(Action<bool, string> Check)
    {
        var route = new JsonObject
        {
            ["note"] = "final file 1x1 lies",
            ["upscale_plan"] = new JsonObject
            {
                ["final_size"] = new JsonArray(7680, 2160),
                ["method"] = "wallpaper_state",
            },
        };
        Check(NativeUpscale.PlanFinal(route) == (7680, 2160)
              && NativeUpscale.MethodLabel(route, false).Contains("full-resolution")
              && NativeUpscale.MethodLabel(route, true) == "each photo checked"
              && NativeUpscale.MethodLabel(new JsonObject(), false) == "finished pixels only",
              "1.6.1 structured plan, never note parsing; state/plain/batch labels");
        var s = new NativeSettings { Action = "upscale", UpscaleModel = "remacri" };
        var body = NativePayload.RouteBody(s, "", true, false, false, (3754, 1056),
            sourceResultId: new string('a', 32));
        var job = NativePayload.JobBody(s, "", "upscale", false, "auto", "x", null,
            "wall.png", (3754, 1056), sourceResultId: new string('a', 32));
        Check(NativeJson.Str(body, "source_result_id") == new string('a', 32)
              && NativeJson.Str(job, "source_result_id") == new string('a', 32)
              && NativeJson.Str(job, "upscale_model") == "remacri",
              "1.6.1 card/History identity rides route and job; model persists");
        Check(NativeUpscale.HistoryStateLabel(new JsonObject
                  { ["generation_id"] = new string('b', 32) }).Contains("Full-resolution")
              && NativeUpscale.HistoryStateLabel(new JsonObject()).Contains("Plain")
              && NativeUpscale.ClearConfirmation.Contains("PNGs, History and sidecars stay")
              && NativeUpscale.ClearConfirmation.Contains("cannot be undone")
              && NativeUpscale.StorageLabel(new JsonObject
                  { ["total_bytes"] = 123456789, ["generations"] = 3,
                    ["originals"] = 2, ["sidecars"] = 4 }).Contains("never leaves this PC"),
              "1.6.1 History detail, storage total and clear-out wording");
        // Independent review: a known rerun input replaces whatever is
        // loaded; Edit/logo/old entries have none.  Cleared data is
        // labelled missing, never stored.
        NativeHistoryRerun Rerun(string route, string? rid = null,
            string? gen = null, string? parent = null) => new(
            new NativeSettings { Action = route }, "", null, null, rid, gen, parent);
        Check(NativeRerun.StoredInput(Rerun("upscale", parent: new string('a', 32))) == "parent"
              && NativeRerun.StoredInput(Rerun("extend", new string('b', 32), new string('b', 32))) == "original"
              && NativeRerun.StoredInput(Rerun("extend")) == null
              && NativeRerun.StoredInput(Rerun("edit", new string('b', 32), new string('b', 32))) == null
              && NativeRerun.StoredInput(Rerun("logo", new string('b', 32), new string('b', 32))) == null
              && NativeRerun.StoredInput(Rerun("upscale", parent: "../etc")) == null
              && NativeUpscale.HistoryStateLabel(new JsonObject
                  { ["generation_id"] = new string('b', 32),
                    ["wallpaper_state_available"] = false }).Contains("cleared or is missing"),
              "1.6.1 review: known rerun input, edit/logo none, cleared label");
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "windows", "NativeApp.cs")))
            root = Directory.GetParent(root)!.FullName;
        string app = File.ReadAllText(Path.Combine(root, "windows", "NativeApp.cs"));
        string panels = File.ReadAllText(Path.Combine(root, "windows", "NativePanels.cs"));
        string dialogs = File.ReadAllText(Path.Combine(root, "windows", "NativeDialogs.cs"));
        Check(app.Contains("/upscale-identify") && app.Contains("seq != _inputSeq")
              && app.Contains("ParentResultId") && app.Contains("/original")
              && app.Contains("Upscale to 7680x2160")
              && panels.Contains("Clear wallpaper upscale data")
              && panels.Contains("/result-data/storage")
              && app.Contains("NativeRerun.StoredInput(rerun)")
              && app.Contains("no other image was kept in its place")
              && app.Contains("/png\"")
              && !app.Contains("rerun.NeedsImage && _input == null)\n        {\n            try")
              && dialogs.Contains("stable 1.6.1 / AMD 1.7-beta.1") && dialogs.Contains("Reset queue")
              && Logic.Version == "1.7-beta.1",
              "1.6.1 identify guard, Rerun parent/original, card, Models, Help, version");
    }
}
