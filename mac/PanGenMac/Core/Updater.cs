using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace PanGenMac.Core;

/// PanGen version that can compare Mac betas: "2.0-beta.1",
/// "mac-v2.0-beta.2", "v2.0", "2.0". A release outranks its betas;
/// beta.10 outranks beta.2 (numeric, never string compare).
public readonly record struct MacVersion(int Major, int Minor, int Patch,
    string Label, int LabelNumber) : IComparable<MacVersion>
{
    private int LabelRank => Label switch
    {
        "" => 3, "rc" => 2, "beta" => 1, "alpha" => 0, _ => 1,
    };

    public int CompareTo(MacVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        c = LabelRank.CompareTo(other.LabelRank);
        if (c != 0) return c;
        c = string.Compare(Label, other.Label, StringComparison.Ordinal);
        if (c != 0) return c;
        return LabelNumber.CompareTo(other.LabelNumber);
    }

    public static bool operator >(MacVersion a, MacVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(MacVersion a, MacVersion b) => a.CompareTo(b) < 0;
    public static bool operator >=(MacVersion a, MacVersion b) => a.CompareTo(b) >= 0;
    public static bool operator <=(MacVersion a, MacVersion b) => a.CompareTo(b) <= 0;

    public override string ToString() =>
        Label.Length == 0
            ? (Patch == 0 ? $"{Major}.{Minor}" : $"{Major}.{Minor}.{Patch}")
            : $"{Major}.{Minor}-{(Patch == 0 ? "" : Patch + ".")}{Label}.{LabelNumber}";

    /// Accepts "2.0-beta.1", "mac-v2.0-beta.1", "v2.0", "2.0.1".
    /// Null for anything that is not exactly that shape.
    public static MacVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.StartsWith("mac-", StringComparison.OrdinalIgnoreCase)) t = t[4..];
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        var label = "";
        var labelNumber = 0;
        var dash = t.IndexOf('-');
        if (dash >= 0)
        {
            var suffix = t[(dash + 1)..];
            t = t[..dash];
            var dot = suffix.LastIndexOf('.');
            if (dot <= 0 || !int.TryParse(suffix[(dot + 1)..], out labelNumber) || labelNumber < 0)
                return null;
            label = suffix[..dot].ToLowerInvariant();
            if (label.Length == 0 || !label.All(char.IsLetter)) return null;
        }
        var parts = t.Split('.');
        if (parts.Length is < 2 or > 3) return null;
        if (!int.TryParse(parts[0], out var major) || major < 0) return null;
        if (!int.TryParse(parts[1], out var minor) || minor < 0) return null;
        var patch = 0;
        if (parts.Length == 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return null;
        // Reject things int.TryParse tolerates ("+2", " 2") in the core.
        if (!parts.All(p => p.Length > 0 && p.All(char.IsDigit))) return null;
        return new MacVersion(major, minor, patch, label, labelNumber);
    }
}

/// One installable Mac update, exactly as GitHub published it.
public sealed record UpdateRelease(string Tag, string Version, MacVersion Parsed,
    string Name, string HtmlUrl, string AssetName, string AssetUrl,
    long AssetSize, string AssetSha256);

/// Updater preferences in Application Support (survives app replacement,
/// like models/history/settings). Startup check defaults on; skipping a
/// version silences that exact version only — a newer one still offers.
public sealed class UpdateSettings
{
    private readonly string _path;
    public bool CheckOnStartup { get; set; } = true;
    public string? SkippedVersion { get; set; }
    /// Completion sound (the steak sizzle), on by default like Windows.
    public bool SoundOn { get; set; } = true;

    public UpdateSettings(string? path = null) =>
        _path = path ?? Path.Combine(AppPaths.DataDir, "update-settings.json");

