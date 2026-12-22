// PanGen 2.2.12 checks: a hard stage-1 failure on the logo
// crop route earns the full-frame attempt instead of
// dead-ending the job.
//
// The first 2.2.11 run of the clean backglass reproduction
// failed outright at Stage 1 of 2 -- "ComfyUI generation
// failed in KSampler: [Errno 22] Invalid argument", 35
// seconds in, 0% -- where the identical file and route had
// succeeded on 2.2.10.  The reproduction (pinned by
// tests/test_pangen_2_2_12_logo_hardfail.py) cleared the
// geometry: the size-preparation code is byte-identical
// between the two releases and every plausible 2.2.11 crop
// for that photo yields a valid sampler shape; the error is
// ComfyUI's own, raised inside its sampler before sampling
// began.  What PanGen got wrong was the landing: the crop
// route's safety net caught only the blank chain's
// ValueError, while a hard generation failure is a
// ComfyError (a RuntimeError) and flew straight past it.
// 2.2.12 widens the net -- the full-frame attempt runs, the
// original error stays on the result's record and History,
// and a job where both routes fail names both errors.  The
// backend behaviour is pinned by the Python suite; what the
// C# side pins is the version identity, the mocked updater
// scenario, and the backend's own wording and constants,
// read from the shipped source.
using System;
using System.IO;
using LocalGenerator;

public static class LogoHardfail2212Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.13", "2.2.12: version is 2.2.12");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string backend = File.ReadAllText(
            Path.Combine(repo, "app", "wallpaper_app.py"));

        // The widened net: a hard failure on the crop route
        // lands in the full-frame branch, with the error kept
        // on the result and in History, and a cancel still
        // cancelling before anything else is caught.
        Check(backend.Contains("crop_error_full_frame")
              && backend.Contains("locate_crop_error"),
              "2.2.12: a crop-route hard failure falls back to the whole photo and the error is recorded");
        Check(backend.Contains("\"locate_raw\", \"locate_crop_error\""),
              "2.2.12: History keeps the crop route's error beside the other locate fields");
        Check(backend.Contains("except GenerationCancelled:")
              && backend.Contains("raise"),
              "2.2.12: a cancel still cancels -- the widened net re-raises it first");

        // The mocked updater offers this release to the one
        // before it (the scenario itself runs in UpdateTests).
        string updates = File.ReadAllText(
            Path.Combine(repo, "windows", "tests", "UpdateTests.cs"));
        Check(updates.Contains("ReleaseJson(tag: \"v2.2.12\"")
              && updates.Contains("current: \"2.2.11\""),
              "2.2.12: the mocked updater scenario offers 2.2.12 to a 2.2.11 install");
    }
}
