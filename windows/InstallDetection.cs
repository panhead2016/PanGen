using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace LocalGenerator;

// PanGen 1.5.1: Setup finds the install it already registered.
//
// Setup has always written an Apps (uninstall) registry entry with
// InstallLocation and DisplayVersion, but it never read it back, so
// a custom folder (say somewhere on C: instead of AppData) had to be
// browsed to by hand every time.  This is the reading half, kept
// WinForms- and registry-free so the Linux tests can judge it with
// fixtures: the caller hands in how to read one registry value and
// how to tell whether a folder really holds an install.
//
// Detection only ever reads.  It creates no registry entries, no
// shortcuts and no folders, so a ZIP/portable install stays exactly
// as unregistered as it was; an install beside Setup is still found
// by looking beside Setup.  The Start Menu shortcut is deliberately
// not consulted: reading a .lnk needs COM, the shortcut may have
// been moved or deleted by hand, and the registry entry Setup wrote
// itself is the one reliable record of where it installed.

/// One registered install, already validated: the folder exists and
/// really holds an install.  DisplayVersion is the registry's own
/// text for that folder, or null when it was missing or nonsense --
/// a version is only ever claimed for the folder it belongs to.
/// install.json carries no version, so it is never a version source.
public sealed record RegisteredInstall(string Folder, string? DisplayVersion, bool OldKey);

/// What Setup should say about a folder, and whether Install may run.
public sealed record FolderVerdict(string Text, bool Refused);

public static class InstallDetection
{
    /// Registry value names the reader is asked for, and the two key
    /// names (current first, then the old-name key).  The full key
    /// paths live with the registry code in Common.cs.
    public const string CurrentKey = "PanGen";
    public const string OldKey = "LocalGenerator";

    /// The registered install, or null.  The current key wins; the
    /// old-name key is tried when the current one is missing, stale
    /// or corrupt.  Every failure is plain absence, never an error:
    /// no key, no value, a value that is not text (the reader returns
    /// null), an empty or control-character path, a folder that is
    /// gone, or a folder that holds no install all simply mean
    /// "not this one" and Setup falls through to its old defaults.
    public static RegisteredInstall? FindRegistered(
        Func<string, string, string?> readValue, Func<string, bool> hasInstall)
    {
        foreach (string key in new[] { CurrentKey, OldKey })
        {
            string? folder;
            string? version;
            try
            {
                folder = CleanFolder(readValue(key, "InstallLocation"));
                version = readValue(key, "DisplayVersion");
            }
            catch { continue; }   // a registry that cannot be read is no registry
            if (folder == null) continue;
            bool real;
            try { real = hasInstall(folder); }
            catch { real = false; }
            if (!real) continue;   // stale: the folder is gone, or empty now
            return new RegisteredInstall(folder, SaneVersion(version), key == OldKey);
        }
        return null;
    }

    /// A registry path worth trusting, or null.  Quotes and a trailing
    /// slash are tidied (never the drive root's); empty text and
    /// control characters are corrupt, not a folder.
    public static string? CleanFolder(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string folder = raw.Trim().Trim('"').Trim();
        if (folder == "" || folder.Any(char.IsControl)) return null;
        while (folder.Length > 3 && (folder[^1] == '\\' || folder[^1] == '/'))
            folder = folder[..^1];
        return folder == "" ? null : folder;
    }