    public static UpdateSettings Load(string? path = null)
    {
        var settings = new UpdateSettings(path);
        try
        {
            if (!File.Exists(settings._path)) return settings;
            using var doc = JsonDocument.Parse(File.ReadAllText(settings._path));
            var root = doc.RootElement;
            if (root.TryGetProperty("check_on_startup", out var check) &&
                check.ValueKind is JsonValueKind.True or JsonValueKind.False)
                settings.CheckOnStartup = check.GetBoolean();
            if (root.TryGetProperty("skipped_version", out var skipped) &&
                skipped.ValueKind == JsonValueKind.String)
                settings.SkippedVersion = skipped.GetString();
            if (root.TryGetProperty("completion_sound", out var sound) &&
                sound.ValueKind is JsonValueKind.True or JsonValueKind.False)
                settings.SoundOn = sound.GetBoolean();
        }
        catch { /* corrupt settings read as defaults; never lock the app out */ }
        return settings;
    }

    public void Save()
    {
        try
        {
            AtomicFile.WriteJson(_path, new Dictionary<string, object?>
            {
                ["check_on_startup"] = CheckOnStartup,
                ["skipped_version"] = SkippedVersion,
                ["completion_sound"] = SoundOn,
            });
        }
        catch { /* a failed preference save must never break the app */ }
    }
}

/// Mac auto-updater. One unauthenticated GET of the GitHub releases list,
/// filtered to `mac-v*` pre-releases only — Windows Latest is never even
/// a candidate. No token, no telemetry, nothing sent but the request
/// itself. The update ZIP is downloaded with the same segmented,
/// resumable downloader as the models and verified against GitHub's
/// exact size + SHA-256 digest before anything on disk is touched.
/// Application Support (models, output, History, settings) is never
/// touched by an update; only PanGen.app itself is replaced.
public static class Updater
{
    public const string ReleasesUrl =
        "https://api.github.com/repos/panhead2016/PanGen/releases?per_page=30";

