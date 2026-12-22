// PanGen 2.2.5 checks: Start with an empty prompt, and the
// honest name for an empty prompt box.
//
// The toggle is the window's choice alone (no backend reads
// it), persisted in ui-state beside Auto-describe.  These pin:
// the ui-state round trip (an older file has no field, which
// the window reads as the default, off), the empty-box name in
// both auto-describe directions, and the shipped-source wiring
// (Settings toggle, the launch restore honouring it, the card
// naming an empty box through the one helper).
using System;
using System.IO;
using LocalGenerator;

public static class EmptyPrompt225Tests
{
    public static void Run(Action<bool, string> Check)
    {
        // ---- ui-state round trip --------------------------------
        var on = new NativeUiState { StartWithEmptyPrompt = true };
        Check(NativeUiStateStore.Deserialize(
                NativeUiStateStore.Serialize(on))?.StartWithEmptyPrompt == true,
              "2.2.5: ui-state keeps an explicit start-with-empty-prompt on");
        var off = new NativeUiState { StartWithEmptyPrompt = false };
        Check(NativeUiStateStore.Deserialize(
                NativeUiStateStore.Serialize(off))?.StartWithEmptyPrompt == false,
              "2.2.5: ui-state keeps an explicit start-with-empty-prompt off");
        var legacy = NativeUiStateStore.Deserialize("{\"Version\": 1}");
        Check(legacy?.StartWithEmptyPrompt == null,
              "2.2.5: an older ui-state has no start-empty field (null -> default off)");

        // ---- the empty box's name, both directions ---------------
        Check(NativeTasks.EmptyPromptName(true)
                  == "Empty — auto-describe will write the prompt",
              "2.2.5: an empty box with auto-describe applying says who writes the prompt");
        Check(NativeTasks.EmptyPromptName(false) == "Empty",
              "2.2.5: an empty box without auto-describe is plainly Empty");

        // ---- shipped-source wiring --------------------------------
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string win = Path.Combine(repo, "windows");
        string nativeApp = File.ReadAllText(Path.Combine(win, "NativeApp.cs"));
        string nativeLogic = File.ReadAllText(Path.Combine(win, "NativeLogic.cs"));
        Check(nativeApp.Contains("new PanToggle(\"Start with an empty prompt\")"),
              "2.2.5: Settings carries the toggle, named as asked");
        Check(nativeApp.Contains("_restored?.StartWithEmptyPrompt ?? false")
              && nativeApp.Contains("StartWithEmptyPrompt = _startWithEmptyPrompt,"),
              "2.2.5: the window reads the choice at launch and saves it back");
        Check(nativeApp.Contains("!_startWithEmptyPrompt")
              && nativeApp.Contains("if (_startWithEmptyPrompt)"),
              "2.2.5: the launch restore honours the toggle (no slots loaded, box blanked)");
        Check(nativeApp.Contains(
                  "NativeTasks.EmptyPromptName(task == \"wallpaper\" && _autoDescribe)")
              && !nativeApp.Contains("\"No prompt yet\""),
              "2.2.5: the card names an empty box through the helper; the old words are gone");
        Check(nativeLogic.Contains("EmptyPromptName(bool autoDescribeApplies)"),
              "2.2.5: the empty-name rule lives in one tested place");
        Check(Logic.Version == "2.2.14", "2.2.5: version is 2.2.12");
    }
}
