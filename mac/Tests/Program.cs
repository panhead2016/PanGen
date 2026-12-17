using PanGenMac.Core;

var passed = 0; var failed = new List<string>();
void Check(string name, bool ok, string? detail = null)
{
    if (ok) passed++;
    else failed.Add(detail is null ? name : $"{name}: {detail}");
}
void Eq<T>(string name, T got, T want) => Check(name, EqualityComparer<T>.Default.Equals(got, want), $"got {got}, want {want}");
void Throws(string name, Action a)
{
    try { a(); Check(name, false, "did not throw"); } catch { passed++; }
}

// ---------- prompts, exact ----------
Eq("trigger", Prompts.Trigger,
    "Outpaint the image: replace the solid gray areas with a seamless continuation of the scene, keeping the existing picture unchanged.");
Eq("training blank", Prompts.TrainingPrompt(""), Prompts.Trigger);
Eq("training null", Prompts.TrainingPrompt(null), Prompts.Trigger);
Eq("training whitespace", Prompts.TrainingPrompt("  \n "), Prompts.Trigger);
Eq("training exact prefill", Prompts.TrainingPrompt(Prompts.BackgroundPrompt), Prompts.Trigger);
Eq("training padded old prefill", Prompts.TrainingPrompt("  " + Prompts.OldBackgroundPrompt + "  "), Prompts.Trigger);
var custom = "A  whole-picture,\nwith odd spacing -- no full stop";
Eq("training custom verbatim", Prompts.TrainingPrompt(custom), Prompts.Trigger + " Scene: " + custom);
Check("training custom has no edge completion", !Prompts.TrainingPrompt(custom).Contains(Prompts.EdgeCompletion));
Check("non-prefill description not erased",
    Prompts.TrainingPrompt("a quiet dock at dusk, whole picture").Contains("Scene: a quiet dock"));
Eq("edited prefill verbatim", Prompts.TrainingPrompt(Prompts.BackgroundPrompt + " edited"),
    Prompts.Trigger + " Scene: " + Prompts.BackgroundPrompt + " edited");
Eq("original blank", Prompts.OriginalPrompt(""), Prompts.Trigger + " " + Prompts.EdgeCompletion);
Check("original adds full stop", Prompts.OriginalPrompt("  quiet dock  ").Contains("Scene: quiet dock. "));
Check("original sends prefill", Prompts.OriginalPrompt(Prompts.BackgroundPrompt).Contains(Prompts.BackgroundPrompt));
Check("original old maps to current",
    Prompts.OriginalPrompt(Prompts.OldBackgroundPrompt).Contains(Prompts.BackgroundPrompt) &&
    !Prompts.OriginalPrompt(Prompts.OldBackgroundPrompt).Contains(Prompts.OldBackgroundPrompt));
Check("edge completion under 900", Prompts.EdgeCompletion.Length < 900, Prompts.EdgeCompletion.Length.ToString());
Throws("unknown route", () => Prompts.ForRoute("nope", ""));

// ---------- geometry ----------
Eq("aligned placement pinned",
    Geometry.AlignedPlacement(new Placement(966, 0, 564, 704), new Size2(2496, 704), new Size2(3754, 1056)),
    new Placement(1452, 0, 850, 1056));

var frames = new Dictionary<string, (Size2 Full, Size2 Safe, string Anchor)>
{
    ["iphone"] = (new(896, 1952), new(672, 1472), "bottom"),
    ["ipad"] = (new(1152, 1536), new(864, 1152), "bottom"),
    ["ultrawide"] = (new(2496, 704), new(1920, 544), "center"),
    ["mac"] = (new(1632, 1056), new(1248, 800), "center"),
    ["16:9"] = (new(1760, 992), new(1312, 736), "center"),
};
var stageTable = new (Size2 Source, Dictionary<string, (int, int)> Want)[]
{
    (new(1440, 1799), new() { ["iphone"] = (1,1), ["ipad"] = (1,1), ["ultrawide"] = (2,2), ["mac"] = (1,1), ["16:9"] = (1,2) }),
    (new(800, 1200),  new() { ["iphone"] = (1,1), ["ipad"] = (1,1), ["ultrawide"] = (3,3), ["mac"] = (2,2), ["16:9"] = (2,2) }),
    (new(1920, 1080), new() { ["iphone"] = (2,2), ["ipad"] = (2,2), ["ultrawide"] = (1,1), ["mac"] = (1,1), ["16:9"] = (1,1) }),
    (new(1000, 1000), new() { ["iphone"] = (2,2), ["ipad"] = (1,1), ["ultrawide"] = (2,2), ["mac"] = (1,1), ["16:9"] = (1,1) }),
};
foreach (var (source, want) in stageTable)
foreach (var (key, f) in frames)
{
    Eq($"stages {source} {key} full",
        Geometry.StageCount(Geometry.FitWholePhoto(source, f.Full, f.Anchor), f.Full), want[key].Item1);
    Eq($"stages {source} {key} safe/standard",
        Geometry.StageCount(Geometry.FitWholePhoto(source, f.Safe, f.Anchor), f.Safe), want[key].Item2);
}