    /// A DisplayVersion Setup may repeat back: a plain PanGen version
    /// ("1.5", "1.5.1") or a beta one ("1.6-beta.1").  Anything else
    /// is treated as no version at all rather than shown.
    public static string? SaneVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string text = raw.Trim();
        if (PanVersion.TryParse(text, out var version)) return version.ToString();
        return Regex.IsMatch(text, @"^\d{1,4}\.\d{1,4}(?:\.\d{1,4})?-beta(?:\.\d{1,4})?$",
            RegexOptions.IgnoreCase) ? text : null;
    }

    /// Are these the same folder, as Windows would judge it?  Text
    /// only (no disk access), so it works in the Linux tests too:
    /// slashes unified, trailing slash and case ignored.
    public static bool SameFolder(string? a, string? b)
    {
        static string Norm(string? s) =>
            (CleanFolder(s) ?? "").Replace('/', '\\').TrimEnd('\\');
        string left = Norm(a), right = Norm(b);
        return left != "" && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// Setup's default folder, in priority order:
    ///   1. an install beside Setup -- running Setup from inside an
    ///      install folder is a deliberate, portable choice;
    ///   2. the registered install -- the custom folder Setup itself
    ///      recorded, which is the whole point of 1.5.1;
    ///   3. an existing PanGen AppData install;
    ///   4. an existing old-name AppData install, reused in place;
    ///   5. the fresh PanGen AppData folder.
    /// A registered AMD beta install is shown, not skipped: opening
    /// on some other folder in silence would invite a second install
    /// nobody asked for, while showing it lets the folder note refuse
    /// it plainly and say to choose a different folder.
    public static string ChooseInstallDir(string exeDir, bool exeDirHasInstall,
        RegisteredInstall? registered,
        string oldDir, bool oldDirHasInstall, string newDir, bool newDirHasInstall) =>
        exeDirHasInstall ? exeDir
        : registered != null ? registered.Folder
        : Logic.ChooseInstallDir(exeDir, false, oldDir, oldDirHasInstall,
            newDir, newDirHasInstall);

    /// An AMD beta install, judged by what that folder itself says:
    /// an amd-* profile in its install.json, and/or a beta
    /// DisplayVersion registered for that exact folder.  Stable
    /// Setup must never overwrite one -- different ComfyUI build,
    /// different profiles -- so the folder is refused, not "fixed".
    public static bool IsAmdBeta(string? profile, string? displayVersionForFolder) =>
        (profile ?? "").Trim().StartsWith("amd-", StringComparison.OrdinalIgnoreCase)
        || (SaneVersion(displayVersionForFolder) ?? "")
            .Contains("-beta", StringComparison.OrdinalIgnoreCase);

    /// Update mode's AMD guard, the same evidence as normal Setup:
    /// the folder's own amd-* profile, or a beta DisplayVersion
    /// registered for that exact folder (never another folder's).
    public static bool UpdateRefused(string? profile, string root,
        RegisteredInstall? registered) =>
        IsAmdBeta(profile,
            registered != null && SameFolder(root, registered.Folder)
                ? registered.DisplayVersion : null);

    /// The folder note and whether Install may run there.
    /// `displayVersionForFolder` must already be scoped by the caller
    /// to the registered folder: a manually chosen other folder gets
    /// existing-install wording with no invented version.  A newer
    /// install is refused rather than downgraded -- a manual Setup
    /// opened by habit should never quietly take PanGen backwards;
    /// the newer Setup, or a different folder, is the way on.
    /// Same version is a repair/reinstall and stays allowed.
    /// Versions are judged through the December renumbering
    /// (PanVersionRenumber, 2.2.5): an old-line install counts as
    /// its mapped version, never its raw old-line number.
    public static FolderVerdict Verdict(string setupVersion,
        string? displayVersionForFolder, string? profile,
        bool hasComfy, bool hasInstallJson)
    {
        if (IsAmdBeta(profile, displayVersionForFolder))
            return new FolderVerdict(
                "This folder is a PanGen AMD beta install, so this stable Setup will not "
                + "install over it — that would replace its AMD ComfyUI and profiles. "
                + "Choose a different folder for the stable version, or use the AMD beta "
                + "Setup for this one.", Refused: true);
        if (!hasComfy && !hasInstallJson)
            return new FolderVerdict(
                "Fresh install. Models are big, so a drive with plenty of room is a good idea.",
                Refused: false);

        string? known = SaneVersion(displayVersionForFolder);
        PanVersion installed = default, setup = default;
        bool compared = known != null
            && PanVersion.TryParse(known, out installed)
            && PanVersion.TryParse(setupVersion, out setup);
        // The December renumbering (2.2.5): an old-line install
        // counts as its mapped version, so a folder installed as
        // 2.7.2 counts as 2.2.2 here and this Setup UPDATES it.
        // The plain numeric compare read every new-line Setup as
        // a downgrade and refused the crossover install outright.
        PanVersion counted = PanVersionRenumber.ToCurrentLine(installed);
        bool renumbered = compared && counted != installed;
        if (compared && counted > setup)
            return new FolderVerdict(
                $"PanGen {known} is already installed here, which is newer than this "
                + $"Setup ({setupVersion}), so Setup will not downgrade it. Use the "
                + $"PanGen {known} Setup or newer, or choose a different folder.",
                Refused: true);

        string reuse = hasComfy
            ? "reuse ComfyUI, models and output"
            : "download ComfyUI and keep models and output";
        if (!compared)
            return new FolderVerdict(hasComfy
                ? "Existing install found here — ComfyUI, models and output will be reused, never deleted."
                : "install.json found here, but no ComfyUI. ComfyUI will be downloaded; models and output are kept.",
                Refused: false);
        if (counted == setup)
            return new FolderVerdict(renumbered
                ? $"This install is PanGen {counted} in the current numbering — it was "
                    + $"installed as {known}, before the versions were renumbered in "
                    + $"December — the same version as this Setup, so this is a "
                    + $"repair/reinstall. Setup will {reuse}, never delete them."
                : $"PanGen {known} is already installed here — the same version as this "
                    + $"Setup, so this is a repair/reinstall. Setup will {reuse}, never delete them.",
                Refused: false);
        return new FolderVerdict(renumbered
            ? $"This install is PanGen {counted} in the current numbering — it was "
                + $"installed as {known}, before the versions were renumbered in "
                + $"December. Setup will update it to {setupVersion} and {reuse}, "
                + $"never delete them."
            : $"PanGen {known} is already installed here — Setup will update it to "
                + $"{setupVersion} and {reuse}, never delete them.",
            Refused: false);
    }
}
