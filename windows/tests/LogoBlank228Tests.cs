// PanGen 2.2.8 checks: a saved prompt's Apply refreshes the
// prompt card at once, and the release's version identity.
//
// The defect (reported 2026-12-21): in the Saved prompts flow,
// Apply landed the words in the prompt box, but the prompt card
// -- the "Your prompt / <preview>" card with the Saved and
// Edit... buttons -- kept showing the old prompt until the
// card's Edit... and Done were clicked.  The card's name and
// preview are computed in the layout pass (the Prompt() section
// of LayoutComposerCore reads _prompt.Text), and Apply's path
// ran no layout at all: ApplyPresetPrompt set the text and the
// dialog callback only set the status line.  Every other writer
// of _prompt.Text reaches a layout (UpdateToolUi, or the
// geometry gate in UpdateSizeDetail, whose geometry string
// carries the is-default bit) -- Apply was the one stale path.
// It now ends with LayoutComposer(), the same call the Edit...
// toggle makes.  Apply stays words-only (2.0.1): no settings
// move, and the empty-prompt session choice does not gate it
// (2.2.7) -- both pinned below against the shipped source.
using System;
using System.IO;
using LocalGenerator;

public static class LogoBlank228Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.10", "2.2.8: version is 2.2.10");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string app = File.ReadAllText(Path.Combine(repo, "windows", "NativeApp.cs"));

        // The card preview is layout-computed from the box text.
        Check(app.Contains("_promptName.Text = isDefault ? \"Default\"")
              && app.Contains("NativeText.ShortPrompt(_prompt.Text)"),
              "2.2.8: the prompt card's name and preview are computed from _prompt.Text in the layout pass");

        // Apply's own body: words land, prefill as ever, then the
        // layout the card was waiting for -- and nothing else.
        int start = app.IndexOf("private void ApplyPresetPrompt", StringComparison.Ordinal);
        Check(start >= 0, "2.2.8: ApplyPresetPrompt exists");
        string body = app.Substring(start,
            app.IndexOf("\n    private ", start + 10, StringComparison.Ordinal) - start);
        int textAt = body.IndexOf("_prompt.Text = prompt;", StringComparison.Ordinal);
        int layoutAt = body.IndexOf("LayoutComposer();", StringComparison.Ordinal);
        Check(textAt >= 0 && layoutAt > textAt,
              "2.2.8: Apply lays the panel out after the words land, so the card shows them at once");
        Check(body.Contains("PrefillWallpaperPrompt"),
              "2.2.8: Apply still runs the wallpaper prefill, as it always has");
        Check(!body.Contains("ApplySettings") && !body.Contains("CaptureSettings")
              && !body.Contains("_startWithEmptyPrompt"),
              "2.2.8: Apply stays words-only (no settings move) and is not gated by the empty-prompt choice");
        Check(app.Contains("ApplyPresetPrompt(prompt); Status(\"Saved prompt applied.\");"),
              "2.2.8: the presets dialog's Apply still lands on ApplyPresetPrompt");

        // The logo panel sentence is honest per engine now: Qwen
        // keeps the photo's own pixels when its isolation lines
        // up; Klein still redraws, and still says so.
        Check(app.Contains("stage1 == \"Qwen\"")
              && app.Contains("keeps your photo's own pixels for the lettering"),
              "2.2.8: the logo caption promises Qwen's pixel-real lettering, with the fallback named");
        Check(app.Contains("{stage1} redraws the whole frame, so proofread spelling and colours."),
              "2.2.8: the Klein caption keeps the redraw warning word for word");
    }
}