// Mac Standard reproduces the safe column canvases
Eq("mac standard ultrawide canvas", Presets.Canvas(Presets.ByKey("ultrawide"), "standard"), new Size2(1920, 544));
Eq("mac standard iphone canvas", Presets.Canvas(Presets.ByKey("iphone"), "standard"), new Size2(672, 1472));
foreach (var p in Presets.All)
foreach (var mode in new[] { "standard", "safe" })
{
    var c = Presets.Canvas(p, mode);
    Check($"canvas {p.Key} {mode} grid/caps", c.W % 32 == 0 && c.H % 32 == 0 && c.W <= 2048 && c.H <= 2048 && c.Area <= 1024L * 1024, c.ToString());
}

// the extreme portrait case, exact (Mac Standard)
var extreme = Geometry.Plan(new Size2(1440, 1799), new Size2(1920, 544), "center");
Eq("extreme placement", extreme.Placement, new Placement(742, 0, 435, 544));
Check("extreme kept", Math.Abs(extreme.KeptFraction - 0.2266) < 0.001, extreme.KeptFraction.ToString());
Eq("extreme stages", extreme.Stages.Count, 2);
Eq("extreme intermediate rect", extreme.Stages[0].Rect, new Placement(503, 0, 914, 544));
Eq("extreme stage1 canvas capped", extreme.Stages[0].CanvasSize, new Size2(1280, 768));
Eq("extreme final canvas", extreme.Stages[1].CanvasSize, new Size2(1920, 544));
Check("extreme extensions 1", extreme.Stages[0] is { ExtLeft: 239, ExtRight: 240, ExtTop: 0, ExtBottom: 0 },
    $"{extreme.Stages[0].ExtLeft},{extreme.Stages[0].ExtRight},{extreme.Stages[0].ExtTop},{extreme.Stages[0].ExtBottom}");
Check("extreme extensions 2", extreme.Stages[1] is { ExtLeft: 503, ExtRight: 503, ExtTop: 0, ExtBottom: 0 });
Eq("windows uncapped intermediate",
    Geometry.IntermediateSize(new Size2(1186, 704), 2496L * 704, capped: false), new Size2(1728, 1024));

// never-crops + sweep invariants
var sources = new[] { new Size2(1440,1799), new Size2(800,1200), new Size2(1920,1080), new Size2(1000,1000),
    new Size2(900,1600), new Size2(4032,3024), new Size2(600,2400), new Size2(3000,800) };
foreach (var source in sources)
foreach (var preset in Presets.All)
foreach (var mode in new[] { "standard", "safe" })
{
    var frame = Presets.Canvas(preset, mode);
    var plan = Geometry.Plan(source, frame, preset.Anchor);
    var p = plan.Placement;
    var ok = p.X >= 0 && p.Y >= 0 && p.Right <= frame.W && p.Bottom <= frame.H &&
             (p.Width == frame.W || p.Height == frame.H) &&
             Math.Abs((double)p.Width / p.Height - (double)source.W / source.H) < 0.02 * (double)source.W / source.H + 0.01;
    Check($"never crops {source} {preset.Key} {mode}", ok, p.ToString());
    var last = plan.Stages[^1];
    Check($"plan ends at frame {source} {preset.Key} {mode}", last.Rect == new Placement(0, 0, frame.W, frame.H));
    foreach (var s in plan.Stages)
    {
        Check($"stage caps {source} {preset.Key} {mode} #{s.Index}",
            s.CanvasSize.Area <= 1024L * 1024 && s.CanvasSize.W <= 2048 && s.CanvasSize.H <= 2048 &&
            s.CanvasSize.W % 32 == 0 && s.CanvasSize.H % 32 == 0, s.CanvasSize.ToString());
        Check($"stage kept {source} {preset.Key} {mode} #{s.Index}", s.RectKeptFraction >= 0.449, s.RectKeptFraction.ToString());
        Check($"stage sides {source} {preset.Key} {mode} #{s.Index}",
            Math.Max(s.ExtLeft, s.ExtRight) <= s.KnownRect.Width && Math.Max(s.ExtTop, s.ExtBottom) <= s.KnownRect.Height);
    }
    if (preset.Anchor == "bottom")
        Check($"bottom anchor {source} {preset.Key} {mode}", p.Bottom == frame.H);
}
Throws("stages=0 raises", () => Geometry.Plan(new Size2(100, 100), new Size2(1024, 1024), "center", 0));
Throws("unknown anchor", () => Geometry.FitWholePhoto(new Size2(10, 10), new Size2(100, 100), "sideways"));
Throws("qwen canvas over cap refused", () => Geometry.ValidateQwenEditCanvas(new Size2(2560, 544)));
Throws("qwen canvas off grid refused", () => Geometry.ValidateQwenEditCanvas(new Size2(1920, 540)));
Throws("klein canvas over cap refused", () => Geometry.ValidateKleinCanvas(new Size2(1600, 1024)));
var kleinSize = Geometry.KleinEditSize(new Size2(4032, 3024));
Check("klein edit size capped", kleinSize.W <= 1536 && kleinSize.H <= 1536 && kleinSize.W % 32 == 0, kleinSize.ToString());
Eq("repair px same size", Geometry.BoundaryRepairPx(new Size2(1920, 544), new Size2(1920, 544)), 4);
Eq("7680 is ultrawide only", Presets.FinalSize(Presets.ByKey("ultrawide"), "standard", true), new Size2(7680, 2160));
Eq("shape final = native", Presets.FinalSize(Presets.ByKey("square"), "safe"), new Size2(768, 768));

