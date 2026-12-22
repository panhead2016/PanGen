// PanGen 2.2.11 checks: Cut out a logo keeps the whole
// title and the fine outlines, and the release's version
// identity.
//
// The defects (both proven on the real run that made
// 2.2.10): the Qwen route on a clean straight-on copy of
// the backglass art produced the first full-lockup success
// of the whole effort -- both wordmark lines and the stars,
// pixel-real -- and still ended one line short, the
// title's subsidiary line of smaller lettering below the
// wordmark, across a gap between other elements; and some
// letters and small stars were missing their outlines, the
// fine strokes the redraw's silhouette runs thin on (and
// stage 2's key removal hands back at partial alpha).
// 2.2.11 states ONE lockup definition (LOGO_LOCKUP_SCOPE)
// carried verbatim by both the locate request and Qwen's
// stage-1 extraction prompt -- main lettering, the title's
// own subsidiary line(s) completing it above or below even
// across a gap, decoration integral to the logo; words that
// merely sit nearby are not annexed -- and adds thin-feature
// recovery to the pixel-real swap, growing the verified
// alpha back over the photo's own outline pixels, judged on
// the source's colours alone.  The definition is structural
// only: no title, lettering style, decoration or colour is
// named.  The backend behaviour is pinned by
// tests/test_pangen_2_2_11_logo_complete.py; what the C#
// side pins is the version identity, the mocked updater
// scenario, and the backend's own wording and constants,
// read from the shipped source.
using System;
using System.IO;
using LocalGenerator;

public static class LogoComplete2211Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.15", "2.2.11: version is 2.2.12");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string backend = File.ReadAllText(
            Path.Combine(repo, "app", "wallpaper_app.py"));

        // One lockup definition, defined once and carried by
        // both prompts that decide what the logo is.
        Check(backend.Contains("LOGO_LOCKUP_SCOPE = (")
              && backend.Contains("+ LOGO_LOCKUP_SCOPE"),
              "2.2.11: one shared lockup definition feeds the locate request and the extraction prompt");
        Check(backend.Contains("sitting directly above")
              && backend.Contains("or below the main lettering")
              && backend.Contains("when a gap, or other elements of the picture, sit between")
              && backend.Contains("one designed unit"),
              "2.2.11: the lockup includes the title's own subsidiary line, even across a gap");
        Check(backend.Contains("merely sit nearby")
              && backend.Contains("a caption, a sign")
              && backend.Contains("a different name"),
              "2.2.11: words that merely sit nearby are not annexed into the lockup");

        // Thin-feature recovery lives in the swap, bounded and
        // colour-judged, and its count is recorded.
        Check(backend.Contains("def logo_thin_feature_recovery")
              && backend.Contains("LOGO_RECOVER_RADIUS_PX = 3")
              && backend.Contains("colour_recovered_px"),
              "2.2.11: the swap recovers the photo's thin detail and records how much");

        // The mocked updater offers this release to the one
        // before it (the scenario itself runs in UpdateTests).
        string updates = File.ReadAllText(
            Path.Combine(repo, "windows", "tests", "UpdateTests.cs"));
        Check(updates.Contains("ReleaseJson(tag: \"v2.2.11\"")
              && updates.Contains("current: \"2.2.10\""),
              "2.2.11: the mocked updater scenario offers 2.2.11 to a 2.2.10 install");
    }
}