    /// Parse a GitHub releases payload into installable Mac updates.
    /// Anything that is not a non-draft `mac-v*` pre-release carrying the
    /// exact `PanGen-Mac-<version>.zip` asset with a size and a
    /// `sha256:` digest on github.com is skipped. A payload that is not
    /// a JSON array at all throws FormatException (callers stay silent).
    public static List<UpdateRelease> ParseReleases(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new FormatException("releases payload is not an array");
        var result = new List<UpdateRelease>();
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            try
            {
                if (release.ValueKind != JsonValueKind.Object) continue;
                string? Str(string key) =>
                    release.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                        ? v.GetString() : null;
                bool Flag(string key) =>
                    release.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
                var tag = Str("tag_name");
                if (tag is null || !tag.StartsWith("mac-v", StringComparison.Ordinal)) continue;
                if (!Flag("prerelease") || Flag("draft")) continue;
                var version = tag["mac-v".Length..];
                if (MacVersion.Parse(version) is not { } parsed) continue;
                var wantAsset = $"PanGen-Mac-{version}.zip";
                if (!release.TryGetProperty("assets", out var assets) ||
                    assets.ValueKind != JsonValueKind.Array) continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object) continue;
                    string? AStr(string key) =>
                        asset.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                            ? v.GetString() : null;
                    if (AStr("name") != wantAsset) continue;
                    var url = AStr("browser_download_url");
                    var digest = AStr("digest");
                    if (url is null || digest is null) continue;
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                        uri.Scheme != "https" || uri.Host != "github.com") continue;
                    if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) continue;
                    var sha = digest["sha256:".Length..].ToLowerInvariant();
                    if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) continue;
                    if (!asset.TryGetProperty("size", out var sizeEl) ||
                        !sizeEl.TryGetInt64(out var size) || size <= 0) continue;
                    result.Add(new UpdateRelease(tag, version, parsed,
                        Str("name") ?? $"PanGen for Mac {version}",
                        Str("html_url") ?? "", wantAsset, url, size, sha));
                    break; // one exact asset per release
                }
            }
            catch { /* one malformed release never hides the others */ }
        }
        return result;
    }

    /// The newest Mac pre-release strictly newer than current, honouring
    /// an exact skipped version (a still-newer release still offers).
    public static UpdateRelease? SelectUpdate(IEnumerable<UpdateRelease> releases,
        MacVersion current, string? skippedVersion)
    {
        var skipped = MacVersion.Parse(skippedVersion);
        return releases
            .Where(r => r.Parsed > current && (skipped is null || r.Parsed != skipped.Value))
            .OrderByDescending(r => r.Parsed)
            .FirstOrDefault();
    }

    /// One background check. Null means "nothing to offer" for every
    /// quiet reason: current, skipped, offline, rate-limited (403/429),
    /// malformed payload. Never throws for those; only cancellation
    /// propagates. No auth header is ever sent.
    public static async Task<UpdateRelease?> CheckAsync(string currentVersion,
        string? skippedVersion, HttpMessageHandler? handler = null,
        CancellationToken ct = default)
    {
        if (MacVersion.Parse(currentVersion) is not { } current) return null;
        try
        {
            using var http = new HttpClient(handler ?? new HttpClientHandler())
            {
                Timeout = TimeSpan.FromSeconds(20),
            };
            using var req = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.UserAgent.ParseAdd($"PanGen-Mac/{currentVersion}");
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null; // incl. rate limits: silent
            var json = await resp.Content.ReadAsStringAsync(ct);
            return SelectUpdate(ParseReleases(json), current, skippedVersion);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; } // offline / DNS / malformed: silent
    }

    /// Download the exact ZIP asset and verify exact size + SHA-256
    /// against GitHub's digest, via the segmented downloader (resume
    /// included). Nothing is installed or replaced here.
    public static async Task<string> DownloadVerified(UpdateRelease update, string stagingDir,
        Action<Downloader.Progress>? onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(stagingDir);
        var zipPath = Path.Combine(stagingDir, update.AssetName);
        var file = new RemoteFile(update.AssetName, update.AssetSize, update.AssetSha256, null);
        using var downloader = new Downloader();
        await downloader.Download(update.AssetUrl, file, zipPath, onProgress,
            0, update.AssetSize, ct);
        // Downloader already verified; verify once more from disk so the
        // install step never trusts a progress callback's word for it.
        await Downloader.Verify(zipPath, file, ct);
        return zipPath;
    }

    /// Extract a verified update ZIP and prove it is the expected app:
    /// PanGen.app with its executable and an Info.plist naming the
    /// expected version. Entries escaping the staging folder are
    /// refused. Executable bits from the ZIP are restored. Returns the
    /// extracted PanGen.app path. Throws plain errors; the running app
    /// is untouched.
    public static string ExtractVerifiedApp(string zipPath, string stagingDir,
        string expectedVersion)
    {
        var extractDir = Path.Combine(stagingDir, "extracted");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, recursive: true);
        Directory.CreateDirectory(extractDir);
        var root = Path.GetFullPath(extractDir) + Path.DirectorySeparatorChar;
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Length == 0) continue;
                var dest = Path.GetFullPath(Path.Combine(extractDir, entry.FullName));
                if (!dest.StartsWith(root, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"The update ZIP contains a path outside the app ({entry.FullName}). Nothing was installed.");
                if (entry.FullName.EndsWith('/'))
                {
                    Directory.CreateDirectory(dest);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
                // Restore the unix mode the ZIP recorded (executable bit).
                var mode = (UnixFileMode)((entry.ExternalAttributes >> 16) & 0xFFF);
                if (mode != 0 && !OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(dest, mode); } catch { /* checked below */ }
                }
            }
        }
        var app = Path.Combine(extractDir, "PanGen.app");
        var exe = Path.Combine(app, "Contents", "MacOS", "PanGen");
        var plist = Path.Combine(app, "Contents", "Info.plist");
        if (!File.Exists(exe) || !File.Exists(plist))
            throw new InvalidOperationException(
                "The update ZIP does not contain a complete PanGen.app. Nothing was installed.");
        if (!OperatingSystem.IsWindows() &&
            !File.GetUnixFileMode(exe).HasFlag(UnixFileMode.UserExecute))
            File.SetUnixFileMode(exe, File.GetUnixFileMode(exe) |
                UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        var plistText = File.ReadAllText(plist);
        if (!plistText.Contains(expectedVersion, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"The update ZIP's app does not say version {expectedVersion} in its Info.plist. Nothing was installed.");
        return app;
    }

    /// The running bundle: …/PanGen.app/Contents/MacOS/ → …/PanGen.app.
    /// Null when not running from a bundle (development runs), where an
    /// in-place update must refuse plainly instead of guessing.
    public static string? CurrentBundlePath(string? baseDirectory = null)
    {
        var dir = new DirectoryInfo(baseDirectory ?? AppContext.BaseDirectory);
        // MacOS -> Contents -> PanGen.app
        var bundle = dir.Parent?.Parent;
        return bundle is not null && bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            ? bundle.FullName : null;
    }

    private static string ShellQuote(string value) =>
        "'" + value.Replace("'", "'\\''") + "'";

    /// The swap script: waits for this process to exit, moves the old
    /// bundle aside, moves the verified new bundle into its exact place,
    /// strips the quarantine flag from the new bundle only (the ZIP was
    /// digest-verified by PanGen itself; the build is still ad-hoc
    /// signed and not notarized, and the release notes say so), relaunches,
    /// and removes the old bundle. Any failure restores the old bundle
    /// and relaunches it. Application Support is never touched.
    /// openCommand/xattrCommand are injectable for tests only.
    public static string BuildSwapScript(string currentApp, string newApp, int waitForPid,
        string logPath, string openCommand = "/usr/bin/open",
        string xattrCommand = "/usr/bin/xattr")
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(currentApp))!;
        var backup = Path.Combine(parent, ".PanGen.app.old-" + Guid.NewGuid().ToString("N")[..8]);
        var staged = Path.Combine(parent, ".PanGen.app.new-" + Guid.NewGuid().ToString("N")[..8]);
        return $$"""
            #!/bin/sh
            # PanGen self-update swap. Generated by PanGen after the update
            # ZIP was verified by exact size and SHA-256 against GitHub.
            CURRENT={{ShellQuote(currentApp)}}
            NEW={{ShellQuote(newApp)}}
            BACKUP={{ShellQuote(backup)}}
            STAGED={{ShellQuote(staged)}}
            LOG={{ShellQuote(logPath)}}
            PID={{waitForPid}}
            log() { echo "$(date '+%Y-%m-%d %H:%M:%S') $1" >> "$LOG" 2>/dev/null; }
            log "update swap starting (waiting for pid $PID)"
            i=0
            while kill -0 "$PID" 2>/dev/null && [ $i -lt 120 ]; do sleep 0.5; i=$((i+1)); done
            if kill -0 "$PID" 2>/dev/null; then log "old PanGen still running; giving up, nothing changed"; exit 1; fi
            rm -rf "$STAGED" "$BACKUP"
            if ! cp -R "$NEW" "$STAGED"; then log "could not stage the new app; nothing changed"; rm -rf "$STAGED"; exit 1; fi
            chmod +x "$STAGED/Contents/MacOS/PanGen" 2>/dev/null
            {{ShellQuote(xattrCommand)}} -dr com.apple.quarantine "$STAGED" 2>/dev/null
            if ! mv "$CURRENT" "$BACKUP"; then log "could not move the old app aside; nothing changed"; rm -rf "$STAGED"; exit 1; fi
            if ! mv "$STAGED" "$CURRENT"; then
              log "could not move the new app into place; restoring the old app"
              mv "$BACKUP" "$CURRENT"
              {{ShellQuote(openCommand)}} "$CURRENT" 2>/dev/null
              exit 1
            fi
            log "new app in place; relaunching"
            if {{ShellQuote(openCommand)}} "$CURRENT"; then
              rm -rf "$BACKUP"
              log "update complete; old app removed"
            else
              log "relaunch failed; old app kept at $BACKUP"
            fi
            """;
    }

    /// Write the swap script beside the staged update and launch it
    /// detached. The caller then quits the app; the script does the rest.
    public static void LaunchSwap(string currentApp, string newApp, string stagingDir,
        string logPath)
    {
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var script = Path.Combine(stagingDir, "pangen-update-swap.sh");
        File.WriteAllText(script, BuildSwapScript(currentApp, newApp,
            Environment.ProcessId, logPath));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);
        var psi = new ProcessStartInfo("/bin/sh", script)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        Process.Start(psi);
    }
}