// ---------- seeds / names ----------
Eq("seed 0 is real", Seeds.Parse("0"), 0L);
Eq("seed blank random in range", Seeds.Parse("", new Random(1)) is >= 0 and <= Seeds.SeedMax, true);
Throws("seed negative", () => Seeds.Parse("-1"));
Throws("seed overflow", () => Seeds.Parse("2147483648"));
Throws("seed float", () => Seeds.Parse("1.5"));
try { Seeds.Parse("x"); } catch (ArgumentException ex) { Eq("seed refusal text", ex.Message, Seeds.Refusal); }
Eq("seed offset wraps", Seeds.Offset(Seeds.SeedMax, 2), 1L);
Eq("stem sanitised", Naming.SanitisedStem("/a/b/My Photo!! (1).jpg"), "My-Photo-1");
Check("stem capped", Naming.SanitisedStem(new string('a', 100) + ".png").Length <= 48);

// ---------- imaging ----------
var flat = new RgbImage(64, 48, 128);
Eq("lanczos flat stays flat", flat.ResizeLanczos(200, 30).Get(100, 15), (128, 128, 128));
Eq("box flat stays flat", flat.ResizeBox(17, 9).Get(8, 4), (128, 128, 128));
Eq("blur flat stays flat", flat.GaussianBlur(10).Get(0, 0), (128, 128, 128));
var checker = new RgbImage(256, 256);
for (var y = 0; y < 256; y++) for (var x = 0; x < 256; x++) { var v = (x + y) % 2 == 0 ? 0 : 255; checker.Set(x, y, v, v, v); }
var down = checker.ResizeLanczos(32, 32).Get(16, 16);
Check("lanczos downsample does not alias to an extreme", down.R is > 60 and < 195, down.ToString());
Eq("gain map exact 1", Seam.GainValue(100, 100), 128);
Eq("gain map cap lo", Seam.GainValue(0, 255), 100);
Eq("gain map cap hi", Seam.GainValue(255, 0), 164);
Eq("gain apply integer", (int)Seam.GainApply(200, 100, 100), 200);
Eq("repair weight same", Seam.RepairWeight(40), 1.0);
Eq("repair weight different", Seam.RepairWeight(90), 0.0);
Check("repair weight middle smoothstep", Math.Abs(Seam.RepairWeight(65) - 0.5) < 1e-9);
Eq("tone lut move clamped", (int)Seam.ToneLut(1.18, 32, 255), 255);
Eq("tone lut identity", (int)Seam.ToneLut(1.0, 0, 77), 77);

// ---------- seam composite (synthetic, measured tolerances) ----------
RgbImage Striped(int w, int h, int shift = 0)
{
    var img = new RgbImage(w, h);
    for (var y = 0; y < h; y++)
    for (var x = 0; x < w; x++)
    {
        var v = ((y / 24) % 2 == 0 ? 170 : 120) + shift + (x * 20 / Math.Max(1, w));
        img.Set(x, y, v, v - 10, v - 25);
    }
    return img;
}
{
    // Redraw slightly darker everywhere, with a dark line at the rectangle.
    var frame = Striped(900, 500, -18);
    var photo = Striped(300, 500);
    var p = new Placement(300, 0, 300, 500);
    for (var y = 0; y < 500; y++) { frame.Set(299, y, 30, 30, 30); frame.Set(600, y, 30, 30, 30); }
    var (result, treatment) = Seam.CompositePhotoBack(frame, photo, p, true, 6, 42);
    Check("seam tone applied", ((Dictionary<string, object?>)treatment["tone_match"]!)["applied"] is true);
    // Photo pixel-exact well beyond the feather.
    var exact = true;
    for (var y = 0; y < 500 && exact; y += 17)
    for (var x = 130; x < 170; x++)
        if (result.Get(300 + x, y) != photo.Get(x, y)) exact = false;
    Check("photo pixel-exact beyond feather", exact);
    // The dark boundary line is gone: just outside the seam is near the photo tone.
    var outside = result.Get(298, 250); var inside = photo.Get(2, 250);
    Check("dark boundary line removed", Math.Abs(outside.R - inside.R) < 45, $"{outside} vs {inside}");
    var far = result.Get(20, 250);
    Check("far background not wrecked", far.R is > 60 and < 220, far.ToString());
}
{
    // Wildly different redraw: refused, hard paste, photo pixel-exact everywhere.
    var frame = new RgbImage(900, 500);
    for (var y = 0; y < 500; y++) for (var x = 0; x < 900; x++) frame.Set(x, y, 20, 200, 40);
    var photo = Striped(300, 500);
    var p = new Placement(300, 0, 300, 500);
    var (result, treatment) = Seam.CompositePhotoBack(frame, photo, p, true, 6, 42);
    Check("wild redraw refused", ((Dictionary<string, object?>)treatment["tone_match"]!)["applied"] is false);
    Check("refusal hard paste exact", result.Get(300, 10) == photo.Get(0, 10) && result.Get(599, 490) == photo.Get(299, 490));
}
{
    // Photo fills the frame: plain paste.
    var photo = Striped(200, 200);
    var (result, treatment) = Seam.CompositePhotoBack(new RgbImage(200, 200, 9), photo, new Placement(0, 0, 200, 200));
    Check("fills frame exact", result.Get(5, 5) == photo.Get(5, 5));
    Eq("fills frame feather 0", (int)treatment["interior_feather_px"]!, 0);
}
{
    // A continuation the crop cut off must survive the line repair: bright
    // subject touching the left edge, continuing outside.
    var frame = Striped(900, 500, -10);
    var photo = Striped(300, 500);
    for (var y = 200; y < 300; y++)
    {
        for (var x = 0; x < 60; x++) photo.Set(x, y, 240, 210, 180);
        for (var x = 220; x < 360; x++) frame.Set(x, y, 232, 202, 172);
    }
    var p = new Placement(300, 0, 300, 500);
    var (result, _) = Seam.CompositePhotoBack(frame, photo, p, true, 6, 7);
    var cont = result.Get(292, 250);
    Check("cut-off continuation survives", cont.R > 180, cont.ToString());
}

