using System;
using System.Collections.Generic;
using LocalGenerator;

// PanGen 1.5.1: Setup finds the existing install.  The registry is a
// fixture dictionary and the disk is a set of folders that hold an
// install, exactly the seams Common.cs fills with the real registry
// and Install.HasInstall.  Also the shipped-1.5 updater judging this
// release: the same PanVersion and release parsing 1.5 shipped with.
static class InstallDetectionTests
{
    public static void Run(Action<bool, string> Check)
    {
        // key -> (InstallLocation, DisplayVersion); absent key = no key.
        RegisteredInstall? Find(Dictionary<string, (string?, string?)> reg,
            params string[] onDisk) =>
            InstallDetection.FindRegistered(
                (key, value) => reg.TryGetValue(key, out var e)
                    ? value == "InstallLocation" ? e.Item1 : e.Item2 : null,
                folder => Array.IndexOf(onDisk, folder) >= 0);

        const string custom = @"C:\PanGen";
        var valid = Find(new() { ["PanGen"] = (custom, "1.5") }, custom);
        Check(valid is { Folder: custom, DisplayVersion: "1.5", OldKey: false },
              "1.5.1: a valid registered custom folder is found with its version");
        Check(Find(new() { ["PanGen"] = ("\"C:\\PanGen\\\"", "1.5") }, custom)?.Folder == custom,
              "1.5.1: quotes and a trailing slash in the registry are tidied");
        Check(Find(new() { ["PanGen"] = (@"C:\Gone", "1.5") }) == null
              && Find(new()) == null
              && Find(new() { ["PanGen"] = (null, "1.5") }) == null
              && Find(new() { ["PanGen"] = ("", "1.5") }) == null
              && Find(new() { ["PanGen"] = ("   ", null) }) == null
              && Find(new() { ["PanGen"] = ("C:\\Bad\0Path", "1.5") }, "C:\\Bad\0Path") == null,
              "1.5.1: stale, missing and corrupt registry entries are plain absence");
        Check(InstallDetection.FindRegistered(
                  (_, _) => throw new InvalidOperationException("no registry"),
                  _ => true) == null
              && InstallDetection.FindRegistered(
                  (k, v) => v == "InstallLocation" ? custom : "1.5",
                  _ => throw new System.IO.IOException("disk")) == null,
              "1.5.1: an unreadable registry or disk never crashes Setup");
        var old = Find(new() { ["LocalGenerator"] = (@"C:\Old Place", "1.4") }, @"C:\Old Place");
        var fellThrough = Find(new()
        {
            ["PanGen"] = (@"C:\Gone", "1.5"),
            ["LocalGenerator"] = (@"C:\Old Place", "1.4"),
        }, @"C:\Old Place");
        var currentWins = Find(new()
        {
            ["PanGen"] = (custom, "1.5"),
            ["LocalGenerator"] = (@"C:\Old Place", "1.4"),
        }, custom, @"C:\Old Place");
        Check(old is { OldKey: true, DisplayVersion: "1.4" }
              && fellThrough is { OldKey: true }
              && currentWins is { Folder: custom, OldKey: false },
              "1.5.1: old key tried when the current one is missing or stale; current wins");
        Check(Find(new() { ["PanGen"] = (custom, "banana") }, custom)?.DisplayVersion == null
              && Find(new() { ["PanGen"] = (custom, "1.6-beta.1") }, custom)?.DisplayVersion == "1.6-beta.1"
              && InstallDetection.SaneVersion(" v1.5 ") == "1.5",
              "1.5.1: nonsense versions are no version; a beta version is kept");
        Check(InstallDetection.SaneVersion("1.5.1") == "1.5.1"
              && InstallDetection.SaneVersion("1.6.2.3") == null
              && InstallDetection.SaneVersion("") == null
              && InstallDetection.SaneVersion(null) == null,
              "1.5.1: only sane DisplayVersions are ever repeated back");

        // Priority: beside Setup, registered, PanGen AppData, old
        // AppData, fresh.
        string Choose(bool exe, RegisteredInstall? reg, bool oldDir, bool newDir) =>
            InstallDetection.ChooseInstallDir("exe", exe, reg, "old", oldDir, "new", newDir);
        var reg = new RegisteredInstall(custom, "1.5", false);
        Check(Choose(true, reg, true, true) == "exe"
              && Choose(false, reg, true, true) == custom
              && Choose(false, null, true, true) == "new"
              && Choose(false, null, true, false) == "old"
              && Choose(false, null, false, false) == "new",
              "1.5.1 priority: beside Setup, registered, PanGen AppData, old AppData, fresh");

        Check(InstallDetection.SameFolder(@"C:\PanGen\", "c:/pangen")
              && !InstallDetection.SameFolder(@"C:\PanGen", @"C:\PanGen2")
              && !InstallDetection.SameFolder("", @"C:\PanGen")
              && !InstallDetection.SameFolder(null, null),
              "1.5.1: folder identity ignores case and slashes, never matches empty");

        // Wording states.
        var fresh = InstallDetection.Verdict("1.5.1", null, null, false, false);
        var unknown = InstallDetection.Verdict("1.5.1", null, "16gb", true, true);
        var noComfy = InstallDetection.Verdict("1.5.1", null, "16gb", false, true);
        var older = InstallDetection.Verdict("1.5.1", "1.5", "16gb", true, true);
        var olderNoComfy = InstallDetection.Verdict("1.5.1", "1.5", "16gb", false, true);
        var same = InstallDetection.Verdict("1.5.1", "1.5.1", "16gb", true, true);
        var newer = InstallDetection.Verdict("1.5.1", "1.6", "16gb", true, true);
        Check(!fresh.Refused && fresh.Text.StartsWith("Fresh install.")
              && !unknown.Refused && unknown.Text.StartsWith("Existing install found here")
              && !unknown.Text.Contains("1.5")
              && !noComfy.Refused && noComfy.Text.StartsWith("install.json found here"),
              "1.5.1: fresh and unversioned wording unchanged, no invented version");
        Check(!older.Refused
              && older.Text == "PanGen 1.5 is already installed here — Setup will update it to "
                   + "1.5.1 and reuse ComfyUI, models and output, never delete them."
              && olderNoComfy.Text.Contains("download ComfyUI and keep models and output"),
              "1.5.1: an older registered install is named and updated in place");
        Check(!same.Refused && same.Text.Contains("same version") && same.Text.Contains("repair/reinstall")
              && newer.Refused && newer.Text.Contains("newer than this Setup")
              && newer.Text.Contains("will not downgrade")
              && newer.Text.Contains("choose a different folder"),
              "1.5.1: same version repairs; a newer install is refused, never downgraded");

        // AMD beta protection.
        var amdProfile = InstallDetection.Verdict("1.5.1", null, "amd-16gb", true, true);
        var amdBeta = InstallDetection.Verdict("1.5.1", "1.6-beta.1", "16gb", true, true);
        Check(amdProfile.Refused && amdBeta.Refused
              && amdProfile.Text.Contains("AMD beta install")
              && amdProfile.Text.Contains("Choose a different folder")
              && InstallDetection.IsAmdBeta("AMD-8gb", null)
              && !InstallDetection.IsAmdBeta("16gb", "1.5")
              && !InstallDetection.IsAmdBeta(null, null)
              && !InstallDetection.Verdict("1.5.1", "1.5", "12gb", true, true).Refused,
              "1.5.1: AMD beta folders refused by profile or beta version; Nvidia unaffected");

        // The shipped 1.5 updater judging this release.  PanVersion,
        // ParseRelease and ShouldPrompt are byte-for-byte the code 1.5
        // shipped (UpdateLogic.cs unchanged in 1.5.1), run here as 1.5.
        PanVersion V(string s) { PanVersion.TryParse(s, out var v); return v; }
        Check(V("1.5") < V("1.5.1") && V("1.5.1") < V("1.6")
              && PanVersion.TryParse("v1.5.1", out var tag) && tag.ToString() == "1.5.1"
              && UpdateRules.ShouldPrompt(V("1.5.1"), V("1.5"), null)
              && !UpdateRules.ShouldPrompt(V("1.5.1"), V("1.5.1"), null),
              "1.5 updater: 1.5 < 1.5.1 < 1.6, tag v1.5.1 accepted, 1.5 prompts");
        string sha = new string('a', 64);
        var release = UpdateClient.ParseRelease($$"""
            {"tag_name":"v1.5.1","name":"PanGen 1.5.1","draft":false,"prerelease":false,
             "html_url":"https://github.com/panhead2016/PanGen/releases/tag/v1.5.1",
             "body":"Setup remembers.","assets":[
              {"name":"PanGen-1.5.1.zip","size":10,"state":"uploaded","digest":"sha256:{{sha}}",
               "browser_download_url":"https://github.com/panhead2016/PanGen/releases/download/v1.5.1/PanGen-1.5.1.zip"},
              {"name":"PanGen-Setup-1.5.1.exe","size":72000000,"state":"uploaded","digest":"sha256:{{sha}}",
               "browser_download_url":"https://github.com/panhead2016/PanGen/releases/download/v1.5.1/PanGen-Setup-1.5.1.exe"}]}
            """)!;
        Check(release.VersionText == "1.5.1"
              && release.SetupAsset is { Name: "PanGen-Setup-1.5.1.exe" }
              && Logic.SetupFileName == "PanGen-Setup-2.2.13.exe"
              && release.Version > V("1.5"),
              "1.5 updater: exact historical asset found; current Setup name is 2.2.13");

        // Stable 1.6 versus the existing AMD 1.6-beta.1: normal Setup
        // and update mode refuse by amd-* profile or a beta version
        // registered for that exact folder, never another folder's.
        var betaReg = new RegisteredInstall(custom, "1.6-beta.1", false);
        Check(InstallDetection.Verdict("1.6", "1.6-beta.1", "16gb", true, true).Refused
              && InstallDetection.Verdict("1.6", null, "amd-16gb", true, true).Refused
              && InstallDetection.UpdateRefused("amd-12gb", custom, null)
              && InstallDetection.UpdateRefused("16gb", custom, betaReg)
              && !InstallDetection.UpdateRefused("16gb", @"C:\Other", betaReg)
              && !InstallDetection.UpdateRefused("16gb", custom,
                    new RegisteredInstall(custom, "1.5.1", false))
              && !InstallDetection.Verdict("1.6", "1.5.1", "16gb", true, true).Refused,
              "1.6 Setup and update refuse AMD beta profile/version; Nvidia unaffected");
        var release16 = UpdateClient.ParseRelease($$"""
            {"tag_name":"v1.6","name":"PanGen 1.6","draft":false,"prerelease":false,
             "html_url":"https://github.com/panhead2016/PanGen/releases/tag/v1.6",
             "body":"Qwen edits.","assets":[
              {"name":"PanGen-1.6.zip","size":10,"state":"uploaded","digest":"sha256:{{sha}}",
               "browser_download_url":"https://github.com/panhead2016/PanGen/releases/download/v1.6/PanGen-1.6.zip"},
              {"name":"PanGen-Setup-1.6.exe","size":72000000,"state":"uploaded","digest":"sha256:{{sha}}",
               "browser_download_url":"https://github.com/panhead2016/PanGen/releases/download/v1.6/PanGen-Setup-1.6.exe"}]}
            """)!;
        Check(release16.VersionText == "1.6"
              && release16.SetupAsset is { Name: "PanGen-Setup-1.6.exe" }
              && UpdateRules.ShouldPrompt(release16.Version, V("1.5.1"), null)
              && !UpdateRules.ShouldPrompt(release16.Version, V("1.6"), null),
              "updater 1.5.1 to 1.6: exact PanGen-Setup-1.6.exe asset");

        // The renumbered folder verdict (2.2.5).  An old-line
        // install counts as its mapped version: the 2.2.5 Setup
        // UPDATES a folder installed as 2.7.2 (2.2.2) or 2.7.0
        // (2.2.0) instead of refusing it as a downgrade -- the
        // refusal that blocked the manual crossover install.
        // A genuinely newer new-line install is still refused,
        // the ordinary 2.2.4 -> 2.2.5 update is unchanged, a
        // mapped-equal version repairs, and the AMD refusal
        // still wins over every version judgement.
        var cross272 = InstallDetection.Verdict("2.2.5", "2.7.2", "16gb", true, true);
        var cross270 = InstallDetection.Verdict("2.2.5", "2.7.0", "16gb", true, true);
        var plainUpdate = InstallDetection.Verdict("2.2.5", "2.2.4", "16gb", true, true);
        var mappedRepair = InstallDetection.Verdict("2.2.2", "2.7.2", "16gb", true, true);
        var realDowngrade = InstallDetection.Verdict("2.2.5", "2.2.6", "16gb", true, true);
        var amdOldLine = InstallDetection.Verdict("2.2.5", "2.7.2", "amd-16gb", true, true);
        Check(!cross272.Refused && cross272.Text.Contains("update it to 2.2.5")
              && cross272.Text.Contains("2.2.2") && cross272.Text.Contains("installed as 2.7.2")
              && !cross270.Refused && cross270.Text.Contains("update it to 2.2.5")
              && cross270.Text.Contains("2.2.0"),
              "2.2.5 verdict: old-line folders (2.7.2, 2.7.0) are updated, named by their mapped version");
        Check(!plainUpdate.Refused
              && plainUpdate.Text == "PanGen 2.2.4 is already installed here — Setup will update it to "
                   + "2.2.5 and reuse ComfyUI, models and output, never delete them."
              && !mappedRepair.Refused && mappedRepair.Text.Contains("repair/reinstall")
              && mappedRepair.Text.Contains("2.2.2"),
              "2.2.5 verdict: 2.2.4 updates exactly as before; a mapped-equal version repairs");
        Check(realDowngrade.Refused && realDowngrade.Text.Contains("will not downgrade")
              && amdOldLine.Refused && amdOldLine.Text.Contains("AMD beta install"),
              "2.2.5 verdict: a genuine new-line downgrade is still refused; AMD refusal unchanged");
    }
}
