using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LocalGenerator;

// PanGen 1.5: the GitHub updater, minus the window.
//
// One unauthenticated request to the public repo's "latest release"
// endpoint, a numeric version comparison, and -- only when the user
// presses Update now -- one Setup download that is run only after its
// exact size and SHA-256 match what GitHub's API said.  No token, no
// account, no telemetry, no identifiers: the request is a normal
// GitHub API request carrying PanGen's version in its User-Agent and
// nothing else about this PC or this install.
//
// Everything here is WinForms-free so the Linux tests can run it for
// real (windows/tests).  The only seam is the HttpMessageHandler, the
// same one Downloads.cs has: tests hand in an in-process fake, the
// program always gets a real client, and the production URL below is
// a constant.  There is deliberately no environment variable, setting
// or argument that can point the updater at another server.

/// A PanGen release version: "1.5", "1.10", "2.0" (a third part is
/// accepted so a hypothetical 1.5.1 can never confuse an older app).
/// Compared numerically, part by part -- the whole point, because as
/// text "1.10" sorts before "1.9" and 1.9 would never be offered it.
public readonly struct PanVersion : IComparable<PanVersion>
{
    private readonly int[]? _parts;

    private PanVersion(int[] parts) => _parts = parts;

    public bool IsValid => _parts is { Length: >= 2 };

    /// "v1.5", "1.5" and "V1.10" parse; "1", "1.x", "1.5-beta",
    /// "v1.6.2.3", "" and anything with words in it do not.  A tag
    /// that does not parse is simply not an update.
    public static bool TryParse(string? text, out PanVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = Regex.Match(text.Trim(),
            @"^[vV]?(\d{1,4})\.(\d{1,4})(?:\.(\d{1,4}))?$");
        if (!m.Success) return false;
        var parts = new List<int>
        {
            int.Parse(m.Groups[1].Value),
            int.Parse(m.Groups[2].Value),
        };
        if (m.Groups[3].Success) parts.Add(int.Parse(m.Groups[3].Value));
        version = new PanVersion(parts.ToArray());
        return true;
    }

    public int CompareTo(PanVersion other)
    {
        int count = Math.Max(_parts?.Length ?? 0, other._parts?.Length ?? 0);
        for (int i = 0; i < count; i++)
        {
            int a = _parts != null && i < _parts.Length ? _parts[i] : 0;
            int b = other._parts != null && i < other._parts.Length ? other._parts[i] : 0;
            if (a != b) return a.CompareTo(b);
        }
        return 0;
    }

    public static bool operator <(PanVersion a, PanVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(PanVersion a, PanVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(PanVersion a, PanVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(PanVersion a, PanVersion b) => a.CompareTo(b) >= 0;
    public static bool operator ==(PanVersion a, PanVersion b) => a.CompareTo(b) == 0;
    public static bool operator !=(PanVersion a, PanVersion b) => a.CompareTo(b) != 0;
    public override bool Equals(object? obj) => obj is PanVersion v && this == v;
    public override int GetHashCode()
    {
        // 1.5 and 1.5.0 compare equal, so they must hash equal too.
        int hash = 17;
        for (int i = 0; i < 3; i++)
            hash = hash * 31 + (_parts != null && i < _parts.Length ? _parts[i] : 0);
        return hash;
    }

    /// The version as its tag spelled it, minus the v and any leading
    /// zeros: "v1.10" is "1.10", never "1.1".
    public override string ToString() =>
        _parts == null ? "" : string.Join(".", _parts);
}

/// The December 2026 renumbering, as a translation (2.2.5).
/// PanGen's first days shipped a minor per engine (2.1.0 ...
/// 2.7.2 in two days); the line was then renumbered down to
/// calmer numbering, and the published mapping is the one in
/// the changelog.  A version an old-line install reports about
/// ITSELF means its mapped value wherever versions are compared
/// -- the updater's check and the Setup folder verdict alike --
/// so a 2.7.2 install is offered, and its folder accepts, the
/// new line's updates.  The plain numeric compare read every
/// new-line release as a downgrade for such an install, and the
/// Setup's own guard refused even the manual crossover install.
/// Only the exact old-line releases are keys: anything at or
/// below 2.0.4, anything the new line itself uses (2.2.2 is the
/// GGUF release, never an old-line number), and anything
/// unlisted compares as-is, so a genuinely newer install still
/// refuses a downgrade.  (The sixth engine release, old 2.1.0,
/// maps to 2.1.0 -- itself -- so it needs no entry.)
public static class PanVersionRenumber
{
    private static readonly (PanVersion Old, PanVersion Mapped)[] Entries =
    {
        (V("2.2.0"), V("2.1.0")),   // FLUX.2 Klein 9B engine release
        (V("2.3.0"), V("2.1.0")),   // Krea 2 engine release
        (V("2.4.0"), V("2.1.0")),   // Full-frame engine release
        (V("2.5.0"), V("2.1.0")),   // Ideogram engine release
        (V("2.6.0"), V("2.1.0")),   // MOSS engine release
        (V("2.4.1"), V("2.1.1")),   // staged-pass join banding fix
        (V("2.6.1"), V("2.1.2")),   // downloads fix
        (V("2.7.0"), V("2.2.0")),   // auto-describe
        (V("2.7.1"), V("2.2.1")),   // grain matching, Full-frame crash fix
        (V("2.7.2"), V("2.2.2")),   // GGUF Ideogram
    };

    private static PanVersion V(string text) =>
        PanVersion.TryParse(text, out var v) ? v : default;

    /// The version `version` counts as in the current numbering:
    /// its mapped value when it is an old-line release, itself
    /// otherwise.
    public static PanVersion ToCurrentLine(PanVersion version)
    {
        foreach (var (old, mapped) in Entries)
            if (version == old) return mapped;
        return version;
    }

    /// Was this version published under the old numbering?
    public static bool IsOldLine(PanVersion version) =>
        Entries.Any(e => version == e.Old);
}

/// One file attached to a GitHub release, exactly as the API reported
/// it.  Digest is the lowercase hex half of GitHub's "sha256:..."
/// string, or null when GitHub did not send a usable one.
public sealed record UpdateAsset(string Name, long Size, string? Sha256, string DownloadUrl);

public sealed record UpdateRelease(
    PanVersion Version, string Tag, string Title, string NotesMarkdown,
    string PageUrl, IReadOnlyList<UpdateAsset> Assets)
{
    public string VersionText => Version.ToString();

    /// The one Setup file this release may install from, by exact
    /// name.  No fuzzy matching and no guessing: a release without
    /// PanGen-Setup-&lt;version&gt;.exe gets a plain message and the
    /// release page, never some other exe that happened to be there.
    public UpdateAsset? SetupAsset => Assets.FirstOrDefault(a =>
        string.Equals(a.Name, $"PanGen-Setup-{VersionText}.exe", StringComparison.Ordinal));
}

public enum UpdateCheckKind { UpToDate, Available, Failed }

/// UpToDate covers same, older, draft, prerelease and unparseable-tag
/// releases alike: none of them is an update, and none of them is
/// worth a popup.  Failed is the network or GitHub itself -- silent
/// on startup, said plainly when the check was asked for by hand.
public sealed record UpdateCheckResult(
    UpdateCheckKind Kind, UpdateRelease? Release = null, string? Error = null)
{
    public static readonly UpdateCheckResult UpToDate = new(UpdateCheckKind.UpToDate);
}

/// A download or verification problem, worded for the window.
public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message) { }
}

public static class UpdateRules
{
    public const string Repo = "panhead2016/PanGen";
    public const string LatestReleaseUrl =
        "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/" + Repo + "/releases";

    /// Should the startup popup appear for this release?  Newer than
    /// the running app, and not the one version the user skipped.  A
    /// still-newer release after a skip pops up again -- Skip means
    /// "not this one", never "stop telling me".
    public static bool ShouldPrompt(PanVersion release, PanVersion current,
        string? skippedVersion)
    {
        // The December renumbering (2.2.5): an old-line install
        // counts as its mapped version, exactly as in CheckAsync.
        current = PanVersionRenumber.ToCurrentLine(current);
        return release.IsValid && current.IsValid && release > current
            && !(PanVersion.TryParse(skippedVersion, out var skipped) && skipped == release);
    }

    /// A Setup download may only start at this repo's own release
    /// download address, over HTTPS.  The API is trusted for the
    /// size and the hash; it is not trusted to send PanGen to an
    /// arbitrary host for an executable.
    public static bool IsReleaseDownloadUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/" + Repo + "/releases/download/",
                StringComparison.OrdinalIgnoreCase);
    }

    // Where github.com release downloads really land: GitHub's own
    // release-asset CDN (release-assets today, objects before it).
    // Redirects are followed by hand in UpdateClient precisely so
    // every hop can be judged against this list; a hop anywhere else
    // stops the download instead of being followed on trust.
    private static readonly string[] DownloadHosts =
        { "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com" };

    public static bool IsAllowedDownloadHop(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && DownloadHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    public static bool IsAllowedApiHop(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase);

    /// The release page a button may open: the API's own address when
    /// it really is this repo on github.com, otherwise the tag page
    /// built from the already-validated tag.
    public static string PageUrl(string? apiHtmlUrl, string tag)
    {
        if (Uri.TryCreate(apiHtmlUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/" + Repo + "/releases",
                StringComparison.OrdinalIgnoreCase))
            return uri.ToString();
        return ReleasesPageUrl + "/tag/" + Uri.EscapeDataString(tag);
    }
}