// ---------- terminal progress ----------
{
    var now = DateTimeOffset.Now;
    var t = new ProgressTracker(4, () => now);
    t.ReportStep("Generating", 5, 25);
    Check("real percent", Math.Abs(t.Percent!.Value - 5.0) < 0.01, t.Percent.ToString());
    t.Fail("engine said no");
    var frozen = t.Percent;
    t.ReportStep("Generating", 25, 25); t.PassCompleted(); t.SetPhase("late");
    Check("error terminal, late updates ignored", t.Status == ProgressTracker.State.Error && t.Percent == frozen);
    Eq("error headline", t.Headline, "Failed");
    Eq("real error kept", t.ErrorMessage, "engine said no");
    Check("error has no eta, not indeterminate", t.Eta is null && !t.Indeterminate);
    now = now.AddMinutes(5);
    Check("elapsed frozen at end", t.Elapsed < TimeSpan.FromMinutes(1));
}
{
    var t = new ProgressTracker(2);
    t.PassCompleted(); t.ReportStep("Generating", 17, 20); // 50 + 42.5/… = 92.5? (1+0.85)/2
    t.Cancel();
    Check("cancelled keeps last real percent", Math.Abs(t.Percent!.Value - 92.5) < 0.01, t.Percent.ToString());
    Check("cancelled no eta", t.Eta is null);
    Eq("cancelled headline", t.Headline, "Cancelled");
}
{
    var t = new ProgressTracker(3);
    t.Done();
    Check("done 100/0", t.Percent == 100.0 && t.Eta == TimeSpan.Zero && !t.Indeterminate);
    var s = new ProgressTracker(1);
    Check("no eta before real steps", s.Eta is null);
    s.Stop("engine stopped answering");
    Eq("stopped headline", s.Headline, "Stopped");
}

