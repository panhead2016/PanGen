// PanGen 2.2.10 checks: Cut out a logo's locate step asks
// for the complete lockup, and the release's version
// identity.
//
// The defect (proven on a real photo an hour after 2.2.9
// shipped): the locate-then-extract route worked -- the
// HARLEM wordmark came back pixel-real on transparency --
// but GLOBETROTTERS, the second line of the lockup sitting
// directly beneath HARLEM in the photo, was not extracted:
// the located box had snapped to the dominant top line.
// 2.2.10 asks the vision model for the complete lockup
// (every line, topmost to bottommost, with the logo's own
// flanking decoration -- stars the named case -- inside the
// box) and grows the crop's vertical margin to a full box
// height per side, so a box that still lands tight keeps
// the line below or above inside the extraction area.  The
// backend behaviour is pinned by
// tests/test_pangen_2_2_10_logo_lockup.py; what the C# side
// pins is the version identity, the mocked updater scenario,
// and the backend's own wording and margin constants, read
// from the shipped source.
using System;
using System.IO;
using LocalGenerator;

public static class LogoLockup2210Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.14", "2.2.12: version is 2.2.12");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string backend = File.ReadAllText(
            Path.Combine(repo, "app", "wallpaper_app.py"));

        // The locate request asks for the whole lockup: every
        // line of the lettering as one unit, and the logo's own
        // flanking decoration (stars named) inside the box by
        // default -- not only when the user asks for it.
        Check(backend.Contains("the complete logo")
              && backend.Contains("covers the WHOLE lockup as one unit")
              && backend.Contains("topmost element to the bottommost")
              && backend.Contains("never just the largest line"),
              "2.2.10: the locate request asks for every line of the lockup, topmost to bottommost");
        Check(backend.Contains("stars are the common case")
              && backend.Contains("lockup too and go inside the box")
              && backend.Contains("score displays, the surrounding picture"),
              "2.2.10: flanking stars are part of the lockup by default; the scene around the logo stays outside");

        // The crop's vertical margin is a full box height per
        // side; the sideways margin is unchanged.
        Check(backend.Contains("LOCATE_CROP_MARGIN_Y_FRACTION = 1.0")
              && backend.Contains("LOCATE_CROP_MARGIN_FRACTION = 0.15"),
              "2.2.10: crop margin is a full box height above and below, 15% sideways as before");

        // The mocked updater offers this release to the one
        // before it (the scenario itself runs in UpdateTests).
        string updates = File.ReadAllText(
            Path.Combine(repo, "windows", "tests", "UpdateTests.cs"));
        Check(updates.Contains("ReleaseJson(tag: \"v2.2.10\"")
              && updates.Contains("current: \"2.2.9\""),
              "2.2.10: the mocked updater scenario offers 2.2.10 to a 2.2.9 install");
    }
}