/// Per-install updater settings: the startup-check tick and the one
/// skipped version.  app-data, beside ui-state.json, so a same-folder
/// update keeps both and two installs never share them.
public sealed class UpdateSettings
{
    public bool CheckOnStartup = true;
    public string? SkippedVersion;
}

public static class UpdateSettingsStore
{
    public static string PathFor(string root) =>
        Path.Combine(root, "app-data", "update-settings.json");

    /// Missing, unreadable or corrupt all mean the defaults (check on
    /// startup, nothing skipped): a broken settings file must never
    /// stop PanGen opening, and the next save rewrites it clean.
    public static UpdateSettings Load(string root)
    {
        try
        {
            string path = PathFor(root);
            if (!File.Exists(path)) return new UpdateSettings();
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var settings = new UpdateSettings();
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return settings;
            if (doc.RootElement.TryGetProperty("check_on_startup", out var check)
                && check.ValueKind is JsonValueKind.True or JsonValueKind.False)
                settings.CheckOnStartup = check.GetBoolean();
            if (doc.RootElement.TryGetProperty("skipped_version", out var skipped)
                && skipped.ValueKind == JsonValueKind.String
                && PanVersion.TryParse(skipped.GetString(), out var version))
                settings.SkippedVersion = version.ToString();
            return settings;
        }
        catch { return new UpdateSettings(); }
    }