// ---------- catalog / downloads units ----------
Eq("qwen total bytes", Catalog.Qwen.TotalBytes, 11209108237L);
Eq("klein total bytes", Catalog.Klein.TotalBytes, 4619704367L);
Eq("ausboss bytes", Catalog.Ausboss.Bytes, 159436576L);
Eq("engine bytes", Catalog.EngineTarball.Bytes, 98356049L);
Check("qwen licence is research, not apache", Catalog.Qwen.Licence.Contains("Research") && !Catalog.Qwen.Licence.Contains("Apache"));
Check("pinned urls, no latest", !Catalog.EngineUrl.Contains("latest") && Catalog.Qwen.BaseUrl.Contains("1cdbb51e"));
Eq("content-range start", Downloader.ContentRangeStart("bytes 123-456/789"), 123L);
Eq("content-range junk", Downloader.ContentRangeStart("nonsense"), (long?)null);
Check("state matches", Downloader.StateMatches(new Downloader.PartState("u", 10, "\"e\""), "u", 10, "\"e\""));
Check("state etag change restarts", !Downloader.StateMatches(new Downloader.PartState("u", 10, "\"e\""), "u", 10, "\"f\""));
Check("state size change restarts", !Downloader.StateMatches(new Downloader.PartState("u", 10, null), "u", 11, null));
{
    var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pangen-tests-" + Guid.NewGuid().ToString("N"))).FullName;
    var f = Path.Combine(dir, "x.bin");
    File.WriteAllText(f, "hello\n");
    // known git blob id for "hello\n"
    Eq("git blob sha1", await Downloader.GitBlobHex(f), "ce013625030ba8dba906f756967f9e9ca394464a");
    var sha = await Downloader.Sha256Hex(f);
    await Downloader.Verify(f, new RemoteFile("x.bin", 6, sha, null));
    passed++; // verify good file
    try { await Downloader.Verify(f, new RemoteFile("x.bin", 7, sha, null)); Check("verify size", false); }
    catch { passed++; }
    try { await Downloader.Verify(f, new RemoteFile("x.bin", 6, new string('0', 64), null)); Check("verify hash", false); }
    catch { passed++; }
    Check("installed exact size", Downloader.Installed(f, new RemoteFile("x.bin", 6, null, null)));
    File.WriteAllText(f + ".part.json", "{}");
    Check("state present means not installed", !Downloader.Installed(f, new RemoteFile("x.bin", 6, null, null)));

    // output folder rules
    var setting = new OutputFolderSetting(dir);
    var customDir = Path.Combine(dir, "My Pictures ü");
    Check("choose creates", setting.Choose(customDir) is null && Directory.Exists(customDir));
    Eq("custom persists", new OutputFolderSetting(dir).Current, customDir);
    Directory.Delete(customDir);
    Throws("missing custom never recreated", () => setting.ResolveForJob());
    Check("missing custom still missing", !Directory.Exists(customDir));
    setting.Reset();
    Check("reset to default", setting.ResolveForJob().EndsWith("Output"));
    Check("relative refused", setting.Choose("relative/path") is not null);
    Check("app-data refused", setting.Choose(dir) is not null);

    // history corrupt backup + whitelist + dedupe
    var history = new HistoryStore(Path.Combine(dir, "history.json"));
    File.WriteAllText(Path.Combine(dir, "history.json"), "{not json");
    Eq("corrupt history reads empty", history.Load().Count, 0);
    Check("corrupt backed up", Directory.GetFiles(dir, "history.json.corrupt-*.bak").Length == 1);
    history.Add(new() { ["file"] = "a.png", ["output_dir"] = dir, ["prompt"] = "p" });
    history.Add(new() { ["file"] = "a.png", ["output_dir"] = dir, ["prompt"] = "p2" });
    Eq("history dedupe", history.Load().Count, 1);
    var wl = HistoryStore.WhitelistSettings(new Dictionary<string, object?>
        { ["task"] = "wallpaper", ["secret_path"] = "/x", ["mode"] = new string('m', 300) });
    Check("settings whitelist", wl.ContainsKey("task") && !wl.ContainsKey("secret_path") && ((string)wl["mode"]!).Length == 200);

    // atomic write + unique names
    AtomicFile.WriteBytes(Path.Combine(dir, "a.png"), new byte[] { 1, 2, 3 });
    var reserved = new HashSet<string>();
    Eq("unique skips existing", Naming.Unique(dir, "a", reserved, _ => false), "a-2");
    Eq("unique respects reservation", Naming.Unique(dir, "a", reserved, _ => false), "a-3");
    Directory.Delete(dir, true);
}


