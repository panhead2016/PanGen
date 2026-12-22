// PanGen 2.2.0 checks: Auto-describe's window half.
//
// The backend owns the captioning; the window owns the choice.
// These pin: the Settings toggle's app-data file the backend
// reads (absent or damaged means ON, the documented default),
// the ui-state round trip, the result card's meta label and
// note, the History rerun's "(auto-described)" prompt label,
// and the cross-language agreement on the file name.
using System;
using System.IO;
using System.Text.Json.Nodes;
using LocalGenerator;

public static class AutoDescribe270Tests
{
    public static void Run(Action<bool, string> Check)
    {
        string root = Path.Combine(Path.GetTempPath(),
            "pangen-autodescribe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { RunAll(Check, root); }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    private static JsonObject Entry(bool autoDescribed, string? note)
    {
        var e = new JsonObject
        {
            ["file"] = "extend-ultrawide-20261219-120000.png",
            ["prompt"] = "a woman in a yellow sundress at a diner counter, photorealistic",
            ["route"] = "extend", ["output"] = "ultrawide",
            ["model"] = "Qwen 2.1 Outpaint LoRA v2", ["model_key"] = "qwen_outpaint",
            ["seed"] = 42L, ["source_name"] = "photo.jpg",
            ["settings"] = new JsonObject
            {
                ["action"] = "extend", ["output"] = "ultrawide",
                ["resolution"] = "standard", ["model"] = "qwen_outpaint",
                ["seed"] = 42L, ["guidance"] = 30,
            },
        };
        if (autoDescribed) e["prompt_auto_described"] = true;
        if (note != null) e["auto_describe_note"] = note;
        return e;
    }

    private static void RunAll(Action<bool, string> Check, string root)
    {
        // ---- the toggle's app-data file -------------------------
        Check(AutoDescribeStore.Load(root),
              "2.2.0: absent auto-describe.json reads as ON (the default)");
        AutoDescribeStore.Save(root, false);
        Check(File.ReadAllText(AutoDescribeStore.PathFor(root))
                  .Contains("\"auto_describe\": false")
              && !AutoDescribeStore.Load(root),
              "2.2.0: Save(false) writes the file the backend reads, and Load honours it");
        AutoDescribeStore.Save(root, true);
        Check(AutoDescribeStore.Load(root), "2.2.0: Save(true) reads back on");
        File.WriteAllText(AutoDescribeStore.PathFor(root), "not json {");
        Check(AutoDescribeStore.Load(root),
              "2.2.0: a damaged toggle file reads as ON, never a silent off");
        File.WriteAllText(AutoDescribeStore.PathFor(root),
            "{\"auto_describe\": \"no\"}");
        Check(AutoDescribeStore.Load(root),
              "2.2.0: a non-boolean toggle value reads as ON");

        // ---- ui-state round trip --------------------------------
        var state = new NativeUiState { AutoDescribe = false };
        var back = NativeUiStateStore.Deserialize(
            NativeUiStateStore.Serialize(state));
        Check(back?.AutoDescribe == false,
              "2.2.0: ui-state keeps an explicit auto-describe off");
        var legacy = NativeUiStateStore.Deserialize("{\"Version\": 1}");
        Check(legacy?.AutoDescribe == null,
              "2.2.0: an older ui-state has no auto-describe field (null -> default on)");

        // ---- result card meta ------------------------------------
        string metaAuto = NativeText.ResultMeta(Entry(true, null));
        Check(metaAuto.Contains("prompt auto-described"),
              "2.2.0: an auto-described result's meta says so");
        const string noteText = "Auto-describe did not run: it uses the "
            + "Qwen3-VL model from the Qwen or Ideogram pack, which is "
            + "not installed on this PC, so this job ran with an empty prompt.";
        string metaNote = NativeText.ResultMeta(Entry(false, noteText));
        Check(metaNote.EndsWith(noteText),
              "2.2.0: a caption that could not run leaves its plain note at the end of the meta");
        string metaPlain = NativeText.ResultMeta(Entry(false, null));
        Check(!metaPlain.Contains("auto-descri"),
              "2.2.0: an ordinary typed-prompt result carries no auto-describe text");

        // ---- History rerun label ---------------------------------
        var wire = (JsonObject)JsonNode.Parse(Entry(true, null).ToJsonString())!;
        var rerun = NativeRerun.Normalize(wire).Rerun!;
        Check(rerun.PromptAutoDescribed
              && NativeRerun.PromptLine(rerun)
                    .StartsWith("Prompt (auto-described): "),
              "2.2.0: History names an auto-described prompt as one, caption in the box");
        var wireTyped = (JsonObject)JsonNode.Parse(Entry(false, null).ToJsonString())!;
        var rerunTyped = NativeRerun.Normalize(wireTyped).Rerun!;
        Check(!rerunTyped.PromptAutoDescribed
              && NativeRerun.PromptLine(rerunTyped).StartsWith("Prompt: "),
              "2.2.0: a typed prompt keeps the plain Prompt label");

        // ---- shipped-source agreement -----------------------------
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeDialogs.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string win = Path.Combine(repo, "windows");
        string app = File.ReadAllText(Path.Combine(
            repo, "app", "wallpaper_app.py"));
        string nativeApp = File.ReadAllText(Path.Combine(win, "NativeApp.cs"));
        string downloads = File.ReadAllText(Path.Combine(win, "Downloads.cs"));
        Check(app.Contains("AUTO_DESCRIBE_FILENAME = \"auto-describe.json\"")
              && downloads.Contains("\"auto-describe.json\""),
              "2.2.0: backend and window agree on the toggle file name");
        Check(nativeApp.Contains("Auto-describe empty prompts")
              && nativeApp.Contains("AutoDescribeStore.Save"),
              "2.2.0: Settings carries the toggle and writes the backend's file");
        Check(app.Contains("def auto_describe(")
              && app.Contains("TextGenerateV2")
              && app.Contains("SaveText"),
              "2.2.0: the backend captions through ComfyUI's core text nodes");
        Check(Logic.Version == "2.2.12", "2.2.0: version is 2.2.0");
    }
}
