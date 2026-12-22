// PanGen 2.2.13 checks: Cut out a logo leaves clean edges.
//
// The 2.2.12 rerun on the backglass photo pulled the complete
// lockup -- every line of the title and the full star fields --
// in the source's own pixels, and showed the swap's remaining
// flaw: the redraw's silhouette runs fat in places, so the
// final alpha keeps a rim of the photo's own background (and
// the JPEG-ringed edge pixels beside the outlines), which the
// pixel-real swap faithfully copies into the cutout.  Against
// transparency the rim reads as dark splotches hugging the
// artwork.  2.2.13 adds a source-referenced defringe to the
// Qwen route's swap: in the alpha's boundary band, a pixel
// whose source colour is the local background (estimated from
// the transparent pixels just outside the alpha) is removed,
// a pixel wearing one of the logo's own colours keeps its
// claim, a blend pixel's alpha is re-derived against the
// background and its colour unmixed, and a background pocket
// the fat silhouette enclosed is flooded away where it
// connects back to the outside.  The change is recorded as
// colour_defringed_px beside the existing colour_* fields in
// the result, the sidecar and History.  The backend behaviour
// is pinned by the Python suite; what the C# side pins is the
// version identity, the mocked updater scenario, and the
// backend's own wiring, read from the shipped source.
using System;
using System.IO;
using LocalGenerator;

public static class LogoDefringe2213Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.13", "2.2.13: version is 2.2.13");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string backend = File.ReadAllText(
            Path.Combine(repo, "app", "wallpaper_app.py"));

        // The defringe exists, runs inside the verified swap
        // after the thin-feature recovery, and its count is
        // recorded on the result and kept by History.
        Check(backend.Contains("def logo_defringe(")
              && backend.Contains("out, record[\"defringed\"] = logo_defringe(out, source, (dx, dy))"),
              "2.2.13: the swap defringes the verified cutout against the source");
        Check(backend.Contains("\"colour_defringed_px\": colour[\"defringed\"]"),
              "2.2.13: the result record carries colour_defringed_px beside the other colour fields");
        Check(backend.Contains("\"colour_recovered_px\", \"colour_defringed_px\""),
              "2.2.13: History keeps colour_defringed_px beside colour_recovered_px");

        // The mocked updater offers this release to the one
        // before it (the scenario itself runs in UpdateTests).
        string updates = File.ReadAllText(
            Path.Combine(repo, "windows", "tests", "UpdateTests.cs"));
        Check(updates.Contains("ReleaseJson(tag: \"v2.2.13\"")
              && updates.Contains("current: \"2.2.12\""),
              "2.2.13: the mocked updater scenario offers 2.2.13 to a 2.2.12 install");
    }
}