    /// True when it landed.  Atomic (temp file, then move over), so a
    /// crash mid-save leaves the old settings, never half a file.
    public static bool Save(string root, UpdateSettings settings)
    {
        try
        {
            string path = PathFor(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["check_on_startup"] = settings.CheckOnStartup,
                ["skipped_version"] = settings.SkippedVersion,
            }, new JsonSerializerOptions { WriteIndented = true });
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch { return false; }
    }
}

/// The release notes, cut down to something a popup can show: no raw
/// markdown punctuation, no checksum table, no code fences, and a
/// clean stop with an ellipsis.  The full notes are one button away
/// on the release page; this is the "what is it" glance.
public static class UpdateText
{
    public const int ExcerptLimit = 1100;

    public static string Excerpt(string? markdown, int limit = ExcerptLimit)
    {
        var lines = new List<string>();
        bool inCode = false;
        foreach (string raw in (markdown ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            string trimmed = line.Trim();
            if (trimmed.StartsWith("```")) { inCode = !inCode; continue; }
            if (inCode) continue;
            // Tables (the Downloads checksum table above all), rules,
            // and any line carrying a bare SHA-256.
            if (trimmed.StartsWith("|") || trimmed is "---" or "***" or "___") continue;
            if (Regex.IsMatch(trimmed, @"\b[0-9a-fA-F]{64}\b")) continue;

            var heading = Regex.Match(trimmed, @"^#{1,6}\s+(.*)$");
            if (heading.Success)
            {
                string title = Clean(heading.Groups[1].Value);
                // Everything from the download table on is packaging,
                // not what's new.
                if (title.Equals("Downloads", StringComparison.OrdinalIgnoreCase)
                    || title.Equals("Download", StringComparison.OrdinalIgnoreCase)
                    || title.StartsWith("SHA-256", StringComparison.OrdinalIgnoreCase)
                    || title.Equals("Checksums", StringComparison.OrdinalIgnoreCase))
                    break;
                if (title != "") lines.Add(title);
                continue;
            }
            if (trimmed == "") { lines.Add(""); continue; }
            line = Regex.Replace(trimmed, @"^>\s?", "");
            line = Regex.Replace(line, @"^[-*+]\s+", "•  ");
            line = Clean(line);
            if (line != "") lines.Add(line);
        }
        // One blank line between paragraphs, none at the edges.
        var tidy = new List<string>();
        foreach (string line in lines)
        {
            if (line == "" && (tidy.Count == 0 || tidy[^1] == "")) continue;
            tidy.Add(line);
        }
        while (tidy.Count > 0 && tidy[^1] == "") tidy.RemoveAt(tidy.Count - 1);
        string text = string.Join("\r\n", tidy).Trim();
        if (text.Length > limit)
        {
            string cut = text[..limit];
            int at = Math.Max(cut.LastIndexOf('\n'), cut.LastIndexOf(' '));
            if (at > limit / 2) cut = cut[..at];
            text = cut.TrimEnd() + " …";
        }
        return text;
    }

    private static string Clean(string line)
    {
        line = Regex.Replace(line, @"!\[[^\]]*\]\([^)]*\)", "");          // images
        line = Regex.Replace(line, @"\[([^\]]+)\]\([^)]*\)", "$1");      // links keep their words
        line = Regex.Replace(line, @"<[^>]+>", "");                        // html
        line = line.Replace("**", "").Replace("__", "").Replace("`", "");
        if (line.Trim().StartsWith("*") && line.Trim().EndsWith("*") && line.Trim().Length > 2)
            line = line.Replace("*", "");
        return line.Trim();
    }
}

/// Talks to GitHub: one check, and the one download Update now asks
/// for.  Redirects are followed by hand (five at most) so every hop
/// is judged; the check has a short timeout and no retry loop, ever.
public sealed class UpdateClient
{
    private readonly HttpClient _http;
    private readonly TimeSpan _checkTimeout;

