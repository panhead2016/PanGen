// PanGen 2.2.7 checks: the trio on one photo, the Show
// explanations choice, the honest Default prompt button, the
// session-long empty prompt, and the prompt card pair's
// centred bounds.
//
// (1) The Also make section used to require a batch queue
// (_batch.Count > 0), which hid the "iPhone + iPad +
// Ultrawide" trio from the one-photo-at-a-time flow entirely.
// It now shows for the one loaded photo too, headed "ALSO
// MAKE FOR THIS PHOTO", and a single Extend run with extra
// frames ticked sends the same frames a batch photo owes --
// BatchOutputs is the one list both paths read, so its
// behaviour is pinned here at the payload level, beside the
// shipped-source wiring for the section and the frame loop.
// (2) "Show explanations" (Settings, on by default) hides the
// Technical Detail block and the Advanced note paragraphs;
// every control stays.  (3) The button that loads the default
// prompt is named for what it does: "Default prompt".
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LocalGenerator;

public static class Panel227Tests
{
    public static void Run(Action<bool, string> Check)
    {
        // ---- the frame list both paths owe ----------------------
        var trio = new NativeSettings
        {
            Output = "iphone",
            AlsoMake = new List<string> { "ipad", "ultrawide" },
        };
        Check(NativePayload.BatchOutputs("extend", "iphone", trio)
                  .SequenceEqual(new[] { "iphone", "ipad", "ultrawide" }),
              "2.2.7: a photo with iPad + Ultrawide ticked owes exactly the trio's three frames");
        var plain = new NativeSettings { Output = "iphone" };
        Check(NativePayload.BatchOutputs("extend", "iphone", plain)
                  .SequenceEqual(new[] { "iphone" }),
              "2.2.7: no ticks, one frame -- the single job this path has always sent");
        var messy = new NativeSettings
        {
            Output = "iphone",
            AlsoMake = new List<string> { "iphone", "auto", "mac" },
        };
        Check(NativePayload.BatchOutputs("extend", "iphone", messy)
                  .SequenceEqual(new[] { "iphone", "mac" }),
              "2.2.7: the primary is never its own extra, and only fixed frames ride along");
        Check(NativePayload.TrioPrimary == "iphone"
              && NativePayload.TrioAlsoMake.SequenceEqual(new[] { "ipad", "ultrawide" })
              && NativePayload.BatchJobOutput("extend", "ipad") == "ipad",
              "2.2.7: the trio is still iPhone first, iPad + Ultrawide riding, each sent as its own output");

        // ---- ui-state round trip --------------------------------
        var on = new NativeUiState { ShowExplanations = true };
        Check(NativeUiStateStore.Deserialize(
                NativeUiStateStore.Serialize(on))?.ShowExplanations == true,
              "2.2.7: ui-state keeps an explicit show-explanations on");
        var off = new NativeUiState { ShowExplanations = false };
        Check(NativeUiStateStore.Deserialize(
                NativeUiStateStore.Serialize(off))?.ShowExplanations == false,
              "2.2.7: ui-state keeps an explicit show-explanations off");
        var legacy = NativeUiStateStore.Deserialize("{\"Version\": 1}");
        Check(legacy?.ShowExplanations == null,
              "2.2.7: an older ui-state has no explanations field (null -> default on)");

        // ---- shipped-source wiring --------------------------------
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string win = Path.Combine(repo, "windows");
        string nativeApp = File.ReadAllText(Path.Combine(win, "NativeApp.cs"));
        string nativeLogic = File.ReadAllText(Path.Combine(win, "NativeLogic.cs"));

        Check(nativeLogic.Contains("public bool? ShowExplanations { get; set; }"),
              "2.2.7: the explanations choice lives in ui-state");
        Check(nativeApp.Contains("_restored?.ShowExplanations ?? true")
              && nativeApp.Contains("ShowExplanations = _showExplanations,"),
              "2.2.7: the window reads the choice at launch (default on) and saves it back");
        Check(nativeApp.Contains("new PanToggle(\"Show explanations\")")
              && nativeApp.Contains("_showExplanations = showExpl.On;"),
              "2.2.7: Settings carries the toggle, named as asked");
        Check(nativeApp.Contains("_startWithEmptyPrompt, _showExplanations, HfTokenStore.Load(_root)")
              && nativeApp.Split("_startWithEmptyPrompt, _showExplanations, HfTokenStore.Load(_root)").Length - 1 == 2,
              "2.2.7: the warm-Settings state records the choice in both builders");

        Check(nativeApp.Contains("_advancedNote.Visible = generative && _showExplanations;")
              && nativeApp.Contains("if (generative && _showExplanations)"),
              "2.2.7: the Advanced notes place only while explanations show");
        Check(nativeApp.Contains(
                  "showRoute = showSize = showModel = showEditModel = showBackend = false;"),
              "2.2.7: explanations off takes the whole Technical Detail block with it");
        Check(nativeApp.Contains("_advancedNote = Caption(")
              && nativeApp.Contains("Auto steps: Qwen wallpaper 25 a stage"),
              "2.2.7: the prose itself is untouched -- off hides it, on restores it word for word");
        Check(nativeApp.Contains("Lanczos resize, NOT native 7680 generation"),
              "2.2.7: the Advanced checkboxes keep their full label text, warnings included");

        Check(nativeApp.Contains("bool also = (_batch.Count > 0 || _input != null)"),
              "2.2.7: Also make shows for a batch OR the one loaded photo");
        Check(nativeApp.Contains("\"ALSO MAKE FOR EACH PHOTO\" : \"ALSO MAKE FOR THIS PHOTO\""),
              "2.2.7: the section names its subject -- each photo in a batch, this photo alone");
        Check(nativeApp.Contains("frames.Count > 1")
              && nativeApp.Contains("output: NativePayload.BatchJobOutput(routeKind, frames[i]),"),
              "2.2.7: a single Extend run with frames ticked sends one job per frame");

        Check(nativeApp.Contains("NativeUi.Button(\"Default prompt\")")
              && !nativeApp.Contains("\"Use background prompt\""),
              "2.2.7: the button is named Default prompt; the old label is gone");
        Check(nativeApp.Contains("_prompt.Text = NativeTasks.BackgroundPrompt;"),
              "2.2.7: the renamed button still loads the default prompt, nothing else");

        // ---- the empty-prompt promise lasts the session --------
        Check(nativeApp.Contains(
                  "_prompt.Text = task == \"wallpaper\" && !_startWithEmptyPrompt"),
              "2.2.7: a task switch restores the wallpaper slot without the prefill for an empty-prompt user");
        Check(nativeApp.Contains(
                  "if (CurrentTask() == \"wallpaper\" && !_startWithEmptyPrompt)"),
              "2.2.7: a settings apply never refills an empty-prompt user's box either");
        Check(nativeApp.Split("_prompt.Text = NativeTasks.PrefillWallpaperPrompt(_prompt.Text);").Length - 1 == 2,
              "2.2.7: the prefill itself survives at its two explicit-action sites (saved prompts, settings applies) -- gated, not removed");

        // ---- the prompt card pair keeps its placed bounds -------
        Check(nativeApp.Contains("_promptSaved.AutoSize = false;")
              && nativeApp.Contains("_promptEdit.AutoSize = false;"),
              "2.2.7: the prompt card's Saved/Edit pair no longer autosizes -- its centred bounds hold on any font metrics");
        Check(nativeApp.Contains("_promptSaved.SetBounds(width - D(330), D(18), D(134), D(60));")
              && nativeApp.Contains("_promptEdit.SetBounds(width - D(180), D(18), D(156), D(60));")
              && nativeApp.Contains("Put(_promptCard, x, y, width, D(96));"),
              "2.2.7: the pair's placed bounds are the centred ones they always were (18 + 60 in a 96 card)");
        Check(Logic.Version == "2.2.11", "2.2.7: version is 2.2.11");
    }
}
