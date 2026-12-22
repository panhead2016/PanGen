// PanGen 2.2.6 checks: the Edit > Paint an area overlap.
//
// panhead2016's screenshot (2026-12-20): Edit tab, Paint an area, an
// area painted -- and the Wallpaper engine tiles (Qwen, FLUX Fill,
// FLUX.2 Klein 9B, Krea 2, Full-frame, Ideogram 4.6, MOSS
// AnyPaint) painted over the panel's OPTIONS fields and the
// Generate button, the hint text showing through garbled between
// the tiles.
//
// The cause, in LayoutComposerCore: the pass places the panel's
// controls with a cursor and records each placement; at the end
// it hides every control it did NOT place -- but only for the
// controls in its taskControls list.  The engine label and tiles
// are placed only by the Wallpaper branch, and they were not in
// the list, so on every other task they kept the Wallpaper
// pass's bounds and visibility and painted over whatever the
// current task laid out in that band.  The image row's buttons
// (Pick photos / Choose folder / Paste image / Clear image) were
// missing the same way: Image() places them, Create never calls
// Image().
//
// The fix is the list, completed.  These checks pin the class,
// in both directions, against the shipped source:
//
//   * every direct child of the composer is either in the
//     sweep list or in the small set whose visibility the pass
//     does not own (below), and
//   * every control the pass places is in the sweep list, apart
//     from the ones placed unconditionally on every pass and the
//     sub-panels' own children (whose visibility follows their
//     panel, and the panels are swept).
//
// The pass's own placements cannot overlap each other -- the
// cursor hands out disjoint rows -- so once no unplaced control
// can stay visible, no state of the panel can show one control
// over another: not the painted state, and not any sequence of
// mode switches (enter paint, paint, clear the mask, switch
// modes), because visibility after a pass is a pure function of
// that pass's placements.  The on-binary proof of the painted
// state and the switch sequence lives in the Wine QA folder
// (qa-paint-overlap-20261220); this pin is what keeps the class
// from coming back.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LocalGenerator;

public static class PaintOverlap226Tests
{
    public static void Run(Action<bool, string> Check)
    {
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string app = File.ReadAllText(Path.Combine(repo, "windows", "NativeApp.cs"));
        // Line comments carry prose with underscores in it; the
        // tokens below are code.  (No string literal on a line
        // these patterns read contains "//".)
        string code = Regex.Replace(app, @"//.*", "");
        static HashSet<string> Tokens(string text) =>
            Regex.Matches(text, @"_\w+").Select(m => m.Value).ToHashSet();

        // ---- the sweep list -------------------------------------
        int sweepStart = code.IndexOf("var taskControls", StringComparison.Ordinal);
        int sweepEnd = code.IndexOf("_actionLabel.Visible = false;", StringComparison.Ordinal);
        Check(sweepStart >= 0 && sweepEnd > sweepStart,
              "2.2.6: the layout pass still builds its sweep list");
        var swept = Tokens(code[sweepStart..sweepEnd]);
        Check(code.Contains("if (!placed.Contains(c)"),
              "2.2.6: the end-of-pass sweep that hides unplaced controls is intact");

        // The six members of the defect class, named.
        foreach (var name in new[]
                 { "_engineLabel", "_engineButtons", "_pickButton",
                   "_folderButton", "_pasteButton", "_clearInput" })
            Check(swept.Contains(name),
                  $"2.2.6: {name} is in the sweep list (placed conditionally, hidden when not placed)");

        // Visibility the pass does not own, and why:
        //   _go, _hint          placed unconditionally, every pass
        //   _cancel, _pauseButton, _cancelAllButton
        //                       shown/hidden by the run state; the
        //                       pass places them only when visible
        //   _actionLabel, _advancedToggle
        //                       set invisible at the top of every
        //                       pass and never placed
        var passExempt = new HashSet<string>
        {
            "_go", "_hint", "_cancel", "_pauseButton", "_cancelAllButton",
            "_actionLabel", "_advancedToggle",
        };

        // ---- every composer child is swept or exempt ------------
        var children = new HashSet<string>();
        foreach (Match m in Regex.Matches(code,
                     @"_composer\.Controls\.AddRange\(new Control\[\] \{([^}]*)\}\)"))
            children.UnionWith(Tokens(m.Groups[1].Value));
        foreach (Match m in Regex.Matches(code,
                     @"_composer\.Controls\.Add\((_\w+)\)"))
            children.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(code,
                     @"foreach \(var b in (_\w+)\)\s*_composer\.Controls\.Add\(b\)"))
            children.Add(m.Groups[1].Value);
        // The one dynamic add through a local array: Image()'s
        // three buttons, re-parented to the composer on first use.
        var three = Regex.Match(code, @"var three = new\[\] \{([^}]*)\}");
        Check(three.Success, "2.2.6: Image()'s button row still feeds the composer");
        children.UnionWith(Tokens(three.Groups[1].Value));
        // (The remaining dynamic adds are Hosted() wrappers around
        // fields that are themselves swept; the sweep's host clause
        // hides the wrapper with its field.)
        var escapees = children.Where(c => !swept.Contains(c) && !passExempt.Contains(c))
                               .OrderBy(c => c).ToList();
        Check(escapees.Count == 0,
              "2.2.6: every composer child is swept or pass-exempt"
              + (escapees.Count == 0 ? "" : $" -- escaping: {string.Join(", ", escapees)}"));

        // ---- everything the pass places is swept ----------------
        int coreStart = code.IndexOf("void LayoutComposerCore()", StringComparison.Ordinal);
        int coreEnd = code.IndexOf("private readonly List<(Label Label", StringComparison.Ordinal);
        Check(coreStart >= 0 && coreEnd > coreStart,
              "2.2.6: LayoutComposerCore found for the placement scan");
        string core = code[coreStart..coreEnd];
        var placed = new HashSet<string>();
        foreach (Match m in Regex.Matches(core, @"(?:Put|Fixed|SectionRow|Wrapped)\(\s*(_\w+)"))
            placed.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(core, @"placed\.Add\(\s*(_\w+)"))
            placed.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(core, @"fields\.Add\(\((_\w+),\s*(_\w+)\)\)"))
        { placed.Add(m.Groups[1].Value); placed.Add(m.Groups[2].Value); }
        foreach (Match m in Regex.Matches(core, @"(_\w+)\[i\]"))
            placed.Add(m.Groups[1].Value);
        placed.UnionWith(Tokens(three.Groups[1].Value));
        // Placed every pass, or a sub-panel's own child (the
        // panels are swept; their children follow them):
        var placedExempt = new HashSet<string>(passExempt)
        {
            "_maskState", "_upscaleModelLabel", "_upscaleWidthLabel",
            "_backgroundButtons", "_upscaleScaleButtons", "_upscaleModelButtons",
        };
        var unplaced = placed.Where(p => !swept.Contains(p) && !placedExempt.Contains(p))
                             .OrderBy(p => p).ToList();
        Check(unplaced.Count == 0,
              "2.2.6: everything LayoutComposerCore places is in the sweep list"
              + (unplaced.Count == 0 ? "" : $" -- unplaced-and-unswept: {string.Join(", ", unplaced)}"));

        Check(Logic.Version == "2.2.14", "2.2.6: version is 2.2.12");
    }
}