    // handler is only ever passed by the tests (an in-process fake,
    // exactly as in Downloads.cs); the program always gets a real
    // client with automatic redirects off, because the hops are
    // judged one by one below.
    public UpdateClient(HttpMessageHandler? handler = null, TimeSpan? checkTimeout = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            // The check carries its own short token; a Setup download
            // is as long as the line needs and has a Cancel button.
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"PanGen/{Logic.Version} (+https://github.com/{UpdateRules.Repo})");
        _checkTimeout = checkTimeout ?? TimeSpan.FromSeconds(10);
    }

    /// The latest published release, judged against `current`.
    /// Never throws for the network: offline, DNS, a timeout, a rate
    /// limit and malformed JSON are all a Failed result the caller
    /// can log and, on startup, say nothing about.
    public async Task<UpdateCheckResult> CheckAsync(string? current = null,
        CancellationToken ct = default)
    {
        if (!PanVersion.TryParse(current ?? Logic.Version, out var running))
            return new UpdateCheckResult(UpdateCheckKind.Failed,
                Error: "PanGen could not read its own version number.");
        // The December renumbering (2.2.5): a running old-line
        // build counts as its mapped version, so a 2.7.2 install
        // is offered the new line instead of every release
        // reading as older than what it already has.
        running = PanVersionRenumber.ToCurrentLine(running);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_checkTimeout);
        try
        {
            using var response = await GetAsync(new Uri(UpdateRules.LatestReleaseUrl),
                UpdateRules.IsAllowedApiHop, api: true, limit.Token);
            if (!response.IsSuccessStatusCode)
                return new UpdateCheckResult(UpdateCheckKind.Failed,
                    Error: response.StatusCode is HttpStatusCode.Forbidden
                        or HttpStatusCode.TooManyRequests
                        ? "GitHub is rate-limiting update checks from this connection right now. Try again later."
                        : $"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}. Try again later.");
            string json = await ReadCappedAsync(response, 2_000_000, limit.Token);
            var release = ParseRelease(json);
            // Draft, prerelease, an unparseable tag, the same version
            // or an older one: not an update, and not news.
            if (release == null || release.Version <= running)
                return UpdateCheckResult.UpToDate;
            return new UpdateCheckResult(UpdateCheckKind.Available, release);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateCheckKind.Failed,
                Error: "GitHub did not answer in time. Check the internet connection and try again.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException
            or JsonException or FormatException or UpdateException)
        {
            return new UpdateCheckResult(UpdateCheckKind.Failed,
                Error: e is JsonException or FormatException
                    ? "GitHub's answer could not be read. Try again later."
                    : "GitHub could not be reached (" + Short(e.Message)
                      + "). Check the internet connection and try again.");
        }
    }

    /// One release from the API's JSON.  Null for a draft, a
    /// prerelease (the latest endpoint should never send either, and
    /// they are refused anyway) or a tag that is not a PanGen
    /// version.  Malformed JSON throws, for CheckAsync to word.
    public static UpdateRelease? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("The release was not an object.");
        if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
        string tag = Str(root, "tag_name") ?? "";
        if (!PanVersion.TryParse(tag, out var version)) return null;
        var assets = new List<UpdateAsset>();
        if (root.TryGetProperty("assets", out var list)
            && list.ValueKind == JsonValueKind.Array)
            foreach (var a in list.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                string? state = Str(a, "state");
                if (state != null && state != "uploaded") continue;
                string name = Str(a, "name") ?? "";
                long size = a.TryGetProperty("size", out var s)
                    && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n) ? n : 0;
                if (name == "" || size <= 0) continue;
                assets.Add(new UpdateAsset(name, size, Sha256Of(Str(a, "digest")),
                    Str(a, "browser_download_url") ?? ""));
            }
        string title = Str(root, "name")?.Trim() ?? "";
        return new UpdateRelease(version, tag,
            title == "" ? $"PanGen {version}" : title,
            Str(root, "body") ?? "",
            UpdateRules.PageUrl(Str(root, "html_url"), tag),
            assets);
    }

    /// GitHub's "sha256:&lt;64 hex&gt;" to the hex alone, or null for
    /// anything else.  A Setup without a usable digest is never run.
    public static string? Sha256Of(string? digest)
    {
        var m = Regex.Match(digest ?? "", @"^sha256:([0-9a-fA-F]{64})$");
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// Download this release's Setup into `folder` and prove it: the
    /// exact file by name, from this repo's own release address,
    /// every redirect hop judged, no more bytes than GitHub said,
    /// then exact size and SHA-256 before the file is given its real
    /// name.  Any mismatch deletes what arrived and says so plainly;
    /// a cancelled download leaves nothing behind either.
    public async Task<string> DownloadSetupAsync(UpdateRelease release, string folder,
        Action<long, long>? progress = null, CancellationToken ct = default)
    {
        var asset = release.SetupAsset
            ?? throw new UpdateException(
                $"The PanGen {release.VersionText} release does not include "
                + $"PanGen-Setup-{release.VersionText}.exe, so PanGen will not guess at another file. "
                + "The release page has whatever was published.");
        if (asset.Sha256 == null)
            throw new UpdateException(
                "GitHub did not report a SHA-256 for that Setup file, so PanGen will not "
                + "download and run it unverified. The release page has the same file "
                + "if you want it by hand.");
        if (!UpdateRules.IsReleaseDownloadUrl(asset.DownloadUrl))
            throw new UpdateException(
                "That Setup download address is not this repo's own GitHub release "
                + "address, so PanGen refused it. The release page is the safe route.");

        Directory.CreateDirectory(folder);
        string partial = Path.Combine(folder, asset.Name + ".part");
        string final = Path.Combine(folder, asset.Name);
        try
        {
            using var response = await GetAsync(new Uri(asset.DownloadUrl),
                UpdateRules.IsAllowedDownloadHop, api: false, ct);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException(
                    $"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase} "
                    + "for the Setup download. Nothing was changed; try again later.");
            long done = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var body = await response.Content.ReadAsStreamAsync(ct))
            await using (var file = new FileStream(partial, FileMode.Create,
                FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
            {
                var buffer = new byte[128 * 1024];
                int read;
                while ((read = await body.ReadAsync(buffer, ct)) > 0)
                {
                    done += read;
                    if (done > asset.Size)
                        throw new UpdateException(
                            "The Setup download arrived larger than GitHub said it should be, "
                            + "so it was thrown away. Nothing was changed.");
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    progress?.Invoke(done, asset.Size);
                }
            }
            string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (done != asset.Size || actual != asset.Sha256)
                throw new UpdateException(
                    "The downloaded Setup did not match GitHub's size and SHA-256 for it, "
                    + "so it was thrown away and nothing was run. PanGen is exactly as it was; "
                    + "try again, or use the release page.");
            File.Move(partial, final, overwrite: true);
            return final;
        }
        catch
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch { }
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri url, Func<Uri, bool> allowed,
        bool api, CancellationToken ct)
    {
        for (int hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (api)
            {
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            }
            var response = await _http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                return response;
            var location = response.Headers.Location;
            response.Dispose();
            if (location == null || hop >= 5)
                throw new UpdateException("GitHub redirected the request too many times.");
            var next = location.IsAbsoluteUri ? location : new Uri(url, location);
            if (!allowed(next))
                throw new UpdateException(
                    $"GitHub redirected to {next.Host}, which is not a GitHub address "
                    + "PanGen will follow for an update. Nothing was downloaded.");
            url = next;
        }
    }

    private static async Task<string> ReadCappedAsync(HttpResponseMessage response,
        int limit, CancellationToken ct)
    {
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await body.ReadAsync(buffer, ct)) > 0)
        {
            if (memory.Length + read > limit)
                throw new FormatException("The release answer was implausibly large.");
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static string Short(string message) =>
        message.Length <= 140 ? message.TrimEnd('.') : message[..140].TrimEnd() + "…";

    private static string? Str(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
    private static bool Bool(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
}

/// Setup's update mode, as arguments: --update "&lt;install folder&gt;"
/// and optionally --wait-pid &lt;pid&gt;, the PanGen that is closing so
/// its files unlock.  Parsed here, WinForms-free, so the tests can
/// judge the exact command line the app hands Setup.
public sealed record UpdateRequest(string InstallDir, int? WaitPid)
{
    public static UpdateRequest? Parse(string[] args)
    {
        string? dir = null;
        int? pid = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--update", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    return new UpdateRequest("", null);   // asked for, but no folder
                dir = args[++i];
            }
            else if (args[i].Equals("--wait-pid", StringComparison.OrdinalIgnoreCase)
                && i + 1 < args.Length && int.TryParse(args[++i], out var n) && n > 0)
                pid = n;
        }
        return dir == null ? null : new UpdateRequest(dir, pid);
    }
}

/// Which model packs an install already has, judged locally: a file
/// only that pack owns, or the whole pack present (the 12 GB Qwen
/// Edit trio is all shared with Outpaint, so unique-file judging
/// alone would never see it; the shared FLUX encoders alone still
/// cannot make a Fill quant look installed, because its GGUF is
/// missing).  Profile-aware when the profile is known, so the trio
/// on 16 GB reports Outpaint and on 12 GB reports Qwen Edit.  Update mode reports this and touches none of
/// it: finished models, partials and download state are left exactly
/// as they are, and no model server is even asked.
public static class UpdateModels
{
    public static List<Pack> Detected(string comfyDir, Func<string, bool>? exists = null,
        string? profile = null)
    {
        exists ??= path =>
        {
            try { return new FileInfo(path).Length > 0; }
            catch { return false; }
        };
        var byPack = Enum.GetValues<Pack>()
            .ToDictionary(p => p, p => Catalog.ModelsFor(new[] { p }, comfyDir));
        var owners = byPack.Values.SelectMany(i => i)
            .GroupBy(i => i.Destination, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        bool Offered(Pack pack) => profile switch
        {
            "16gb" => pack != Pack.QwenEdit,
            "12gb" => pack != Pack.Qwen,
            "8gb" => pack is not (Pack.Qwen or Pack.QwenEdit),
            _ => true,
        };
        bool qwenTrio = byPack[Pack.QwenEdit].All(i => exists(i.Destination));
        return byPack
            .Where(kv => Offered(kv.Key)
                && (kv.Value.Any(i => owners[i.Destination] == 1 && exists(i.Destination))
                    || (kv.Value.Count > 0 && kv.Value.All(i => exists(i.Destination)))
                    // The trio alone on 16 GB is still the Qwen pack's
                    // files (Edit works; the LoRAs are the missing bit).
                    || (kv.Key == Pack.Qwen && qwenTrio)))
            .Select(kv => kv.Key).ToList();
    }

    public static string Name(Pack pack) => pack switch
    {
        Pack.Qwen => "Qwen 2.1 Outpaint",
        Pack.QwenEdit => "Qwen 2.1 Edit (12GB)",
        Pack.FillQ6 => "FLUX.1 Fill Q6_K",
        Pack.FillQ8 => "FLUX.1 Fill Q8_0",
        Pack.FillQ3 => "FLUX.1 Fill Q3_K_S",
        Pack.Klein => "FLUX.2 Klein",
        Pack.Upscale => "AI Upscale",
        Pack.BackgroundRemoval => "AI Background Removal",
        _ => pack.ToString(),
    };
}