// ---------- plain background (Windows 1.6.4 method, Mac staging) ----------
{
    // Synthetic studio wall: lavender top, soft pink band, cream below,
    // subject block centre. Square photo -> iPhone standard (672x1472
    // native, bottom anchor): placement 672x672, top depth 800 (1.19x),
    // kept 45.7%, normally 2 stages -- the one-stage exception case.
    RgbImage StudioWall()
    {
        var img = new RgbImage(1000, 1000);
        var bands = new (double At, int R, int G, int B)[]
        {
            (0.00, 205, 195, 225), // lavender
            (0.12, 230, 195, 205), // soft pink band
            (0.30, 235, 225, 205), // cream
            (1.00, 235, 225, 205),
        };
        for (var y = 0; y < 1000; y++)
        {
            var t = y / 999.0;
            var i = 0;
            while (i < bands.Length - 2 && t > bands[i + 1].At) i++;
            var (a, b) = (bands[i], bands[i + 1]);
            var f = Math.Clamp((t - a.At) / Math.Max(1e-9, b.At - a.At), 0, 1);
            int Lerp(int u, int v) => (int)Math.Round(u + (v - u) * f);
            for (var x = 0; x < 1000; x++)
                img.Set(x, y, Lerp(a.R, b.R), Lerp(a.G, b.G), Lerp(a.B, b.B));
        }
        for (var y = 250; y < 920; y++)           // subject block
            for (var x = 400; x < 600; x++)
                img.Set(x, y, 70, 60, 90);
        return img;
    }
    var iphone = Presets.ByKey("iphone");
    var frame = Presets.Canvas(iphone, "standard");
    Eq("plain test frame is Mac native iPhone", frame, new Size2(672, 1472));
    var studio = StudioWall();
    var reading = PlainBackground.Measure(studio, frame, iphone.Anchor);
    Check("studio wall measures plain", reading.Plain,
        string.Join("; ", reading.Sides.Select(kv =>
            $"{kv.Key} cells={kv.Value.PlainCells:0.00} tex={kv.Value.Texture:0.00} " +
            $"depthRange={kv.Value.DepthRange} cross={kv.Value.CrossBands} rep={kv.Value.RepeatedBands}")));
    Check("studio kept inside training range", reading.KeptFraction >= 0.45,
        reading.KeptFraction.ToString("0.000"));
    Eq("studio normally staged", reading.PlannedStages, 2);
    Check("studio one-stage exception", reading.OneStageException);
    Eq("one-stage plan has one stage",
        Geometry.Plan(studio.Size, frame, iphone.Anchor, stagesOverride: 1).Stages.Count, 1);
    var (sent, added) = PlainBackground.PromptFor(Prompts.TrainingRoute, "", reading);
    Check("plain scene added on blank training prompt", added);
    Eq("plain prompt exact", sent, Prompts.Trigger + " " + PlainBackground.Scene);
    Eq("plain scene exact Windows sentence", PlainBackground.Scene,
        "Scene: the subject against a plain, empty, unbroken background that fills the whole picture, " +
        "with soft light and colour changing only gradually from edge to edge.");
    var (sentPrefill, addedPrefill) =
        PlainBackground.PromptFor(Prompts.TrainingRoute, Prompts.BackgroundPrompt, reading);
    Check("plain scene added on untouched prefill", addedPrefill && sentPrefill == sent);
    // User words are never rewritten, plain or not.
    var (sentUser, addedUser) =
        PlainBackground.PromptFor(Prompts.TrainingRoute, "a quiet dock at dusk", reading);
    Check("user prompt never rewritten", !addedUser &&
        sentUser == Prompts.TrainingPrompt("a quiet dock at dusk"));
    // Original route never gets the scene sentence.
    var (sentOriginal, addedOriginal) =
        PlainBackground.PromptFor(Prompts.OriginalRoute, "", reading);
    Check("original route never gets scene", !addedOriginal &&
        sentOriginal == Prompts.OriginalPrompt("") &&
        !sentOriginal.Contains(PlainBackground.Scene));
    var sidecar = reading.ToSidecar();
    Check("plain sidecar reading complete",
        sidecar["plain"] is true && sidecar["one_stage_exception"] is true &&
        sidecar.ContainsKey("kept_fraction") && sidecar.ContainsKey("planned_stages") &&
        ((Dictionary<string, object?>)sidecar["sides"]!).ContainsKey("top"));

    // Structured room: window frames and door edges everywhere.
    var room = new RgbImage(1000, 1000);
    for (var y = 0; y < 1000; y++)
        for (var x = 0; x < 1000; x++)
        {
            var frameLine = x % 125 < 10 || y % 125 < 10;
            var pane = (x / 125 + y / 125) % 2 == 0;
            if (frameLine) room.Set(x, y, 40, 35, 30);
            else if (pane) room.Set(x, y, 180, 200, 220);
            else room.Set(x, y, 150, 130, 110);
        }
    var roomReading = PlainBackground.Measure(room, frame, iphone.Anchor);
    Check("structured room not plain", !roomReading.Plain && !roomReading.OneStageException,
        string.Join("; ", roomReading.Sides.Select(kv =>
            $"{kv.Key} cells={kv.Value.PlainCells:0.00} tex={kv.Value.Texture:0.00}")));
    var (sentRoom, addedRoom) = PlainBackground.PromptFor(Prompts.TrainingRoute, "", roomReading);
    Check("structured room gets no scene", !addedRoom && sentRoom == Prompts.Trigger);
    // No large side (photo fills the frame) reads not plain, no error.
    var fills = PlainBackground.Measure(studio, new Size2(672, 672), "center");
    Check("no large side not plain, no error", !fills.Plain && fills.Error is null && fills.Sides.Count == 0);
}

// ---------- Qwen Best Quality edit/create request shape ----------
{
    var qwenEdit = PanGenMac.EditCreateRequests.Build(true, "qwen-id",
        "  make it dusk, verbatim  ", 7, new Size2(1024, 768), "aW1n");
    Eq("qwen edit steps", (int)qwenEdit["steps"]!, 25);
    Eq("qwen edit guidance", (double)qwenEdit["guidance_scale"]!, 1.0);
    Eq("qwen edit mode", (string)qwenEdit["mode"]!, "edit");
    Eq("qwen edit image sent", (string)qwenEdit["image"]!, "aW1n");
    Eq("qwen edit prompt verbatim trimmed", (string)qwenEdit["prompt"]!, "make it dusk, verbatim");
    Check("qwen edit has no LoRA", !qwenEdit.ContainsKey("lora_paths") && !qwenEdit.ContainsKey("lora_scales"));
    var qwenCreate = PanGenMac.EditCreateRequests.Build(true, "qwen-id",
        "a dock", 7, new Size2(1312, 736), null);
    Eq("qwen create steps", (int)qwenCreate["steps"]!, 25);
    Eq("qwen create size as given", (string)qwenCreate["size"]!, "1312x736");
    Check("qwen create sends no image/mode/lora",
        !qwenCreate.ContainsKey("image") && !qwenCreate.ContainsKey("mode") &&
        !qwenCreate.ContainsKey("lora_paths"));
    var kleinEdit = PanGenMac.EditCreateRequests.Build(false, "klein-id",
        "make it dusk", 7, new Size2(1024, 768), "aW1n");
    Eq("klein edit unchanged steps", (int)kleinEdit["steps"]!, 4);
    Check("klein edit no ref_resolution", !kleinEdit.ContainsKey("ref_resolution"));
    var qwenSize = Geometry.QwenEditSize(new Size2(4032, 3024));
    Check("qwen edit size capped ~1MP/1536/32",
        qwenSize.W <= 1536 && qwenSize.H <= 1536 && qwenSize.W % 32 == 0 && qwenSize.H % 32 == 0 &&
        qwenSize.Area <= 1024L * 1024, qwenSize.ToString());
    var qwenWide = Geometry.QwenEditSize(new Size2(6000, 1000));
    Check("qwen edit extreme aspect scaled not clamped",
        qwenWide.W <= 1536 && Math.Abs((double)qwenWide.W / qwenWide.H - 6.0) < 0.6, qwenWide.ToString());
}

