// PanGen 2.2.14 checks: Cut out a logo stands faint elements
// back up.
//
// The 2.2.13 rerun on the backglass photo pulled the complete
// lockup in the source's own pixels with clean edges, and
// showed the chain's last flaw: the thinnest elements -- the
// script lettering, the subsidiary title line, the smallest
// stars -- came out faint and washed, some small stars
// hollow, because their pixels are part-transparent by nature
// at working size and the defringe lowered blend pixels'
// alpha to their measured coverage.  2.2.14 adds the alpha
// solidify, the last pass of the Qwen route's swap, after
// the defringe: a kept pixel at partial alpha whose source
// colour is unambiguously one of the logo's own colours (the
// support palette, judged on the source photo's pixel) is
// raised toward opaque, scaled by the closeness of the
// match; a pixel explainable as a blend of the local
// background and a logo colour gets no raise, so the halo
// the defringe removed does not revive.  Only alpha ever
// changes.  The change is recorded as colour_solidified_px
// beside the existing colour_* fields in the result, the
// sidecar and History.  The backend behaviour is pinned by
// the Python suite; what the C# side pins is the version
// identity, the mocked updater scenario, and the backend's
// own wiring, read from the shipped source.
using System;
using System.IO;
using LocalGenerator;

public static class LogoSolidify2214Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.15", "2.2.14: version is 2.2.14");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string backend = File.ReadAllText(
            Path.Combine(repo, "app", "wallpaper_app.py"));

        // The solidify exists and runs inside the verified
        // swap after the defringe -- the stage ordering is
        // recovery, then defringe, then solidify.
        int recoveryAt = backend.IndexOf(
            "out, record[\"recovered\"] = logo_thin_feature_recovery(",
            StringComparison.Ordinal);
        int defringeAt = backend.IndexOf(
            "out, record[\"defringed\"] = logo_defringe(out, source, (dx, dy))",
            StringComparison.Ordinal);
        int solidifyAt = backend.IndexOf(
            "out, record[\"solidified\"] = logo_solidify(out, source, (dx, dy))",
            StringComparison.Ordinal);
        Check(backend.Contains("def logo_solidify(")
              && recoveryAt >= 0 && defringeAt > recoveryAt
              && solidifyAt > defringeAt,
              "2.2.14: the swap solidifies the verified cutout after the defringe");
        Check(backend.Contains("\"colour_solidified_px\": colour[\"solidified\"]"),
              "2.2.14: the result record carries colour_solidified_px beside the other colour fields");
        Check(backend.Contains("\"colour_solidified_px\","),
              "2.2.14: History keeps colour_solidified_px beside colour_defringed_px");

        // The mocked updater offers this release to the one
        // before it (the scenario itself runs in UpdateTests).
        string updates = File.ReadAllText(
            Path.Combine(repo, "windows", "tests", "UpdateTests.cs"));
        Check(updates.Contains("ReleaseJson(tag: \"v2.2.14\"")
              && updates.Contains("current: \"2.2.13\""),
              "2.2.14: the mocked updater scenario offers 2.2.14 to a 2.2.13 install");
    }
}
