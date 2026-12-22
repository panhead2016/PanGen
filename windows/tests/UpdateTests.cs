using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LocalGenerator;

// UpdateLogic.cs on Linux, against an in-process fake GitHub: the
// same handler seam Downloads.cs tests use, so the production URL
// stays a constant and no test release is ever published.  The JSON
// shape mirrors the real public API answer checked 2026-12-15
// (tag_name v1.4, Setup asset with a "sha256:..." digest).
static class UpdateTests
{
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Reply = null!;
        public readonly List<(string Url, string UserAgent, bool Authorised)> Requests = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.ToString(),
                request.Headers.UserAgent.ToString(),
                request.Headers.Authorization != null));
            ct.ThrowIfCancellationRequested();
            return Reply(request, ct);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string ReleaseJson(string tag = "v1.6", bool draft = false,
        bool prerelease = false, string? assets = null, string body = "### Added\\n- A thing.") =>
        $$"""
        {"tag_name":"{{tag}}","name":"PanGen {{tag[1..]}} — A thing","draft":{{(draft ? "true" : "false")}},
         "prerelease":{{(prerelease ? "true" : "false")}},
         "html_url":"https://github.com/panhead2016/PanGen/releases/tag/{{tag}}",
         "body":"{{body}}","assets":[{{assets ?? ""}}]}
        """;

    private static string Asset(string name, long size, string? digest, string? url = null) =>
        $$"""{"name":"{{name}}","size":{{size}},"state":"uploaded","digest":{{(digest == null ? "null" : $"\"{digest}\"")}},"browser_download_url":"{{url ?? $"https://github.com/panhead2016/PanGen/releases/download/v1.6/{name}"}}"}""";

    public static async Task RunAsync(Action<bool, string> Check)
    {
        PanVersion V(string s) { PanVersion.TryParse(s, out var v); return v; }

        // ---- versions: numeric, never text ----------------------------
        Check(V("1.4") < V("1.5") && V("1.5") < V("1.10") && V("1.9") < V("1.10")
              && V("1.10") < V("2.0") && V("v1.5") == V("1.5") && V("1.5") == V("1.5.0")
              && V("1.5.1") > V("1.5") && V("2.0") > V("1.99"),
              "versions compare numerically: 1.4 < 1.5 < 1.9 < 1.10 < 2.0");
        Check(V("2.0.1") > V("2.0") && V("2.0.1") > V("2.0.0")
              && UpdateRules.ShouldPrompt(V("2.0.1"), V("2.0"), null)
              && !UpdateRules.ShouldPrompt(V("2.0"), V("2.0.1"), null),
              "2.0.1 is newer than 2.0, so a 2.0 install is offered it (and never the reverse)");
        Check(V("v1.10").ToString() == "1.10" && V("V2.0").ToString() == "2.0"
              && new[] { "", "1", "1.x", "1.5-beta", "v1.6.2.3", "latest", "1.5 ", null }
                  .Count(s => PanVersion.TryParse(s, out _)) == 1,
              "tag spelling kept (1.10, never 1.1); malformed tags refused");
        Check(UpdateRules.ShouldPrompt(V("1.6"), V("1.5"), null)
              && !UpdateRules.ShouldPrompt(V("1.6"), V("1.5"), "1.6")
              && UpdateRules.ShouldPrompt(V("1.7"), V("1.5"), "1.6")
              && !UpdateRules.ShouldPrompt(V("1.5"), V("1.5"), null)
              && !UpdateRules.ShouldPrompt(V("1.4"), V("1.5"), null)
              && UpdateRules.ShouldPrompt(V("1.6"), V("1.5"), "garbage"),
              "Skip suppresses only that version; a still-newer release pops again");

        // ---- release parsing -------------------------------------------
        byte[] setup = Encoding.UTF8.GetBytes("a pretend Setup, bytes and all. " + new string('x', 5000));
        string sha = Convert.ToHexString(SHA256.HashData(setup)).ToLowerInvariant();
        string assets = Asset("PanGen-1.6.zip", 123, "sha256:" + new string('a', 64))
            + "," + Asset("PanGen-Setup-1.6.exe", setup.Length, "sha256:" + sha);
        var release = UpdateClient.ParseRelease(ReleaseJson(assets: assets))!;
        Check(release.VersionText == "1.6" && release.Title.Contains("A thing")
              && release.SetupAsset is { } a && a.Size == setup.Length && a.Sha256 == sha
              && release.PageUrl == "https://github.com/panhead2016/PanGen/releases/tag/v1.6",
              "real API shape: tag, title, exact Setup asset, sha256 digest");
        Check(UpdateClient.ParseRelease(ReleaseJson(draft: true)) == null
              && UpdateClient.ParseRelease(ReleaseJson(prerelease: true)) == null
              && UpdateClient.ParseRelease(ReleaseJson(tag: "nightly")) == null,
              "draft, prerelease and unparseable tags are not updates");
        Check(UpdateClient.ParseRelease(ReleaseJson(assets:
                  Asset("PanGen-Setup.exe", 10, "sha256:" + sha) + ","
                  + Asset("Other-Setup-1.6.exe", 10, "sha256:" + sha) + ","
                  + Asset("PanGen-Setup-1.60.exe", 10, "sha256:" + sha)))!.SetupAsset == null
              && UpdateClient.ParseRelease(ReleaseJson(assets:
                  Asset("PanGen-Setup-1.6.exe", 10, null)))!.SetupAsset!.Sha256 == null
              && UpdateClient.Sha256Of("sha256:" + sha.ToUpperInvariant()) == sha
              && UpdateClient.Sha256Of("md5:" + sha) == null
              && UpdateClient.Sha256Of("sha256:short") == null,
              "Setup by exact name only; a digest is sha256 plus 64 hex or nothing");
        Check(UpdateRules.PageUrl("https://evil.example/panhead2016/PanGen/releases/tag/v1.6", "v1.6")
                  == "https://github.com/panhead2016/PanGen/releases/tag/v1.6"
              && UpdateRules.IsReleaseDownloadUrl(
                  "https://github.com/panhead2016/PanGen/releases/download/v1.6/PanGen-Setup-1.6.exe")
              && !UpdateRules.IsReleaseDownloadUrl(
                  "https://github.com/someone-else/PanGen/releases/download/v1.6/PanGen-Setup-1.6.exe")
              && !UpdateRules.IsReleaseDownloadUrl(
                  "http://github.com/panhead2016/PanGen/releases/download/v1.6/PanGen-Setup-1.6.exe"),
              "release page and download must be this repo, on github.com, over HTTPS");

        // ---- notes excerpt ---------------------------------------------
        string excerpt = UpdateText.Excerpt(
            "**December 15, 2026**\n\n### Added\n- A **proper** popup with `code` and "
            + "[a link](https://example.com).\n- Second thing.\n\n```\nsecret code\n```\n\n"
            + "---\n\n### Downloads\n\n| File | SHA-256 |\n|---|---|\n| `PanGen-Setup-1.6.exe` | `"
            + sha + "` |\n");
        Check(excerpt.Contains("Added") && excerpt.Contains("•  A proper popup with code and a link.")
              && !excerpt.Contains("**") && !excerpt.Contains("`") && !excerpt.Contains("|")
              && !excerpt.Contains(sha) && !excerpt.Contains("Downloads")
              && !excerpt.Contains("secret code") && !excerpt.Contains("example.com"),
              "excerpt: readable notes, no markdown, checksum table or code fence");
        string longNotes = UpdateText.Excerpt("### Added\n" + string.Join("\n",
            Enumerable.Range(0, 80).Select(i => $"- Thing number {i} with several words in it.")));
        Check(longNotes.Length <= UpdateText.ExcerptLimit + 4 && longNotes.EndsWith("…")
              && UpdateText.Excerpt(null) == "" && UpdateText.Excerpt("  \n\n") == "",
              "excerpt truncates cleanly; empty notes stay empty");

        // ---- settings, arguments, models --------------------------------
        string root = Path.Combine(Path.GetTempPath(), "pangen-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var fresh = UpdateSettingsStore.Load(root);
            Check(fresh.CheckOnStartup && fresh.SkippedVersion == null
                  && UpdateSettingsStore.Save(root,
                      new UpdateSettings { CheckOnStartup = false, SkippedVersion = "1.6" })
                  && UpdateSettingsStore.Load(root) is { CheckOnStartup: false, SkippedVersion: "1.6" }
                  && UpdateSettingsStore.PathFor(root).EndsWith(
                      Path.Combine("app-data", "update-settings.json")),
                  "settings: on by default, tick and skip persist per install in app-data");
            File.WriteAllText(UpdateSettingsStore.PathFor(root), "{ not json");
            Check(UpdateSettingsStore.Load(root) is { CheckOnStartup: true, SkippedVersion: null },
                  "a corrupt settings file means defaults, never a broken launch");

            Check(UpdateRequest.Parse(new[] { "--update", @"C:\PanGen Folder", "--wait-pid", "4242" })
                      is { InstallDir: @"C:\PanGen Folder", WaitPid: 4242 }
                  && UpdateRequest.Parse(new[] { "--install" }) == null
                  && UpdateRequest.Parse(new[] { "--update" }) is { InstallDir: "" }
                  && Logic.ModeFor(@"C:\temp\anything.exe", new[] { "--update", @"C:\PanGen" })
                      == RunMode.Installer,
                  "update command line: exact folder and pid; --update is always Setup");

            string comfy = Path.Combine(root, "ComfyUI");
            var q6 = Catalog.ModelsFor(new[] { Pack.FillQ6 }, comfy);
            var detected = UpdateModels.Detected(comfy,
                path => q6.Any(i => i.Destination == path));
            Check(detected.SequenceEqual(new[] { Pack.FillQ6 })
                  && UpdateModels.Detected(comfy, _ => false).Count == 0
                  && UpdateModels.Detected(comfy, _ => true).Count == Enum.GetValues<Pack>().Length,
                  "model detection: shared FLUX encoders never make Q8/Q3 look installed");

            // ---- the check, against the fake ---------------------------
            async Task<(UpdateCheckResult Result, FakeGitHub Fake)> CheckWith(
                Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply,
                string current = "1.5", TimeSpan? timeout = null)
            {
                var fake = new FakeGitHub { Reply = reply };
                return (await new UpdateClient(fake, timeout).CheckAsync(current), fake);
            }
            var (available, fake) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(assets: assets))));
            Check(available.Kind == UpdateCheckKind.Available
                  && available.Release!.VersionText == "1.6"
                  && fake.Requests.Count == 1
                  && fake.Requests[0].Url
                      == "https://api.github.com/repos/panhead2016/PanGen/releases/latest"
                  && fake.Requests[0].UserAgent.Contains("PanGen/" + Logic.Version)
                  && !fake.Requests[0].Authorised,
                  "one unauthenticated request to the hardcoded latest endpoint, version in the User-Agent");
            Check((await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v1.5"))))).Result.Kind
                      == UpdateCheckKind.UpToDate
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v1.4"))))).Result.Kind
                      == UpdateCheckKind.UpToDate
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(prerelease: true))))).Result.Kind
                      == UpdateCheckKind.UpToDate,
                  "same, older and prerelease: up to date, no popup");
            var setup201 = Asset("PanGen-Setup-2.0.1.exe", setup.Length, "sha256:" + sha);
            var (available201, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.0.1", assets: setup201))), current: "2.0");
            Check(available201.Kind == UpdateCheckKind.Available
                  && available201.Release!.VersionText == "2.0.1"
                  && available201.Release.SetupAsset?.Name == "PanGen-Setup-2.0.1.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.0.1"))),
                      current: "2.0.1")).Result.Kind == UpdateCheckKind.UpToDate,
                  "2.0.1: offered to a 2.0 install with its exact Setup asset; a 2.0.1 install is up to date");
            var setup202 = Asset("PanGen-Setup-2.0.2.exe", setup.Length, "sha256:" + sha);
            var (available202, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.0.2", assets: setup202))), current: "2.0.1");
            Check(available202.Kind == UpdateCheckKind.Available
                  && available202.Release!.VersionText == "2.0.2"
                  && available202.Release.SetupAsset?.Name == "PanGen-Setup-2.0.2.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.0.2"))),
                      current: "2.0.2")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.0.2") > V("2.0.1"),
                  "2.0.2: offered to a 2.0.1 install with its exact Setup asset; a 2.0.2 install is up to date");
            var setup203 = Asset("PanGen-Setup-2.0.3.exe", setup.Length, "sha256:" + sha);
            var (available203, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.0.3", assets: setup203))), current: "2.0.2");
            Check(available203.Kind == UpdateCheckKind.Available
                  && available203.Release!.VersionText == "2.0.3"
                  && available203.Release.SetupAsset?.Name == "PanGen-Setup-2.0.3.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.0.3"))),
                      current: "2.0.3")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.0.3") > V("2.0.2"),
                  "2.0.3: offered to a 2.0.2 install with its exact Setup asset; a 2.0.3 install is up to date");
            var setup204 = Asset("PanGen-Setup-2.0.4.exe", setup.Length, "sha256:" + sha);
            var (available204, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.0.4", assets: setup204))), current: "2.0.3");
            Check(available204.Kind == UpdateCheckKind.Available
                  && available204.Release!.VersionText == "2.0.4"
                  && available204.Release.SetupAsset?.Name == "PanGen-Setup-2.0.4.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.0.4"))),
                      current: "2.0.4")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.0.4") > V("2.0.3"),
                  "2.0.4: offered to a 2.0.3 install with its exact Setup asset; a 2.0.4 install is up to date");
            var setup210 = Asset("PanGen-Setup-2.1.0.exe", setup.Length, "sha256:" + sha);
            var (available210, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.1.0", assets: setup210))), current: "2.0.4");
            Check(available210.Kind == UpdateCheckKind.Available
                  && available210.Release!.VersionText == "2.1.0"
                  && available210.Release.SetupAsset?.Name == "PanGen-Setup-2.1.0.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.1.0"))),
                      current: "2.1.0")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.1.0") > V("2.0.4"),
                  "2.1.0: offered to a 2.0.4 install with its exact Setup asset; a 2.1.0 install is up to date");
            var setup211 = Asset("PanGen-Setup-2.1.1.exe", setup.Length, "sha256:" + sha);
            var (available211, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.1.1", assets: setup211))), current: "2.1.0");
            Check(available211.Kind == UpdateCheckKind.Available
                  && available211.Release!.VersionText == "2.1.1"
                  && available211.Release.SetupAsset?.Name == "PanGen-Setup-2.1.1.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.1.1"))),
                      current: "2.1.1")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.1.1") > V("2.1.0"),
                  "2.1.1: offered to a 2.1.0 install with its exact Setup asset; a 2.1.1 install is up to date");
            var setup212 = Asset("PanGen-Setup-2.1.2.exe", setup.Length, "sha256:" + sha);
            var (available212, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.1.2", assets: setup212))), current: "2.1.1");
            Check(available212.Kind == UpdateCheckKind.Available
                  && available212.Release!.VersionText == "2.1.2"
                  && available212.Release.SetupAsset?.Name == "PanGen-Setup-2.1.2.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.1.2"))),
                      current: "2.1.2")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.1.2") > V("2.1.1"),
                  "2.1.2: offered to a 2.1.1 install with its exact Setup asset; a 2.1.2 install is up to date");
            var setup220 = Asset("PanGen-Setup-2.2.0.exe", setup.Length, "sha256:" + sha);
            var (available220, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.0", assets: setup220))), current: "2.1.2");
            // The "2.2.0 install" half changed in 2.2.5: the only
            // binary that ever reported 2.2.0 as its own version
            // is the OLD-line Klein build (the renumbered v2.2.0
            // release is the old 2.7.0 binary retitled, bytes
            // unchanged), so under the renumber-aware compare it
            // counts as 2.1.0 and the v2.2.0 release -- the
            // auto-describe build -- is a genuine update for it.
            Check(available220.Kind == UpdateCheckKind.Available
                  && available220.Release!.VersionText == "2.2.0"
                  && available220.Release.SetupAsset?.Name == "PanGen-Setup-2.2.0.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.0"))),
                      current: "2.2.0")).Result.Kind == UpdateCheckKind.Available
                  && V("2.2.0") > V("2.1.2"),
                  "2.2.0: offered to a 2.1.2 install with its exact Setup asset; an old-line 2.2.0 (Klein) install counts as 2.1.0 and is offered it too");
            var setup221 = Asset("PanGen-Setup-2.2.1.exe", setup.Length, "sha256:" + sha);
            var (available221, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.1", assets: setup221))), current: "2.2.0");
            Check(available221.Kind == UpdateCheckKind.Available
                  && available221.Release!.VersionText == "2.2.1"
                  && available221.Release.SetupAsset?.Name == "PanGen-Setup-2.2.1.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.1"))),
                      current: "2.2.1")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.1") > V("2.2.0"),
                  "2.2.1: offered to a 2.2.0 install with its exact Setup asset; a 2.2.1 install is up to date");
            var setup222 = Asset("PanGen-Setup-2.2.2.exe", setup.Length, "sha256:" + sha);
            var (available222, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.2", assets: setup222))), current: "2.2.1");
            Check(available222.Kind == UpdateCheckKind.Available
                  && available222.Release!.VersionText == "2.2.2"
                  && available222.Release.SetupAsset?.Name == "PanGen-Setup-2.2.2.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.2"))),
                      current: "2.2.2")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.2") > V("2.2.1"),
                  "2.2.2: offered to a 2.2.1 install with its exact Setup asset; a 2.2.2 install is up to date");
            var setup223 = Asset("PanGen-Setup-2.2.3.exe", setup.Length, "sha256:" + sha);
            var (available223, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.3", assets: setup223))), current: "2.2.2");
            Check(available223.Kind == UpdateCheckKind.Available
                  && available223.Release!.VersionText == "2.2.3"
                  && available223.Release.SetupAsset?.Name == "PanGen-Setup-2.2.3.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.3"))),
                      current: "2.2.3")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.3") > V("2.2.2"),
                  "2.2.3: offered to a 2.2.2 install with its exact Setup asset; a 2.2.3 install is up to date");
            // Renumber-aware compare (2.2.5): a 2.7.2 install
            // counts as 2.2.2, so the new line IS offered.  (The
            // renumber originally pinned the opposite here -- the
            // updater staying silent was the accepted cost -- but
            // the Setup's own downgrade guard then refused the
            // manual crossover install too; both compares now
            // translate through PanVersionRenumber.)
            Check((await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.3"))),
                      current: "2.7.2")).Result.Kind == UpdateCheckKind.Available
                  && PanVersionRenumber.ToCurrentLine(V("2.7.2")) == V("2.2.2"),
                  "renumber: a 2.7.2 install counts as 2.2.2 and IS offered 2.2.3");
            var setup224 = Asset("PanGen-Setup-2.2.4.exe", setup.Length, "sha256:" + sha);
            var (available224, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.4", assets: setup224))), current: "2.2.3");
            Check(available224.Kind == UpdateCheckKind.Available
                  && available224.Release!.VersionText == "2.2.4"
                  && available224.Release.SetupAsset?.Name == "PanGen-Setup-2.2.4.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.4"))),
                      current: "2.2.4")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.4") > V("2.2.3"),
                  "2.2.4: offered to a 2.2.3 install with its exact Setup asset; a 2.2.4 install is up to date");
            var setup225 = Asset("PanGen-Setup-2.2.5.exe", setup.Length, "sha256:" + sha);
            var (available225, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.5", assets: setup225))), current: "2.2.4");
            Check(available225.Kind == UpdateCheckKind.Available
                  && available225.Release!.VersionText == "2.2.5"
                  && available225.Release.SetupAsset?.Name == "PanGen-Setup-2.2.5.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.5"))),
                      current: "2.2.5")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.5") > V("2.2.4"),
                  "2.2.5: offered to a 2.2.4 install with its exact Setup asset; a 2.2.5 install is up to date");
            var setup226 = Asset("PanGen-Setup-2.2.6.exe", setup.Length, "sha256:" + sha);
            var (available226, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.6", assets: setup226))), current: "2.2.5");
            Check(available226.Kind == UpdateCheckKind.Available
                  && available226.Release!.VersionText == "2.2.6"
                  && available226.Release.SetupAsset?.Name == "PanGen-Setup-2.2.6.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.6"))),
                      current: "2.2.6")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.6") > V("2.2.5"),
                  "2.2.6: offered to a 2.2.5 install with its exact Setup asset; a 2.2.6 install is up to date");
            var setup227 = Asset("PanGen-Setup-2.2.7.exe", setup.Length, "sha256:" + sha);
            var (available227, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.7", assets: setup227))), current: "2.2.6");
            Check(available227.Kind == UpdateCheckKind.Available
                  && available227.Release!.VersionText == "2.2.7"
                  && available227.Release.SetupAsset?.Name == "PanGen-Setup-2.2.7.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.7"))),
                      current: "2.2.7")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.7") > V("2.2.6"),
                  "2.2.7: offered to a 2.2.6 install with its exact Setup asset; a 2.2.7 install is up to date");
            var setup228 = Asset("PanGen-Setup-2.2.8.exe", setup.Length, "sha256:" + sha);
            var (available228, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.8", assets: setup228))), current: "2.2.7");
            Check(available228.Kind == UpdateCheckKind.Available
                  && available228.Release!.VersionText == "2.2.8"
                  && available228.Release.SetupAsset?.Name == "PanGen-Setup-2.2.8.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.8"))),
                      current: "2.2.8")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.8") > V("2.2.7"),
                  "2.2.8: offered to a 2.2.7 install with its exact Setup asset; a 2.2.8 install is up to date");
            var setup229 = Asset("PanGen-Setup-2.2.9.exe", setup.Length, "sha256:" + sha);
            var (available229, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.9", assets: setup229))), current: "2.2.8");
            Check(available229.Kind == UpdateCheckKind.Available
                  && available229.Release!.VersionText == "2.2.9"
                  && available229.Release.SetupAsset?.Name == "PanGen-Setup-2.2.9.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.9"))),
                      current: "2.2.9")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.9") > V("2.2.8"),
                  "2.2.9: offered to a 2.2.8 install with its exact Setup asset; a 2.2.9 install is up to date");
            var setup2210 = Asset("PanGen-Setup-2.2.10.exe", setup.Length, "sha256:" + sha);
            var (available2210, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.10", assets: setup2210))), current: "2.2.9");
            Check(available2210.Kind == UpdateCheckKind.Available
                  && available2210.Release!.VersionText == "2.2.10"
                  && available2210.Release.SetupAsset?.Name == "PanGen-Setup-2.2.10.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.10"))),
                      current: "2.2.10")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.10") > V("2.2.9"),
                  "2.2.10: offered to a 2.2.9 install with its exact Setup asset; a 2.2.10 install is up to date");
            var setup2211 = Asset("PanGen-Setup-2.2.11.exe", setup.Length, "sha256:" + sha);
            var (available2211, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.11", assets: setup2211))), current: "2.2.10");
            Check(available2211.Kind == UpdateCheckKind.Available
                  && available2211.Release!.VersionText == "2.2.11"
                  && available2211.Release.SetupAsset?.Name == "PanGen-Setup-2.2.11.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.11"))),
                      current: "2.2.11")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.11") > V("2.2.10"),
                  "2.2.11: offered to a 2.2.10 install with its exact Setup asset; a 2.2.11 install is up to date");
            var setup2212 = Asset("PanGen-Setup-2.2.12.exe", setup.Length, "sha256:" + sha);
            var (available2212, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.12", assets: setup2212))), current: "2.2.11");
            Check(available2212.Kind == UpdateCheckKind.Available
                  && available2212.Release!.VersionText == "2.2.12"
                  && available2212.Release.SetupAsset?.Name == "PanGen-Setup-2.2.12.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.12"))),
                      current: "2.2.12")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.12") > V("2.2.11"),
                  "2.2.12: offered to a 2.2.11 install with its exact Setup asset; a 2.2.12 install is up to date");
            var setup2213 = Asset("PanGen-Setup-2.2.13.exe", setup.Length, "sha256:" + sha);
            var (available2213, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.13", assets: setup2213))), current: "2.2.12");
            Check(available2213.Kind == UpdateCheckKind.Available
                  && available2213.Release!.VersionText == "2.2.13"
                  && available2213.Release.SetupAsset?.Name == "PanGen-Setup-2.2.13.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.13"))),
                      current: "2.2.13")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.13") > V("2.2.12"),
                  "2.2.13: offered to a 2.2.12 install with its exact Setup asset; a 2.2.13 install is up to date");
            var setup2214 = Asset("PanGen-Setup-2.2.14.exe", setup.Length, "sha256:" + sha);
            var (available2214, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.14", assets: setup2214))), current: "2.2.13");
            Check(available2214.Kind == UpdateCheckKind.Available
                  && available2214.Release!.VersionText == "2.2.14"
                  && available2214.Release.SetupAsset?.Name == "PanGen-Setup-2.2.14.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.14"))),
                      current: "2.2.14")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.14") > V("2.2.13"),
                  "2.2.14: offered to a 2.2.13 install with its exact Setup asset; a 2.2.14 install is up to date");
            var setup2215 = Asset("PanGen-Setup-2.2.15.exe", setup.Length, "sha256:" + sha);
            var (available2215, _) = await CheckWith((_, _) =>
                Task.FromResult(Json(ReleaseJson(tag: "v2.2.15", assets: setup2215))), current: "2.2.14");
            Check(available2215.Kind == UpdateCheckKind.Available
                  && available2215.Release!.VersionText == "2.2.15"
                  && available2215.Release.SetupAsset?.Name == "PanGen-Setup-2.2.15.exe"
                  && (await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.15"))),
                      current: "2.2.15")).Result.Kind == UpdateCheckKind.UpToDate
                  && V("2.2.15") > V("2.2.14"),
                  "2.2.15: offered to a 2.2.14 install with its exact Setup asset; a 2.2.15 install is up to date");
            // The mapping itself, and what it must never touch:
            // every published old-line release translates; the new
            // line's own numbers, anything at or below 2.0.4, and
            // a genuinely newer version all compare as-is.
            Check(PanVersionRenumber.ToCurrentLine(V("2.2.0")) == V("2.1.0")
                  && PanVersionRenumber.ToCurrentLine(V("2.3.0")) == V("2.1.0")
                  && PanVersionRenumber.ToCurrentLine(V("2.4.0")) == V("2.1.0")
                  && PanVersionRenumber.ToCurrentLine(V("2.5.0")) == V("2.1.0")
                  && PanVersionRenumber.ToCurrentLine(V("2.6.0")) == V("2.1.0")
                  && PanVersionRenumber.ToCurrentLine(V("2.4.1")) == V("2.1.1")
                  && PanVersionRenumber.ToCurrentLine(V("2.6.1")) == V("2.1.2")
                  && PanVersionRenumber.ToCurrentLine(V("2.7.0")) == V("2.2.0")
                  && PanVersionRenumber.ToCurrentLine(V("2.7.1")) == V("2.2.1")
                  && PanVersionRenumber.ToCurrentLine(V("2.7.2")) == V("2.2.2")
                  && PanVersionRenumber.ToCurrentLine(V("2.1.0")) == V("2.1.0")
                  && PanVersionRenumber.ToCurrentLine(V("2.0.4")) == V("2.0.4")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.2")) == V("2.2.2")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.5")) == V("2.2.5")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.6")) == V("2.2.6")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.7")) == V("2.2.7")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.8")) == V("2.2.8")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.9")) == V("2.2.9")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.10")) == V("2.2.10")
                  && PanVersionRenumber.ToCurrentLine(V("2.2.11")) == V("2.2.11")
                  && PanVersionRenumber.IsOldLine(V("2.7.2"))
                  && !PanVersionRenumber.IsOldLine(V("2.2.2")),
                  "renumber map: the ten old-line releases translate; everything else is itself");
            Check((await CheckWith((_, _) => Task.FromResult(Json(ReleaseJson(tag: "v2.2.5"))),
                      current: "2.7.2")).Result.Kind == UpdateCheckKind.Available
                  && UpdateRules.ShouldPrompt(V("2.2.5"), V("2.7.2"), null)
                  && !UpdateRules.ShouldPrompt(V("2.2.5"), V("2.2.6"), null)
                  && !UpdateRules.ShouldPrompt(V("2.2.2"), V("2.7.2"), null),
                  "renumber: a 2.7.2 install is offered and prompted 2.2.5; a newer install is not prompted; its own mapped release is not news");
            var limited = (await CheckWith((_, _) =>
                Task.FromResult(Json("{}", HttpStatusCode.Forbidden)))).Result;
            var malformed = (await CheckWith((_, _) =>
                Task.FromResult(Json("{ definitely not json")))).Result;
            var offline = (await CheckWith((_, _) =>
                throw new HttpRequestException("No such host is known."))).Result;
            var slow = (await CheckWith(async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return Json(ReleaseJson());
            }, timeout: TimeSpan.FromMilliseconds(100))).Result;
            Check(limited.Kind == UpdateCheckKind.Failed && limited.Error!.Contains("rate-limiting")
                  && malformed.Kind == UpdateCheckKind.Failed
                  && offline.Kind == UpdateCheckKind.Failed && offline.Error!.Contains("internet")
                  && slow.Kind == UpdateCheckKind.Failed && slow.Error!.Contains("in time"),
                  "403, malformed JSON, offline and timeout are plain failures, never exceptions");

            // ---- the download ------------------------------------------
            async Task<string> DownloadWith(UpdateRelease rel,
                Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply,
                string folder, Action<long, long>? progress = null, CancellationToken ct = default) =>
                await new UpdateClient(new FakeGitHub { Reply = reply })
                    .DownloadSetupAsync(rel, folder, progress, ct);
            async Task<string> Refused(UpdateRelease rel,
                Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply,
                string folder)
            {
                try { await DownloadWith(rel, reply, folder); return ""; }
                catch (UpdateException e) { return e.Message; }
            }

            string good = Path.Combine(root, "good");
            long reported = 0;
            string downloaded = await DownloadWith(release, (request, _) =>
            {
                if (request.RequestUri!.Host == "github.com")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri(
                        "https://release-assets.githubusercontent.com/github-production-release-asset/1/2?sig=x");
                    return Task.FromResult(redirect);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new ByteArrayContent(setup) });
            }, good, (done, _) => reported = done);
            Check(File.ReadAllBytes(downloaded).SequenceEqual(setup)
                  && Path.GetFileName(downloaded) == "PanGen-Setup-1.6.exe"
                  && reported == setup.Length
                  && Directory.GetFiles(good).Length == 1,
                  "download: GitHub CDN redirect followed, real progress, size and SHA-256 proven");

            string bad = Path.Combine(root, "bad");
            string mismatch = await Refused(release, (_, _) => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(setup.Select(b => (byte)(b ^ 1)).ToArray()) }), bad);
            string oversized = await Refused(release, (_, _) => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(setup.Concat(new byte[] { 1 }).ToArray()) }), bad);
            string foreignHop = await Refused(release, (_, _) =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://evil.example/PanGen-Setup-1.6.exe");
                return Task.FromResult(redirect);
            }, bad);
            Check(mismatch.Contains("SHA-256") && oversized.Contains("larger")
                  && foreignHop.Contains("evil.example")
                  && (!Directory.Exists(bad) || Directory.GetFiles(bad).Length == 0),
                  "hash mismatch, oversized body and a foreign redirect: thrown away, nothing left");

            var noSetup = UpdateClient.ParseRelease(ReleaseJson(assets:
                Asset("PanGen-1.6.zip", 10, "sha256:" + sha)))!;
            var noDigest = UpdateClient.ParseRelease(ReleaseJson(assets:
                Asset("PanGen-Setup-1.6.exe", setup.Length, null)))!;
            var foreign = UpdateClient.ParseRelease(ReleaseJson(assets:
                Asset("PanGen-Setup-1.6.exe", setup.Length, "sha256:" + sha,
                    "https://evil.example/PanGen-Setup-1.6.exe")))!;
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> never =
                (_, _) => throw new Exception("the network must not be touched");
            Check((await Refused(noSetup, never, bad)).Contains("does not include")
                  && (await Refused(noDigest, never, bad)).Contains("unverified")
                  && (await Refused(foreign, never, bad)).Contains("refused"),
                  "missing Setup, missing digest, foreign address: refused before any request");

            // Cancelled halfway through the body: no partial, no exe.
            string cancelledFolder = Path.Combine(root, "cancelled");
            using var cts = new CancellationTokenSource();
            bool cancelled = false;
            try
            {
                await DownloadWith(release, (_, _) => Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StreamContent(new Trickle(setup, cts)) }),
                    cancelledFolder, ct: cts.Token);
            }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && Directory.GetFiles(cancelledFolder).Length == 0,
                  "a cancelled download leaves neither a partial nor an exe");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// Serves one chunk, then cancels the download it is feeding.
    private sealed class Trickle : Stream
    {
        private readonly byte[] _data;
        private readonly CancellationTokenSource _cts;
        private int _at;
        public Trickle(byte[] data, CancellationTokenSource cts) { _data = data; _cts = cts; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,
            CancellationToken ct = default)
        {
            if (_at > 0)
            {
                _cts.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            int n = Math.Min(64, Math.Min(buffer.Length, _data.Length - _at));
            _data.AsMemory(_at, n).CopyTo(buffer);
            _at += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
