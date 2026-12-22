// PanGen 2.2.9 checks: Cut out a logo locates the logo first
// on the Qwen route, and the release's version identity.
//
// The defect (proven on a real photo the day 2.2.8 shipped):
// on a pinball backglass listing photo -- the wordmark small
// at the top of a packed backglass, wall, frame and caption
// around it -- the full-frame Qwen stage 1 painted a blank key
// screen twice on one machine and hallucinated a zoomed
// fragment on another.  A zoomed hallucination has no valid
// alignment, so 2.2.8's pixel-real swap had nothing true to
// rescue.  2.2.9 aims first: the on-disk Qwen3-VL locates the
// logo, PanGen crops that region with a margin, and the whole
// existing pipeline runs on the crop; any locate outcome short
// of a usable box runs the full-frame route unchanged, and a
// crop route that produces no logo earns one full-frame
// attempt.  The backend behaviour is pinned by
// tests/test_pangen_2_2_9_logo_locate.py; what the window
// itself must keep honest is the panel caption -- it now says
// Qwen finds the logo first -- and the version identity.
using System;
using System.IO;
using LocalGenerator;

public static class LogoLocate229Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.11", "2.2.9: version is 2.2.11");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string app = File.ReadAllText(Path.Combine(repo, "windows", "NativeApp.cs"));

        // The Qwen logo caption tells the truth about the route
        // now: locate first, isolate there, pixel-real lettering
        // with the fallback named -- the 2.2.8 promise kept word
        // for word inside the new sentence.
        Check(app.Contains("stage1 == \"Qwen\"")
              && app.Contains("Qwen finds the logo in the photo first and isolates it there")
              && app.Contains("keeps your photo's own pixels for the lettering"),
              "2.2.9: the Qwen logo caption says the logo is found first, and keeps the pixel-real promise");
        Check(app.Contains("{stage1} redraws the whole frame, so proofread spelling and colours."),
              "2.2.9: the Klein caption keeps the redraw warning word for word");

        // The mocked updater offers this release to the one
        // before it (the scenario itself runs in UpdateTests).
        string updates = File.ReadAllText(
            Path.Combine(repo, "windows", "tests", "UpdateTests.cs"));
        Check(updates.Contains("ReleaseJson(tag: \"v2.2.9\"")
              && updates.Contains("current: \"2.2.8\""),
              "2.2.9: the mocked updater scenario offers 2.2.9 to a 2.2.8 install");
    }
}