Eq("version", PanGenVersion.Version, "2.0-beta.1");
Check("untested label", PanGenVersion.Untested.Contains("UNTESTED ON REAL MAC HARDWARE"));

// ---------- fake-engine end to end (Linux QA; NOT a real Mac or mlx-serve) ----------
// A scripted stand-in speaking the documented mlx-serve HTTP/SSE shapes:
// fills gray, redraws known content slightly darker. This proves PanGen's
// client, staging, composite, sidecar, History and batch isolation only.
// Opt-in: the build VM's network policy blocks .NET loopback TCP
// ("Other TCP connections is turned off"), so this could not run there.
// Run it anywhere loopback works with PANGEN_FAKE_ENGINE=1.
if (Environment.GetEnvironmentVariable("PANGEN_FAKE_ENGINE") == "1" && File.Exists("/usr/bin/python3"))
{
    var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pangen-fake-" + Guid.NewGuid().ToString("N"))).FullName;
    Environment.SetEnvironmentVariable("PANGEN_DATA_DIR", root);
    PanGenMac.Core.AppPaths.Ensure();
    Directory.CreateDirectory(PanGenMac.Core.AppPaths.EngineDir);
    File.WriteAllText(PanGenMac.Core.AppPaths.EngineBinary, """
        #!/usr/bin/python3
        import sys, json, base64, io
        from http.server import BaseHTTPRequestHandler, HTTPServer
        from PIL import Image, ImageEnhance
        args = sys.argv[1:]
        port = int(args[args.index('--port')+1])
        log = args[args.index('--log-file')+1]
        open(log,'a').write('[image] lora: matched 192 module-attachment(s) (FAKE ENGINE)\n')
        class H(BaseHTTPRequestHandler):
            def log_message(self,*a): pass
            def send_json(self,obj,code=200):
                b=json.dumps(obj).encode(); self.send_response(code)
                self.send_header('Content-Type','application/json'); self.send_header('Content-Length',str(len(b))); self.end_headers(); self.wfile.write(b)
            def do_GET(self):
                self.send_json({"status":"ok"} if self.path=='/health' else {"loading":[]})
            def do_POST(self):
                body=json.loads(self.rfile.read(int(self.headers.get('Content-Length',0))) or b'{}')
                if self.path=='/v1/load-model':
                    return self.send_json({"model":{"id":"fake-"+body['model'].rstrip('/').split('/')[-1],"loaded":True,"state":"ready"}})
                if self.path=='/v1/unload-model':
                    return self.send_json({"model":{"id":body.get('model'),"loaded":False,"state":"unloaded"}})
                w,h=[int(v) for v in body['size'].lower().split('x')]
                assert 'sampler' not in body and 'scheduler' not in body and 'denoise' not in body and 'mask' not in body and 'cfg' not in body
                if 'image' in body:
                    img=Image.open(io.BytesIO(base64.b64decode(body['image']))).convert('RGB')
                    assert img.size==(w,h), (img.size,(w,h))
                    px=img.load()
                    for y in range(h):
                        for x in range(w):
                            if px[x,y]==(128,128,128): px[x,y]=(150,140,125)
                    img=ImageEnhance.Brightness(img).enhance(0.92)
                else:
                    img=Image.new('RGB',(w,h),(90,110,160))
                buf=io.BytesIO(); img.save(buf,'PNG')
                self.send_response(200); self.send_header('Content-Type','text/event-stream'); self.end_headers()
                total=body.get('steps',4)
                for step in range(0,total+1,5):
                    self.wfile.write(f'data: {json.dumps({"type":"progress","stage":"Generating","step":step,"total":total})}\n\n'.encode()); self.wfile.flush()
                self.wfile.write(f'data: {json.dumps({"type":"complete","data":[{"b64_json":base64.b64encode(buf.getvalue()).decode()}]})}\n\n'.encode())
        HTTPServer(('127.0.0.1',port),H).serve_forever()
        """);
    File.SetUnixFileMode(PanGenMac.Core.AppPaths.EngineBinary,
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var photoPath = Path.Combine(root, "synthetic portrait.png");
    var synth = new RgbImage(720, 900);
    for (var y = 0; y < 900; y++) for (var x = 0; x < 720; x++)
        synth.Set(x, y, 160 + (y / 30 % 2) * 30, 140, 120 + x / 12);
    File.WriteAllBytes(photoPath, PanGenMac.Codec.EncodePng(synth));
    var corrupt = Path.Combine(root, "corrupt.png");
    File.WriteAllText(corrupt, "not an image");
    var outFolder = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
    using var engine = new PanGenMac.Engine();
    var jobs = new PanGenMac.Jobs(engine);
    var settings = new PanGenMac.JobSettings("wallpaper", "ultrawide", "standard",
        Prompts.TrainingRoute, Prompts.BackgroundPrompt, 42, 1, false, new Size2(1024, 1024), 2, false);
    var outcome = await jobs.Run(new[] { corrupt, photoPath }, settings, outFolder, CancellationToken.None);
    Eq("fake batch: one saved", outcome.Saved.Count, 1);
    Eq("fake batch: corrupt named and skipped", outcome.Failures.Count, 1);
    Check("fake failure names the photo", outcome.Failures[0].Contains("corrupt.png"));
    var savedPath = Path.Combine(outFolder, outcome.Saved[0]);
    var (resultImg, _) = PanGenMac.Codec.Decode(savedPath);
    Eq("fake ultrawide final size", resultImg.Size, new Size2(3754, 1056));
    Check("sidecar written", File.Exists(savedPath + ".json"));
    var sidecar = File.ReadAllText(savedPath + ".json");
    Check("sidecar honest", sidecar.Contains("1920x544") && sidecar.Contains("never cropped") &&
        sidecar.Contains("Qwen Research") && sidecar.Contains("\"native_7680_generation\": false"));
    Check("sidecar training trigger alone", sidecar.Contains(Prompts.Trigger) && !sidecar.Contains("Scene: the same scene"));
    Check("history recorded", new HistoryStore().Load().Count == 1);
    Check("engine lora line captured in app log", File.ReadAllText(PanGenMac.Log.Path_).Contains("matched 192"));
    var edit = await jobs.Run(new[] { photoPath },
        settings with { Task = "edit", Prompt = "make it dusk" }, outFolder, CancellationToken.None);
    Eq("fake klein edit saved", edit.Saved.Count, 1);
    var create = await jobs.Run(Array.Empty<string>(),
        settings with { Task = "create", Prompt = "a dock" }, outFolder, CancellationToken.None);
    Eq("fake klein create saved", create.Saved.Count, 1);
    var resize = await jobs.Run(new[] { photoPath },
        settings with { Task = "resize", ResizeScale = 2 }, outFolder, CancellationToken.None);
    Eq("lanczos resize saved", resize.Saved.Count, 1);
    Eq("resize size", PanGenMac.Codec.Decode(Path.Combine(outFolder, resize.Saved[0])).Image.Size, new Size2(1440, 1800));
    Check("help/about carry version, drop text, untested",
        PanGenMac.Copy.About.Contains("2.0-beta.1") && PanGenMac.Copy.DropTitle == "Drop an image or a whole folder here" &&
        PanGenMac.Copy.Help.Contains("UNTESTED ON REAL MAC HARDWARE") && PanGenMac.Copy.Help.Contains("not an AI upscale"));
    engine.Stop();
    Directory.Delete(root, true);
}


// Codec + resize job, no engine involved.
{
    var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pangen-codec-" + Guid.NewGuid().ToString("N"))).FullName;
    Environment.SetEnvironmentVariable("PANGEN_DATA_DIR", root);
    var img = new RgbImage(120, 80);
    for (var y = 0; y < 80; y++) for (var x = 0; x < 120; x++) img.Set(x, y, x * 2, y * 3, 99);
    var path = Path.Combine(root, "synthetic.png");
    File.WriteAllBytes(path, PanGenMac.Codec.EncodePng(img));
    var (back, _) = PanGenMac.Codec.Decode(path);
    Eq("png round trip size", back.Size, new Size2(120, 80));
    Eq("png round trip pixel", back.Get(10, 10), img.Get(10, 10));
    using var engine = new PanGenMac.Engine();
    var jobs = new PanGenMac.Jobs(engine);
    var outcome = await jobs.Run(new[] { path }, new PanGenMac.JobSettings(
        "resize", "mac", "standard", Prompts.TrainingRoute, "", 0, 1, false, new Size2(1024, 1024), 2, false),
        root, CancellationToken.None);
    Eq("resize job saved", outcome.Saved.Count, 1);
    Check("resize sidecar says not AI",
        File.ReadAllText(Path.Combine(root, outcome.Saved[0] + ".json")).Contains("does not fake one"));
    Directory.Delete(root, true);
    Check("copy: version/drop/untested/no fake upscale",
        PanGenMac.Copy.About.Contains("2.0-beta.1") &&
        PanGenMac.Copy.DropTitle == "Drop an image or a whole folder here" &&
        PanGenMac.Copy.Help.Contains("UNTESTED ON REAL MAC HARDWARE") &&
        PanGenMac.Copy.Help.Contains("not an AI upscale") &&
        PanGenMac.Copy.About.Contains("panhead2016"));
}

Console.WriteLine($"{passed} passed, {failed.Count} failed");
foreach (var f in failed.Take(40)) Console.WriteLine("FAIL " + f);
return failed.Count == 0 ? 0 : 1;
